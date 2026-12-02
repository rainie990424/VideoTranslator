using System.Diagnostics;
using System.Text;
using VideoTranslator.Core;

namespace VideoTranslator.App;

/// <summary>
/// Runs the same two made-up business letters through every letter model and writes the full
/// results, so quality can be compared. No real letter or company data is involved.
/// </summary>
internal static class LetterCompare
{
    private static readonly (string Name, string Letter, string Notes, string Language)[] Samples =
    {
        ("虛構英文信",
            "Dear Sales Team,\n\nWe received lot #A-2417 of the PX-450C power module (24V, 120W) on November 18. "
            + "During incoming inspection, 7 of 300 units showed output voltage of 22.6V, below your specification of "
            + "24V ±3%. Our production line is scheduled to use this lot from December 10.\n\n"
            + "Please let us know the root cause and whether you can send replacements before December 8. "
            + "We also need to discuss who will cover our re-inspection cost of USD 1,850.\n\n"
            + "In addition, could you quote 1,200 units of the same model for delivery in Q1 2027?\n\n"
            + "Best regards,\nAlex Morgan\nProcurement, Northfield Example Ltd.",
            "已收到通知。請對方提供不良品序號、量測條件和照片。原因還在調查。交期、費用和報價之後另外回覆。",
            "跟來信相同"),
        ("虛構日文信",
            "株式会社サンプル電機\nご担当者様\n\nいつも大変お世話になっております。架空商事の山田でございます。\n\n"
            + "11月20日に納品いただきましたコネクタ CN-08F（数量500個、ロット B2611）につきまして、"
            + "嵌合力が仕様値（15N以下）を超えるものが12個確認され、最大値は18.4Nでした。\n\n"
            + "つきましては、原因と再発防止策を12月12日までにご報告いただけますでしょうか。"
            + "また、次回分2,000個の納期を1月15日に前倒しすることは可能でしょうか。\n\n"
            + "お忙しいところ恐れ入りますが、よろしくお願い申し上げます。",
            "謝謝來信，造成不便很抱歉。請對方寄回 3 個不良品供分析，並告知量測使用的治具。收到樣品後開始分析。",
            "日文"),
    };

    public static async Task<string> RunAsync(Func<CloudModel, ILetterChat> chatFor, Action<string> status,
        CancellationToken ct)
    {
        var report = new StringBuilder($"# 信件模型比較 {DateTime.Now:yyyy-MM-dd HH:mm}\n\n信件內容全部是虛構的。\n");
        var dir = Path.Combine(AppPaths.Root, "logs");
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, "letter-compare.md");
        void Save() => File.WriteAllText(file, report.ToString(), Encoding.UTF8);
        try
        {
            foreach (var model in LetterModels.All)
            {
                report.Append($"\n# 模型：{model.Name}（{model.Id}）\n");
                var chat = chatFor(model);
                var assistant = new LetterAssistant(chat, ChineseText.ToTraditional);
                foreach (var sample in Samples)
                {
                    report.Append($"\n## {sample.Name}\n");
                    var watch = Stopwatch.StartNew();
                    double before = (chat as CloudLetterChat)?.Spent ?? 0;
                    void Progress(string step) => status($"比較中：{model.Name}　{sample.Name}　{step}");
                    try
                    {
                        var a = await assistant.AnalyzeAsync(sample.Letter, Progress, ct);
                        report.Append($"\n### A\n{a.Translation}\n\n### B\n{a.Analysis}\n\n### E（分析時）\n{a.Pending}\n");
                        var r = await assistant.ReplyAsync(sample.Letter, sample.Notes, sample.Language, a.Pending,
                            Progress, ct);
                        report.Append($"\n### 中文回覆內容\n{sample.Notes}\n\n### C\n{r.Draft}\n\n### D\n{r.BackTranslation}\n"
                            + $"\n### E（回覆後）\n{r.Pending}\n\n### 程式提醒\n"
                            + string.Join("\n", a.Warnings.Concat(r.Warnings).DefaultIfEmpty("無")) + "\n");
                    }
                    catch (Exception e) when (e is not (OperationCanceledException or QuotaExhaustedException))
                    {
                        report.Append($"\n失敗：{e.Message}\n");
                        // A refused model would fail the same way again.
                        if (e is FatalServiceException) break;
                    }
                    report.Append($"\n耗時 {watch.Elapsed.TotalSeconds:0} 秒；成功請求約 "
                        + $"{((chat as CloudLetterChat)?.Spent ?? 0) - before:0} Neurons\n");
                    Save();
                }
            }
        }
        catch (QuotaExhaustedException e) { report.Append("\n中止：" + e.Message + "\n"); }
        finally { Save(); }
        return file;
    }
}
