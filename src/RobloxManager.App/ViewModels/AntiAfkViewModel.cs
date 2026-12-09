using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using RobloxManager.App.Services;
using RobloxManager.Core.Processes;
using RobloxManager.Data.Repositories;

namespace RobloxManager.App.ViewModels;

/// <summary>
/// Anti-AFK ("antikick"): one switch for all accounts. Every N minutes (2 by default) it visits each open Roblox window
/// in the order of the Accounts page and gives it one click / key press, so Roblox does not disconnect it for being
/// idle (it does so after 20 minutes). Before touching a window it waits until the user has stopped typing/moving the
/// mouse for a moment, and it always returns the focus, the cursor and minimized windows to how they were.
/// </summary>
public sealed partial class AntiAfkViewModel : ObservableObject
{
    private const int FirstRoundDelaySeconds = 10;
    private const int UserIdleMs = 1500;
    private static readonly TimeSpan MaxWaitForUser = TimeSpan.FromSeconds(45);

    private readonly AppStore _store;
    private readonly SettingsRepository _settings;
    private readonly InstanceService _instances;
    private readonly Dispatcher _dispatcher;
    private readonly ILogger<AntiAfkViewModel> _logger;
    private readonly DispatcherTimer _clock;
    private CancellationTokenSource? _loop;
    private DateTime _nextRoundUtc;
    private bool _roundRunning;

    public AntiAfkViewModel(AppStore store, SettingsRepository settings, InstanceService instances, Dispatcher dispatcher,
        ILogger<AntiAfkViewModel> logger)
    {
        _store = store;
        _settings = settings;
        _instances = instances;
        _dispatcher = dispatcher;
        _logger = logger;
        _clock = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _clock.Tick += (_, _) => UpdateCountdown();
        _statusText = L.T("Desactivado");
    }

    /// <summary>Intervals offered in Settings (seconds).</summary>
    public IReadOnlyList<AntiAfkIntervalOption> Intervals { get; } = new[] { 60, 120, 180, 300, 600, 900 }
        .Select(s => new AntiAfkIntervalOption(s, L.Plural(s / 60, "Cada {0} minuto", "Cada {0} minutos")))
        .ToList();

    public IReadOnlyList<AntiAfkActionOption> Actions { get; } = new[]
    {
        new AntiAfkActionOption(AntiAfkAction.RightClick, L.T("Clic derecho en el centro (gira la cámara un instante)")),
        new AntiAfkActionOption(AntiAfkAction.Space, L.T("Tecla Espacio (el personaje salta una vez)")),
        new AntiAfkActionOption(AntiAfkAction.LeftClicks, L.T("Varios clics izquierdos en el centro")),
    };

    [ObservableProperty] private string _statusText;

    [ObservableProperty] private string _lastRoundText = string.Empty;

    /// <summary>The switch in the sidebar. Saved, so it stays on after reopening the app.</summary>
    public bool IsEnabled
    {
        get => _store.Settings.AntiAfkEnabled;
        set
        {
            if (value == _store.Settings.AntiAfkEnabled)
            {
                return;
            }

            _store.Settings.AntiAfkEnabled = value;
            _settings.Save(_store.Settings);
            OnPropertyChanged();
            _logger.LogInformation("Antikick {State}", value ? "activado" : "desactivado");
            if (value)
            {
                StartLoop();
            }
            else
            {
                StopLoop();
            }
        }
    }

    public AntiAfkIntervalOption? SelectedInterval
    {
        get => Intervals.FirstOrDefault(i => i.Seconds == _store.Settings.AntiAfkIntervalSeconds)
               ?? Intervals.MinBy(i => Math.Abs(i.Seconds - _store.Settings.AntiAfkIntervalSeconds));
        set
        {
            if (value is null || value.Seconds == _store.Settings.AntiAfkIntervalSeconds)
            {
                return;
            }

            _store.Settings.AntiAfkIntervalSeconds = value.Seconds;
            _settings.Save(_store.Settings);
            OnPropertyChanged();
            if (IsEnabled && !_roundRunning)
            {
                _nextRoundUtc = DateTime.UtcNow.AddSeconds(Math.Min(value.Seconds, (_nextRoundUtc - DateTime.UtcNow).TotalSeconds));
            }
        }
    }

    public AntiAfkActionOption? SelectedAction
    {
        get => Actions.FirstOrDefault(a => a.Action == _store.Settings.AntiAfkAction) ?? Actions[0];
        set
        {
            if (value is null || value.Action == _store.Settings.AntiAfkAction)
            {
                return;
            }

            _store.Settings.AntiAfkAction = value.Action;
            _settings.Save(_store.Settings);
            OnPropertyChanged();
            OnPropertyChanged(nameof(UsesLeftClicks));
        }
    }

    /// <summary>Show the "clicks per window" choice only for the left-click mode.</summary>
    public bool UsesLeftClicks => _store.Settings.AntiAfkAction == AntiAfkAction.LeftClicks;

    /// <summary>Left clicks per window offered in Settings.</summary>
    public IReadOnlyList<AntiAfkClickOption> ClickCounts { get; } = Enumerable.Range(1, AntiAfkInput.MaxClicks)
        .Select(n => new AntiAfkClickOption(n, L.Plural(n, "{0} clic por ventana", "{0} clics por ventana")))
        .ToList();

    public AntiAfkClickOption? SelectedClickCount
    {
        get => ClickCounts.FirstOrDefault(c => c.Count == _store.Settings.AntiAfkClickCount) ?? ClickCounts[AntiAfkInput.DefaultClicks - 1];
        set
        {
            if (value is null || value.Count == _store.Settings.AntiAfkClickCount)
            {
                return;
            }

            _store.Settings.AntiAfkClickCount = value.Count;
            _settings.Save(_store.Settings);
            OnPropertyChanged();
        }
    }

    /// <summary>Called once the main window is visible: resumes the anti-AFK if it was left on.</summary>
    public void Start()
    {
        if (IsEnabled)
        {
            StartLoop();
        }
    }

    /// <summary>Settings → "Run a round now".</summary>
    [RelayCommand]
    private void RunNow()
    {
        if (!IsEnabled)
        {
            IsEnabled = true;
        }

        _nextRoundUtc = DateTime.UtcNow;
    }

    public void Stop()
    {
        if (!_dispatcher.CheckAccess())
        {
            _loop?.Cancel(); // called while closing from another thread: just stop the clicks
            return;
        }

        StopLoop();
    }

    private void StartLoop()
    {
        StopLoop();
        _loop = new CancellationTokenSource();
        _nextRoundUtc = DateTime.UtcNow.AddSeconds(FirstRoundDelaySeconds);
        _clock.Start();
        UpdateCountdown();
        _ = LoopAsync(_loop.Token);
    }

    private void StopLoop()
    {
        _loop?.Cancel();
        _loop?.Dispose();
        _loop = null;
        _clock.Stop();
        _roundRunning = false;
        StatusText = L.T("Desactivado");
    }

    private async Task LoopAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                TimeSpan wait = _nextRoundUtc - DateTime.UtcNow;
                if (wait > TimeSpan.Zero)
                {
                    await Task.Delay(wait < TimeSpan.FromSeconds(1) ? wait : TimeSpan.FromSeconds(1), ct);
                    continue;
                }

                var started = DateTime.UtcNow;
                await RunRoundAsync(ct);
                _nextRoundUtc = started.AddSeconds(_store.Settings.AntiAfkIntervalSeconds);
                if (_nextRoundUtc < DateTime.UtcNow)
                {
                    _nextRoundUtc = DateTime.UtcNow.AddSeconds(5);
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task RunRoundAsync(CancellationToken ct)
    {
        var targets = Targets();
        if (targets.Count == 0)
        {
            LastRoundText = L.F("Última ronda {0:HH:mm}: no hay ventanas de Roblox abiertas.", DateTime.Now);
            return;
        }

        _roundRunning = true;
        var action = _store.Settings.AntiAfkAction;
        int clicks = _store.Settings.AntiAfkClickCount;
        int done = 0;
        uint ownInputTick = 0;
        try
        {
            for (int i = 0; i < targets.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var (name, window) = targets[i];
                StatusText = L.F("Pulsando {0} ({1} de {2})…", name, i + 1, targets.Count);

                // Wait for a pause in the user's typing/mouse so the focus change does not steal keystrokes.
                var waitUntil = DateTime.UtcNow + MaxWaitForUser;
                while (DateTime.UtcNow < waitUntil && UserIsActive(ownInputTick))
                {
                    await Task.Delay(250, ct);
                }

                bool ok = await Task.Run(() => AntiAfkInput.Nudge(window, action, clicks), ct);
                ownInputTick = AntiAfkInput.LastInputTick();
                if (ok)
                {
                    done++;
                }
                else
                {
                    _logger.LogInformation("Antikick: no se pudo activar la ventana de {Name}", name);
                }

                await Task.Delay(400, ct);
            }
        }
        finally
        {
            _roundRunning = false;
        }

        LastRoundText = L.F("Última ronda {0:HH:mm}: {1} de {2} ventanas.", DateTime.Now, done, targets.Count);
        _logger.LogInformation("Antikick: ronda completada ({Done} de {Total} ventanas, {Action})", done, targets.Count, action);
    }

    /// <summary>The user touched the keyboard/mouse in the last moment (our own clicks do not count).</summary>
    private static bool UserIsActive(uint ownInputTick)
    {
        uint last = AntiAfkInput.LastInputTick();
        bool ours = ownInputTick != 0 && unchecked((int)(last - ownInputTick)) <= 0;
        return !ours && AntiAfkInput.MillisecondsSinceLastInput() < UserIdleMs;
    }

    /// <summary>Open Roblox windows in the Accounts page order (name + window handle), read on the UI thread.</summary>
    private List<(string Name, IntPtr Window)> Targets()
    {
        var accountOrder = _store.Accounts.Select(a => a.Id).ToList();
        var titles = _store.Accounts.ToDictionary(a => a.Id, a => a.Title);
        var ordered = AntiAfkPlanner.Order(accountOrder, _store.Instances.ToList(),
            i => _instances.GetAccountId(i.Key), i => i.StartedLocal, i => i.WindowHandle != IntPtr.Zero);
        return ordered
            .Select(i => (_instances.GetAccountId(i.Key) is { } id && titles.TryGetValue(id, out var t) ? t : i.DisplayName, i.WindowHandle))
            .ToList();
    }

    private void UpdateCountdown()
    {
        if (!IsEnabled || _roundRunning)
        {
            return;
        }

        var left = _nextRoundUtc - DateTime.UtcNow;
        if (left < TimeSpan.Zero)
        {
            left = TimeSpan.Zero;
        }

        int windows = _store.Instances.Count(i => i.WindowHandle != IntPtr.Zero);
        StatusText = L.F("Próxima ronda en {0}:{1:00} · {2}", (int)left.TotalMinutes, left.Seconds,
            L.Plural(windows, "{0} ventana", "{0} ventanas"));
    }
}

public sealed record AntiAfkIntervalOption(int Seconds, string Name)
{
    public override string ToString() => Name;
}

public sealed record AntiAfkActionOption(AntiAfkAction Action, string Name)
{
    public override string ToString() => Name;
}

public sealed record AntiAfkClickOption(int Count, string Name)
{
    public override string ToString() => Name;
}
