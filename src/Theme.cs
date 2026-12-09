using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace WiFiGameOptimizer;

static class Theme
{
    const int DwmwaUseImmersiveDarkMode = 20;
    const int DwmwaUseImmersiveDarkModeLegacy = 19;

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

    public static void ApplyDarkTitleBar(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        try
        {
            int enabled = 1;
            if (DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref enabled, sizeof(int)) != 0)
                DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkModeLegacy, ref enabled, sizeof(int));
        }
        catch { }
    }

    public static void ApplyDarkMenu(ContextMenuStrip menu)
    {
        if (menu == null) return;
        menu.BackColor = Side;
        menu.ForeColor = Ink;
        menu.Font = Font(9.25f);
        menu.ShowImageMargin = true;
        menu.Renderer = new DarkMenuRenderer();
    }

    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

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

sealed class DarkMenuColorTable : ProfessionalColorTable
{
    public override Color ToolStripDropDownBackground => Theme.Side;
    public override Color ImageMarginGradientBegin => Theme.Side;
    public override Color ImageMarginGradientMiddle => Theme.Side;
    public override Color ImageMarginGradientEnd => Theme.Side;
    public override Color MenuBorder => Theme.Border;
    public override Color MenuItemBorder => Theme.Border;
    public override Color MenuItemSelected => Theme.Panel;
    public override Color MenuItemSelectedGradientBegin => Theme.Panel;
    public override Color MenuItemSelectedGradientEnd => Theme.Panel;
    public override Color MenuItemPressedGradientBegin => Theme.Border;
    public override Color MenuItemPressedGradientEnd => Theme.Border;
    public override Color SeparatorDark => Theme.Border;
    public override Color SeparatorLight => Theme.Border;
    public override Color CheckBackground => Theme.Panel;
    public override Color CheckSelectedBackground => Theme.Border;
    public override Color CheckPressedBackground => Theme.Border;
}

sealed class DarkMenuRenderer : ToolStripProfessionalRenderer
{
    public DarkMenuRenderer() : base(new DarkMenuColorTable())
    {
        RoundedEdges = false;
    }

    protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
    {
        using var bg = new SolidBrush(Theme.Side);
        e.Graphics.FillRectangle(bg, e.AffectedBounds);
    }

    protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
    {
        using var pen = new Pen(Theme.Border);
        var r = new Rectangle(0, 0, e.AffectedBounds.Width - 1, e.AffectedBounds.Height - 1);
        e.Graphics.DrawRectangle(pen, r);
    }

    protected override void OnRenderImageMargin(ToolStripRenderEventArgs e)
    {
        using var bg = new SolidBrush(Theme.Side);
        e.Graphics.FillRectangle(bg, e.AffectedBounds);
    }

    protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
    {
        var rect = new Rectangle(2, 1, e.Item.Width - 4, e.Item.Height - 2);
        Color fill = e.Item.Enabled && e.Item.Selected
            ? Color.FromArgb(35, 50, 76)
            : Theme.Side;
        using var b = new SolidBrush(fill);
        e.Graphics.FillRectangle(b, rect);
        if (e.Item.Enabled && e.Item.Selected)
        {
            using var pen = new Pen(Theme.Border);
            e.Graphics.DrawRectangle(pen, rect.X, rect.Y, rect.Width - 1, rect.Height - 1);
        }
    }

    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        e.TextColor = e.Item.Enabled ? Theme.Ink : Theme.Muted;
        base.OnRenderItemText(e);
    }

    protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
    {
        int y = e.Item.Height / 2;
        using var pen = new Pen(Theme.Border);
        e.Graphics.DrawLine(pen, 8, y, e.Item.Width - 8, y);
    }

    protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
    {
        var r = new Rectangle(e.ImageRectangle.X + 1, e.ImageRectangle.Y + 1, e.ImageRectangle.Width - 2, e.ImageRectangle.Height - 2);
        using var fill = new SolidBrush(Theme.Panel);
        using var pen = new Pen(Theme.Accent);
        e.Graphics.FillRectangle(fill, r);
        e.Graphics.DrawRectangle(pen, r);
        using var checkPen = new Pen(Theme.Green, 2f);
        e.Graphics.DrawLines(checkPen, new[]
        {
            new Point(r.Left + 3, r.Top + r.Height / 2),
            new Point(r.Left + r.Width / 2 - 1, r.Bottom - 4),
            new Point(r.Right - 3, r.Top + 4)
        });
    }

    protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
    {
        e.ArrowColor = e.Item?.Enabled == true ? Theme.Muted : Theme.Border;
        base.OnRenderArrow(e);
    }
}
