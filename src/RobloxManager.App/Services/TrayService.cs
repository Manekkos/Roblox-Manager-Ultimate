using System.Windows;
using RobloxManager.App.ViewModels;
using Forms = System.Windows.Forms;

namespace RobloxManager.App.Services;

/// <summary>
/// Icon in the system tray (next to the clock) while the app runs: open the window, switch the anti-AFK, arrange the
/// Roblox windows or exit. It also shows Windows notifications (disconnection alerts) when the window is not in front,
/// and keeps the app running in the tray when the user chose so in Settings.
/// </summary>
public sealed class TrayService : IDisposable
{
    private readonly AppStore _store;
    private readonly AntiAfkViewModel _antiAfk;
    private readonly RobloxWindowsViewModel _windows;
    private Forms.NotifyIcon? _icon;
    private Forms.ToolStripMenuItem? _antiAfkItem;
    private bool _toldAboutTray;

    public TrayService(AppStore store, AntiAfkViewModel antiAfk, RobloxWindowsViewModel windows)
    {
        _store = store;
        _antiAfk = antiAfk;
        _windows = windows;
    }

    public void Start()
    {
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add(new Forms.ToolStripMenuItem(L.T("Abrir Roblox Manager"), null, (_, _) => ShowMainWindow()) { ShortcutKeyDisplayString = "Ctrl+Alt+R" });
        _antiAfkItem = new Forms.ToolStripMenuItem(L.T("Antikick")) { CheckOnClick = false, ShortcutKeyDisplayString = "Ctrl+Alt+A" };
        _antiAfkItem.Click += (_, _) => _antiAfk.IsEnabled = !_antiAfk.IsEnabled;
        menu.Items.Add(_antiAfkItem);
        menu.Items.Add(new Forms.ToolStripMenuItem(L.T("Organizar ventanas"), null, (_, _) => _windows.ArrangeCommand.Execute(null)) { ShortcutKeyDisplayString = "Ctrl+Alt+O" });
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add(L.T("Salir"), null, (_, _) => App.Exit());
        menu.Opening += (_, _) => _antiAfkItem.Checked = _antiAfk.IsEnabled;

        _icon = new Forms.NotifyIcon
        {
            Icon = LoadIcon(),
            Text = "Roblox Manager Ultimate",
            ContextMenuStrip = menu,
            Visible = true,
        };
        _icon.MouseClick += (_, e) =>
        {
            if (e.Button == Forms.MouseButtons.Left)
            {
                ShowMainWindow();
            }
        };
        _icon.BalloonTipClicked += (_, _) => ShowMainWindow();
        _store.SnapshotApplied += (_, _) => UpdateTooltip();
    }

    /// <summary>A Windows notification from the tray icon (skipped when the app is already in front: it shows its own notice).</summary>
    public void Notify(string title, string text, bool warning)
    {
        if (_icon is null || Application.Current.MainWindow is { IsActive: true, IsVisible: true })
        {
            return;
        }

        _icon.ShowBalloonTip(10_000, title, text, warning ? Forms.ToolTipIcon.Warning : Forms.ToolTipIcon.Info);
    }

    /// <summary>Called when the window goes to the tray: the first time, explain where it went.</summary>
    public void WentToTray()
    {
        if (_toldAboutTray)
        {
            return;
        }

        _toldAboutTray = true;
        _icon?.ShowBalloonTip(6_000, L.T("Sigue abierta en la bandeja"),
            L.T("Roblox Manager sigue funcionando (antikick y avisos incluidos). Haz clic en su icono para abrirla o clic derecho → Salir para cerrarla."),
            Forms.ToolTipIcon.Info);
    }

    public static void ShowMainWindow()
    {
        if (Application.Current.MainWindow is not { } window)
        {
            return;
        }

        window.Show();
        if (window.WindowState == WindowState.Minimized)
        {
            window.WindowState = WindowState.Normal;
        }

        window.Activate();
    }

    private void UpdateTooltip()
    {
        if (_icon is null)
        {
            return;
        }

        int playing = _store.Instances.Count(i => i.WindowHandle != IntPtr.Zero);
        string text = $"Roblox Manager Ultimate\n{L.Plural(playing, "{0} ventana de Roblox", "{0} ventanas de Roblox")} · " +
                      (_antiAfk.IsEnabled ? L.T("Antikick activado") : L.T("Antikick desactivado"));
        _icon.Text = text.Length > 127 ? text[..127] : text; // Windows limit
    }

    private static System.Drawing.Icon LoadIcon()
    {
        var resource = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/app.ico"));
        if (resource?.Stream is { } stream)
        {
            using (stream)
            {
                return new System.Drawing.Icon(stream, Forms.SystemInformation.SmallIconSize);
            }
        }

        return System.Drawing.SystemIcons.Application;
    }

    public void Dispose()
    {
        if (_icon is not null)
        {
            _icon.Visible = false; // removes it from the tray at once (no ghost icon)
            _icon.Dispose();
            _icon = null;
        }
    }
}
