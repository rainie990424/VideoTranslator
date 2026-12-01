namespace VideoTranslator.App;

/// <summary>The dark colours used by every window.</summary>
internal static class Theme
{
    public static readonly Color Back = Color.FromArgb(20, 23, 28);
    public static readonly Color Panel = Color.FromArgb(29, 33, 40);
    public static readonly Color Control = Color.FromArgb(43, 49, 59);
    public static readonly Color Line = Color.FromArgb(43, 49, 59);
    public static readonly Color Newest = Color.FromArgb(32, 42, 58);
    public static readonly Color Accent = Color.FromArgb(47, 111, 237);
    public static readonly Color Text = Color.FromArgb(232, 234, 237);
    public static readonly Color Original = Color.FromArgb(168, 176, 188);
    public static readonly Color Muted = Color.FromArgb(154, 163, 175);
    public static readonly Color Green = Color.FromArgb(95, 211, 141);
    public static readonly Color Red = Color.FromArgb(255, 138, 128);
    public static readonly Color Yellow = Color.FromArgb(255, 213, 79);

    public static void Apply(Form form)
    {
        form.BackColor = Panel;
        form.ForeColor = Text;
    }

    /// <summary>Flat button; a disabled one fades instead of keeping its bright colour.</summary>
    public static void Style(Button button, Color? back = null, Color? text = null)
    {
        button.FlatStyle = FlatStyle.Flat;
        button.FlatAppearance.BorderSize = 0;
        button.UseVisualStyleBackColor = false;
        void Paint()
        {
            button.BackColor = button.Enabled ? back ?? Control : Control;
            button.ForeColor = button.Enabled ? text ?? Text : Muted;
        }
        button.EnabledChanged += (_, _) => Paint();
        Paint();
    }

    public static void Style(ComboBox box)
    {
        box.FlatStyle = FlatStyle.Flat;
        box.BackColor = Control;
        box.ForeColor = Text;
    }

    public static void Style(DataGridView grid)
    {
        grid.BorderStyle = BorderStyle.None;
        grid.BackgroundColor = Back;
        grid.GridColor = Line;
        grid.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
        grid.EnableHeadersVisualStyles = false;
        grid.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None;
        var header = grid.ColumnHeadersDefaultCellStyle;
        header.BackColor = header.SelectionBackColor = Back;
        header.ForeColor = header.SelectionForeColor = Muted;
        var cell = grid.DefaultCellStyle;
        cell.BackColor = cell.SelectionBackColor = Back;
        cell.ForeColor = cell.SelectionForeColor = Text;
    }
}
