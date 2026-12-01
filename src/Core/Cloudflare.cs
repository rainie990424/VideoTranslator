using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace VideoTranslator.Core;

/// <summary>The session must end: carrying on would be pointless or unsafe.</summary>
public class FatalServiceException(string message) : Exception(message);

/// <summary>Today's free allowance is used up.</summary>
public sealed class QuotaExhaustedException(string message) : FatalServiceException(message);

public sealed record CloudModel(string Id, string Name, double InputPerMillion, double OutputPerMillion);

public static class CloudModels
{
    public const string SpeechId = "@cf/openai/whisper-large-v3-turbo";
    public const double SpeechNeuronsPerMinute = 46.63;

    // Neurons per million tokens, from Cloudflare's pricing page on 2026-11-30.
    public static readonly CloudModel[] Translation =
    {
        // The first one is the default.
        new("@cf/aisingapore/gemma-sea-lion-v4-27b-it", "SEA-LION v4 27B（東南亞語言）", 31876, 50488),
        new("@cf/openai/gpt-oss-20b", "gpt-oss-20b", 18182, 27273),
        new("@cf/google/gemma-4-26b-a4b-it", "Gemma 4 26B", 9091, 27273),
    };

    public static CloudModel Find(string? id) => Translation.FirstOrDefault(m => m.Id == id) ?? Translation[0];
}

/// <summary>Requests sent to one model today (every attempt) and their estimated neurons.</summary>
public sealed record ModelUsage(int Requests, double Neurons);

/// <summary>A snapshot of today's record, for showing to the user.</summary>
public sealed record UsageReport(
    double Neurons, double SpeechSeconds, int Translations, double ComparisonNeurons,
    IReadOnlyDictionary<string, ModelUsage> Models, bool ServiceSaidUsedUp, bool CapReached,
    bool Unreadable, DateTime ResetUtc, TimeSpan UntilReset, int Letters = 0, double LetterNeurons = 0)
{
    public bool Stopped => ServiceSaidUsedUp || CapReached || Unreadable;
    public double RemainingToCap => Stopped ? 0 : Math.Max(0, UsageGuard.DailyCap - Neurons);
    public double RemainingFree => ServiceSaidUsedUp || Unreadable ? 0 : Math.Max(0, UsageGuard.FreeAllowance - Neurons);

    /// <summary>Usage without a per-model record (left by versions before 0.3.0).</summary>
    public double UnclassifiedNeurons => Math.Max(0, Neurons - Models.Values.Sum(m => m.Neurons));

    /// <summary>
    /// Rough minutes of audio with speech that still fit under the cap, from today's own rate.
    /// Null until at least two minutes have been recognised.
    /// </summary>
    public double? EstimatedMinutesLeft
    {
        get
        {
            double minutes = SpeechSeconds / 60;
            double live = Models.Values.Sum(m => m.Neurons) - ComparisonNeurons - LetterNeurons;
            return minutes >= 2 && live > 0 ? RemainingToCap / (live / minutes) : null;
        }
    }
}

/// <summary>
/// The program's own estimate of today's use, kept on the USB drive. It stops sending below
/// Cloudflare's free 10,000 neurons. It cannot see use from other PCs or programs: the real
/// protection against charges is that the account stays on the Workers Free plan.
/// </summary>
public sealed class UsageGuard
{
    public const double DailyCap = 9000;
    public const double FreeAllowance = 10000;

    private sealed record State(string Day, double Neurons, bool Exhausted,
        double SpeechSeconds = 0, int Translations = 0, double ComparisonNeurons = 0,
        Dictionary<string, ModelUsage>? Models = null, bool CapReached = false, bool Unreadable = false,
        int Letters = 0, double LetterNeurons = 0);

    private readonly object _lock = new();
    private readonly string? _file;
    private readonly Func<DateTime> _utcNow;
    private State _state = new("", 0, false);

    public UsageGuard(string? file = null, Func<DateTime>? utcNow = null)
    {
        _file = file;
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
        if (file == null || !File.Exists(file)) return;
        try { _state = JsonSerializer.Deserialize<State>(File.ReadAllText(file)) ?? _state; }
        catch (Exception e) when (e is JsonException or IOException)
        {
            // An unreadable record is treated as "used up" for today, never as zero.
            _state = new State(Today(), DailyCap, false, Unreadable: true);
        }
    }

    // Cloudflare's day starts at 00:00 UTC (08:00 in Taiwan).
    private string Today() => _utcNow().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private State Current() => _state.Day == Today() ? _state : _state = new State(Today(), 0, false);

    public double UsedToday { get { lock (_lock) return Current().Neurons; } }

    public UsageReport Report()
    {
        lock (_lock)
        {
            var s = Current();
            var now = _utcNow();
            var reset = DateTime.SpecifyKind(now.Date.AddDays(1), DateTimeKind.Utc);
            return new UsageReport(s.Neurons, s.SpeechSeconds, s.Translations, s.ComparisonNeurons,
                new Dictionary<string, ModelUsage>(s.Models ?? new()), s.Exhausted, s.CapReached,
                s.Unreadable, reset, reset - now, s.Letters, s.LetterNeurons);
        }
    }

    /// <summary>Counts a request before it is sent, or refuses it.</summary>
    public void Reserve(double neurons, string? model = null)
    {
        lock (_lock)
        {
            var s = Current();
            if (s.Exhausted)
                throw new QuotaExhaustedException("今天的 Cloudflare 免費額度已用完。台灣時間早上 8 點重置後再使用。");
            if (s.Neurons + neurons > DailyCap)
            {
                Save(s with { CapReached = true });
                throw new QuotaExhaustedException(
                    $"已達程式的每日安全上限（估計 {DailyCap:0}，免費額度是 10000）。台灣時間早上 8 點重置後再使用。");
            }
            Save(WithModel(s with { Neurons = s.Neurons + neurons }, model, 1, neurons));
        }
    }

    /// <summary>Replaces an estimate once the real size is known.</summary>
    public void Adjust(double difference, string? model = null)
    {
        lock (_lock)
        {
            var s = Current();
            Save(WithModel(s with { Neurons = Math.Max(0, s.Neurons + difference) }, model, 0, difference));
        }
    }

    private static State WithModel(State s, string? model, int requests, double neurons)
    {
        if (model == null) return s;
        var models = new Dictionary<string, ModelUsage>(s.Models ?? new());
        var old = models.GetValueOrDefault(model) ?? new ModelUsage(0, 0);
        models[model] = new ModelUsage(old.Requests + requests, Math.Max(0, old.Neurons + neurons));
        return s with { Models = models };
    }

    /// <summary>Audio that was recognised successfully.</summary>
    public void RecordSpeech(double seconds)
    {
        lock (_lock) { var s = Current(); Save(s with { SpeechSeconds = s.SpeechSeconds + seconds }); }
    }

    /// <summary>One subtitle translated successfully.</summary>
    public void RecordTranslation()
    {
        lock (_lock) { var s = Current(); Save(s with { Translations = s.Translations + 1 }); }
    }

    /// <summary>Neurons spent comparing models, kept apart so they do not distort the estimate.</summary>
    public void RecordComparison(double neurons)
    {
        lock (_lock) { var s = Current(); Save(s with { ComparisonNeurons = s.ComparisonNeurons + neurons }); }
    }

    /// <summary>Neurons spent by the letter assistant, also kept out of the video estimate.</summary>
    public void RecordLetterSpend(double neurons)
    {
        lock (_lock) { var s = Current(); Save(s with { LetterNeurons = s.LetterNeurons + neurons }); }
    }

    /// <summary>One customer letter analysed.</summary>
    public void RecordLetter()
    {
        lock (_lock) { var s = Current(); Save(s with { Letters = s.Letters + 1 }); }
    }

    public void MarkExhausted()
    {
        lock (_lock) Save(Current() with { Exhausted = true });
    }

    private void Save(State state)
    {
        _state = state;
        if (_file == null) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_file))!);
            File.WriteAllText(_file, JsonSerializer.Serialize(state));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new FatalServiceException("無法寫入用量紀錄（USB 可能是唯讀或已拔除），為了安全停止使用雲端。");
        }
    }
}

/// <summary>
/// The only code that talks to the cloud. It has one fixed destination, never follows
/// redirects and never switches to another service.
/// </summary>
public sealed class CloudflareClient
{
    private const int MaxAttempts = 3;
    private const int MaxFailedRequestsInARow = 3;

    private readonly HttpClient _http;
    private readonly string _account;
    private readonly string _token;
    private readonly Func<int, CancellationToken, Task> _wait;
    private int _failedInARow;
    private readonly int _timeoutSeconds;
    private readonly bool _retryAfterTimeout;

    public UsageGuard Usage { get; }

    public CloudflareClient(string accountId, string token, UsageGuard usage, HttpMessageHandler? handler = null,
        Func<int, CancellationToken, Task>? wait = null, int timeoutSeconds = 60, bool retryAfterTimeout = true)
    {
        if (!IsValidAccountId(accountId)) throw new FatalServiceException("帳號 ID 格式不對（應該是 32 個英數字元）。");
        if (!IsValidToken(token)) throw new FatalServiceException("API 權杖格式不對，請重新複製。");
        _account = accountId;
        _token = token;
        Usage = usage;
        _wait = wait ?? ((attempt, ct) => Task.Delay(TimeSpan.FromSeconds(2 * attempt), ct));
        _http = new HttpClient(handler ?? new SocketsHttpHandler { AllowAutoRedirect = false })
        {
            BaseAddress = new Uri("https://api.cloudflare.com/client/v4/accounts/"),
            Timeout = TimeSpan.FromSeconds(timeoutSeconds),
        };
        _timeoutSeconds = timeoutSeconds;
        _retryAfterTimeout = retryAfterTimeout;
    }

    public static bool IsValidAccountId(string id) => id.Length == 32 && id.All(char.IsAsciiHexDigit);
    public static bool IsValidToken(string token) => token.Length is >= 20 and <= 200
        && token.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.');

    /// <summary>
    /// Sends one request and returns the response body. Every attempt is counted against
    /// the allowance, because a failed or timed out request may still have used some.
    /// </summary>
    public async Task<string> PostAsync(string path, object body, string model, double estimatedNeurons, CancellationToken ct)
    {
        var json = JsonSerializer.Serialize(body);
        string problem = "";
        for (int attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            Usage.Reserve(estimatedNeurons, model);
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, $"{_account}/ai/{path}")
                {
                    Content = new StringContent(json, Encoding.UTF8, "application/json"),
                };
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _token);
                using var response = await _http.SendAsync(request, ct);
                var text = await response.Content.ReadAsStringAsync(ct);
                if (response.IsSuccessStatusCode)
                {
                    _failedInARow = 0;
                    return text;
                }

                var codes = ErrorCodes(text);
                int status = (int)response.StatusCode;
                if (codes.Contains(3036))
                {
                    Usage.MarkExhausted();
                    throw new QuotaExhaustedException("Cloudflare 回覆今天的免費額度已用完。台灣時間早上 8 點重置後再使用。");
                }
                if (codes.Contains(5035))
                    throw new FatalServiceException("這個模型需要付費方案，程式不會使用。請不要升級，改選其他翻譯模型。");
                if (status == 402)
                    throw new FatalServiceException("Cloudflare 回覆需要付款，已停止。請不要加入付款方式。");
                if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                    throw new FatalServiceException($"Cloudflare 拒絕存取（{status}）。請檢查帳號 ID、API 權杖和權限。");

                problem = $"Cloudflare 回覆錯誤 {status}" + (codes.Count > 0 ? $"（代碼 {string.Join(",", codes)}）" : "");
                bool retry = status is 408 or 429 || status >= 500;
                if (!retry) break;
            }
            catch (HttpRequestException)
            {
                problem = "連不上 Cloudflare，請檢查網路";
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                problem = $"Cloudflare 超過 {_timeoutSeconds} 秒沒有回應";
                if (!_retryAfterTimeout) break;
            }
            if (attempt < MaxAttempts) await _wait(attempt, ct);
        }
        if (Interlocked.Increment(ref _failedInARow) >= MaxFailedRequestsInARow)
            throw new FatalServiceException(problem + "。連續多次失敗，已停止。");
        throw new HttpRequestException(problem);
    }

    public static List<int> ErrorCodes(string body)
    {
        var codes = new List<int>();
        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return codes;
            if (root.TryGetProperty("errors", out var errors) && errors.ValueKind == JsonValueKind.Array)
                foreach (var e in errors.EnumerateArray()) Read(e);
            if (root.TryGetProperty("error", out var single)) Read(single);
            Read(root);
        }
        catch (JsonException) { }
        return codes;

        void Read(JsonElement e)
        {
            if (e.ValueKind != JsonValueKind.Object) return;
            foreach (var name in new[] { "code", "internalCode" })
                if (e.TryGetProperty(name, out var c))
                {
                    if (c.ValueKind == JsonValueKind.Number && c.TryGetInt32(out var n)) codes.Add(n);
                    else if (c.ValueKind == JsonValueKind.String && int.TryParse(c.GetString(), out n)) codes.Add(n);
                }
            // Some responses only carry the code inside the message, e.g. "3036: ...".
            if (e.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String)
            {
                var message = m.GetString()!;
                if (message.Contains("daily free allocation", StringComparison.OrdinalIgnoreCase)) codes.Add(3036);
            }
        }
    }
}

public sealed class CloudSpeechRecognizer(CloudflareClient client) : ISpeechRecognizer
{
    public async Task<Transcript> TranscribeAsync(float[] samples, string language, CancellationToken ct)
    {
        var body = new Dictionary<string, object>
        {
            ["audio"] = Convert.ToBase64String(Wav.Encode(samples)),
            ["task"] = "transcribe",
            ["vad_filter"] = true,
        };
        if (language != "auto") body["language"] = language;
        double neurons = samples.Length / (double)Wav.SampleRate / 60 * CloudModels.SpeechNeuronsPerMinute;
        var json = await client.PostAsync("run/" + CloudModels.SpeechId, body, CloudModels.SpeechId, neurons, ct);
        var result = Parse(json, language);
        client.Usage.RecordSpeech(samples.Length / (double)Wav.SampleRate);
        return result;
    }

    public static Transcript Parse(string json, string requestedLanguage)
    {
        using var doc = JsonDocument.Parse(json);
        var result = doc.RootElement.GetProperty("result");
        string? text = null, language = null;
        bool hasInfo = result.TryGetProperty("transcription_info", out var info)
            && info.ValueKind == JsonValueKind.Object;
        if (result.TryGetProperty("text", out var t)) text = t.GetString();
        else if (hasInfo && info.TryGetProperty("text", out t)) text = t.GetString();
        if (hasInfo && info.TryGetProperty("language", out var l)) language = l.GetString();
        if (text == null) throw new InvalidOperationException("雲端回覆裡沒有辨識文字");
        return new Transcript(text, language ?? (requestedLanguage == "auto" ? "" : requestedLanguage));
    }
}

public sealed class CloudTranslator(CloudflareClient client, CloudModel model, bool comparison = false) : ITranslator
{
    public async Task<string> TranslateAsync(string text, IReadOnlyList<string> context, CancellationToken ct)
    {
        var prompt = LlamaTranslator.BuildPrompt(text, context);
        var result = await CompleteAsync(prompt, ct);
        // If the model also translated the context, the output is far too long: retry without it.
        if (context.Count > 0 && result.Length > text.Length * 2 + 40)
            result = await CompleteAsync(LlamaTranslator.BuildPrompt(text, Array.Empty<string>()), ct);
        if (!comparison) client.Usage.RecordTranslation();
        return result;
    }

    private async Task<string> CompleteAsync(string prompt, CancellationToken ct)
    {
        const int maxTokens = 1024; // Includes any hidden reasoning of the model.
        var body = new Dictionary<string, object>
        {
            ["model"] = model.Id,
            ["messages"] = new[] { new { role = "user", content = prompt } },
            ["temperature"] = 0.2,
            ["max_tokens"] = maxTokens,
        };
        if (model.Id.Contains("gpt-oss")) body["reasoning_effort"] = "low";
        // Generous estimate (one token per character), corrected from the reply below.
        double estimate = (prompt.Length * model.InputPerMillion + 400 * model.OutputPerMillion) / 1e6;
        var json = await client.PostAsync("v1/chat/completions", body, model.Id, estimate, ct);
        double spent = estimate;

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.TryGetProperty("usage", out var usage) && usage.ValueKind == JsonValueKind.Object
            && usage.TryGetProperty("prompt_tokens", out var input) && input.TryGetInt32(out var inTokens)
            && usage.TryGetProperty("completion_tokens", out var output) && output.TryGetInt32(out var outTokens))
        {
            spent = (inTokens * model.InputPerMillion + outTokens * model.OutputPerMillion) / 1e6;
            client.Usage.Adjust(spent - estimate, model.Id);
        }
        if (comparison) client.Usage.RecordComparison(spent);

        var content = root.GetProperty("choices")[0].GetProperty("message").GetProperty("content");
        var translation = TextTools.CleanTranslation(
            content.ValueKind == JsonValueKind.String ? content.GetString()! : "");
        if (translation.Length == 0) throw new InvalidOperationException("翻譯模型沒有回傳文字");
        return translation;
    }
}
