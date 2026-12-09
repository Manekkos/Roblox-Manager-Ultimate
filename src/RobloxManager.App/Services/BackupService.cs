using System.IO;
using System.Windows.Threading;
using Microsoft.Extensions.Logging;
using RobloxManager.Data;

namespace RobloxManager.App.Services;

/// <summary>Daily copy of data.db in "backups" (the last 7 days), at startup and every hour while the app runs for days.</summary>
public sealed class BackupService
{
    private readonly AppPaths _paths;
    private readonly ILogger<BackupService> _logger;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromHours(1) };
    private int _running;

    public BackupService(AppPaths paths, ILogger<BackupService> logger)
    {
        _paths = paths;
        _logger = logger;
        _timer.Tick += (_, _) => RunDaily();
    }

    public string BackupDirectory => Path.Combine(_paths.Root, "backups");

    public event EventHandler? Changed;

    public void Start()
    {
        RunDaily();
        _timer.Start();
    }

    /// <summary>Newest copy, or null when there is none yet.</summary>
    public DateTime? LastBackupDay => DatabaseBackup.List(BackupDirectory) is { Count: > 0 } list ? list[0].Day : null;

    public int Count => DatabaseBackup.List(BackupDirectory).Count;

    /// <summary>Makes today's copy now (replacing an earlier one of today). Returns an error message or null.</summary>
    public async Task<string?> BackupNowAsync()
    {
        if (Interlocked.Exchange(ref _running, 1) == 1)
        {
            return null;
        }

        try
        {
            string path = await Task.Run(() => DatabaseBackup.CreateNow(_paths.DatabasePath, BackupDirectory, DateTime.Now));
            _logger.LogInformation("Copia de seguridad creada: {Path}", path);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
        {
            _logger.LogWarning(ex, "No se pudo crear la copia de seguridad");
            return ex.Message;
        }
        finally
        {
            Interlocked.Exchange(ref _running, 0);
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    private void RunDaily()
    {
        if (Interlocked.Exchange(ref _running, 1) == 1)
        {
            return;
        }

        Task.Run(() =>
        {
            try
            {
                if (DatabaseBackup.CreateDailyIfMissing(_paths.DatabasePath, BackupDirectory, DateTime.Now) is { } path)
                {
                    _logger.LogInformation("Copia de seguridad diaria creada: {Path}", path);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
            {
                _logger.LogWarning(ex, "No se pudo crear la copia de seguridad diaria");
            }
            finally
            {
                Interlocked.Exchange(ref _running, 0);
            }
        }).ContinueWith(_ => Changed?.Invoke(this, EventArgs.Empty), TaskScheduler.FromCurrentSynchronizationContext());
    }
}
