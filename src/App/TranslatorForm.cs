using VideoTranslator.Core;

namespace VideoTranslator.App;

/// <summary>General translator: source on the left, translation on the right. Nothing is saved.</summary>
internal sealed class TranslatorForm : Form
{
    private readonly UsageGuard _usage;
    private readonly Func<CloudModel, bool, ILetterChat?> _newChat;
    private readonly TextBox _source = Box(false);
    private readonly TextBox _result = Box(true);
    private readonly TextBox _warnings = Box(true);
    private readonly ComboBox _language = new() { DropDownStyle = ComboBoxStyle.DropDown, Width = 150 };
    private readonly ComboBox _style = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 150 };
    private readonly ComboBox _model = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 270 };
    private readonly Button _translate = Layouts.Button("翻譯");
    private readonly Button _cancel = Layouts.Button("取消");
    private readonly Button _copy = Layouts.Button("複製譯文");
    private readonly Button _clear = Layouts.Button("清除");
    private readonly Label _status = new() { AutoSize = true, Margin = new Padding(3, 6, 3, 6) };
    private CancellationTokenSource? _cts;

    internal bool CloseWithoutAsking;

    public TranslatorForm(UsageGuard usage, Func<CloudModel, bool, ILetterChat?> newChat)
    {
        _usage = usage;
        _newChat = newChat;
        Text = "翻譯機（日常與商務翻譯）";
        Font = new Font("Microsoft JhengHei UI", 10.5f);
        AutoScaleMode = AutoScaleMode.Dpi;
        Theme.Apply(this);
        var area = Screen.PrimaryScreen!.WorkingArea;
        Size = new Size(Math.Min(1100, area.Width), Math.Min(680, area.Height));
        MinimumSize = new Size(800, 500);
        _language.Items.AddRange(new object[] { "繁體中文", "英文", "日文", "韓文", "泰文" });
        _language.Text = "繁體中文";
        _style.Items.AddRange(new object[] { "日常口語", "商務正式" });
        _style.SelectedIndex = 0;
        _model.Items.AddRange(LetterModels.All.Select(m => (object)m.Name).ToArray());
        _model.SelectedIndex = Array.IndexOf(LetterModels.All, CloudStore.LetterModel);
        Theme.Style(_language);
        Theme.Style(_style);
        Theme.Style(_model);
        Theme.Style(_translate, Theme.Accent, Color.White);
        _translate.Click += async (_, _) => await TranslateAsync();
        _cancel.Click += (_, _) => _cts?.Cancel();
        _copy.Click += (_, _) =>
        {
            if (_result.Text.Length == 0) return;
            try { Clipboard.SetText(_result.Text); _status.Text = "已複製譯文。"; }
            catch (Exception e) { _status.Text = "複製失敗：" + e.Message; }
        };
        _clear.Click += (_, _) => { _source.Clear(); _result.Clear(); _warnings.Clear(); _status.Text = "已清除。"; };
        _source.TextChanged += (_, _) => { if (_result.Text.Length > 0) { _result.Clear(); _warnings.Clear(); _status.Text = "原文已修改，舊譯文已清掉。"; } };
        FormClosing += (_, e) =>
        {
            if (_cts == null) return;
            if (CloseWithoutAsking) { _cts.Cancel(); return; }
            if (MessageBox.Show(this, "翻譯還在進行，要取消並關閉嗎？", Text, MessageBoxButtons.YesNo) == DialogResult.Yes) _cts.Cancel();
            else e.Cancel = true;
        };

        var top = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true };
        top.Controls.AddRange(new Control[] { Caption("翻成"), _language, Caption("風格"), _style, Caption("模型"), _model });
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true };
        buttons.Controls.AddRange(new Control[] { _translate, _cancel, _copy, _clear });
        var boxes = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2 };
        boxes.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        boxes.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        boxes.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        boxes.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        boxes.Controls.Add(Caption("原文（貼上或輸入）"), 0, 0);
        boxes.Controls.Add(Caption("譯文"), 1, 0);
        boxes.Controls.Add(_source, 0, 1);
        boxes.Controls.Add(_result, 1, 1);
        _warnings.Height = 150;
        _warnings.Dock = DockStyle.Bottom;
        _warnings.ForeColor = Theme.Yellow;
        var foot = new Label
        {
            Dock = DockStyle.Bottom, AutoSize = true, ForeColor = Theme.Muted,
            Text = "文字會傳到 Cloudflare，請只處理公司和對方允許的內容。程式不儲存原文與譯文。AI 可能誤譯，重要內容請自己核對。",
        };
        _status.Dock = DockStyle.Bottom;
        Controls.Add(boxes);
        Controls.Add(foot);
        Controls.Add(_status);
        Controls.Add(_warnings);
        Controls.Add(buttons);
        Controls.Add(top);
        SetBusy(false);
    }

    private static TextBox Box(bool readOnly) => new()
    {
        Multiline = true, Dock = DockStyle.Fill, ScrollBars = ScrollBars.Vertical, ReadOnly = readOnly,
        AcceptsReturn = true, MaxLength = 100_000, BackColor = Theme.Back, ForeColor = Theme.Text,
        BorderStyle = BorderStyle.FixedSingle, Font = new Font("Microsoft JhengHei UI", 12f),
    };

    private static Label Caption(string text) =>
        new() { Text = text, AutoSize = true, ForeColor = Theme.Muted, Margin = new Padding(6, 8, 3, 3) };

    private static string Lines(string text) => text.Replace("\r\n", "\n").Replace("\n", "\r\n");

    private void SetBusy(bool busy)
    {
        _source.ReadOnly = busy;
        _language.Enabled = _style.Enabled = _model.Enabled = _translate.Enabled = _clear.Enabled = !busy;
        _cancel.Enabled = busy;
        _copy.Enabled = !busy;
    }

    private static bool IsEnglish(string language) =>
        language.Trim().Equals("英文", StringComparison.Ordinal) || language.Trim().Equals("English", StringComparison.OrdinalIgnoreCase);

    internal void FillForTest(string text) => _source.Text = text;
    internal string ResultForTest() => _result.Text;

    internal async Task TranslateAsync()
    {
        if (_cts != null) return;
        var text = _source.Text;
        if (string.IsNullOrWhiteSpace(text)) { _status.Text = "請先輸入要翻譯的文字。"; return; }
        ILetterChat? chat;
        // English is translated more reliably by gpt-oss-120b; the saved choice is not changed.
        var model = IsEnglish(_language.Text) ? LetterModels.All.First(m => m.Id.Contains("gpt-oss")) : LetterModels.All[_model.SelectedIndex];
        try { chat = _newChat(model, false); }
        catch (Exception e) { _status.Text = "無法開始：" + e.Message; return; }
        if (chat == null) return;
        try { CloudStore.LetterModel = LetterModels.All[_model.SelectedIndex]; } catch { }
        if (IsEnglish(_language.Text)) _status.Text = "翻成英文自動使用 gpt-oss-120b，會比較慢。";

        var cts = _cts = new CancellationTokenSource();
        _result.Clear();
        _warnings.Clear();
        SetBusy(true);
        try
        {
            var assistant = new LetterAssistant(chat, ChineseText.ToTraditional);
            var r = await assistant.TranslateAsync(text, _language.Text, _style.SelectedIndex == 1,
                s => { if (!IsDisposed) _status.Text = s; }, cts.Token);
            if (IsDisposed) return;
            _result.Text = Lines(r.Text);
            var notes = r.Warnings.Count == 0 ? "・程式沒有發現數字或型號差異，內容仍請自己核對。"
                : string.Join("\n", r.Warnings.Select(w => "・" + w));
            _warnings.Text = Lines(r.BackTranslation.Length == 0 ? notes
                : "【譯文回譯成中文，請對照原文看意思有沒有跑掉】\n" + r.BackTranslation + "\n\n" + notes);
            _status.Text = "完成。";
        }
        catch (OperationCanceledException) { if (!IsDisposed) _status.Text = "已取消。"; }
        catch (Exception e) { if (!IsDisposed) _status.Text = "失敗：" + e.Message; }
        finally
        {
            _cts = null;
            cts.Dispose();
            if (!IsDisposed) SetBusy(false);
        }
    }
}
