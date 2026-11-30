namespace VideoTranslator.App;

internal static class AppPaths
{
    public static string Root => AppContext.BaseDirectory;
    public const string AccurateModel = "models/ggml-large-v3-turbo-q5_0.bin";
    public const string FastModel = "models/ggml-small-q5_1.bin";
    public const string VadModel = "models/ggml-silero-v5.1.2.bin";
    public const string TranslationModel = "models/translation.gguf";
    public const string WhisperExe = "engine/whisper-server.exe";
    public const string LlamaExe = "engine/llama-server.exe";
}
