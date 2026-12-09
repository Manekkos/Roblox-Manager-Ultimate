using Microsoft.Data.Sqlite;
using RobloxManager.Data;

namespace RobloxManager.Tests;

/// <summary>Daily database copies ("backups\data-yyyy-MM-dd.db").</summary>
public sealed class BackupTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "rmu-backup-" + Guid.NewGuid().ToString("N"));

    public BackupTests() => Directory.CreateDirectory(_dir);

    private string Backups => Path.Combine(_dir, "backups");

    private string CreateDatabase()
    {
        var db = new AppDatabase(Path.Combine(_dir, "data.db"));
        db.MigrateOrRecover(out _);
        using var c = db.Open();
        c.Execute("INSERT INTO Accounts (Username, CreatedAtUtc, UpdatedAtUtc) VALUES ('Alt1', '2026-01-01', '2026-01-01')");
        return db.DatabasePath;
    }

    [Fact]
    public void Daily_CreatesOneCopyPerDay_WithTheData()
    {
        string db = CreateDatabase();
        var day = new DateTime(2026, 12, 9, 10, 0, 0);

        string? first = DatabaseBackup.CreateDailyIfMissing(db, Backups, day);
        Assert.NotNull(first);
        Assert.Equal("data-2026-12-09.db", Path.GetFileName(first));
        Assert.Null(DatabaseBackup.CreateDailyIfMissing(db, Backups, day.AddHours(5))); // same day: nothing new

        using var copy = new SqliteConnection($"Data Source={first};Pooling=False");
        copy.Open();
        using var cmd = copy.CreateCommand();
        cmd.CommandText = "SELECT Username FROM Accounts";
        Assert.Equal("Alt1", cmd.ExecuteScalar());
        Assert.False(File.Exists(first + ".tmp"));
    }

    [Fact]
    public void Daily_KeepsOnlyTheNewestSeven_AndNeverTouchesOtherFiles()
    {
        string db = CreateDatabase();
        Directory.CreateDirectory(Backups);
        File.WriteAllText(Path.Combine(Backups, "mine.db"), "not ours");

        var start = new DateTime(2026, 12, 1);
        for (int d = 0; d < 10; d++)
        {
            DatabaseBackup.CreateDailyIfMissing(db, Backups, start.AddDays(d));
        }

        var list = DatabaseBackup.List(Backups);
        Assert.Equal(7, list.Count);
        Assert.Equal(new DateTime(2026, 12, 10), list[0].Day); // newest first
        Assert.Equal(new DateTime(2026, 12, 4), list[^1].Day);
        Assert.True(File.Exists(Path.Combine(Backups, "mine.db")));
    }

    [Fact]
    public void Now_ReplacesTodaysCopy_AndNoDatabaseMeansNoCopy()
    {
        Assert.Null(DatabaseBackup.CreateDailyIfMissing(Path.Combine(_dir, "missing.db"), Backups, DateTime.Now));

        string db = CreateDatabase();
        var day = new DateTime(2026, 12, 9);
        DatabaseBackup.CreateDailyIfMissing(db, Backups, day);
        string again = DatabaseBackup.CreateNow(db, Backups, day);
        Assert.Single(DatabaseBackup.List(Backups));
        Assert.Equal("data-2026-12-09.db", Path.GetFileName(again));
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}
