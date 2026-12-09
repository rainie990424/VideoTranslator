using System.Diagnostics;
using System.Threading.Channels;

namespace VideoTranslator.Core;

/// <summary>One subtitle row. The same Id links the original text to its translation.</summary>
public sealed record SubtitleUpdate(
    int Id, string Original, string Language, string? Translation,
    double AudioSeconds, double AsrSeconds, double? TranslateSeconds, double DelaySeconds);

/// <summary>
/// Segments are recognised and translated strictly in order. With local models only one
/// runs at a time, because two 4-thread models on a 4-core CPU slow each other down.
/// </summary>
public sealed class Pipeline : IAsyncDisposable
{
    private const double MaxBacklogSeconds = 600;
    /// <summary>Longest audio that still fits Whisper's smaller window (see AudioContext).</summary>
    private const int MaxMergedSamples = (int)(12.8 * Wav.SampleRate);

    private sealed record Job(int Id, float[] Samples, long Created);
    private sealed record Pending(SubtitleUpdate Row, long Created);

    private readonly ISpeechRecognizer _asr;
    private readonly ITranslator _translator;
    private readonly Func<string> _language;
    private readonly Func<string, string> _postProcess;
    private readonly Channel<Job> _audio = Channel.CreateUnbounded<Job>();
    private readonly Channel<Pending> _text = Channel.CreateUnbounded<Pending>();
    private readonly SemaphoreSlim _cpu;
    private int _failed;
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _asrTask;
    private readonly Task _translateTask;
    private readonly object _lock = new();
    private double _backlogSeconds;
    private int _nextId;

    public event Action<SubtitleUpdate>? Updated;
    public event Action<string>? Problem;
    /// <summary>Raised once when the whole session has to stop; nothing more is sent.</summary>
    public event Action<string>? Fatal;

    public double BacklogSeconds { get { lock (_lock) return _backlogSeconds; } }

    public Pipeline(ISpeechRecognizer asr, ITranslator translator, Func<string> language,
        Func<string, string>? postProcess = null, bool oneModelAtATime = true)
    {
        _cpu = new SemaphoreSlim(oneModelAtATime ? 1 : 2);
        _asr = asr;
        _translator = translator;
        _language = language;
        _postProcess = postProcess ?? (s => s);
        _asrTask = Task.Run(RecognizeLoop);
        _translateTask = Task.Run(TranslateLoop);
    }

    private void Fail(string reason)
    {
        if (Interlocked.Exchange(ref _failed, 1) != 0) return;
        _cts.Cancel();
        Fatal?.Invoke(reason);
    }

    public void Enqueue(float[] samples)
    {
        if (Volatile.Read(ref _failed) != 0) return;
        double seconds = samples.Length / (double)Wav.SampleRate;
        lock (_lock)
        {
            if (_backlogSeconds + seconds > MaxBacklogSeconds)
            {
                Problem?.Invoke("落後超過 10 分鐘，這段聲音已略過。請暫停影片，或改用「較快」模式。");
                return;
            }
            _backlogSeconds += seconds;
        }
        _audio.Writer.TryWrite(new Job(Interlocked.Increment(ref _nextId), samples, Stopwatch.GetTimestamp()));
    }

    /// <summary>Waits until everything queued has been processed.</summary>
    public async Task CompleteAsync()
    {
        _audio.Writer.TryComplete();
        await _asrTask;
        await _translateTask;
    }

    private async Task RecognizeLoop()
    {
        var ct = _cts.Token;
        string previous = "";
        int repeats = 0;
        try
        {
            await foreach (var job in _audio.Reader.ReadAllAsync(ct))
            {
                var samples = job.Samples;
                double seconds = samples.Length / (double)Wav.SampleRate;
                try
                {
                    Transcript result;
                    var watch = new Stopwatch();
                    await _cpu.WaitAsync(ct);
                    try
                    {
                        // Recognising 3 seconds costs about as much as 12, so short pieces that
                        // queued up while we were busy are recognised together.
                        samples = MergeWaiting(samples);
                        seconds = samples.Length / (double)Wav.SampleRate;
                        watch.Start();
                        result = await _asr.TranscribeAsync(samples, _language(), ct);
                    }
                    finally { _cpu.Release(); }

                    var text = TextTools.CleanTranscript(result.Text);
                    if (text.Length == 0) continue;
                    // The same line a third time in a row is almost always a recognition loop.
                    repeats = text == previous ? repeats + 1 : 0;
                    previous = text;
                    if (repeats >= 2) continue;

                    var row = new SubtitleUpdate(job.Id, text, result.Language, null, seconds,
                        watch.Elapsed.TotalSeconds, null, Stopwatch.GetElapsedTime(job.Created).TotalSeconds);
                    Updated?.Invoke(row);
                    _text.Writer.TryWrite(new Pending(row, job.Created));
                }
                catch (FatalServiceException e) { Fail(e.Message); break; }
                catch (Exception e) when (!ct.IsCancellationRequested)
                {
                    Problem?.Invoke("有一段聲音辨識失敗：" + e.Message);
                }
                finally { lock (_lock) _backlogSeconds -= seconds; }
            }
        }
        catch (OperationCanceledException) { }
        finally { _text.Writer.TryComplete(); }
    }

    private float[] MergeWaiting(float[] first)
    {
        var parts = new List<float[]> { first };
        int length = first.Length;
        while (_audio.Reader.TryPeek(out var next) && length + next.Samples.Length <= MaxMergedSamples
               && _audio.Reader.TryRead(out next))
        {
            parts.Add(next.Samples);
            length += next.Samples.Length;
        }
        if (parts.Count == 1) return first;
        var merged = new float[length];
        int at = 0;
        foreach (var part in parts)
        {
            part.CopyTo(merged, at);
            at += part.Length;
        }
        return merged;
    }

    private async Task TranslateLoop()
    {
        var ct = _cts.Token;
        var context = new Queue<string>();
        try
        {
            await foreach (var item in _text.Reader.ReadAllAsync(ct))
            {
                string translation;
                var watch = new Stopwatch();
                try
                {
                    await _cpu.WaitAsync(ct);
                    try
                    {
                        watch.Start();
                        translation = _postProcess(await _translator.TranslateAsync(
                            item.Row.Original, context.ToArray(), ct));
                        // If the model copied the "original  =>  translation" layout of the context, keep the last part.
                        var arrow = translation.LastIndexOf("=>", StringComparison.Ordinal);
                        if (arrow >= 0 && translation[(arrow + 2)..].Trim().Length > 0) translation = translation[(arrow + 2)..].Trim();
                    }
                    finally { _cpu.Release(); }
                }
                catch (FatalServiceException e) { Fail(e.Message); break; }
                catch (Exception e) when (!ct.IsCancellationRequested)
                {
                    Problem?.Invoke("有一句翻譯失敗：" + e.Message);
                    translation = "（翻譯失敗）";
                }
                context.Enqueue(translation.StartsWith('（') ? item.Row.Original
                    : item.Row.Original + "  =>  " + translation);
                while (context.Count > 3) context.Dequeue();
                Updated?.Invoke(item.Row with
                {
                    Translation = translation,
                    TranslateSeconds = watch.Elapsed.TotalSeconds,
                    DelaySeconds = Stopwatch.GetElapsedTime(item.Created).TotalSeconds,
                });
            }
        }
        catch (OperationCanceledException) { }
    }

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        _audio.Writer.TryComplete();
        try { await Task.WhenAll(_asrTask, _translateTask); }
        catch (OperationCanceledException) { }
        _cts.Dispose();
        _cpu.Dispose();
    }
}
