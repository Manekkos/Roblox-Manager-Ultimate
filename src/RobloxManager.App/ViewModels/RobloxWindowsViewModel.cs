using System.Windows;
using System.Windows.Interop;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using RobloxManager.App.Services;
using RobloxManager.Core.Processes;
using RobloxManager.Data.Repositories;

namespace RobloxManager.App.ViewModels;

/// <summary>
/// The open Roblox windows as a group: tile them in a grid ("Organizar ventanas") and show each account's name in its
/// window title, so twelve windows called "Roblox" can be told apart in the taskbar and Alt+Tab.
/// </summary>
public sealed partial class RobloxWindowsViewModel : ObservableObject
{
    private readonly AppStore _store;
    private readonly SettingsRepository _settings;
    private readonly InstanceService _instances;
    private readonly ToastService _toasts;
    private readonly ILogger<RobloxWindowsViewModel> _logger;

    /// <summary>Windows the app renamed, with the title it gave them (to restore "Roblox" when turned off or on exit).</summary>
    private readonly Dictionary<IntPtr, string> _renamed = new();
    private bool _titleWorkRunning;

    /// <summary>Roblox windows seen in the last snapshot (null until the first one: windows already open don't count as new).</summary>
    private HashSet<IntPtr>? _knownWindows;
    private readonly System.Windows.Threading.DispatcherTimer _autoArrange = new() { Interval = TimeSpan.FromSeconds(5) };

    public RobloxWindowsViewModel(AppStore store, SettingsRepository settings, InstanceService instances, ToastService toasts,
        ILogger<RobloxWindowsViewModel> logger)
    {
        _store = store;
        _settings = settings;
        _instances = instances;
        _toasts = toasts;
        _logger = logger;
        store.SnapshotApplied += (_, _) =>
        {
            UpdateTitles();
            WatchForNewWindows();
        };
        _autoArrange.Tick += async (_, _) =>
        {
            _autoArrange.Stop();
            if (_store.Settings.AutoArrangeWindows)
            {
                await ArrangeCoreAsync(quiet: true);
            }
        };
    }

    /// <summary>"Organizar solas las ventanas nuevas" (saved immediately).</summary>
    public bool AutoArrange
    {
        get => _store.Settings.AutoArrangeWindows;
        set
        {
            if (value == _store.Settings.AutoArrangeWindows)
            {
                return;
            }

            _store.Settings.AutoArrangeWindows = value;
            _settings.Save(_store.Settings);
            OnPropertyChanged();
        }
    }

    /// <summary>A new Roblox window (re)starts a 5 s countdown, so launching 12 accounts in a row arranges once at the end.</summary>
    private void WatchForNewWindows()
    {
        var now = _store.Instances.Where(i => i.WindowHandle != IntPtr.Zero).Select(i => i.WindowHandle).ToHashSet();
        bool appeared = _knownWindows is not null && now.Any(h => !_knownWindows.Contains(h));
        _knownWindows = now;
        if (appeared && _store.Settings.AutoArrangeWindows)
        {
            _autoArrange.Stop();
            _autoArrange.Start();
        }
    }

    /// <summary>Saved immediately (like the anti-AFK switch).</summary>
    public bool ShowAccountInTitle
    {
        get => _store.Settings.ShowAccountInWindowTitle;
        set
        {
            if (value == _store.Settings.ShowAccountInWindowTitle)
            {
                return;
            }

            _store.Settings.ShowAccountInWindowTitle = value;
            _settings.Save(_store.Settings);
            OnPropertyChanged();
            if (value)
            {
                UpdateTitles();
            }
            else
            {
                RestoreTitles();
            }
        }
    }

    /// <summary>"Al cerrar o minimizar, seguir en la bandeja" (saved immediately).</summary>
    public bool KeepInTray
    {
        get => _store.Settings.KeepInTray;
        set
        {
            if (value == _store.Settings.KeepInTray)
            {
                return;
            }

            _store.Settings.KeepInTray = value;
            _settings.Save(_store.Settings);
            OnPropertyChanged();
        }
    }

    /// <summary>Open Roblox windows, in the Accounts page order (same order as the anti-AFK).</summary>
    private List<InstanceItemViewModel> OrderedWithWindow() =>
        AntiAfkPlanner.Order(_store.Accounts.Select(a => a.Id).ToList(), _store.Instances.ToList(),
            i => _instances.GetAccountId(i.Key), i => i.StartedLocal, i => i.WindowHandle != IntPtr.Zero);

    [RelayCommand]
    private Task ArrangeAsync() => ArrangeCoreAsync(quiet: false);

    private async Task ArrangeCoreAsync(bool quiet)
    {
        var windows = OrderedWithWindow().Select(i => i.WindowHandle).ToList();
        if (windows.Count == 0)
        {
            if (!quiet)
            {
                _toasts.Show(L.T("Organizar ventanas"), L.T("No hay ninguna ventana de Roblox abierta."), ToastKind.Info);
            }

            return;
        }

        IntPtr appWindow = Application.Current.MainWindow is { } main ? new WindowInteropHelper(main).Handle : IntPtr.Zero;
        var area = RobloxWindowTools.WorkAreaOf(appWindow);
        int moved = await Task.Run(() => RobloxWindowTools.Arrange(windows, area));
        _logger.LogInformation("Ventanas organizadas: {Moved} de {Total} en {Area}", moved, windows.Count, area);
        if (quiet && moved == windows.Count)
        {
            return;
        }

        _toasts.Show(L.T("Ventanas organizadas"),
            L.F("{0} de {1} ventanas colocadas en cuadrícula, en el orden de la página Cuentas.", moved, windows.Count),
            moved == windows.Count ? ToastKind.Success : ToastKind.Warning, 5);
    }

    private void UpdateTitles()
    {
        if (!_store.Settings.ShowAccountInWindowTitle || _titleWorkRunning)
        {
            return;
        }

        var work = new List<(IntPtr Window, string Title)>();
        foreach (var item in _store.Instances)
        {
            if (item.WindowHandle == IntPtr.Zero)
            {
                continue;
            }

            if (item.AccountId is null)
            {
                // No longer linked to an account: give back the plain title the app had replaced.
                if (_renamed.TryGetValue(item.WindowHandle, out var given) && item.WindowTitle == given)
                {
                    work.Add((item.WindowHandle, "Roblox"));
                }

                continue;
            }

            string wanted = RobloxWindowTools.TitleFor(item.AccountName);
            if (!string.Equals(item.WindowTitle, wanted, StringComparison.Ordinal))
            {
                work.Add((item.WindowHandle, wanted));
            }
        }

        if (work.Count == 0)
        {
            return;
        }

        _titleWorkRunning = true;
        Task.Run(() =>
        {
            var done = new List<(IntPtr, string)>();
            foreach (var (window, title) in work)
            {
                if (RobloxWindowTools.SetTitle(window, title))
                {
                    done.Add((window, title));
                }
            }

            return done;
        }).ContinueWith(t =>
        {
            _titleWorkRunning = false;
            if (t.IsCompletedSuccessfully)
            {
                foreach (var (window, title) in t.Result)
                {
                    if (title == "Roblox")
                    {
                        _renamed.Remove(window);
                    }
                    else
                    {
                        _renamed[window] = title;
                    }
                }
            }
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>Gives back the original "Roblox" title to every window the app renamed (still open and unchanged since).</summary>
    public void RestoreTitles()
    {
        var windows = _renamed.ToList();
        _renamed.Clear();
        foreach (var (window, title) in windows)
        {
            if (RobloxWindowTools.GetTitle(window) == title)
            {
                RobloxWindowTools.SetTitle(window, "Roblox");
            }
        }
    }
}
