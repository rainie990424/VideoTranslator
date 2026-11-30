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
    private readonly Label _status = new() { Dock = DockStyle.Bottom, Height = 48, Padding = new Padding(8, 4, 8, 4), Text = "尚未開始" };
    private readonly DataGridView _grid = new();
    private readonly Dictionary<int, DataGridViewRow> _rows = new();
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 500 };
    private const int MaxRows = 500;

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
        Size = new Size(980, 190);
        StartPosition = FormStartPosition.CenterScreen;

        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(6) };
        _language.Items.AddRange(Languages.Select(l => (object)l.Name).ToArray());
        _language.SelectedIndex = 0;
        _language.SelectedIndexChanged += (_, _) => _languageCode = Languages[_language.SelectedIndex].Code;
        _mode.Items.AddRange(new object[] { "較快（建議舊電腦）", "高準確（非常慢）" });
        _mode.SelectedIndex = 0;
        _onTop.CheckedChanged += (_, _) => TopMost = _onTop.Checked;
        bar.Controls.AddRange(new Control[]
        {
            _start, _stop,
            new Label { Text = "影片語言", AutoSize = true, Margin = new Padding(14, 10, 2, 0) }, _language,
            new Label { Text = "辨識模式", AutoSize = true, Margin = new Padding(14, 10, 2, 0) }, _mode,
            _onTop,
        });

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
        _grid.BackgroundColor = SystemColors.Window;
        _grid.Columns.Add("original", "原始語言");
        _grid.Columns.Add("translation", "繁體中文");
        foreach (DataGridViewColumn c in _grid.Columns) c.SortMode = DataGridViewColumnSortMode.NotSortable;
        _grid.Visible = false;

        Controls.Add(_grid);
        Controls.Add(_status);
        Controls.Add(bar);

        _start.Click += (_, _) => _session = StartAsync();
        _stop.Click += async (_, _) => await StopAsync();
        _timer.Tick += (_, _) => RefreshStatus();
        FormClosing += OnClosing;
    }

    private async Task StartAsync()
    {
        _start.Enabled = false;
        _mode.Enabled = false;
        _stop.Enabled = true;
        var cts = _cts = new CancellationTokenSource();
        try
        {
            var model = _mode.SelectedIndex == 1 ? AppPaths.AccurateModel : AppPaths.FastModel;
            var engines = await EngineSet.StartAsync(model, s => _status.Text = s, cts.Token);
            _engines = engines; // Stored first, so Stop can always close them.
            cts.Token.ThrowIfCancellationRequested();

            _pipeline = new Pipeline(new WhisperClient(engines.Whisper.Http),
                new LlamaTranslator(engines.Llama.Http), () => _languageCode, ChineseText.ToTraditional);
            _pipeline.Updated += u => Post(() => Show(u, cts));
            _pipeline.Problem += p => Post(() => _note = p);

            _capture = new AudioCapture();
            _capture.SegmentReady += _pipeline.Enqueue;
            _capture.Status += s => Post(() => _note = s);
            _capture.Start();

            Size = new Size(Width, Math.Max(Height, 620));
            _grid.Visible = true;
            _note = _languageCode == "auto" ? "提示：知道影片語言時，在「影片語言」指定它，辨識會快很多。" : "";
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

    private void Post(Action action)
    {
        if (IsHandleCreated && !IsDisposed) BeginInvoke(action);
    }

    private void Show(SubtitleUpdate u, CancellationTokenSource session)
    {
        if (session != _cts || session.IsCancellationRequested) return;
        bool atBottom = _grid.Rows.Count == 0
            || _grid.Rows[^1].Displayed;
        if (!_rows.TryGetValue(u.Id, out var row))
        {
            row = _grid.Rows[_grid.Rows.Add(u.Original, "翻譯中…")];
            _rows[u.Id] = row;
        }
        if (u.Translation != null)
        {
            row.Cells[1].Value = u.Translation;
            _lastDelay = u.DelaySeconds;
            PerformanceLog.Write(u);
        }
        while (_grid.Rows.Count > MaxRows)
        {
            var oldest = _grid.Rows[0];
            foreach (var key in _rows.Where(p => p.Value == oldest).Select(p => p.Key).ToList()) _rows.Remove(key);
            _grid.Rows.RemoveAt(0);
        }
        _grid.ClearSelection();
        // Do not jump while the user is reading older lines.
        if (atBottom && _grid.Rows.Count > 0 && _grid.DisplayedRowCount(false) > 0)
            _grid.FirstDisplayedScrollingRowIndex =
                Math.Max(0, _grid.Rows.Count - Math.Max(1, _grid.DisplayedRowCount(false)) + 1);
    }

    private void RefreshStatus()
    {
        if (_engines == null || _pipeline == null || _capture == null || _stopping) return;
        if (_engines.Whisper.HasExited || _engines.Llama.HasExited)
        {
            _ = StopAsync("辨識或翻譯引擎意外結束，請再按一次開始");
            return;
        }
        var sound = _capture.Level > 0.003f ? "🔊 收到聲音" : "🔈 目前沒有聲音";
        var backlog = _pipeline.BacklogSeconds;
        var behind = backlog > 30 ? "　⚠ 跟不上影片，建議先暫停影片" : "";
        _status.Text = string.Format(CultureInfo.InvariantCulture,
            "翻譯中　{0}　待辨識 {1:0} 秒　最近一句延遲 {2:0} 秒　記憶體 {3:0.0} GB{4}\n{5}",
            sound, backlog, _lastDelay, _engines.MemoryBytes / 1073741824.0, behind, _note);
    }

    private async Task StopAsync(string message = "已停止")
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
        _rows.Clear();
        _grid.Rows.Clear();
        _grid.Visible = false;
        if (WindowState == FormWindowState.Normal) Size = new Size(Width, MinimumSize.Height);
        _cts.Dispose();
        _cts = null;
        _start.Enabled = true;
        _mode.Enabled = true;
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
