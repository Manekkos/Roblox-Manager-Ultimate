using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Extensions.Logging;
using RobloxManager.App.ViewModels;

namespace RobloxManager.App.Services;

/// <summary>
/// Keyboard shortcuts that work from any window, even from inside Roblox (RegisterHotKey, the documented Windows API):
/// Ctrl+Alt+A anti-AFK on/off, Ctrl+Alt+O arrange the Roblox windows, Ctrl+Alt+R open Roblox Manager.
/// A shortcut another program already uses is skipped and reported in Settings.
/// </summary>
public sealed class HotkeyService : IDisposable
{
    private const int WmHotkey = 0x0312;
    private const uint ModAlt = 0x0001, ModControl = 0x0002, ModNoRepeat = 0x4000;

    private readonly AppStore _store;
    private readonly AntiAfkViewModel _antiAfk;
    private readonly RobloxWindowsViewModel _windows;
    private readonly TrayService _tray;
    private readonly ToastService _toasts;
    private readonly ILogger<HotkeyService> _logger;
    private readonly List<int> _registered = new();
    private HwndSource? _source;

    public static readonly IReadOnlyList<(int Id, uint Key, string Text)> Shortcuts = new[]
    {
        (1, 0x41u, "Ctrl+Alt+A"), // A: anti-AFK
        (2, 0x4Fu, "Ctrl+Alt+O"), // O: arrange windows
        (3, 0x52u, "Ctrl+Alt+R"), // R: open Roblox Manager
    };

    public HotkeyService(AppStore store, AntiAfkViewModel antiAfk, RobloxWindowsViewModel windows, TrayService tray, ToastService toasts,
        ILogger<HotkeyService> logger)
    {
        _store = store;
        _antiAfk = antiAfk;
        _windows = windows;
        _tray = tray;
        _toasts = toasts;
        _logger = logger;
    }

    /// <summary>Shortcuts that could not be registered (in use by another program), e.g. "Ctrl+Alt+O".</summary>
    public IReadOnlyList<string> Unavailable { get; private set; } = Array.Empty<string>();

    public event EventHandler? StatusChanged;

    public void Start()
    {
        if (Application.Current.MainWindow is not { } window)
        {
            return;
        }

        IntPtr handle = new WindowInteropHelper(window).EnsureHandle(); // also exists while the window is hidden in the tray
        _source = HwndSource.FromHwnd(handle);
        _source?.AddHook(WndProc);
        Apply();
    }

    /// <summary>Registers or unregisters the shortcuts according to the setting.</summary>
    public void Apply()
    {
        if (_source is null)
        {
            return;
        }

        UnregisterAll();
        var unavailable = new List<string>();
        if (_store.Settings.GlobalHotkeysEnabled)
        {
            foreach (var (id, key, text) in Shortcuts)
            {
                if (RegisterHotKey(_source.Handle, id, ModControl | ModAlt | ModNoRepeat, key))
                {
                    _registered.Add(id);
                }
                else
                {
                    unavailable.Add(text);
                    _logger.LogWarning("Atajo {Shortcut} no disponible (lo usa otro programa)", text);
                }
            }
        }

        Unavailable = unavailable;
        StatusChanged?.Invoke(this, EventArgs.Empty);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != WmHotkey)
        {
            return IntPtr.Zero;
        }

        handled = true;
        switch (wParam.ToInt32())
        {
            case 1:
                _antiAfk.IsEnabled = !_antiAfk.IsEnabled;
                string state = _antiAfk.IsEnabled ? L.T("Antikick activado") : L.T("Antikick desactivado");
                _toasts.Show(state, L.T("Cambiado con Ctrl+Alt+A."), _antiAfk.IsEnabled ? ToastKind.Success : ToastKind.Info, 4);
                _tray.Notify(state, L.T("Cambiado con Ctrl+Alt+A."), warning: false);
                break;
            case 2:
                _windows.ArrangeCommand.Execute(null);
                break;
            case 3:
                TrayService.ShowMainWindow();
                break;
        }

        return IntPtr.Zero;
    }

    private void UnregisterAll()
    {
        if (_source is null)
        {
            return;
        }

        foreach (int id in _registered)
        {
            UnregisterHotKey(_source.Handle, id);
        }

        _registered.Clear();
    }

    public void Dispose()
    {
        UnregisterAll();
        _source?.RemoveHook(WndProc);
        _source = null;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
}
