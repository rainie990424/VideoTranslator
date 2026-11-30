using VideoTranslator.Core;

namespace VideoTranslator.App;

internal sealed class EngineSet : IDisposable
{
    public required EngineProcess Whisper { get; init; }
    public required EngineProcess Llama { get; init; }
    public long MemoryBytes => Whisper.MemoryBytes + Llama.MemoryBytes;

    public static async Task<EngineSet> StartAsync(string asrModel, Action<string> status, CancellationToken ct)
    {
        foreach (var file in new[] { AppPaths.WhisperExe, AppPaths.LlamaExe, asrModel,
                     AppPaths.VadModel, AppPaths.TranslationModel })
            if (!File.Exists(Path.Combine(AppPaths.Root, file)))
                throw new FileNotFoundException($"缺少檔案：{file}\n請重新解壓縮完整的 ZIP。");

        // Leave nothing to chance on old CPUs: use at most the number of real cores.
        var threads = Math.Clamp(Environment.ProcessorCount, 1, 4).ToString();

        status("正在載入語音辨識模型…（從 USB 載入需要一點時間）");
        var whisper = await EngineProcess.StartAsync(AppPaths.WhisperExe, new[]
        {
            "-m", asrModel, "-t", threads, "-l", "auto",
            "-bs", "5", "--vad", "-vm", AppPaths.VadModel,
        }, "", ct);
        try
        {
            status("正在載入翻譯模型…");
            var llama = await EngineProcess.StartAsync(AppPaths.LlamaExe, new[]
            {
                "-m", AppPaths.TranslationModel, "-t", threads, "-c", "2048",
                "--parallel", "1", "--cache-ram", "0", "--jinja", "--no-webui",
            }, "health", ct);
            return new EngineSet { Whisper = whisper, Llama = llama };
        }
        catch
        {
            whisper.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        Whisper.Dispose();
        Llama.Dispose();
    }
}
