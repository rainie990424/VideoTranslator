using System.Globalization;
using VideoTranslator.Core;

namespace VideoTranslator.App;

/// <summary>
/// Today's use as recorded by this program, so the Cloudflare website is not needed every day.
/// It only reads the record; opening it sends nothing.
/// </summary>
internal sealed class UsageForm : Form
{
    private readonly UsageGuard _usage;
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 1000 };
    private readonly Label _state;
    private readonly Label _used, _remaining, _left, _minutes, _count, _letters, _reset, _extra;
    private readonly DataGridView _models = new();

    public UsageForm(UsageGuard usage)
    {
        _usage = usage;
        Text = "今日用量";
        var table = Layouts.Table(this);
        _state = Layouts.Text("");
        _state.Font = new Font(Font.FontFamily, 13f, FontStyle.Bold);

        var values = new TableLayoutPanel { AutoSize = true, ColumnCount = 2, Margin = new Padding(0, 6, 0, 6) };
        Label Row(string name)
        {
            var title = Layouts.Text(name);
            title.ForeColor = Theme.Muted;
            title.Margin = new Padding(3, 5, 18, 3);
            var value = Layouts.Text("");
            value.MaximumSize = new Size(390, 0);
            value.Margin = new Padding(3, 5, 3, 3);
            values.Controls.Add(title);
            values.Controls.Add(value);
            return value;
        }
        _used = Row("今日已使用 Neurons");
        _remaining = Row("今日剩餘 Neurons");
        _left = Row("大約還能翻譯");
        _minutes = Row("今日語音辨識分鐘數");
        _count = Row("今日翻譯次數");
        _letters = Row("今日信件處理");
        _reset = Row("距離額度重置");

        _models.ReadOnly = true;
        _models.AllowUserToAddRows = _models.AllowUserToDeleteRows = _models.AllowUserToResizeRows = false;
        _models.AllowUserToResizeColumns = false;
        _models.RowHeadersVisible = false;
        _models.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        _models.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize;
        _models.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCells;
        _models.Size = new Size(600, 170);
        Theme.Style(_models);
        _models.Columns.Add("model", "模型");
        _models.Columns.Add("requests", "請求次數");
        _models.Columns.Add("neurons", "Neurons（估計）");
        _models.Columns[0].FillWeight = 54;
        _models.Columns[1].FillWeight = 20;
        _models.Columns[2].FillWeight = 26;
        foreach (DataGridViewColumn c in _models.Columns) c.SortMode = DataGridViewColumnSortMode.NotSortable;

        _extra = Layouts.Text("");
        var note = Layouts.Text(
            "這些是本程式記在這支 USB 上的估計值，看不到其他電腦或程式的用量，實際額度以 Cloudflare 為準。\n"
            + "翻譯次數是成功翻譯的字幕句數，不含信件和模型比較；請求次數包含重試。分鐘數是成功辨識的音訊長度。");
        note.ForeColor = Theme.Muted;
        var close = Layouts.Button("關閉");
        close.Click += (_, _) => Close();
        CancelButton = close;
        table.Controls.AddRange(new Control[]
        {
            _state, values, Layouts.Text("每種模型的消耗量"), _models, _extra, note, close,
        });

        _timer.Tick += (_, _) => RefreshValues();
        FormClosed += (_, _) => _timer.Dispose();
        RefreshValues();
        _timer.Start();
    }

    private static string Number(double value) => value.ToString("#,0", CultureInfo.InvariantCulture);

    private static string ModelName(string id) => id == CloudModels.SpeechId
        ? "Whisper large-v3-turbo（辨識）"
        : (CloudModels.Translation.Concat(LetterModels.All).FirstOrDefault(m => m.Id == id)?.Name ?? id) + "（文字）";

    private void RefreshValues()
    {
        var r = _usage.Report();
        (_state.Text, _state.ForeColor) =
            r.ServiceSaidUsedUp ? ("● 免費額度已用完（Cloudflare 回覆）", Theme.Red)
            : r.Unreadable ? ("● 用量紀錄讀不到，為了安全，今天視為已用完", Theme.Red)
            : r.CapReached ? ("● 已達程式安全上限，今天停止送出", Theme.Red)
            : r.RemainingToCap < UsageGuard.DailyCap * 0.2 ? ("● 免費額度尚未用完，但快到程式上限", Theme.Yellow)
            : ("● 免費額度尚未用完（本程式估計）", Theme.Green);
        _used.Text = Number(r.Neurons);
        _remaining.Text = $"{Number(r.RemainingToCap)}（到程式安全上限 {Number(UsageGuard.DailyCap)}）\n"
            + $"{Number(r.RemainingFree)}（到免費額度 {Number(UsageGuard.FreeAllowance)}）";
        _left.Text = r.Stopped ? "0 分鐘"
            : r.EstimatedMinutesLeft is double left ? $"{Number(left)} 分鐘有聲內容（依今天用量粗估）"
            : "辨識滿 2 分鐘後顯示粗估";
        _minutes.Text = (r.SpeechSeconds / 60).ToString("0.0", CultureInfo.InvariantCulture) + " 分鐘";
        _count.Text = Number(r.Translations) + " 次";
        _letters.Text = $"{Number(r.Letters)} 封，信件約用 {Number(r.LetterNeurons)} Neurons";
        var wait = r.UntilReset;
        _reset.Text = $"{(int)wait.TotalHours} 小時 {wait.Minutes} 分 {wait.Seconds} 秒"
            + $"（這台電腦時間 {r.ResetUtc.ToLocalTime():M/d HH:mm}）";

        var rows = r.Models.OrderByDescending(p => p.Value.Neurons).ToList();
        while (_models.Rows.Count > rows.Count) _models.Rows.RemoveAt(_models.Rows.Count - 1);
        while (_models.Rows.Count < rows.Count) _models.Rows.Add();
        for (int i = 0; i < rows.Count; i++)
            _models.Rows[i].SetValues(ModelName(rows[i].Key), Number(rows[i].Value.Requests), Number(rows[i].Value.Neurons));
        _models.ClearSelection();

        var extra = new List<string>();
        if (rows.Count == 0) extra.Add("今天還沒有分模型的紀錄。");
        if (r.ComparisonNeurons >= 0.5) extra.Add($"其中「比較翻譯模型」用掉約 {Number(r.ComparisonNeurons)}。");
        if (r.UnclassifiedNeurons >= 0.5)
            extra.Add($"另有 {Number(r.UnclassifiedNeurons)} 沒有分模型紀錄（舊版留下），已算在總量內。");
        _extra.Text = string.Join("\n", extra);
    }
}
