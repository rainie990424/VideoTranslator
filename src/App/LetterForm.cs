using System.Text;
using VideoTranslator.Core;

namespace VideoTranslator.App;

/// <summary>
/// Customer letter translation and reply drafting. Letters stay in memory only: they are not
/// saved to the USB drive, and the program never sends mail.
/// </summary>
internal sealed class LetterForm : Form
{
    private readonly UsageGuard _usage;
    // Returns null when the user does not unlock the cloud key. The flag marks model comparison.
    private readonly Func<CloudModel, bool, ILetterChat?> _newChat;

    private readonly TextBox _letter = Box(false);
    private readonly TextBox _notes = Box(false);
    private readonly TextBox _output = Box(true);
    private readonly TextBox _warnings = Box(true);
    private readonly ComboBox _language = new() { DropDownStyle = ComboBoxStyle.DropDown, Width = 150 };
    private readonly TextBox _signature = new() { Width = 300, BorderStyle = BorderStyle.FixedSingle };
    private readonly ComboBox _model = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 270 };
    private readonly Button _analyse = Layouts.Button("翻譯與分析");
    private readonly Button _write = Layouts.Button("產生回覆");
    private readonly Button _cancel = Layouts.Button("取消");
    private readonly Button _copyReply = Layouts.Button("複製回覆（C）");
    private readonly Button _copyAll = Layouts.Button("複製全部");
    private readonly Button _clear = Layouts.Button("清除");
    private readonly Button _compare = Layouts.Button("比較模型（虛構信件）");
    private readonly Label _status = new() { AutoSize = true, Margin = new Padding(3, 6, 3, 6) };

    private LetterAnalysis? _analysis;
    private LetterReply? _reply;
    private bool _replyOutdated;
    private CancellationTokenSource? _cts;

    /// <summary>Set by the window test so that closing does not wait for an answer.</summary>
    internal bool CloseWithoutAsking;

    public LetterForm(UsageGuard usage, Func<CloudModel, bool, ILetterChat?> newChat)
    {
        _usage = usage;
        _newChat = newChat;
        Text = "信件助理（客戶來信翻譯與回覆草稿）";
        Font = new Font("Microsoft JhengHei UI", 10.5f);
        AutoScaleMode = AutoScaleMode.Dpi;
        Theme.Apply(this);
        var area = Screen.PrimaryScreen!.WorkingArea;
        Size = new Size(Math.Min(1180, area.Width), Math.Min(760, area.Height));
        MinimumSize = new Size(900, 560);
        StartPosition = FormStartPosition.CenterScreen;

        _language.Items.AddRange(new object[] { LetterAssistant.SameLanguage, "英文", "日文", "繁體中文" });
        _language.Text = LetterAssistant.SameLanguage;
        _model.Items.AddRange(LetterModels.All.Select(m => (object)m.Name).ToArray());
        _model.SelectedIndex = Array.IndexOf(LetterModels.All, CloudStore.LetterModel);
        Theme.Style(_language);
        Theme.Style(_model);
        try { _signature.Text = CloudStore.Signature.Replace("\r", "").Replace("\n", " / "); } catch { }
        Theme.Style(_analyse, Theme.Accent, Color.White);
        Theme.Style(_write, Theme.Accent, Color.White);
        _warnings.ForeColor = Theme.Yellow;
        _warnings.BackColor = Theme.Panel;

        var left = Column(
            (Caption("客戶來信（貼上原文）"), null),
            (_letter, 62f),
            (Caption("想回覆的內容（用中文寫，可以先空著；其他語言可在「回覆語言」自行輸入）"), null),
            (_notes, 38f),
            (Flow(Caption("回覆語言"), _language), null),
            (Flow(Caption("模型"), _model), null),
            (Flow(Caption("我方署名（選填，例：王小明 / ○○公司，會存在 USB）"), _signature), null),
            (Flow(_analyse, _write, _cancel), null));
        var right = Column(
            (Caption("結果"), null),
            (_output, 76f),
            (Caption("請核對（程式提醒）"), null),
            (_warnings, 24f),
            (Flow(_copyReply, _copyAll, _clear, _compare), null));

        var main = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Padding = new Padding(8) };
        main.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 43));
        main.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 57));
        main.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        main.Controls.Add(left, 0, 0);
        main.Controls.Add(right, 1, 0);

        var note = new Label
        {
            Dock = DockStyle.Bottom, Height = 46, Padding = new Padding(12, 2, 12, 2), ForeColor = Theme.Muted,
            Text = "來信和回覆內容會傳到 Cloudflare，請只處理公司和客戶允許的內容。程式不存信件、不寄信。\n"
                + "AI 可能漏譯、誤解或寫出不該有的承諾，寄出前請自己核對。數字核對只看數字和型號，沒有提醒不代表正確。",
        };
        var statusBar = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(9, 0, 9, 0) };
        statusBar.Controls.Add(_status);
        Controls.Add(main);
        Controls.Add(statusBar);
        Controls.Add(note);

        _analyse.Click += async (_, _) => await ProcessAsync(analyseAgain: true, replyAsked: false);
        _write.Click += async (_, _) => await ProcessAsync(analyseAgain: false, replyAsked: true);
        _cancel.Click += (_, _) => _cts?.Cancel();
        _copyReply.Click += (_, _) => { if (_reply != null) Copy(_reply.Draft, "已複製回覆（C）。貼到信件後請再核對一次。"); };
        _copyAll.Click += (_, _) => Copy(_output.Text + "\n\n【請核對】\n" + _warnings.Text, "已複製全部結果。");
        _clear.Click += (_, _) =>
        {
            _letter.Clear();
            _notes.Clear();
            Forget();
            _status.Text = "已清除。";
        };
        _compare.Click += async (_, _) => await CompareAsync();
        _model.SelectedIndexChanged += (_, _) => SaveModel();
        _signature.Leave += (_, _) => { try { CloudStore.Signature = _signature.Text.Replace(" / ", "\n"); } catch { } };
        _signature.TextChanged += (_, _) => Outdate();
        _letter.TextChanged += (_, _) =>
        {
            if (_analysis == null && _reply == null) return;
            Forget();
            _status.Text = "來信已修改，舊結果已清掉，請重新處理。";
        };
        _notes.TextChanged += (_, _) => Outdate();
        _language.TextChanged += (_, _) => Outdate();
        FormClosing += OnClosing;
        SetBusy(false);
    }

    private static TextBox Box(bool readOnly) => new()
    {
        Multiline = true, Dock = DockStyle.Fill, ScrollBars = ScrollBars.Vertical, ReadOnly = readOnly,
        AcceptsReturn = true, MaxLength = 100_000, BackColor = Theme.Back, ForeColor = Theme.Text,
        BorderStyle = BorderStyle.FixedSingle, Font = new Font("Microsoft JhengHei UI", 12f),
    };

    private static Label Caption(string text) =>
        new() { Text = text, AutoSize = true, ForeColor = Theme.Muted, Margin = new Padding(3, 8, 3, 3) };

    private static FlowLayoutPanel Flow(params Control[] controls)
    {
        var panel = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, 3, 0, 0) };
        panel.Controls.AddRange(controls);
        return panel;
    }

    private static TableLayoutPanel Column(params (Control Control, float? Share)[] rows)
    {
        var table = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = rows.Length };
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        foreach (var (control, share) in rows)
        {
            table.RowStyles.Add(share is float s ? new RowStyle(SizeType.Percent, s) : new RowStyle(SizeType.AutoSize));
            table.Controls.Add(control, 0, table.Controls.Count);
        }
        return table;
    }

    private static string Lines(string text) => text.Replace("\r\n", "\n").Replace("\n", Environment.NewLine);

    private void Copy(string text, string done)
    {
        try
        {
            Clipboard.SetText(Lines(text));
            _status.Text = done;
        }
        catch (System.Runtime.InteropServices.ExternalException) { _status.Text = "剪貼簿暫時無法使用，請再按一次。"; }
    }

    private void SaveModel()
    {
        try { CloudStore.LetterModel = LetterModels.All[_model.SelectedIndex]; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _status.Text = "無法記住模型選擇：" + e.Message;
        }
    }

    private void Forget()
    {
        _analysis = null;
        _reply = null;
        _replyOutdated = false;
        Render();
        SetBusy(_cts != null);
    }

    private void Outdate()
    {
        if (_reply == null || _replyOutdated) return;
        _replyOutdated = true;
        Render();
        SetBusy(_cts != null);
    }

    private void SetBusy(bool busy)
    {
        _letter.ReadOnly = _notes.ReadOnly = busy;
        _language.Enabled = _model.Enabled = _signature.Enabled = !busy;
        _analyse.Enabled = _write.Enabled = _clear.Enabled = _compare.Enabled = !busy;
        _cancel.Enabled = busy;
        _copyAll.Enabled = !busy && _analysis != null;
        // Only a complete, current draft with its back translation can be copied.
        _copyReply.Enabled = !busy && _reply is { DraftUsable: true } && !_replyOutdated;
    }

    private void Render()
    {
        var text = new StringBuilder();
        var warnings = new List<string>();
        if (_analysis != null)
        {
            const string notYet = "（尚未產生。填寫想回覆的內容後按「產生回覆」。）";
            text.Append("A. 客戶原文翻譯\n").Append(_analysis.Translation)
                .Append("\n\nB. 客戶需求與重點分析\n").Append(_analysis.Analysis)
                .Append("\n\nC. 建議回覆內容\n").Append(_reply?.Draft ?? notYet)
                .Append("\n\nD. 建議回覆的繁體中文反向翻譯\n").Append(_reply?.BackTranslation ?? notYet)
                .Append("\n\nE. 尚待確認事項\n");
            // Both lists are shown, so an item the second pass forgets does not disappear.
            if (_reply != null) text.Append("【撰寫回覆後】\n").Append(_reply.Pending).Append("\n\n【分析來信時】\n");
            text.Append(_analysis.Pending);
            if (_replyOutdated) warnings.Add("回覆內容或語言已修改，畫面上的 C、D 是修改前的版本。請再按「產生回覆」。");
            if (_reply != null) warnings.AddRange(_reply.Warnings);
            warnings.AddRange(_analysis.Warnings);
            if (warnings.Count == 0) warnings.Add("程式沒有發現數字或型號差異。內容和語氣仍請自己核對。");
        }
        _output.Text = Lines(text.ToString());
        _warnings.Text = Lines(string.Join("\n", warnings.Select(w => "・" + w)));
    }

    private void Status(string text)
    {
        if (!IsDisposed) _status.Text = text;
    }

    internal async Task ProcessAsync(bool analyseAgain, bool replyAsked)
    {
        if (_cts != null) return;
        var letter = _letter.Text;
        if (string.IsNullOrWhiteSpace(letter)) { Status("請先貼上客戶來信。"); return; }
        if (letter.Length > LetterText.MaxLetterLength)
        {
            Status($"信件超過 {LetterText.MaxLetterLength} 個字元，請分次處理。");
            return;
        }
        ILetterChat? chat;
        try { chat = _newChat(LetterModels.All[_model.SelectedIndex], false); }
        catch (Exception e) { Status("無法開始：" + e.Message); return; }
        if (chat == null) return;

        var cts = _cts = new CancellationTokenSource();
        if (analyseAgain) Forget();
        SetBusy(true);
        try
        {
            var assistant = new LetterAssistant(chat, ChineseText.ToTraditional);
            if (_analysis == null)
            {
                var analysis = await assistant.AnalyzeAsync(letter, Status, cts.Token);
                if (IsDisposed) return;
                _analysis = analysis;
                _usage.RecordLetter();
                Render();
            }
            var notes = _notes.Text;
            if (replyAsked || notes.Trim().Length > 0)
            {
                _reply = null;
                _replyOutdated = false;
                Render();
                var reply = await assistant.ReplyAsync(letter, notes, _language.Text, _analysis.Pending, Status, cts.Token, _signature.Text.Replace(" / ", "\n"));
                if (IsDisposed) return;
                _reply = reply;
                Render();
            }
            Status(_reply is { DraftUsable: false } ? "完成，但回覆有問題，請看「請核對」。" : "完成。寄出前請自己核對。");
        }
        catch (OperationCanceledException) { Status("已取消。已經送出的請求仍可能計入額度。"); }
        catch (Exception e) { Status("失敗：" + e.Message); }
        finally
        {
            _cts = null;
            cts.Dispose();
            if (!IsDisposed) SetBusy(false);
        }
    }

    private async Task CompareAsync()
    {
        if (_cts != null) return;
        if (MessageBox.Show(this,
                "會用 2 封程式內建的虛構信件測試 2 個模型（約 16 次請求）。\n"
                + "上次這兩個模型成功的請求共約 900 Neurons，花了約 2 分鐘；這次可能不同。\n"
                + "不會送出你貼上的信件。要開始嗎？", "比較模型", MessageBoxButtons.OKCancel) != DialogResult.OK) return;
        var chats = new Dictionary<string, ILetterChat>();
        try
        {
            foreach (var model in LetterModels.All)
            {
                var chat = _newChat(model, true);
                if (chat == null) return;
                chats[model.Id] = chat;
            }
        }
        catch (Exception e) { Status("無法開始：" + e.Message); return; }

        var cts = _cts = new CancellationTokenSource();
        SetBusy(true);
        try
        {
            var file = await LetterCompare.RunAsync(m => chats[m.Id], Status, cts.Token);
            if (IsDisposed) return;
            Status("比較完成，報告在 logs\\letter-compare.md");
            MessageBox.Show(this, "比較完成。請把這個檔案傳回給我：\n" + file, "比較模型");
        }
        catch (OperationCanceledException) { Status("已取消比較。"); }
        catch (Exception e) { Status("比較失敗：" + e.Message); }
        finally
        {
            _cts = null;
            cts.Dispose();
            if (!IsDisposed) SetBusy(false);
        }
    }

    private void OnClosing(object? sender, FormClosingEventArgs e)
    {
        if (!CloseWithoutAsking && e.CloseReason == CloseReason.UserClosing
            && (_cts != null || _letter.TextLength > 0 || _notes.TextLength > 0)
            && MessageBox.Show(this, "關閉後，信件和結果會清掉（沒有存檔）。要關閉嗎？", Text,
                MessageBoxButtons.OKCancel) != DialogResult.OK)
        {
            e.Cancel = true;
            return;
        }
        _cts?.Cancel();
    }

    /// <summary>For the window test only.</summary>
    internal void FillForTest(string letter, string notes)
    {
        _letter.Text = letter;
        _notes.Text = notes;
    }

    internal (string Output, bool CanCopyReply) StateForTest() => (_output.Text, _copyReply.Enabled);

    internal void ChangeNotesForTest(string notes) => _notes.Text = notes;

    internal IEnumerable<Control> ButtonsForTest() =>
        new Control[] { _analyse, _write, _cancel, _copyReply, _copyAll, _clear, _compare, _language, _model };
}
