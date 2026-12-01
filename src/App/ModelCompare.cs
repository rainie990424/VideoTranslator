using System.Diagnostics;
using System.Text;
using VideoTranslator.Core;

namespace VideoTranslator.App;

/// <summary>
/// Translates the same fixed sample sentences with every cloud model and writes a report,
/// so translation quality can be compared fairly. No user audio or text is involved.
/// </summary>
internal static class ModelCompare
{
    private static readonly (string Name, string Text)[] Samples =
    {
        ("泰文 1", "วันนี้เราจะมาสอนทำผัดไทยกันนะคะ สูตรนี้ทำง่ายมาก ใครๆ ก็ทำได้"),
        ("泰文 2", "ไม่เป็นไรครับ เดี๋ยวผมจัดการเอง คุณไปพักก่อนเถอะ"),
        ("泰文 3", "ราคานี้ถือว่าคุ้มมาก แต่ถ้าใครงบน้อยก็รอช่วงลดราคาได้ครับ"),
        ("泰英混合", "ตัวนี้ battery อึดมาก แต่กล้องยังไม่ค่อย impressive เท่าไหร่"),
        ("日文 1", "いやあ、まさかこんな結果になるとは思わなかったですね。でも、とりあえずやってみましょう。"),
        ("日文敬語", "お忙しいところ恐れ入りますが、ご確認いただけますと幸いです。"),
        ("日英混合", "このアップデート、UIはかなりいい感じなんだけど、バッテリーの drain がやばいんですよ。"),
        ("韓文", "솔직히 이렇게 될 줄은 몰랐는데, 일단 한번 해 보죠."),
        ("中日混合", "這個真的很かわいい，我們等一下一起去買吧，でもお金が足りないかも。"),
        ("英文", "Honestly, I didn't see that coming, but let's roll with it and see where this goes."),
    };

    public static async Task<string> RunAsync(CloudflareClient client, Action<string> status, CancellationToken ct)
    {
        var report = new StringBuilder($"# 翻譯模型比較 {DateTime.Now:yyyy-MM-dd HH:mm}\n\n");
        var dir = Path.Combine(AppPaths.Root, "logs");
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, "model-compare.md");
        try
        {
            foreach (var model in CloudModels.Translation)
            {
                report.Append($"## {model.Name}（{model.Id}）\n\n");
                var translator = new CloudTranslator(client, model, comparison: true);
                int failures = 0;
                for (int i = 0; i < Samples.Length && failures < 2; i++)
                {
                    status($"比較中：{model.Name}　{i + 1}/{Samples.Length}");
                    var watch = Stopwatch.StartNew();
                    try
                    {
                        var result = ChineseText.ToTraditional(
                            await translator.TranslateAsync(Samples[i].Text, Array.Empty<string>(), ct));
                        report.Append($"- {Samples[i].Name}（{watch.Elapsed.TotalSeconds:0.0} 秒）\n  - {Samples[i].Text}\n  - {result}\n");
                    }
                    catch (Exception e) when (e is not (OperationCanceledException or QuotaExhaustedException))
                    {
                        // One model failing must not hide the results of the others.
                        failures++;
                        report.Append($"- {Samples[i].Name}：失敗（{e.Message}）\n");
                        if (e is FatalServiceException) break;
                    }
                }
                report.Append('\n');
                File.WriteAllText(file, report.ToString(), Encoding.UTF8);
            }
        }
        catch (QuotaExhaustedException e) { report.Append("\n中止：" + e.Message + "\n"); }
        report.Append($"\n今日估計用量：{client.Usage.UsedToday:0} / {UsageGuard.DailyCap:0}\n");
        File.WriteAllText(file, report.ToString(), Encoding.UTF8);
        return file;
    }
}
