using VideoTranslator.Core;

int failures = 0;
void Check(string name, bool ok)
{
    Console.WriteLine($"{(ok ? "PASS" : "FAIL")} {name}");
    if (!ok) failures++;
}

static float[] Tone(double seconds) => Enumerable.Range(0, (int)(seconds * 16000))
    .Select(i => (float)(0.2 * Math.Sin(i * 0.2))).ToArray();
static float[] Silence(double seconds) => new float[(int)(seconds * 16000)];

List<float[]> Segment(params float[][] parts) => SegmentWith(new SegmenterOptions(), parts);

List<float[]> SegmentWith(SegmenterOptions options, params float[][] parts)
{
    var found = new List<float[]>();
    var segmenter = new Segmenter(options);
    segmenter.SegmentReady += found.Add;
    foreach (var part in parts) segmenter.Add(part);
    segmenter.Flush();
    return found;
}

Check("silence gives no segment", Segment(Silence(5)).Count == 0);
Check("a pause splits two sentences", Segment(Silence(1), Tone(2), Silence(1.5), Tone(2), Silence(1)).Count == 2);
Check("a short click is ignored", Segment(Silence(1), Tone(0.1), Silence(2)).Count == 0);
Check("pausing the player keeps the last sentence", Segment(Silence(0.5), Tone(3)).Count == 1);
var longParts = Segment(Tone(40));
Check("long speech is cut", longParts.Count >= 4 && longParts.All(p => p.Length <= 12 * 16000));
Check("long speech loses no audio", Math.Abs(longParts.Sum(p => p.Length) - 40 * 16000) <= 480);

var cloud = SegmenterOptions.Cloud;
var cloudLong = SegmentWith(cloud, Tone(40));
Check("cloud cuts long speech by 7 seconds",
    cloudLong.All(p => p.Length <= 7.05 * 16000) && cloudLong.SkipLast(1).All(p => p.Length >= 3.9 * 16000));
Check("cloud long speech loses no audio", Math.Abs(cloudLong.Sum(p => p.Length) - 40 * 16000) <= 480);
Check("cloud joins short phrases across short pauses",
    SegmentWith(cloud, Silence(1), Tone(0.9), Silence(1), Tone(0.9), Silence(1), Tone(0.9), Silence(2)).Count == 1);
var apart = new List<float[]>();
var live = new Segmenter(cloud);
live.SegmentReady += apart.Add;
live.Add(Tone(1.2));
live.Add(Silence(1.6));
Check("cloud sends a short phrase after a long pause", apart.Count == 1);
live.Add(Tone(4));
live.Add(Silence(0.8));
Check("cloud ends a long enough phrase at a short pause", apart.Count == 2);

var samples = Tone(0.5);
var decoded = Wav.Decode(Wav.Encode(samples));
Check("wav round trip", decoded.Length == samples.Length && Math.Abs(decoded[100] - samples[100]) < 0.001);

Check("sound tag removed", TextTools.CleanTranscript("[Music]") == "");
Check("speech with brackets kept", TextTools.CleanTranscript("hello (world) again") == "hello (world) again");
Check("decoder loop collapsed", TextTools.CleanTranscript(string.Concat(Enumerable.Repeat("thank you ", 8))) == "thank you");
Check("normal repetition kept", TextTools.CleanTranscript("no no no") == "no no no");
Check("whisper json", WhisperClient.Parse("{\"text\":\"สวัสดี\",\"language\":\"th\"}") == new Transcript("สวัสดี", "th"));

var promptWithContext = LlamaTranslator.BuildPrompt("ไว้ที่หน้าประตู", new[] { "เดินออกมาจากโบท  =>  走出寺廟" });
Check("subtitle prompt keeps context pairs and bans added words", promptWithContext.Contains("走出寺廟")
    && promptWithContext.Contains("Do not add a person") && promptWithContext.Contains("（辨識不清）")
    && LlamaTranslator.BuildPrompt("x", Array.Empty<string>()).Contains("Do not add a person"));
Check("short audio uses the smaller window", WhisperClient.AudioContext(11 * 16000) == 768);
Check("long audio keeps enough window", WhisperClient.AudioContext(20 * 16000) == 1128
    && WhisperClient.AudioContext(40 * 16000) == 1500);

static async Task<List<SubtitleUpdate>> RunPipeline(ISpeechRecognizer asr, Action<Pipeline> feed, Action? release = null)
{
    var rows = new List<SubtitleUpdate>();
    await using var pipeline = new Pipeline(asr, new FakeTranslator(), () => "auto");
    pipeline.Updated += r => { lock (rows) rows.Add(r); };
    feed(pipeline);
    release?.Invoke();
    await pipeline.CompleteAsync();
    if (pipeline.BacklogSeconds > 0.001) throw new Exception("backlog not cleared");
    return rows.Where(r => r.Translation != null).ToList();
}

// Pieces too long to merge stay separate and in order.
var done = await RunPipeline(new FakeAsr(), p => { for (int i = 0; i < 5; i++) p.Enqueue(Tone(7 + i)); });
Check("pipeline keeps order and pairing",
    done.Select(r => r.Original).SequenceEqual(new[] { "line 7", "line 8", "line 9", "line 10", "line 11" })
    && done.All(r => r.Translation == "zh:" + r.Original));

// While the recogniser is busy, waiting short pieces are joined up to 12.8 seconds.
var gated = new GatedAsr();
var merged = await RunPipeline(gated, p =>
{
    p.Enqueue(Tone(1));
    gated.Started.Task.Wait(5000);
    for (int i = 0; i < 6; i++) p.Enqueue(Tone(3));
}, () => gated.Release.SetResult());
Check("waiting short pieces are merged without loss",
    merged.Select(r => r.Original).SequenceEqual(new[] { "line 1", "line 12", "line 6" })
    && Math.Abs(merged.Sum(r => r.AudioSeconds) - 19) < 0.001);

var slow = new Pipeline(new SlowAsr(), new FakeTranslator(), () => "auto");
slow.Enqueue(Tone(1));
await Task.Delay(100);
var stop = slow.DisposeAsync().AsTask();
Check("stop cancels work in progress", await Task.WhenAny(stop, Task.Delay(3000)) == stop);

await CloudTests.RunAsync(Check);

return failures == 0 ? 0 : 1;

class FakeAsr : ISpeechRecognizer
{
    public Task<Transcript> TranscribeAsync(float[] s, string l, CancellationToken ct) =>
        Task.FromResult(new Transcript($"line {s.Length / 16000}", "en"));
}
class GatedAsr : ISpeechRecognizer
{
    public readonly TaskCompletionSource Started = new();
    public readonly TaskCompletionSource Release = new();
    public async Task<Transcript> TranscribeAsync(float[] s, string l, CancellationToken ct)
    {
        Started.TrySetResult();
        await Release.Task.WaitAsync(ct);
        return new Transcript($"line {s.Length / 16000}", "en");
    }
}
class SlowAsr : ISpeechRecognizer
{
    public async Task<Transcript> TranscribeAsync(float[] s, string l, CancellationToken ct)
    {
        await Task.Delay(60000, ct);
        return new Transcript("x", "en");
    }
}
class FakeTranslator : ITranslator
{
    public Task<string> TranslateAsync(string t, IReadOnlyList<string> c, CancellationToken ct) => Task.FromResult("zh:" + t);
}
