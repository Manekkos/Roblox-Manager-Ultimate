using System.Windows;
using System.Windows.Markup;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using RobloxManager.App.Services;
using RobloxManager.App.ViewModels;
using RobloxManager.Core.Accounts;
using RobloxManager.Core.Diagnostics;
using RobloxManager.Core.Fps;
using RobloxManager.Core.Gpu;
using RobloxManager.Core.Limits;
using RobloxManager.Core.Localization;
using RobloxManager.Core.Monitoring;
using RobloxManager.Core.Processes;
using RobloxManager.Core.Security;
using RobloxManager.Data;
using RobloxManager.Data.Repositories;

namespace RobloxManager.App;

public partial class App : Application
{
    // With RMU_DATA_DIR (developer test data) the copy is independent of the user's normal one.
    private static readonly string InstanceSuffix = Environment.GetEnvironmentVariable("RMU_DATA_DIR") is { Length: > 0 } dev
        ? "." + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(dev.ToUpperInvariant())))[..12]
        : string.Empty;
    private static readonly string SingleInstanceMutexName = @"Local\RobloxManagerUltimate.SingleInstance" + InstanceSuffix;
    private static readonly string ShowWindowEventName = @"Local\RobloxManagerUltimate.ShowWindow" + InstanceSuffix;
    private EventWaitHandle? _showWindowEvent;

    private Mutex? _singleInstance;
    private ServiceProvider? _services;
    private ILogger<App>? _logger;
    private bool _shutdownDone;

    public static IServiceProvider Services => ((App)Current)._services!;

    /// <summary>Argument used when the app restarts itself (language change); the new copy waits for the old one to exit.</summary>
    public const string RestartArgument = "--restart";

    private bool _startMinimized;

    /// <summary>True once the app is really closing (tray "Salir", update, restart, Windows sign-out): the window may close
    /// instead of going to the tray.</summary>
    public static bool ExitRequested { get; private set; }

    /// <summary>Closes the app for real (also when "keep in the tray" is on).</summary>
    public static void Exit(int exitCode = 0)
    {
        ExitRequested = true;
        Current.Shutdown(exitCode);
    }

    public App()
    {
        // Language first: App.xaml resources and every window read their texts when they are created.
        L.SetLanguage(null);
        FrameworkElement.LanguageProperty.OverrideMetadata(typeof(FrameworkElement),
            new FrameworkPropertyMetadata(XmlLanguage.GetLanguage(L.Culture.IetfLanguageTag)));
    }

    /// <summary>Starts a new copy of the app and closes this one (used to apply a language change).</summary>
    public static void Restart()
    {
        string? exe = Environment.ProcessPath;
        if (exe is null)
        {
            return;
        }

        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe, RestartArgument) { UseShellExecute = false })?.Dispose();
        Exit();
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Only one copy of THIS manager (unrelated to Roblox's own instances). An elevated restart waits for the old copy.
        _singleInstance = new Mutex(false, SingleInstanceMutexName);
        bool acquired;
        try
        {
            bool waitForOldCopy = e.Args.Contains("--elevated") || e.Args.Contains(RestartArgument);
            acquired = _singleInstance.WaitOne(waitForOldCopy ? TimeSpan.FromSeconds(20) : TimeSpan.Zero);
        }
        catch (AbandonedMutexException)
        {
            acquired = true; // previous copy crashed
        }

        if (!acquired)
        {
            if (ActivateRunningCopy())
            {
                _singleInstance.Dispose();
                _singleInstance = null;
                Shutdown(0);
                return;
            }

            MessageBox.Show(L.T("Roblox Manager Ultimate ya se está ejecutando."), L.T("Roblox Manager Ultimate"), MessageBoxButton.OK, MessageBoxImage.Information);
            _singleInstance.Dispose();
            _singleInstance = null;
            Shutdown(0);
            return;
        }

        var paths = new AppPaths();
        var fileLogger = new FileLoggerProvider(paths.LogsDirectory);
        try
        {
            _services = ConfigureServices(paths, fileLogger);
            _logger = _services.GetRequiredService<ILogger<App>>();
            _logger.LogInformation("Inicio de Roblox Manager Ultimate {Version} (elevado: {Elevated})",
                typeof(App).Assembly.GetName().Version, ElevationHelper.IsElevated);
            RegisterExceptionHandlers();
            _startMinimized = e.Args.Contains(StartupRegistration.MinimizedArgument);
            Initialize();
        }
        catch (DatabaseFromNewerVersionException ex)
        {
            fileLogger.CreateLogger("Startup").LogWarning("Base de datos de una versión más nueva (v{Db} > v{Max}); no se toca", ex.DatabaseVersion, ex.SupportedVersion);
            MessageBox.Show(
                L.T("Esta copia de Roblox Manager Ultimate es más antigua que la que guardó tus datos.\n\n") +
                L.T("Tus cuentas, sesiones y ajustes están a salvo y NO se han modificado. Abre la versión actualizada ") +
                L.T("(o ejecuta el instalador más reciente) para seguir usándolos.\n\n") + ex.Message,
                L.T("Roblox Manager Ultimate — versión antigua"), MessageBoxButton.OK, MessageBoxImage.Warning);
            Shutdown(2);
        }
        catch (Exception ex)
        {
            fileLogger.CreateLogger("Startup").LogCritical(ex, "Error fatal al iniciar");
            MessageBox.Show(L.F("No se pudo iniciar la aplicación:\n\n{0}\n\nRevisa los registros en {1}.", ex.Message, paths.LogsDirectory),
                L.T("Roblox Manager Ultimate"), MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    private static ServiceProvider ConfigureServices(AppPaths paths, FileLoggerProvider fileLogger)
    {
        var services = new ServiceCollection();
        services.AddLogging(b =>
        {
            b.ClearProviders();
            b.SetMinimumLevel(LogLevel.Information);
            b.AddProvider(fileLogger);
        });

        services.AddSingleton(paths);
        services.AddSingleton(Current.Dispatcher);
        services.AddSingleton(new AppDatabase(paths.DatabasePath));
        services.AddSingleton<ProtectedDataService>();
        services.AddSingleton<AccountRepository>();
        services.AddSingleton<ProfileRepository>();
        services.AddSingleton<InstanceRepository>();
        services.AddSingleton<ResourceLimitRepository>();
        services.AddSingleton<SettingsRepository>();
        services.AddSingleton<PerformanceHistoryRepository>();
        services.AddSingleton<PlaytimeRepository>();

        services.AddSingleton(sp => new ResourceLimiter(sp.GetRequiredService<ILogger<ResourceLimiter>>()));
        services.AddSingleton(sp => new GpuMonitor(sp.GetRequiredService<ILogger<GpuMonitor>>(),
            new IGpuVendorProvider[] { new NvmlProvider(sp.GetRequiredService<ILogger<NvmlProvider>>()) }));
        services.AddSingleton(sp => new FpsMonitor(sp.GetRequiredService<ILogger<FpsMonitor>>()));
        services.AddSingleton(sp => new MonitoringService(
            sp.GetRequiredService<ResourceLimiter>(), sp.GetRequiredService<GpuMonitor>(), sp.GetRequiredService<FpsMonitor>(),
            sp.GetRequiredService<AppStore>().Settings.GetTargetProcessNames(), sp.GetRequiredService<ILogger<MonitoringService>>()));
        services.AddSingleton(sp => new RobloxPublicApi(sp.GetRequiredService<ILogger<RobloxPublicApi>>()));
        services.AddSingleton(sp => new RobloxSessionClient(sp.GetRequiredService<ILogger<RobloxSessionClient>>()));
        services.AddSingleton(sp => new MultiInstanceGuard(sp.GetRequiredService<ILogger<MultiInstanceGuard>>()));
        services.AddSingleton<AccountLauncher>();
        services.AddSingleton<AppProfileService>();
        services.AddSingleton<PlaytimeTracker>();
        services.AddSingleton<DiscordPresenceService>();
        services.AddSingleton(sp => new RobloxManager.Core.Updates.AppUpdater(sp.GetRequiredService<ILogger<RobloxManager.Core.Updates.AppUpdater>>()));

        services.AddSingleton<AppStore>();
        services.AddSingleton<ToastService>();
        services.AddSingleton<DialogService>();
        services.AddSingleton<InstanceService>();
        services.AddSingleton<LimitWorkflow>();
        services.AddSingleton<MainNavigation>();

        services.AddSingleton<DashboardViewModel>();
        services.AddSingleton<AccountsViewModel>();
        services.AddSingleton<InstancesViewModel>();
        services.AddSingleton<ResourceManagerViewModel>();
        services.AddSingleton<ProfilesViewModel>();
        services.AddSingleton<SettingsViewModel>();
        services.AddSingleton<AppAccountViewModel>();
        services.AddSingleton<PlaytimeViewModel>();
        services.AddSingleton<UpdateViewModel>();
        services.AddSingleton<AntiAfkViewModel>();
        services.AddSingleton<RobloxWindowsViewModel>();
        services.AddSingleton<DisconnectAlertsViewModel>();
        services.AddSingleton<TrayService>();
        services.AddSingleton<HotkeyService>();
        services.AddSingleton<BackupService>();
        services.AddSingleton<MainViewModel>();
        services.AddSingleton<MainWindow>();

        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true });
    }

    private void Initialize()
    {
        var sp = _services!;
        var db = sp.GetRequiredService<AppDatabase>();
        int version = db.MigrateOrRecover(out string? backup);
        if (backup is not null)
        {
            _logger!.LogWarning("Base de datos incompatible movida a {Backup}; se creó una nueva", backup);
        }

        _logger!.LogInformation("Base de datos lista: {Path} (esquema v{Version})", db.DatabasePath, version);

        var store = sp.GetRequiredService<AppStore>();
        store.Settings = sp.GetRequiredService<SettingsRepository>().Load();

        // Take Roblox's singleton mutex as early as possible (before any client starts) so several accounts can play.
        if (store.Settings.MultiInstanceEnabled)
        {
            sp.GetRequiredService<MultiInstanceGuard>().Enable();
        }

        CleanupWebViewProfiles(sp.GetRequiredService<AccountLauncher>().WebViewTempRoot);

        // App account: if this profile was changed on another PC (or after a reinstall), bring those settings here first.
        sp.GetRequiredService<AppProfileService>().PullIfNewer();

        sp.GetRequiredService<ProfilesViewModel>().Reload(); // profiles first: account cards show their profile name
        sp.GetRequiredService<AccountRepository>().EnsureOrder(); // accounts from 1.4.x get a position (by name)
        sp.GetRequiredService<AccountsViewModel>().Reload();
        var settingsVm = sp.GetRequiredService<SettingsViewModel>();
        settingsVm.Load();
        settingsVm.ApplyRuntime(store.Settings);

        var window = sp.GetRequiredService<MainWindow>();
        MainWindow = window;
        if (_startMinimized)
        {
            window.WindowState = WindowState.Minimized; // opened by Windows at sign-in ("Abrir con Windows")
        }

        window.Show();
        sp.GetRequiredService<TrayService>().Start();
        sp.GetRequiredService<HotkeyService>().Start();
        sp.GetRequiredService<BackupService>().Start();
        ListenForShowRequests();
        if (_startMinimized && store.Settings.KeepInTray)
        {
            window.Hide(); // straight to the tray
        }

        sp.GetRequiredService<InstanceService>().Start();
        sp.GetRequiredService<PlaytimeTracker>().Start();
        sp.GetRequiredService<DiscordPresenceService>().Start();
        sp.GetRequiredService<UpdateViewModel>().Start();
        sp.GetRequiredService<AntiAfkViewModel>().Start();
        sp.GetRequiredService<DisconnectAlertsViewModel>().Start();
        StartupRegistration.RefreshPathIfEnabled();

        if (store.Settings.MultiInstanceEnabled && sp.GetRequiredService<MultiInstanceGuard>().State == MultiInstanceState.BlockedByRunningRoblox)
        {
            sp.GetRequiredService<ToastService>().Show(L.T("Varias cuentas: no disponible todavía"),
                L.T("Roblox ya estaba abierto (quizá en la bandeja del sistema). Pulsa «Activar ahora» en Ajustes: cerrará Roblox y activará las varias cuentas a la vez."),
                ToastKind.Warning, 14);
        }

        if (backup is not null)
        {
            sp.GetRequiredService<ToastService>().Show(L.T("Base de datos anterior conservada"),
                L.F("Se encontró una base de datos incompatible y se guardó como copia de seguridad: {0}", System.IO.Path.GetFileName(backup)),
                ToastKind.Warning, 12);
        }
    }

    /// <summary>Deletes temporary login browser profiles left behind by a previous run.</summary>
    private static void CleanupWebViewProfiles(string root)
    {
        try
        {
            if (System.IO.Directory.Exists(root))
            {
                System.IO.Directory.Delete(root, recursive: true);
            }
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
        }
    }

    private void RegisterExceptionHandlers()
    {
        SessionEnding += (_, _) => ExitRequested = true; // never hold up a Windows sign-out or shutdown
        DispatcherUnhandledException += (_, args) =>
        {
            _logger?.LogError(args.Exception, "Excepción no controlada en la interfaz");
            args.Handled = true;
            Services.GetService<ToastService>()?.Show(L.T("Error inesperado"), args.Exception.Message, ToastKind.Error, 10);
        };

        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            _logger?.LogCritical(args.ExceptionObject as Exception, "Excepción fatal (terminando: {Terminating})", args.IsTerminating);
            if (args.IsTerminating)
            {
                SafeShutdown();
            }
        };

        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            _logger?.LogError(args.Exception, "Excepción de tarea no observada");
            args.SetObserved();
        };

        Dispatcher.ShutdownStarted += (_, _) => SafeShutdown();
    }

    /// <summary>Opening the app again while it is already running brings the open window to the front instead of an error.</summary>
    private static bool ActivateRunningCopy()
    {
        // The running copy waits on this event and shows its window (also when it is hidden in the tray).
        try
        {
            if (EventWaitHandle.TryOpenExisting(ShowWindowEventName, out var show))
            {
                using (show)
                {
                    AllowSetForegroundWindow(-1); // we were just opened by the user: let the other copy come to the front
                    show.Set();
                    return true;
                }
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or WaitHandleCannotBeOpenedException)
        {
        }

        try
        {
            using var current = System.Diagnostics.Process.GetCurrentProcess();
            foreach (var other in System.Diagnostics.Process.GetProcessesByName(current.ProcessName))
            {
                using (other)
                {
                    if (other.Id != current.Id && other.MainWindowHandle != IntPtr.Zero && WindowEnumerator.Focus(other.MainWindowHandle))
                    {
                        return true;
                    }
                }
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
        }

        return false;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int processId);

    /// <summary>Another copy of the app was opened: bring this one's window to the front (from the tray if hidden).</summary>
    private void ListenForShowRequests()
    {
        try
        {
            _showWindowEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowWindowEventName);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or WaitHandleCannotBeOpenedException or System.IO.IOException)
        {
            return;
        }

        var listener = new Thread(() =>
        {
            try
            {
                while (_showWindowEvent.WaitOne())
                {
                    Dispatcher.BeginInvoke(TrayService.ShowMainWindow);
                }
            }
            catch (ObjectDisposedException)
            {
            }
        })
        { IsBackground = true, Name = "ShowWindowRequests" };
        listener.Start();
    }

    /// <summary>Releases native resources (Job handles, PDH, ETW session) exactly once, even on fatal errors.</summary>
    private void SafeShutdown()
    {
        if (_shutdownDone || _services is null)
        {
            return;
        }

        _shutdownDone = true;
        try
        {
            _services.GetService<AntiAfkViewModel>()?.Stop(); // no clicks while closing
            _services.GetService<RobloxWindowsViewModel>()?.RestoreTitles();
            _services.GetService<HotkeyService>()?.Dispose();
            _services.GetService<TrayService>()?.Dispose();
            _services.GetService<InstanceService>()?.Shutdown();
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Error quitando límites al salir");
        }

        try
        {
            _services.GetService<MonitoringService>()?.Dispose();
            _services.GetService<FpsMonitor>()?.Dispose();
            _logger?.LogInformation("Aplicación cerrada correctamente");
            _services.Dispose();
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Error liberando recursos");
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        SafeShutdown();
        if (_singleInstance is not null)
        {
            try
            {
                _singleInstance.ReleaseMutex();
            }
            catch (ApplicationException)
            {
            }

            _singleInstance.Dispose();
        }

        base.OnExit(e);
    }
}
