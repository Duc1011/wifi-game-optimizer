using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Media;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace WiFiGameOptimizer;

enum TrayHealth { Idle, ActiveOk, WarningError }

sealed class NotificationService : IDisposable
{
    const int QunsBusy = 2;
    const int QunsRunningD3dFullScreen = 3;
    const int QunsPresentationMode = 4;

    readonly NotifyIcon? trayIcon;
    readonly Func<NotificationMode> getMode;
    readonly Func<bool> getSoundInFullscreen;
    readonly Action? defaultOnClick;
    readonly Func<bool>? isFullscreenOverride;
    readonly Dictionary<TrayHealth, Icon> icons = new();
    readonly Dictionary<string, (string Message, DateTimeOffset Time)> recent = new(StringComparer.Ordinal);
    TrayHealth? currentHealth;
    string? currentTooltip;
    Action? lastClickAction;
    bool disposed;

    public string? LastKey { get; private set; }

    public NotificationService(NotifyIcon? trayIcon, Icon? baseIcon, Func<bool> isEnabled)
        : this(trayIcon, baseIcon, () => isEnabled() ? NotificationMode.All : NotificationMode.Off, () => false)
    {
    }

    public NotificationService(
        NotifyIcon? trayIcon,
        Icon? baseIcon,
        Func<NotificationMode> getMode,
        Func<bool> getSoundInFullscreen,
        Action? defaultOnClick = null,
        Func<bool>? isFullscreenOverride = null)
    {
        this.trayIcon = trayIcon;
        this.getMode = getMode;
        this.getSoundInFullscreen = getSoundInFullscreen;
        this.defaultOnClick = defaultOnClick;
        this.isFullscreenOverride = isFullscreenOverride;

        Icon seed = baseIcon ?? SystemIcons.Application;
        icons[TrayHealth.Idle] = (Icon)seed.Clone();
        icons[TrayHealth.ActiveOk] = CreateBadgeIcon(seed, Theme.Green);
        icons[TrayHealth.WarningError] = CreateBadgeIcon(seed, Theme.Rose);

        if (this.trayIcon != null)
            this.trayIcon.BalloonTipClicked += OnBalloonClicked;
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
        try
        {
            trayIcon.Icon = icons[health];
            trayIcon.Text = safeTooltip;
        }
        catch { }
    }

    public bool Notify(string key, string title, string message, ToolTipIcon icon, int cooldownSeconds = 20, Action? onClick = null)
    {
        if (disposed || !TryRecordNotification(key, message, cooldownSeconds, DateTimeOffset.UtcNow, icon))
            return false;

        LastKey = key;
        lastClickAction = onClick;

        bool fullscreen = isFullscreenOverride?.Invoke() ?? IsFullscreenOrBusy();
        if (fullscreen)
        {
            if (getSoundInFullscreen())
            {
                try { SystemSounds.Asterisk.Play(); }
                catch { }
            }
            return true;
        }

        if (trayIcon == null) return true;
        try { trayIcon.ShowBalloonTip(3500, title, message, icon); }
        catch { }
        return true;
    }

    internal bool TryRecordNotification(string key, string message, int cooldownSeconds, DateTimeOffset now) =>
        TryRecordNotification(key, message, cooldownSeconds, now, ToolTipIcon.Info);

    internal bool TryRecordNotification(string key, string message, int cooldownSeconds, DateTimeOffset now, ToolTipIcon icon)
    {
        var mode = getMode();
        if (!ShouldShow(mode, icon)) return false;
        if (recent.TryGetValue(key, out var prev) &&
            string.Equals(prev.Message, message, StringComparison.Ordinal) &&
            (now - prev.Time).TotalSeconds < cooldownSeconds)
            return false;
        recent[key] = (message, now);
        return true;
    }

    internal static bool ShouldShow(NotificationMode mode, ToolTipIcon icon) => mode switch
    {
        NotificationMode.Off => false,
        NotificationMode.ErrorsOnly => icon is ToolTipIcon.Error or ToolTipIcon.Warning,
        _ => true
    };

    internal static bool IsFullscreenOrBusy()
    {
        try
        {
            int hr = SHQueryUserNotificationState(out int state);
            if (hr != 0) return false;
            return state is QunsBusy or QunsRunningD3dFullScreen or QunsPresentationMode;
        }
        catch
        {
            return false;
        }
    }

    internal bool InvokeLastClick()
    {
        if (disposed) return false;
        var action = lastClickAction ?? defaultOnClick;
        if (action == null) return false;
        try { action(); }
        catch { }
        return true;
    }

    void OnBalloonClicked(object? sender, EventArgs e) => InvokeLastClick();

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
            try { trayIcon.BalloonTipClicked -= OnBalloonClicked; } catch { }
            try { trayIcon.Icon = null; } catch { }
        }
        foreach (var icon in icons.Values)
            icon.Dispose();
        icons.Clear();
    }

    [DllImport("user32.dll", SetLastError = true)]
    static extern bool DestroyIcon(IntPtr hIcon);

    [DllImport("shell32.dll")]
    static extern int SHQueryUserNotificationState(out int pquns);
}
