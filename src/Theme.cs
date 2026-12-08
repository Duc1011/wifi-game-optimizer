using System;
using System.Drawing;
using System.Windows.Forms;

namespace WiFiGameOptimizer;

static class Theme
{
    public static readonly Color Base = Color.FromArgb(13, 19, 33);
    public static readonly Color Side = Color.FromArgb(16, 25, 42);
    public static readonly Color Panel = Color.FromArgb(22, 32, 51);
    public static readonly Color Border = Color.FromArgb(39, 54, 78);
    public static readonly Color Ink = Color.FromArgb(237, 243, 255);
    public static readonly Color Muted = Color.FromArgb(149, 170, 203);
    public static readonly Color Accent = Color.FromArgb(112, 211, 255);
    public static readonly Color Green = Color.FromArgb(90, 226, 173);
    public static readonly Color Amber = Color.FromArgb(255, 194, 115);
    public static readonly Color Rose = Color.FromArgb(254, 133, 156);

    public static Font Font(float size, bool bold = false) => new("Segoe UI", size, bold ? FontStyle.Bold : FontStyle.Regular);

    public static Label Label(string text, float size = 10, bool bold = false, Color? color = null) =>
        new() { Text = text, Font = Font(size, bold), ForeColor = color ?? Ink, AutoSize = true, UseMnemonic = false, Margin = new(0, 0, 0, 4) };

    public static Button Button(string text, bool primary = false)
    {
        var back = primary ? Accent : Panel;
        var fore = primary ? Base : Ink;
        var border = primary ? Accent : Border;
        return new StyledButton(back, fore, border)
        {
            Text = text, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Height = 34, MinimumSize = new(0, 34),
            FlatStyle = FlatStyle.Flat, Padding = new(12, 0, 12, 0), Cursor = Cursors.Hand, Font = Font(9.5f, true),
            Margin = new(0, 0, 8, 4), UseVisualStyleBackColor = false, UseMnemonic = false
        };
    }

    public static void StyleButton(Button button, Color back, Color fore)
    {
        if (button is StyledButton sb)
            sb.SetActiveColors(back, fore, back);
        else
        {
            button.BackColor = back;
            button.ForeColor = fore;
            button.FlatAppearance.BorderColor = back;
            button.FlatAppearance.MouseOverBackColor = ControlPaint.Light(back, 0.12f);
        }
    }

    public static TextBox Text(string value, int width) => new()
    {
        Text = value, Width = width, BackColor = Side, ForeColor = Ink,
        BorderStyle = BorderStyle.FixedSingle, Font = Font(9.5f), Margin = new(0, 2, 8, 2)
    };

    public static DataGridView Grid(params (string Label, int Weight)[] columns)
    {
        var grid = new DataGridView
        {
            Dock = DockStyle.Fill, BackgroundColor = Panel, BorderStyle = BorderStyle.None,
            ReadOnly = true, AllowUserToAddRows = false, AllowUserToDeleteRows = false, AllowUserToResizeRows = false,
            RowHeadersVisible = false, SelectionMode = DataGridViewSelectionMode.FullRowSelect,
            MultiSelect = false, EnableHeadersVisualStyles = false, GridColor = Border,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, ColumnHeadersHeight = 30, RowTemplate = { Height = 28 },
            Margin = new(0, 0, 0, 8)
        };
        grid.ColumnHeadersDefaultCellStyle = new() { BackColor = Side, ForeColor = Muted, Font = Font(9, true) };
        grid.DefaultCellStyle = new() { BackColor = Panel, ForeColor = Ink, SelectionBackColor = Border, SelectionForeColor = Ink, Font = Font(9) };
        foreach (var (label, weight) in columns)
            grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = label, FillWeight = weight, SortMode = DataGridViewColumnSortMode.NotSortable });
        return grid;
    }
}

sealed class StyledButton : Button
{
    public Color ActiveBack { get; private set; }
    public Color ActiveFore { get; private set; }
    public Color ActiveBorder { get; private set; }

    public StyledButton(Color back, Color fore, Color border)
    {
        ActiveBack = back;
        ActiveFore = fore;
        ActiveBorder = border;
        SyncColors();
    }

    public void SetActiveColors(Color back, Color fore, Color border)
    {
        ActiveBack = back;
        ActiveFore = fore;
        ActiveBorder = border;
        SyncColors();
    }

    protected override void OnEnabledChanged(EventArgs e)
    {
        base.OnEnabledChanged(e);
        SyncColors();
    }

    void SyncColors()
    {
        if (Enabled)
        {
            BackColor = ActiveBack;
            ForeColor = ActiveFore;
            FlatAppearance.BorderColor = ActiveBorder;
            FlatAppearance.MouseOverBackColor = ControlPaint.Light(ActiveBack, 0.12f);
        }
        else
        {
            var disabledBack = Color.FromArgb(26, 36, 56);
            BackColor = disabledBack;
            ForeColor = Theme.Muted;
            FlatAppearance.BorderColor = Theme.Border;
            FlatAppearance.MouseOverBackColor = disabledBack;
        }
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs pevent)
    {
        base.OnPaint(pevent);
        if (!Enabled && !string.IsNullOrEmpty(Text))
        {
            using var bg = new SolidBrush(Color.FromArgb(26, 36, 56));
            pevent.Graphics.FillRectangle(bg, ClientRectangle);
            using var pen = new Pen(Theme.Border);
            pevent.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
            TextRenderer.DrawText(pevent.Graphics, Text, Font, ClientRectangle, Theme.Muted,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        }
    }
}
