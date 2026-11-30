using System.Net;
using System.Text;
using System.Text.Json;
using VideoTranslator.Core;

/// <summary>Cloud behaviour tested against a fake server: nothing is sent to Cloudflare.</summary>
static class CloudTests
{
    const string Account = "0123456789abcdef0123456789abcdef";
    const string Token = "TEST-token_not_real_1234567890";
    const string SpeechOk = "{\"result\":{\"text\":\"สวัสดี\",\"transcription_info\":{\"language\":\"th\"}},\"success\":true}";
    const string ChatOk = "{\"choices\":[{\"message\":{\"content\":\"你好\"}}],\"usage\":{\"prompt_tokens\":100,\"completion_tokens\":50}}";
    static string Error(int code) => "{\"success\":false,\"errors\":[{\"code\":" + code + ",\"message\":\"x\"}]}";

    sealed class Fake(Func<int, (int Status, string Body)> reply) : HttpMessageHandler
    {
        public int Count;
        public string Url = "", Auth = "", Body = "";
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            int n = Interlocked.Increment(ref Count);
            Url = r.RequestUri!.ToString();
            Auth = r.Headers.Authorization!.ToString();
            Body = await r.Content!.ReadAsStringAsync(ct);
            var (status, body) = reply(n);
            if (status == 0) throw new HttpRequestException("offline");
            return new HttpResponseMessage((HttpStatusCode)status) { Content = new StringContent(body, Encoding.UTF8) };
        }
    }

    static CloudflareClient Client(Fake fake, UsageGuard? usage = null,
        Func<int, CancellationToken, Task>? wait = null) =>
        new(Account, Token, usage ?? new UsageGuard(), fake, wait ?? ((_, _) => Task.CompletedTask));

    static async Task<Exception?> Catch(Func<Task> action)
    {
        try { await action(); return null; }
        catch (Exception e) { return e; }
    }

    public static async Task RunAsync(Action<string, bool> check)
    {
        var audio = new float[16000 * 6];

        var ok = new Fake(_ => (200, SpeechOk));
        var result = await new CloudSpeechRecognizer(Client(ok)).TranscribeAsync(audio, "auto", default);
        check("cloud speech result read", result == new Transcript("สวัสดี", "th"));
        check("cloud speech goes only to Cloudflare",
            ok.Url == $"https://api.cloudflare.com/client/v4/accounts/{Account}/ai/run/@cf/openai/whisper-large-v3-turbo"
            && ok.Auth == "Bearer " + Token);
        using (var sent = JsonDocument.Parse(ok.Body))
            check("auto language sends no language", !sent.RootElement.TryGetProperty("language", out _)
                && sent.RootElement.GetProperty("audio").GetString()!.StartsWith("UklGR"));

        var chat = new Fake(_ => (200, ChatOk));
        var usage = new UsageGuard();
        var translated = await new CloudTranslator(Client(chat, usage), CloudModels.Translation[0])
            .TranslateAsync("hello", Array.Empty<string>(), default);
        check("cloud translation read", translated == "你好" && chat.Url.EndsWith("/ai/v1/chat/completions"));
        check("usage corrected from reply", Math.Abs(usage.UsedToday - (100 * 31876 + 50 * 50488) / 1e6) < 0.001);

        check("default and removed models use SEA-LION",
            CloudModels.Find(null).Id.Contains("sea-lion")
            && CloudModels.Find("@cf/qwen/qwen3-30b-a3b-fp8") == CloudModels.Translation[0]
            && CloudModels.Find("@cf/openai/gpt-oss-20b").Name == "gpt-oss-20b");

        // Daily allowance used up: one request, no retry, then nothing more is sent.
        var empty = new Fake(_ => (429, Error(3036)));
        var guard = new UsageGuard();
        var asr = new CloudSpeechRecognizer(Client(empty, guard));
        var first = await Catch(() => asr.TranscribeAsync(audio, "th", default));
        var second = await Catch(() => asr.TranscribeAsync(audio, "th", default));
        check("quota used up stops without retry",
            first is QuotaExhaustedException && second is QuotaExhaustedException && empty.Count == 1);

        var capped = new UsageGuard();
        capped.Reserve(UsageGuard.DailyCap - 1);
        var never = new Fake(_ => (200, SpeechOk));
        var cap = await Catch(() => new CloudSpeechRecognizer(Client(never, capped)).TranscribeAsync(audio, "th", default));
        check("safety cap blocks before sending", cap is QuotaExhaustedException && never.Count == 0);

        var busy = new Fake(n => n < 3 ? (429, Error(3040)) : (200, SpeechOk));
        await new CloudSpeechRecognizer(Client(busy)).TranscribeAsync(audio, "th", default);
        check("busy server is retried", busy.Count == 3);

        foreach (var (status, code, name) in new[] { (401, 10000, "bad token"), (403, 5035, "paid-only model"), (402, 1, "payment required") })
        {
            var refused = new Fake(_ => (status, Error(code)));
            var error = await Catch(() => new CloudSpeechRecognizer(Client(refused)).TranscribeAsync(audio, "th", default));
            check(name + " stops at once", error is FatalServiceException && refused.Count == 1
                && !error.ToString().Contains(Token));
        }

        var offline = new Fake(_ => (0, ""));
        var client = Client(offline);
        var errors = new List<Exception?>();
        for (int i = 0; i < 3; i++)
            errors.Add(await Catch(() => new CloudSpeechRecognizer(client).TranscribeAsync(audio, "th", default)));
        check("network loss retries, then stops the session", errors[0] is HttpRequestException
            && errors[1] is HttpRequestException && errors[2] is FatalServiceException && offline.Count == 9);

        using (var stop = new CancellationTokenSource())
        {
            var failing = new Fake(_ => (500, "oops"));
            var stopping = Client(failing, wait: (_, ct) => { stop.Cancel(); ct.ThrowIfCancellationRequested(); return Task.CompletedTask; });
            var error = await Catch(() => new CloudSpeechRecognizer(stopping).TranscribeAsync(audio, "th", stop.Token));
            check("Stop during a retry sends nothing more", error is OperationCanceledException && failing.Count == 1);
        }

        var dir = Directory.CreateTempSubdirectory().FullName;
        var file = Path.Combine(dir, "usage.json");
        var day = new DateTime(2026, 12, 1, 23, 0, 0, DateTimeKind.Utc);
        var saved = new UsageGuard(file, () => day);
        saved.Reserve(500);
        saved.MarkExhausted();
        check("used-up state survives restart",
            await Catch(() => { new UsageGuard(file, () => day).Reserve(1); return Task.CompletedTask; }) is QuotaExhaustedException);
        check("new UTC day resets", new UsageGuard(file, () => day.AddHours(2)).UsedToday == 0);
        File.WriteAllText(file, "broken");
        check("damaged usage record is not treated as zero", new UsageGuard(file).UsedToday == UsageGuard.DailyCap);
        Directory.Delete(dir, true);

        // After a fatal error the pipeline must not send the audio still waiting.
        var dead = new Fake(_ => (429, Error(3036)));
        var deadClient = Client(dead);
        var reasons = new List<string>();
        await using (var pipeline = new Pipeline(new CloudSpeechRecognizer(deadClient),
            new CloudTranslator(deadClient, CloudModels.Translation[0]), () => "th", oneModelAtATime: false))
        {
            pipeline.Fatal += r => { lock (reasons) reasons.Add(r); };
            for (int i = 0; i < 5; i++) pipeline.Enqueue(new float[16000 * 12]);
            await pipeline.CompleteAsync();
            pipeline.Enqueue(new float[16000]);
        }
        check("fatal error ends the pipeline once", reasons.Count == 1 && dead.Count == 1);

        var key = new CloudKey(Account, Token);
        var sealed1 = KeyVault.Seal(key, "correct horse");
        check("key opens with the password", KeyVault.Open(sealed1, "correct horse") == key);
        check("wrong password is refused", KeyVault.Open(sealed1, "wrong horse!") == null);
        check("token is not stored in clear text", !Encoding.UTF8.GetString(sealed1).Contains(Token)
            && !Encoding.UTF8.GetString(sealed1).Contains(Account));
    }
}
