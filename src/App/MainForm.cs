using System.Globalization;
using VideoTranslator.Core;

namespace VideoTranslator.App;

internal sealed class MainForm : Form
{
    private static readonly (string Name, string Code)[] Languages =
    {
        ("自動判斷", "auto"), ("英文", "en"), ("日文", "ja"), ("韓文", "ko"), ("泰文", "th"),
        ("中文", "zh"), ("廣東話", "yue"), ("越南文", "vi"), ("印尼文", "id"), ("西班牙文", "es"),
        ("法文", "fr"), ("德文", "de"), ("俄文", "ru"),
    };

    private readonly Button _start = new() { Text = "▶ 開始翻譯", AutoSize = true, Padding = new Padding(12, 4, 12, 4) };
    private readonly Button _stop = new() { Text = "■ 停止", AutoSize = true, Padding = new Padding(12, 4, 12, 4), Enabled = false };
    private readonly ComboBox _language = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 120 };
    private readonly ComboBox _mode = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 150 };
    private readonly CheckBox _onTop = new() { Text = "視窗置頂", AutoSize = true };
    private readonly Label _status = new() { Dock = DockStyle.Fill, Padding = new Padding(8, 4, 8, 4), Text = "尚未開始" };
    private readonly Label _sound = new() { Dock = DockStyle.Left, AutoSize = true, Padding = new Padding(12, 4, 4, 4), Visible = false };
    private readonly Button _usageButton = new() { Text = "今日用量", AutoSize = true, Padding = new Padding(8, 4, 8, 4) };
    // One shared record, so every cloud request and the usage window see the same numbers.
    private readonly UsageGuard _usage = new(CloudStore.UsageFile);
    private UsageForm? _usageForm;
    private readonly Button _letterButton = new() { Text = "信件助理", AutoSize = true, Padding = new Padding(8, 4, 8, 4) };
    private LetterForm? _letterForm;
    private TranslatorForm? _translatorForm;
    private readonly Button _translatorButton = new() { Text = "翻譯機", AutoSize = true, Padding = new Padding(8, 4, 8, 4) };
    private readonly DataGridView _grid = new();
    // Thai drawn through the Chinese font's fallback comes out tiny, so it gets its own font.
    private readonly Font _thaiFont = new("Leelawadee UI", 15f);
    private readonly Dictionary<int, DataGridViewRow> _rows = new();
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 500 };
    private const int MaxRows = 500;

    private const int CloudMode = 0, LocalAccurateMode = 2;
    private readonly Button _cloudSettings = new() { Text = "雲端設定", AutoSize = true, Padding = new Padding(8, 4, 8, 4) };
    private CloudKey? _cloudKey; // Decrypted key, kept in memory only until the program closes.
    private string _modeName = "cloud";

    private volatile string _languageCode = "auto";
    private CancellationTokenSource? _cts;
    private EngineSet? _engines;
    private AudioCapture? _capture;
    private Pipeline? _pipeline;
    private Task _session = Task.CompletedTask;
    private string _note = "";
    private double _lastDelay;
    private bool _stopping;
    private bool _closeAllowed;

    public MainForm()
    {
        Text = "VideoTranslator 影音同步翻譯";
        Font = new Font("Microsoft JhengHei UI", 10.5f);
        AutoScaleMode = AutoScaleMode.Dpi;
        MinimumSize = new Size(760, 190);
        Size = new Size(Math.Min(1100, Screen.PrimaryScreen!.WorkingArea.Width), 190);
        Theme.Apply(this);
        BackColor = Theme.Back;
        StartPosition = FormStartPosition.CenterScreen;

        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(8), BackColor = Theme.Panel };
        Theme.Style(_start, Theme.Accent, Color.White);
        Theme.Style(_stop, text: Theme.Red);
        Theme.Style(_cloudSettings);
        Theme.Style(_usageButton);
        Theme.Style(_letterButton);
        Theme.Style(_translatorButton);
        Theme.Style(_language);
        Theme.Style(_mode);
        _language.Items.AddRange(Languages.Select(l => (object)l.Name).ToArray());
        _language.SelectedIndex = 0;
        _language.SelectedIndexChanged += (_, _) => _languageCode = Languages[_language.SelectedIndex].Code;
        _mode.Items.AddRange(new object[] { "雲端（Cloudflare 免費）", "本機較快", "本機高準確（非常慢）" });
        _mode.SelectedIndex = 0;
        // Fixed pixel widths cut text off on scaled displays, so measure the longest choice.
        foreach (var box in new[] { _language, _mode })
        {
            box.Font = Font;
            box.Width = WidthFor(box);
            box.FontChanged += (_, _) => box.Width = WidthFor(box);
        }
        _onTop.CheckedChanged += (_, _) => TopMost = _onTop.Checked;
        bar.Controls.AddRange(new Control[]
        {
            _start, _stop,
            new Label { Text = "影片語言", AutoSize = true, Margin = new Padding(14, 10, 2, 0) }, _language,
            new Label { Text = "模式", AutoSize = true, Margin = new Padding(14, 10, 2, 0) }, _mode,
            _cloudSettings, _usageButton, _letterButton, _translatorButton, _onTop,
        });
        _onTop.Margin = new Padding(10, 9, 2, 0);
        _usageButton.Click += (_, _) => OpenUsage();
        _letterButton.Click += (_, _) => OpenLetters();
        _translatorButton.Click += (_, _) => OpenTranslator();
        _cloudSettings.Click += (_, _) => OpenCloudSettings();

        _grid.Dock = DockStyle.Fill;
        _grid.ReadOnly = true;
        _grid.AllowUserToAddRows = false;
        _grid.AllowUserToDeleteRows = false;
        _grid.AllowUserToResizeRows = false;
        _grid.RowHeadersVisible = false;
        _grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
        _grid.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.DisplayedCells;
        _grid.DefaultCellStyle.WrapMode = DataGridViewTriState.True;
        _grid.DefaultCellStyle.Font = new Font("Microsoft JhengHei UI", 14f);
        _grid.DefaultCellStyle.Padding = new Padding(4, 6, 4, 6);
        _grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize;
        _grid.ColumnHeadersDefaultCellStyle.Font = Font;
        _grid.ColumnHeadersDefaultCellStyle.Padding = new Padding(4, 4, 4, 4);
        Theme.Style(_grid);
        _grid.Columns.Add("original", "原始語言");
        _grid.Columns.Add("translation", "繁體中文");
        foreach (DataGridViewColumn c in _grid.Columns) c.SortMode = DataGridViewColumnSortMode.NotSortable;
        // Side by side as before; the translation gets more room and larger, brighter text.
        _grid.Columns[0].FillWeight = 42;
        _grid.Columns[1].FillWeight = 58;
        _grid.Columns[0].DefaultCellStyle.Font = new Font("Microsoft JhengHei UI", 12.5f);
        _grid.Columns[0].DefaultCellStyle.ForeColor = Theme.Original;
        _grid.Columns[0].DefaultCellStyle.SelectionForeColor = Theme.Original;
        _grid.Columns[1].DefaultCellStyle.Font = new Font("Microsoft JhengHei UI", 16f);
        _grid.RowPostPaint += (_, e) =>
        {
            if (e.RowIndex != _grid.Rows.Count - 1) return;
            using var brush = new SolidBrush(Theme.Accent);
            e.Graphics.FillRectangle(brush, e.RowBounds.Left, e.RowBounds.Top, LogicalToDeviceUnits(4), e.RowBounds.Height);
        };
        _grid.Visible = false;

        Controls.Add(_grid);
        var bottom = new Panel { Dock = DockStyle.Bottom, Height = 48, BackColor = Theme.Panel, ForeColor = Theme.Muted };
        bottom.Controls.Add(_status);
        bottom.Controls.Add(_sound);
        Controls.Add(bottom);
        Controls.Add(bar);

        _start.Click += (_, _) =>
        {
            // Dialogs are shown before the session starts, so Stop never has to close them.
            if (_mode.SelectedIndex == CloudMode && !UnlockCloudKey()) return;
            _session = StartAsync();
        };
        _stop.Click += async (_, _) => await StopAsync();
        _timer.Tick += (_, _) => RefreshStatus();
        FormClosing += OnClosing;
    }

    private static int WidthFor(ComboBox box) =>
        box.Items.Cast<object>().Max(item => TextRenderer.MeasureText(item.ToString(), box.Font).Width)
        + SystemInformation.VerticalScrollBarWidth + 16;

    /// <summary>
    /// Cloud test of the real window without engines: adds subtitles the way the pipeline
    /// does, in several window states, then presses Stop. Throws if anything goes wrong.
    /// </summary>
    internal async Task RunUiTestAsync(Action<string> log, string shots)
    {
        foreach (Form dialog in new Form[] { new CloudSettingsForm(), new PasswordForm() })
        {
            using (dialog)
            {
                dialog.Show(this);
                Application.DoEvents();
                var area = dialog.Controls[0];
                foreach (Control c in area.Controls)
                    if (c.Right > area.Width || c.Bottom > area.Height)
                        throw new InvalidOperationException($"{dialog.Text}: control outside the window: {c.Text}");
                log($"dialog fits: {dialog.Text} {dialog.ClientSize.Width}x{dialog.ClientSize.Height}");
                dialog.Close();
            }
        }
        // Sample numbers held in memory only, to check the usage window.
        var sample = new UsageGuard();
        sample.Reserve(940, CloudModels.SpeechId);
        sample.Reserve(610, CloudModels.Translation[0].Id);
        sample.Reserve(290, CloudModels.Translation[1].Id);
        sample.RecordComparison(290);
        sample.RecordSpeech(20 * 60);
        sample.RecordTranslation();
        using (var usage = new UsageForm(sample))
        {
            usage.Show(this);
            await Task.Delay(1500);
            var area = usage.Controls[0];
            foreach (Control c in area.Controls)
                if (c.Right > area.Width || c.Bottom > area.Height)
                    throw new InvalidOperationException("usage window: control outside the window: " + c.Text);
            log($"usage window fits: {usage.ClientSize.Width}x{usage.ClientSize.Height}");
            await Screenshot(usage, Path.Combine(shots, "ui-usage.png"), log);
            usage.Close();
        }
        using (var settings = new CloudSettingsForm())
        {
            settings.Show(this);
            await Screenshot(settings, Path.Combine(shots, "ui-settings.png"), log);
            settings.Close();
        }
        using (var letters = new LetterForm(new UsageGuard(), (_, _) => new SampleLetterChat()) { CloseWithoutAsking = true })
        {
            letters.Show(this);
            Application.DoEvents();
            letters.FillForTest("Please quote 100 units of XR-200B.", "已收到 XR-200B 100 台的詢價。");
            await letters.ProcessAsync(analyseAgain: true, replyAsked: false);
            var (output, canCopy) = letters.StateForTest();
            int at = -1;
            foreach (var heading in new[] { "A. ", "B. ", "C. ", "D. ", "E. " })
            {
                int next = output.IndexOf(Environment.NewLine + heading, StringComparison.Ordinal);
                if (heading == "A. ") next = output.StartsWith(heading) ? 0 : -1;
                if (next <= at && heading != "A. " || next < 0)
                    throw new InvalidOperationException("letter result: section missing or out of order: " + heading);
                at = next;
            }
            if (!canCopy) throw new InvalidOperationException("letter result: reply cannot be copied");
            log("letter assistant shows A to E");
            foreach (var size in new[] { letters.Size, letters.MinimumSize })
            {
                letters.Size = size;
                Application.DoEvents();
                foreach (var control in letters.ButtonsForTest())
                {
                    var inside = letters.RectangleToClient(control.RectangleToScreen(control.ClientRectangle));
                    if (!control.Visible || !letters.ClientRectangle.Contains(inside))
                        throw new InvalidOperationException($"letter window {size}: control cut off: {control.Text} {inside}");
                }
                log($"letter window controls fit: {size.Width}x{size.Height}");
            }
            letters.Size = new Size(Math.Min(1000, Screen.FromControl(this).WorkingArea.Width),
                Math.Min(700, Screen.FromControl(this).WorkingArea.Height));
            letters.Location = Screen.FromControl(this).WorkingArea.Location;
            await Screenshot(letters, Path.Combine(shots, "ui-letter.png"), log);
            if (!letters.StateForTest().Output.Contains("100 台") || ChineseText.ToTraditional("这台电脑 100 台") != "這台電腦 100 台")
                throw new InvalidOperationException("character conversion: " + ChineseText.ToTraditional("这台电脑 100 台"));
            log("character conversion keeps 台");
            letters.ChangeNotesForTest("改過的內容");
            if (letters.StateForTest().CanCopyReply)
                throw new InvalidOperationException("letter result: outdated reply can still be copied");
            log("outdated reply cannot be copied");
            letters.Close();
        }
        var session = _cts = new CancellationTokenSource();
        SetRunning(true);
        _grid.Visible = true;
        int id = 0;
        void Add(int count, string text)
        {
            for (int i = 0; i < count; i++)
            {
                var row = new SubtitleUpdate(++id, text + " " + id, "english", null, 3, 1, null, 1);
                Show(row, session);
                Application.DoEvents();
                Show(row with { Translation = "翻譯 " + id + " " + text, TranslateSeconds = 1 }, session);
                Application.DoEvents();
            }
        }
        void RequireNewestVisible(string state)
        {
            if (!_grid.Rows[^1].Displayed) throw new InvalidOperationException("newest subtitle not visible: " + state);
            log("newest subtitle visible: " + state);
        }

        Size = new Size(980, 190);
        Location = new Point(0, Screen.FromControl(this).WorkingArea.Bottom - Height);
        ExpandForSubtitles();
        if (!Screen.FromControl(this).WorkingArea.Contains(Bounds) && Width <= Screen.FromControl(this).WorkingArea.Width)
            throw new InvalidOperationException($"window left the screen: {Bounds}");
        log("window stays on screen when it expands");
        foreach (var (original, chinese) in new[]
        {
            ("วันนี้เราจะมาสอนทำผัดไทยกันนะคะ", "（版面測試範例）今天我們要來教大家做泰式炒河粉喔。"),
            ("สูตรนี้ทำง่ายมาก ใครๆ ก็ทำได้", "（版面測試範例）這個食譜很簡單，誰都做得出來。"),
            ("ราคานี้ถือว่าคุ้มมาก", "（版面測試範例）這個價格算是非常划算。"),
        })
        {
            var row = new SubtitleUpdate(++id, original, "thai", null, 3, 1, null, 1);
            Show(row, session);
            // Not written to the performance log: set the cell directly.
            _rows[row.Id].Cells[1].Value = chinese;
        }
        _sound.Text = "● 收到聲音";
        _sound.ForeColor = Theme.Green;
        _sound.Visible = true;
        _status.Text = "（版面測試範例）語言：自動　待辨識 0 秒　最近一句延遲 3 秒　雲端用量（估計） 1200/9000";
        await Screenshot(this, Path.Combine(shots, "ui-main.png"), log);
        _rows.Clear();
        _grid.Rows.Clear();
        // Repeats the check with larger text, similar to a scaled-up Windows display.
        foreach (var scale in new[] { 1f, 1.5f })
        {
            using var font = new Font(Font.FontFamily, 10.5f * scale);
            _grid.ColumnHeadersDefaultCellStyle.Font = font;
            _language.Font = _mode.Font = font;
            Application.DoEvents();
            int headerText = TextRenderer.MeasureText("繁體中文", font).Height;
            if (_grid.ColumnHeadersHeight < headerText + 4)
                throw new InvalidOperationException($"column header cut off: {_grid.ColumnHeadersHeight} < {headerText}");
            foreach (var box in new[] { _language, _mode })
                foreach (var item in box.Items)
                    if (TextRenderer.MeasureText(item.ToString(), font).Width > box.Width - SystemInformation.VerticalScrollBarWidth)
                        throw new InvalidOperationException("choice cut off: " + item);
            log($"headers and choices fit at text scale {scale:0.0}");
        }
        _grid.ColumnHeadersDefaultCellStyle.Font = Font;
        _language.Font = _mode.Font = Font;
        Add(1, "first");
        RequireNewestVisible("first row (crashed in 0.1.0)");
        Add(30, "short");
        RequireNewestVisible("many rows");
        Add(10, string.Concat(Enumerable.Repeat("a very long subtitle that wraps ", 8)));
        RequireNewestVisible("long wrapped rows");
        Size = MinimumSize;
        Add(3, "tiny window");
        Size = new Size(980, 620);
        Add(2, string.Concat(Enumerable.Repeat("one row taller than the window ", 80)));
        WindowState = FormWindowState.Minimized;
        Add(3, "minimised");
        WindowState = FormWindowState.Normal;
        Application.DoEvents();
        _grid.FirstDisplayedScrollingRowIndex = 0;
        Add(1, "while reading old lines");
        if (_grid.FirstDisplayedScrollingRowIndex != 0) throw new InvalidOperationException("view jumped while reading");
        log("view stays while reading older lines");
        _grid.FirstDisplayedScrollingRowIndex = _grid.Rows.Count - 1;
        Add(MaxRows + 5, "trim");
        if (_grid.Rows.Count > MaxRows) throw new InvalidOperationException("old rows not removed");
        log("row limit works");

        _stop.PerformClick();
        for (int i = 0; i < 100 && _cts != null; i++) await Task.Delay(50);
        if (_cts != null || _grid.Rows.Count != 0 || _grid.Visible || !_start.Enabled)
            throw new InvalidOperationException("Stop did not reset the window");
        log("Stop button clears subtitles and resets the window");
    }

    /// <summary>Fixed replies for the window test; nothing is sent anywhere.</summary>
    private sealed class SampleLetterChat : ILetterChat
    {
        public Task<ChatReply> AskAsync(string system, string user, CancellationToken ct) => Task.FromResult(new ChatReply(
            user.StartsWith("Translate the following letter") ? "（版面測試範例）請提供 XR-200B 100 台的報價。"
            : user.StartsWith("Analyse") ? "===B===\n・（版面測試範例）客戶詢價\n===E===\n・價格和交期需要確認"
            : user.StartsWith("Write a business") ? "===C===\nDear Customer,\n\nWe have received your request for 100 units of XR-200B.\n\nBest regards,\n[Your name]\n===E===\n・價格和交期尚未回覆"
            : "（版面測試範例）我們已收到您對 100 台 XR-200B 的詢價。", false));
    }

    private static async Task Screenshot(Form form, string file, Action<string> log)
    {
        form.TopMost = true;
        form.Activate();
        await Task.Delay(800);
        try
        {
            var bounds = form.Bounds;
            using var image = new Bitmap(bounds.Width, bounds.Height);
            using (var graphics = Graphics.FromImage(image))
                graphics.CopyFromScreen(bounds.Location, Point.Empty, bounds.Size);
            image.Save(file, System.Drawing.Imaging.ImageFormat.Png);
            log($"screenshot saved: {Path.GetFileName(file)} {bounds.Width}x{bounds.Height}");
        }
        // A missing screenshot is reported, but does not decide whether the window works.
        catch (Exception e) { log("screenshot not available: " + e.Message); }
        form.TopMost = false;
    }

    private void OpenCloudSettings()
    {
        using var dialog = new CloudSettingsForm();
        dialog.ShowDialog(this);
        if (dialog.SavedKey != null) _cloudKey = dialog.SavedKey;
        if (dialog.KeyDeleted) _cloudKey = null;
        // Settings can also be opened from the letter window while subtitles are running.
        if (dialog.CompareRequested && _cts == null && UnlockCloudKey()) _session = CompareAsync();
    }

    private bool UnlockCloudKey()
    {
        if (_cloudKey != null) return true;
        if (!File.Exists(CloudStore.KeyFile))
        {
            OpenCloudSettings();
            return _cloudKey != null;
        }
        using var dialog = new PasswordForm();
        if (dialog.ShowDialog(this) == DialogResult.OK) _cloudKey = dialog.Key;
        return _cloudKey != null;
    }

    private CloudflareClient NewCloudClient() => new(_cloudKey!.AccountId, _cloudKey.Token, _usage);

    private void OpenLetters()
    {
        if (_letterForm is { IsDisposed: false })
        {
            _letterForm.WindowState = FormWindowState.Normal;
            _letterForm.Activate();
            return;
        }
        _letterForm = new LetterForm(_usage, NewLetterChat);
        _letterForm.Show(this);
    }

    private void OpenTranslator()
    {
        if (_translatorForm is { IsDisposed: false })
        {
            _translatorForm.WindowState = FormWindowState.Normal;
            _translatorForm.Activate();
            return;
        }
        _translatorForm = new TranslatorForm(_usage, NewLetterChat);
        _translatorForm.Show(this);
    }

    private ILetterChat? NewLetterChat(CloudModel model, bool comparison)
    {
        if (!UnlockCloudKey()) return null;
        // Long replies need more time. A timed out request may still be counted, so it is not resent.
        var client = new CloudflareClient(_cloudKey!.AccountId, _cloudKey.Token, _usage,
            timeoutSeconds: 180, retryAfterTimeout: false);
        client.Usage.Reserve(0); // Fails at once if today's allowance is already used up.
        return new CloudLetterChat(client, model, comparison);
    }

    private void OpenUsage()
    {
        if (_usageForm is { IsDisposed: false })
        {
            _usageForm.WindowState = FormWindowState.Normal;
            _usageForm.Activate();
            return;
        }
        // Not modal, so it can stay open while subtitles keep coming.
        _usageForm = new UsageForm(_usage) { StartPosition = FormStartPosition.CenterScreen };
        _usageForm.Show(this);
    }

    private void SetRunning(bool running)
    {
        _start.Enabled = _mode.Enabled = _cloudSettings.Enabled = !running;
        _stop.Enabled = running;
    }

    private async Task CompareAsync()
    {
        SetRunning(true);
        var cts = _cts = new CancellationTokenSource();
        try
        {
            var file = await ModelCompare.RunAsync(NewCloudClient(), s => _status.Text = s, cts.Token);
            _ = StopAsync("比較完成，報告在 logs\\model-compare.md");
            MessageBox.Show(this, "比較完成。請把這個檔案傳回給我：\n" + file, "比較翻譯模型");
        }
        catch (OperationCanceledException) { }
        catch (Exception e)
        {
            _ = StopAsync("比較失敗");
            MessageBox.Show(this, e.Message, "比較翻譯模型");
        }
    }

    private async Task StartAsync()
    {
        SetRunning(true);
        _rows.Clear();
        _grid.Rows.Clear();
        var cts = _cts = new CancellationTokenSource();
        try
        {
            if (_mode.SelectedIndex == CloudMode)
            {
                _modeName = "cloud";
                var cloud = NewCloudClient();
                cloud.Usage.Reserve(0); // Fails at once if today's allowance is already used up.
                _pipeline = new Pipeline(new CloudSpeechRecognizer(cloud),
                    new CloudTranslator(cloud, CloudStore.Model), () => _languageCode,
                    ChineseText.ToTraditional, oneModelAtATime: false);
            }
            else
            {
                bool accurate = _mode.SelectedIndex == LocalAccurateMode;
                _modeName = accurate ? "local-accurate" : "local-fast";
                var model = accurate ? AppPaths.AccurateModel : AppPaths.FastModel;
                var engines = await EngineSet.StartAsync(model, s => _status.Text = s, cts.Token);
                _engines = engines; // Stored first, so Stop can always close them.
                cts.Token.ThrowIfCancellationRequested();
                _pipeline = new Pipeline(new WhisperClient(engines.Whisper.Http),
                    new LlamaTranslator(engines.Llama.Http), () => _languageCode, ChineseText.ToTraditional);
            }
            // A cloud failure never switches to another service: the session just stops.
            _pipeline.Fatal += reason => Post(() => StopWithReason(reason, cts));
            _pipeline.Updated += u => Post(() => Show(u, cts));
            _pipeline.Problem += p => Post(() => _note = p);

            _capture = new AudioCapture(_modeName == "cloud" ? SegmenterOptions.Cloud : new SegmenterOptions());
            _capture.SegmentReady += _pipeline.Enqueue;
            _capture.Status += s => Post(() => _note = s);
            _capture.Start();

            ExpandForSubtitles();
            _grid.Visible = true;
            _note = _modeName != "cloud" && _languageCode == "auto" ? "提示：知道影片語言時，在「影片語言」指定它，辨識會快很多。" : "";
            _lastDelay = 0;
            _timer.Start();
            RefreshStatus();
        }
        catch (OperationCanceledException) { }
        catch (Exception e)
        {
            if (!cts.IsCancellationRequested)
            {
                _status.Text = "無法開始";
                MessageBox.Show(this, e.Message, "無法開始", MessageBoxButtons.OK, MessageBoxIcon.Error);
                _ = StopAsync("無法開始，請看錯誤訊息");
            }
        }
    }

    /// <summary>Makes room for subtitles without pushing the status bar off the screen.</summary>
    private void ExpandForSubtitles()
    {
        if (WindowState != FormWindowState.Normal) return;
        var area = Screen.FromControl(this).WorkingArea;
        int height = Math.Min(Math.Max(Height, LogicalToDeviceUnits(620)), area.Height);
        Size = new Size(Width, height);
        if (Bottom > area.Bottom) Top = Math.Max(area.Top, area.Bottom - Height);
    }

    private async void StopWithReason(string reason, CancellationTokenSource session)
    {
        if (session != _cts || _stopping) return;
        // Subtitles already shown stay visible so they are not lost without warning.
        await StopAsync("已停止：" + reason, keepSubtitles: true);
        MessageBox.Show(this, reason, "翻譯已停止");
    }

    private void Post(Action action)
    {
        if (IsHandleCreated && !IsDisposed) BeginInvoke(action);
    }

    private void Show(SubtitleUpdate u, CancellationTokenSource session)
    {
        if (session != _cts || session.IsCancellationRequested) return;
        // Hidden or minimised windows report no row as displayed, so treat that as "at the bottom".
        bool atBottom = _grid.Rows.Count == 0 || _grid.DisplayedRowCount(true) == 0
            || _grid.Rows[^1].Displayed;
        if (!_rows.TryGetValue(u.Id, out var row))
        {
            if (_grid.Rows.Count > 0) Highlight(_grid.Rows[^1], false);
            row = _grid.Rows[_grid.Rows.Add(u.Original, "翻譯中…")];
            Highlight(row, true);
            if (u.Original.Any(c => c is >= '\u0E00' and <= '\u0E7F')) row.Cells[0].Style.Font = _thaiFont;
            _rows[u.Id] = row;
        }
        if (u.Translation != null)
        {
            row.Cells[1].Value = u.Translation;
            _lastDelay = u.DelaySeconds;
            PerformanceLog.Write(u, _languageCode, _modeName);
        }
        while (_grid.Rows.Count > MaxRows)
        {
            var oldest = _grid.Rows[0];
            foreach (var key in _rows.Where(p => p.Value == oldest).Select(p => p.Key).ToList()) _rows.Remove(key);
            _grid.Rows.RemoveAt(0);
        }
        _grid.ClearSelection();
        // Do not jump while the user is reading older lines.
        if (atBottom) ScrollToBottom();
    }

    private void Highlight(DataGridViewRow row, bool newest)
    {
        row.DefaultCellStyle.BackColor = row.DefaultCellStyle.SelectionBackColor = newest ? Theme.Newest : Theme.Back;
        _grid.Invalidate();
    }

    /// <summary>
    /// Scrolls so that the newest row is fully visible. The index always stays inside the
    /// list: version 0.1.0 could go one past the end and crash on the first subtitle.
    /// </summary>
    private void ScrollToBottom()
    {
        if (_grid.Rows.Count == 0) return;
        int space = _grid.ClientSize.Height - _grid.ColumnHeadersHeight;
        if (space <= 0) return; // Window minimised or too small to show any row.
        int first = _grid.Rows.Count - 1;
        int used = _grid.Rows[first].GetPreferredHeight(first, DataGridViewAutoSizeRowMode.AllCells, true);
        while (first > 0)
        {
            int height = _grid.Rows[first - 1].GetPreferredHeight(first - 1, DataGridViewAutoSizeRowMode.AllCells, true);
            if (used + height > space) break;
            used += height;
            first--;
        }
        _grid.FirstDisplayedScrollingRowIndex = first;
    }

    private void RefreshStatus()
    {
        if (_pipeline == null || _capture == null || _stopping) return;
        if (_engines != null && (_engines.Whisper.HasExited || _engines.Llama.HasExited))
        {
            _ = StopAsync("辨識或翻譯引擎意外結束，請再按一次開始");
            return;
        }
        bool hearing = _capture.Level > 0.003f;
        _sound.Text = hearing ? "● 收到聲音" : "○ 目前沒有聲音";
        _sound.ForeColor = hearing ? Theme.Green : Theme.Muted;
        _sound.Visible = true;
        var backlog = _pipeline.BacklogSeconds;
        var behind = backlog > 30 ? "　⚠ 跟不上影片，建議先暫停影片" : "";
        var language = _languageCode == "auto" ? "語言：自動" : "語言：" + _language.Text;
        var resource = _engines != null
            ? string.Format(CultureInfo.InvariantCulture, "記憶體 {0:0.0} GB", _engines.MemoryBytes / 1073741824.0)
            : string.Format(CultureInfo.InvariantCulture, "雲端用量（估計） {0:0}/{1:0}",
                _usage.UsedToday, UsageGuard.DailyCap);
        _status.Text = string.Format(CultureInfo.InvariantCulture,
            "{0}　待辨識 {1:0} 秒　最近一句延遲 {2:0} 秒　{3}{4}\n{5}",
            language, backlog, _lastDelay, resource, behind, _note);
    }

    private async Task StopAsync(string message = "已停止", bool keepSubtitles = false)
    {
        if (_stopping || _cts == null) return;
        _stopping = true;
        _stop.Enabled = false;
        _status.Text = "正在停止…";
        _timer.Stop();
        _cts.Cancel();
        _capture?.Dispose();
        _capture = null;
        try { await _session; } catch (OperationCanceledException) { }
        if (_pipeline != null) await _pipeline.DisposeAsync();
        _pipeline = null;
        _engines?.Dispose();
        _engines = null;
        _sound.Visible = false;
        if (!keepSubtitles || _grid.Rows.Count == 0)
        {
            _rows.Clear();
            _grid.Rows.Clear();
            _grid.Visible = false;
            if (WindowState == FormWindowState.Normal) Size = new Size(Width, MinimumSize.Height);
        }
        _cts.Dispose();
        _cts = null;
        SetRunning(false);
        _status.Text = message;
        _stopping = false;
    }

    private async void OnClosing(object? sender, FormClosingEventArgs e)
    {
        if (_closeAllowed || _cts == null) return;
        // If Windows is shutting down, the Job Object ends the engines for us.
        if (e.CloseReason == CloseReason.WindowsShutDown) return;
        e.Cancel = true;
        Hide();
        while (_stopping) await Task.Delay(100);
        await StopAsync();
        _closeAllowed = true;
        Close();
    }
}
