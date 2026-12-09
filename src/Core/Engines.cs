using System.Net.Http.Json;
using System.Text.Json;

namespace VideoTranslator.Core;

public sealed record Transcript(string Text, string Language);

public interface ISpeechRecognizer
{
    Task<Transcript> TranscribeAsync(float[] samples, string language, CancellationToken ct);
}

public interface ITranslator
{
    Task<string> TranslateAsync(string text, IReadOnlyList<string> context, CancellationToken ct);
}

public static class LocalHttp
{
    /// <summary>The engines only listen on this PC, so a system proxy must never be used.</summary>
    public static HttpClient Create(int port) => new(new SocketsHttpHandler { UseProxy = false })
    {
        BaseAddress = new Uri($"http://127.0.0.1:{port}/"),
        Timeout = TimeSpan.FromMinutes(10),
    };
}

/// <summary>Client for whisper.cpp's whisper-server.</summary>
public sealed class WhisperClient(HttpClient http) : ISpeechRecognizer
{
    public async Task<Transcript> TranscribeAsync(float[] samples, string language, CancellationToken ct)
    {
        using var form = new MultipartFormDataContent
        {
            { new ByteArrayContent(Wav.Encode(samples)), "file", "segment.wav" },
            { new StringContent(language), "language" },
            { new StringContent("verbose_json"), "response_format" },
            // Computing all language probabilities costs a second language detection pass.
            { new StringContent("true"), "no_language_probabilities" },
            { new StringContent("false"), "translate" },
            { new StringContent("true"), "vad" },
            { new StringContent(AudioContext(samples.Length).ToString()), "audio_ctx" },
        };
        using var response = await http.PostAsync("inference", form, ct);
        response.EnsureSuccessStatusCode();
        return Parse(await response.Content.ReadAsStringAsync(ct));
    }

    /// <summary>
    /// Whisper always computes a 30 second window (1500 units, 50 per second) unless told
    /// otherwise. A shorter window is much faster. 768 is the smallest value used, because
    /// smaller windows have not been tested well enough.
    /// </summary>
    public static int AudioContext(int sampleCount) =>
        Math.Clamp((int)Math.Ceiling(sampleCount * 50.0 / Wav.SampleRate) + 128, 768, 1500);

    public static Transcript Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.TryGetProperty("error", out var error))
            throw new InvalidOperationException(error.ToString());
        var text = root.GetProperty("text").GetString() ?? "";
        var lang = root.TryGetProperty("language", out var l) ? l.GetString() ?? "" : "";
        return new Transcript(text, lang);
    }
}

/// <summary>Client for llama.cpp's llama-server running a translation model.</summary>
public sealed class LlamaTranslator(HttpClient http, bool useContext = true) : ITranslator
{
    public static string BuildPrompt(string text, IReadOnlyList<string> context)
    {
        const string target = "Traditional Chinese (Taiwan, 台灣繁體中文用語)";
        const string rules = "Rules: translate only what the segment says. Do not add a person (I, you, he, she) "
            + "or any word that is not in the segment, and do not change who does what. Use the same Chinese term "
            + "for the same word as in the earlier lines. The speech comes from automatic recognition and may "
            + "contain mis-heard words: choose the meaning that fits the context. Only if the segment is "
            + "meaningless even with the context, output exactly （辨識不清）. ";
        if (context.Count == 0)
            return $"Translate the following segment into {target}, without additional explanation. {rules}\n\n{text}";
        return "Context (earlier speech with its translation, only so that names and terms stay consistent; "
            + "never translate or repeat it):\n"
            + string.Join("\n", context)
            + $"\n\nUsing the context, translate only the following segment into {target}, "
            + $"without additional explanation. {rules}\n\n" + text;
    }

    public async Task<string> TranslateAsync(string text, IReadOnlyList<string> context, CancellationToken ct)
    {
        var used = useContext ? context : Array.Empty<string>();
        var result = await CompleteAsync(BuildPrompt(text, used), text.Length, ct);
        // If the model also translated the context, the output is far too long: retry without it.
        if (used.Count > 0 && result.Length > text.Length * 2 + 40)
            result = await CompleteAsync(BuildPrompt(text, Array.Empty<string>()), text.Length, ct);
        return result;
    }

    private async Task<string> CompleteAsync(string prompt, int sourceLength, CancellationToken ct)
    {
        var request = new
        {
            messages = new[] { new { role = "user", content = prompt } },
            temperature = 0.2,
            top_p = 0.6,
            top_k = 20,
            repeat_penalty = 1.05,
            max_tokens = Math.Clamp(sourceLength * 3, 128, 768),
            stream = false,
        };
        using var response = await http.PostAsJsonAsync("v1/chat/completions", request, ct);
        response.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        return TextTools.CleanTranslation(doc.RootElement.GetProperty("choices")[0]
            .GetProperty("message").GetProperty("content").GetString() ?? "");
    }
}
