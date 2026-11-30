using System.Diagnostics;
using System.Text;
using System.Text.Json;
using VideoTranslator.Core;

namespace VideoTranslator.App;

/// <summary>
/// Used by the cloud build: runs the real engines and models on WAV files and on text
/// samples, then checks that stopping leaves no engine running.
/// </summary>
internal static class SelfTest
{
    private sealed record TextCase(string Name, string Text, string[]? Context);

    public static async Task<int> RunAsync(string dataDir, string reportPath)
    {
        var report = new StringBuilder("# Self test\n\n");
        bool ok = true;
        void Log(string line)
        {
            report.AppendLine(line);
            File.WriteAllText(reportPath, report.ToString());
        }
        Log($"CPU threads: {Environment.ProcessorCount}. Timings come from this machine, NOT an i5-3470.\n");
        var ids = new List<int>();
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(40));
            var ct = timeout.Token;
            var cases = JsonSerializer.Deserialize<List<TextCase>>(
                await File.ReadAllTextAsync(Path.Combine(dataDir, "cases.json"), ct),
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;

            foreach (var model in new[] { AppPaths.AccurateModel, AppPaths.FastModel })
            {
                var load = Stopwatch.StartNew();
                using var engines = await EngineSet.StartAsync(model, _ => { }, ct);
                ids.Add(engines.Whisper.Id);
                ids.Add(engines.Llama.Id);
                Log($"## {model}\nLoad time: {load.Elapsed.TotalSeconds:0.0}s\n");
                Log($"whisper CPU: {engines.Whisper.CpuFeatures}\n\nllama CPU: {engines.Llama.CpuFeatures}\n");
                try
                {
                    // The program must never ship engines needing newer CPUs than the i5-3470.
                    foreach (var features in new[] { engines.Whisper.CpuFeatures, engines.Llama.CpuFeatures })
                        if (features.Contains("AVX2 = 1") || features.Contains("FMA = 1") || features.Contains("BMI2 = 1"))
                        { ok = false; Log("FAIL: an engine uses instructions the i5-3470 does not have"); }
                    var translator = new LlamaTranslator(engines.Llama.Http);
                    foreach (var language in new[] { "auto", "en" })
                    foreach (var wav in Directory.GetFiles(dataDir, "en-*.wav").Order())
                    {
                        var rows = new List<SubtitleUpdate>();
                        var problems = new List<string>();
                        await using var pipeline = new Pipeline(new WhisperClient(engines.Whisper.Http),
                            translator, () => language, ChineseText.ToTraditional);
                        pipeline.Updated += u => { if (u.Translation != null) lock (rows) rows.Add(u); };
                        pipeline.Problem += p => { lock (problems) problems.Add(p); };
                        var segmenter = new Segmenter();
                        segmenter.SegmentReady += pipeline.Enqueue;
                        segmenter.Add(Wav.Decode(await File.ReadAllBytesAsync(wav, ct)));
                        segmenter.Flush();
                        await pipeline.CompleteAsync().WaitAsync(ct);
                        Log($"### Audio: {Path.GetFileName(wav)} (language setting: {language})");
                        foreach (var r in rows)
                            Log($"- [{r.Language}] audio {r.AudioSeconds:0.0}s, asr {r.AsrSeconds:0.0}s, translate {r.TranslateSeconds:0.0}s\n  - {r.Original}\n  - {r.Translation}");
                        foreach (var p in problems) Log("- PROBLEM: " + p);
                        if (rows.Count == 0 || problems.Count > 0) { ok = false; Log("- FAIL"); }
                    }

                    if (model == AppPaths.AccurateModel)
                    {
                        Log("\n### Text translation (check quality by reading)");
                        foreach (var c in cases)
                        {
                            var context = c.Context ?? Array.Empty<string>();
                            var watch = Stopwatch.StartNew();
                            var result = ChineseText.ToTraditional(await translator.TranslateAsync(c.Text, context, ct));
                            Log($"- {c.Name} ({watch.Elapsed.TotalSeconds:0.0}s{(context.Length > 0 ? ", with context" : "")})\n  - {c.Text}\n  - {result}");
                            if (result.Length == 0) ok = false;
                        }
                    }
                    Log($"\nEngine memory: {engines.MemoryBytes / 1073741824.0:0.00} GB");
                }
                catch
                {
                    Log("whisper log:\n```\n" + engines.Whisper.Tail() + "\n```\nllama log:\n```\n" + engines.Llama.Tail() + "\n```");
                    throw;
                }
            }
        }
        catch (Exception e)
        {
            ok = false;
            Log("\nFAIL: " + e);
        }

        var alive = ids.Where(IsRunning).ToList();
        Log($"\nStop test: {ids.Count} engines started, {alive.Count} still running after stop.");
        if (ids.Count == 0 || alive.Count > 0) ok = false;
        Log(ok ? "\nRESULT: PASS" : "\nRESULT: FAIL");
        return ok ? 0 : 1;
    }

    /// <summary>Starts the engines, writes their ids and waits to be killed (crash test).</summary>
    public static async Task<int> HoldAsync(string idFile)
    {
        using var engines = await EngineSet.StartAsync(AppPaths.FastModel, _ => { }, CancellationToken.None);
        await File.WriteAllTextAsync(idFile, $"{engines.Whisper.Id} {engines.Llama.Id}");
        await Task.Delay(TimeSpan.FromMinutes(10));
        return 0;
    }

    private static bool IsRunning(int id)
    {
        try { using var p = Process.GetProcessById(id); return !p.HasExited; }
        catch (ArgumentException) { return false; }
    }
}
