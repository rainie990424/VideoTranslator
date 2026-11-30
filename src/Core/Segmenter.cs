namespace VideoTranslator.Core;

public sealed record SegmenterOptions
{
    public int EndSilenceMs { get; init; } = 700;
    public int MinVoicedMs { get; init; } = 250;
    public int SoftMaxMs { get; init; } = 12000;
    public int CutSearchMs { get; init; } = 4000;
    public int PreRollMs { get; init; } = 300;
    public float MinThreshold { get; init; } = 0.003f;
    /// <summary>With less speech than this, a short pause does not end the segment.</summary>
    public int MinSegmentMs { get; init; } = 0;
    /// <summary>A pause this long ends the segment however short it is.</summary>
    public int LongPauseMs { get; init; } = 1500;

    /// <summary>
    /// Cloud mode: requests are fast, so waiting for the segment is most of the delay. Cut long
    /// speech sooner, but avoid one or two second fragments that lose the sentence.
    /// </summary>
    public static SegmenterOptions Cloud { get; } = new()
    {
        SoftMaxMs = 7000, CutSearchMs = 3000, MinSegmentMs = 3500,
    };
}

/// <summary>
/// Energy based speech segmentation on 16 kHz mono audio. A segment ends after a pause.
/// Speech without pauses is cut at the quietest point near the length limit, and the
/// remainder is carried into the next segment, so no audio is lost or repeated.
/// A second voice detector (Silero) inside the ASR engine filters out non-speech.
/// Not thread safe.
/// </summary>
public sealed class Segmenter
{
    private const int FrameMs = 30;
    private const int FrameSize = Wav.SampleRate * FrameMs / 1000;

    private sealed record Frame(float[] Samples, float Rms, bool Voiced);

    private readonly SegmenterOptions _o;
    private readonly List<Frame> _current = new();
    private readonly Queue<Frame> _preRoll = new();
    private readonly float[] _pending = new float[FrameSize];
    private int _pendingCount;
    private float _noiseFloor = 0.001f;
    private int _silenceMs;
    private int _voicedMs;
    private bool _inSpeech;

    public event Action<float[]>? SegmentReady;

    public Segmenter(SegmenterOptions? options = null) => _o = options ?? new SegmenterOptions();

    public void Add(ReadOnlySpan<float> samples)
    {
        while (samples.Length > 0)
        {
            int n = Math.Min(FrameSize - _pendingCount, samples.Length);
            samples[..n].CopyTo(_pending.AsSpan(_pendingCount));
            _pendingCount += n;
            samples = samples[n..];
            if (_pendingCount == FrameSize)
            {
                ProcessFrame((float[])_pending.Clone());
                _pendingCount = 0;
            }
        }
    }

    /// <summary>Ends the current segment, e.g. when the player is paused and sends no data.</summary>
    public void Flush()
    {
        _pendingCount = 0;
        if (_inSpeech) Emit(_current.Count);
        Reset();
    }

    private void ProcessFrame(float[] samples)
    {
        double sum = 0;
        foreach (var v in samples) sum += v * v;
        float rms = (float)Math.Sqrt(sum / samples.Length);

        // Follows quiet passages quickly and rises slowly.
        _noiseFloor = rms < _noiseFloor ? rms : _noiseFloor * 1.002f + 0.000001f;
        _noiseFloor = Math.Min(_noiseFloor, 0.02f);
        bool voiced = rms > Math.Max(_o.MinThreshold, _noiseFloor * 3f);
        var frame = new Frame(samples, rms, voiced);

        if (!_inSpeech)
        {
            if (voiced)
            {
                _inSpeech = true;
                _current.AddRange(_preRoll);
                _preRoll.Clear();
                _current.Add(frame);
                _voicedMs = FrameMs;
                _silenceMs = 0;
            }
            else
            {
                _preRoll.Enqueue(frame);
                while (_preRoll.Count > _o.PreRollMs / FrameMs) _preRoll.Dequeue();
            }
            return;
        }

        _current.Add(frame);
        if (voiced) { _voicedMs += FrameMs; _silenceMs = 0; }
        else _silenceMs += FrameMs;

        bool longEnough = _current.Count * FrameMs - _silenceMs >= _o.MinSegmentMs;
        if (_silenceMs >= _o.LongPauseMs || (_silenceMs >= _o.EndSilenceMs && longEnough))
        {
            Emit(_current.Count);
            Reset();
        }
        else if (_current.Count * FrameMs >= _o.SoftMaxMs)
        {
            CutLongSegment();
        }
    }

    private void CutLongSegment()
    {
        int first = Math.Max(1, _current.Count - _o.CutSearchMs / FrameMs);
        int cut = first;
        for (int i = first; i < _current.Count; i++)
            if (_current[i].Rms <= _current[cut].Rms) cut = i;
        Emit(cut + 1);
        _current.RemoveRange(0, cut + 1);
        _voicedMs = _current.Count(f => f.Voiced) * FrameMs;
    }

    private void Emit(int frames)
    {
        if (_current.Take(frames).Count(f => f.Voiced) * FrameMs < _o.MinVoicedMs) return;
        var result = new float[frames * FrameSize];
        for (int i = 0; i < frames; i++) _current[i].Samples.CopyTo(result, i * FrameSize);
        SegmentReady?.Invoke(result);
    }

    private void Reset()
    {
        _current.Clear();
        _preRoll.Clear();
        _inSpeech = false;
        _silenceMs = 0;
        _voicedMs = 0;
    }
}
