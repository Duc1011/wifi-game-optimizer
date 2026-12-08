using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace WiFiGameOptimizer;

enum TrayHealth { Idle, ActiveOk, WarningError }

sealed class NotificationService : IDisposable
{
    readonly NotifyIcon? trayIcon;
    readonly Func<bool> isEnabled;
    readonly Dictionary<TrayHealth, Icon> icons = new();
    readonly Dictionary<string, (string Message, DateTimeOffset Time)> recent = new(StringComparer.Ordinal);
    TrayHealth? currentHealth;
    string? currentTooltip;
    bool disposed;

    public NotificationService(NotifyIcon? trayIcon, Icon? baseIcon, Func<bool> isEnabled)
    {
        this.trayIcon = trayIcon;
        this.isEnabled = isEnabled;
        Icon seed = baseIcon ?? SystemIcons.Application;
        icons[TrayHealth.Idle] = (Icon)seed.Clone();
        icons[TrayHealth.ActiveOk] = CreateBadgeIcon(seed, Theme.Green);
        icons[TrayHealth.WarningError] = CreateBadgeIcon(seed, Theme.Rose);
    }

    public Icon GetIcon(TrayHealth health) => icons[health];

    public void SetTrayHealth(TrayHealth health, string tooltip)
    {
        if (disposed) return;
        string safeTooltip = tooltip.Length > 63 ? tooltip[..63] : tooltip;
        if (currentHealth == health && string.Equals(currentTooltip, safeTooltip, StringComparison.Ordinal))
            return;
        currentHealth = health;
        currentTooltip = safeTooltip;
        if (trayIcon == null) return;
        trayIcon.Icon = icons[health];
        trayIcon.Text = safeTooltip;
    }

    public bool Notify(string key, string title, string message, ToolTipIcon icon, int cooldownSeconds = 20)
    {
        if (disposed || !TryRecordNotification(key, message, cooldownSeconds, DateTimeOffset.UtcNow))
            return false;
        if (trayIcon == null) return true;
        try { trayIcon.ShowBalloonTip(3500, title, message, icon); }
        catch { }
        return true;
    }

    internal bool TryRecordNotification(string key, string message, int cooldownSeconds, DateTimeOffset now)
    {
        if (!isEnabled()) return false;
        if (recent.TryGetValue(key, out var prev) &&
            string.Equals(prev.Message, message, StringComparison.Ordinal) &&
            (now - prev.Time).TotalSeconds < cooldownSeconds)
            return false;
        recent[key] = (message, now);
        return true;
    }

    static Icon CreateBadgeIcon(Icon baseIcon, Color dotColor)
    {
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.Clear(Color.Transparent);
            g.DrawIcon(baseIcon, new Rectangle(0, 0, 32, 32));
            using var ring = new SolidBrush(Theme.Base);
            g.FillEllipse(ring, 18, 18, 14, 14);
            using var dot = new SolidBrush(dotColor);
            g.FillEllipse(dot, 20, 20, 10, 10);
        }
        IntPtr hIcon = bmp.GetHicon();
        try
        {
            using var temp = Icon.FromHandle(hIcon);
            return (Icon)temp.Clone();
        }
        finally { DestroyIcon(hIcon); }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        if (trayIcon != null)
        {
            try { trayIcon.Icon = null; } catch { }
        }
        foreach (var icon in icons.Values)
            icon.Dispose();
        icons.Clear();
    }

    [DllImport("user32.dll", SetLastError = true)]
    static extern bool DestroyIcon(IntPtr hIcon);
}
