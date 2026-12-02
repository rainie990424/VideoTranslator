using VideoTranslator.Core;

namespace VideoTranslator.App;

internal static class CloudStore
{
    private static string Dir => Path.Combine(AppPaths.Root, "settings");
    public static string KeyFile => Path.Combine(Dir, "cloud.key");
    public static string UsageFile => Path.Combine(Dir, "usage.json");
    private static string ModelFile => Path.Combine(Dir, "translation-model.txt");

    public static CloudModel Model
    {
        get => CloudModels.Find(File.Exists(ModelFile) ? File.ReadAllText(ModelFile).Trim() : null);
        set { Directory.CreateDirectory(Dir); File.WriteAllText(ModelFile, value.Id); }
    }

    private static string LetterModelFile => Path.Combine(Dir, "letter-model.txt");

    private static string SignatureFile => Path.Combine(Dir, "signature.txt");

    /// <summary>Our own signature block for replies; plain text, never contains secrets.</summary>
    public static string Signature
    {
        get => File.Exists(SignatureFile) ? File.ReadAllText(SignatureFile).Trim() : "";
        set { Directory.CreateDirectory(Dir); File.WriteAllText(SignatureFile, value.Trim()); }
    }

    public static CloudModel LetterModel
    {
        get => LetterModels.Find(File.Exists(LetterModelFile) ? File.ReadAllText(LetterModelFile).Trim() : null);
        set { Directory.CreateDirectory(Dir); File.WriteAllText(LetterModelFile, value.Id); }
    }

    public static void SaveKey(byte[] data)
    {
        Directory.CreateDirectory(Dir);
        File.WriteAllBytes(KeyFile, data);
    }
}

internal static class Layouts
{
    public static TableLayoutPanel Table(Form form)
    {
        form.Font = new Font("Microsoft JhengHei UI", 10.5f);
        form.AutoScaleMode = AutoScaleMode.Dpi;
        form.FormBorderStyle = FormBorderStyle.FixedDialog;
        form.StartPosition = FormStartPosition.CenterParent;
        form.MaximizeBox = form.MinimizeBox = false;
        Theme.Apply(form);
        form.AutoSize = true;
        form.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        var table = new TableLayoutPanel { AutoSize = true, ColumnCount = 1, Padding = new Padding(14) };
        form.Controls.Add(table);
        return table;
    }

    public static Label Text(string text) =>
        new() { Text = text, AutoSize = true, MaximumSize = new Size(620, 0), Margin = new Padding(3, 8, 3, 2) };

    public static Button Button(string text)
    {
        var button = new Button { Text = text, AutoSize = true, Padding = new Padding(10, 3, 10, 3) };
        Theme.Style(button);
        return button;
    }
}

/// <summary>Enter the Cloudflare account id and token; pick and compare translation models.</summary>
internal sealed class CloudSettingsForm : Form
{
    private readonly TextBox _account = new() { Width = 520 };
    private readonly TextBox _token = new() { Width = 520, UseSystemPasswordChar = true };
    private readonly TextBox _password = new() { Width = 260, UseSystemPasswordChar = true };
    private readonly TextBox _again = new() { Width = 260, UseSystemPasswordChar = true };
    private readonly CheckBox _confirm = new()
    {
        AutoSize = true, MaximumSize = new Size(620, 0),
        Text = "我確認：這個帳號是 Workers Free（免費）方案，沒有升級付費。",
    };
    private readonly ComboBox _model = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 360 };

    /// <summary>Set when a new key was saved, so it can be used without asking again.</summary>
    public CloudKey? SavedKey { get; private set; }
    public bool KeyDeleted { get; private set; }
    public bool CompareRequested { get; private set; }

    public CloudSettingsForm()
    {
        Text = "雲端設定（Cloudflare 免費方案）";
        var table = Layouts.Table(this);
        _model.Items.AddRange(CloudModels.Translation.Select(m => (object)m.Name).ToArray());
        Theme.Style(_model);
        _model.SelectedIndex = Array.IndexOf(CloudModels.Translation, CloudStore.Model);
        var save = Layouts.Button("儲存");
        var compare = Layouts.Button("比較翻譯模型");
        var delete = Layouts.Button("刪除金鑰");
        var close = Layouts.Button("關閉");
        var buttons = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0, 12, 0, 0) };
        buttons.Controls.AddRange(new Control[] { save, compare, delete, close });
        table.Controls.AddRange(new Control[]
        {
            Layouts.Text("使用雲端時，電腦播放的聲音和辨識出的文字會傳到 Cloudflare。\n請不要用在私人通話、會議或機密內容。\n如果任何畫面要求信用卡或升級付費，請停止，不要填寫。"),
            Layouts.Text(File.Exists(CloudStore.KeyFile)
                ? "已經儲存過金鑰。只想換翻譯模型時，下面金鑰欄位留空即可。" : "第一次使用請填寫下面欄位。"),
            Layouts.Text("帳號 ID（Account ID）"), _account,
            Layouts.Text("API 權杖（API Token，只開 Workers AI 權限）"), _token,
            Layouts.Text($"自訂密碼（至少 {KeyVault.MinPasswordLength} 個字元，用來加密金鑰，忘記就要重新設定）"), _password,
            Layouts.Text("再輸入一次密碼"), _again,
            _confirm,
            Layouts.Text("翻譯模型"), _model,
            buttons,
        });
        delete.Enabled = compare.Enabled = File.Exists(CloudStore.KeyFile);
        CancelButton = close;
        close.Click += (_, _) => Close();
        save.Click += (_, _) => Save();
        compare.Click += (_, _) =>
        {
            CloudStore.Model = CloudModels.Translation[_model.SelectedIndex];
            CompareRequested = true;
            Close();
        };
        delete.Click += (_, _) =>
        {
            if (MessageBox.Show(this, "刪除 USB 上儲存的金鑰？\n（權杖若遺失或外流，還要到 Cloudflare 網站撤銷。）",
                    Text, MessageBoxButtons.OKCancel) != DialogResult.OK) return;
            File.Delete(CloudStore.KeyFile);
            KeyDeleted = true;
            Close();
        };
    }

    private void Save()
    {
        try
        {
            var account = _account.Text.Trim();
            var token = _token.Text.Trim();
            bool newKey = account.Length + token.Length > 0 || !File.Exists(CloudStore.KeyFile);
            if (newKey)
            {
                string? problem =
                    !CloudflareClient.IsValidAccountId(account) ? "帳號 ID 應該是 32 個英數字元。"
                    : !CloudflareClient.IsValidToken(token) ? "API 權杖格式不對，請重新複製。"
                    : _password.Text.Length < KeyVault.MinPasswordLength ? $"密碼至少 {KeyVault.MinPasswordLength} 個字元。"
                    : _password.Text != _again.Text ? "兩次輸入的密碼不一樣。"
                    : !_confirm.Checked ? "請先確認帳號是免費方案，再勾選確認欄。" : null;
                if (problem != null) { MessageBox.Show(this, problem, Text); return; }
                var key = new CloudKey(account, token);
                CloudStore.SaveKey(KeyVault.Seal(key, _password.Text));
                SavedKey = key;
            }
            CloudStore.Model = CloudModels.Translation[_model.SelectedIndex];
            Close();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, "無法儲存到 USB：" + e.Message, Text);
        }
    }
}

internal sealed class PasswordForm : Form
{
    private readonly TextBox _password = new() { Width = 300, UseSystemPasswordChar = true };
    public CloudKey? Key { get; private set; }

    public PasswordForm()
    {
        Text = "輸入雲端金鑰密碼";
        var table = Layouts.Table(this);
        var ok = Layouts.Button("確定");
        var cancel = Layouts.Button("取消");
        var buttons = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0, 12, 0, 0) };
        buttons.Controls.AddRange(new Control[] { ok, cancel });
        table.Controls.AddRange(new Control[] { Layouts.Text("請輸入你設定的密碼"), _password, buttons });
        AcceptButton = ok;
        CancelButton = cancel;
        cancel.Click += (_, _) => Close();
        ok.Click += (_, _) =>
        {
            Key = KeyVault.Open(File.ReadAllBytes(CloudStore.KeyFile), _password.Text);
            if (Key != null) { DialogResult = DialogResult.OK; Close(); }
            else MessageBox.Show(this, "密碼不正確，或金鑰檔損壞。", Text);
        };
    }
}
