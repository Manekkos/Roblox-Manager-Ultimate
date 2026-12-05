using RobloxManager.Core.Localization;
using System.Text;
using Microsoft.Data.Sqlite;
using RobloxManager.Core.Models;
using RobloxManager.Core.Security;
using RobloxManager.Data;
using RobloxManager.Data.Repositories;

namespace RobloxManager.Tests;

public sealed class PersistenceTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "rmu-tests-" + Guid.NewGuid().ToString("N"));
    private readonly string _dbPath;

    public PersistenceTests()
    {
        Directory.CreateDirectory(_dir);
        _dbPath = Path.Combine(_dir, "data.db");
    }

    private AppDatabase NewDb()
    {
        var db = new AppDatabase(_dbPath);
        db.MigrateOrRecover(out _);
        return db;
    }

    [Fact]
    public void Migrations_CreateAllTables_AndAreIdempotent()
    {
        var db = NewDb();
        Assert.Equal(Migrations.All.Max(m => m.Version), db.GetSchemaVersion());
        Assert.Equal(db.GetSchemaVersion(), db.Migrate()); // second run applies nothing

        using var c = db.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT name FROM sqlite_master WHERE type='table'";
        var tables = new List<string>();
        using (var r = cmd.ExecuteReader())
        {
            while (r.Read())
            {
                tables.Add(r.GetString(0));
            }
        }

        foreach (string t in new[] { "Accounts", "Instances", "Profiles", "ResourceLimits", "Settings", "PerformanceHistory" })
        {
            Assert.Contains(t, tables);
        }
    }

    [Fact]
    public void BuiltInProfiles_AreSeeded()
    {
        var profiles = new ProfileRepository(NewDb()).GetAll();
        Assert.Equal(new[] { "Low Resources", "Balanced", "Performance", "Custom", "Mínimo (AFK)" }, profiles.Select(p => L.Source(p.Name)).ToArray()); // shown translated, stored with the key
        Assert.All(profiles, p => Assert.True(p.IsBuiltIn));
        Assert.Null(profiles[0].MemoryLimitMb); // no strict commit limit: it could close Roblox
        Assert.Equal(1024, profiles[0].WorkingSetMaxMb);
        Assert.True(profiles[0].BackgroundLightMode);
        Assert.Equal(750, profiles[4].WorkingSetMaxMb);
        Assert.Null(profiles[2].MemoryLimitMb);
    }

    [Fact]
    public void Profiles_CreateEditDuplicateDelete_PersistAcrossReopen()
    {
        var repo = new ProfileRepository(NewDb());
        var created = repo.Insert(new ResourceProfile
        {
            Name = "Farm", MemoryLimitMb = 1536, CpuLimitPercent = 12.5, AffinityMask = 0b1010, MemoryMode = MemoryLimitMode.Hard,
        });
        created.CpuLimitPercent = 20;
        created.AffinityMask = ulong.MaxValue; // full 64-bit round trip
        repo.Update(created);
        var copy = repo.Duplicate(created.Id);
        var copy2 = repo.Duplicate(created.Id);

        AppDatabase.ClearPools();
        var reopened = new ProfileRepository(NewDb());
        var loaded = reopened.GetById(created.Id)!;
        Assert.Equal(20, loaded.CpuLimitPercent);
        Assert.Equal(ulong.MaxValue, loaded.AffinityMask);
        Assert.Equal(1536, loaded.MemoryLimitMb);
        Assert.Equal("Farm (copia)", reopened.GetById(copy.Id)!.Name);
        Assert.Equal("Farm (copia) 2", reopened.GetById(copy2.Id)!.Name);
        Assert.False(reopened.GetById(copy.Id)!.IsBuiltIn);

        Assert.True(reopened.Delete(copy.Id));
        Assert.Null(reopened.GetById(copy.Id));
        var builtIn = reopened.GetAll().First(p => p.IsBuiltIn);
        Assert.False(reopened.Delete(builtIn.Id)); // built-ins cannot be deleted
        Assert.True(reopened.NameExists("farm"));
    }

    [Fact]
    public void DatabaseFromNewerVersion_IsNeverMovedOrReset()
    {
        var db = NewDb();
        new AccountRepository(db, new ProtectedDataService()).Insert(new Account { Username = "keep_me" });
        int future = Migrations.All.Max(m => m.Version) + 1;
        using (var c = db.Open())
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = $"PRAGMA user_version = {future};";
            cmd.ExecuteNonQuery();
        }

        AppDatabase.ClearPools();
        var older = new AppDatabase(_dbPath);
        var ex = Assert.Throws<DatabaseFromNewerVersionException>(() => older.MigrateOrRecover(out _));
        Assert.Equal(future, ex.DatabaseVersion);

        Assert.Empty(Directory.GetFiles(_dir, "*.backup-*")); // nothing moved aside
        Assert.Equal(future, older.GetSchemaVersion());
        Assert.Equal("keep_me", new AccountRepository(older, new ProtectedDataService()).GetAll().Single().Username);
    }

    [Fact]
    public void Migration5_MovesDangerousCommitLimitsToRamInUseCap()
    {
        // A v4 database where the user saved "750 MB strict commit" (would make Roblox's allocations fail).
        var db = new AppDatabase(_dbPath);
        using (var c = db.Open())
        {
            foreach (var m in Migrations.All.Where(m => m.Version <= 4))
            {
                using var cmd = c.CreateCommand();
                cmd.CommandText = m.Sql + $"; PRAGMA user_version = {m.Version};";
                cmd.ExecuteNonQuery();
            }

            using var edit = c.CreateCommand();
            edit.CommandText = "UPDATE Profiles SET MemoryLimitMb = 750, MemoryMode = 0, WorkingSetMaxMb = NULL, UpdatedAtUtc = UpdatedAtUtc + 1 WHERE Name = 'Low Resources';" +
                               "INSERT INTO Profiles (Name, MemoryLimitMb, MemoryMode, CreatedAtUtc, UpdatedAtUtc) VALUES ('Big', 6000, 0, 1, 1);";
            edit.ExecuteNonQuery();
        }

        db.Migrate();
        var profiles = new ProfileRepository(db).GetAll();
        var low = profiles.Single(p => L.Source(p.Name) == "Low Resources");
        Assert.Equal(750, low.WorkingSetMaxMb);
        Assert.Null(low.MemoryLimitMb);
        var big = profiles.Single(p => p.Name == "Big");
        Assert.Equal(6000, big.MemoryLimitMb); // a realistic commit limit is left alone
        Assert.Equal(MemoryLimitMode.Hard, big.MemoryMode);
    }

    [Fact]
    public void ProfileToRequest_ConvertsUnits()
    {
        var p = new ResourceProfile { MemoryLimitMb = 4096, CpuLimitPercent = 30, AffinityMask = 3 };
        var r = p.ToRequest();
        Assert.Equal(4096L * 1024 * 1024, r.ProcessMemoryLimitBytes);
        Assert.Equal(30, r.CpuRatePercent);
        Assert.Equal(3UL, r.AffinityMask);
        Assert.True(new ResourceProfile().ToRequest().IsEmpty);
    }

    [Fact]
    public void Settings_RoundTrip_AndCorruptedValuesFallBack()
    {
        var db = NewDb();
        var repo = new SettingsRepository(db);
        var s = repo.Load();
        Assert.Equal(1000, s.RefreshIntervalMs);

        s.RefreshIntervalMs = 2000;
        s.DefaultProfileId = 3;
        s.TargetProcessNames = "RobloxPlayerBeta.exe;Other";
        repo.Save(s);
        var loaded = repo.Load();
        Assert.Equal(2000, loaded.RefreshIntervalMs);
        Assert.Equal(3, loaded.DefaultProfileId);
        Assert.Equal(new[] { "RobloxPlayerBeta.exe", "Other.exe" }, loaded.GetTargetProcessNames());

        repo.SetRaw(nameof(AppSettings.RefreshIntervalMs), "not-a-number");
        repo.SetRaw(nameof(AppSettings.HistoryRetentionDays), "99999");
        var recovered = repo.Load();
        Assert.Equal(1000, recovered.RefreshIntervalMs); // default
        Assert.Equal(365, recovered.HistoryRetentionDays); // clamped
    }

    [Fact]
    public void Accounts_NotesEncryptedAtRest_NoSecretsColumns()
    {
        var db = NewDb();
        var repo = new AccountRepository(db, new ProtectedDataService());
        const string secretNote = "nota privada muy reconocible 12345";
        var account = repo.Insert(new Account { Username = "Builderman", RobloxUserId = 156, Alias = "Main", Notes = secretNote });

        Assert.Equal(secretNote, repo.GetById(account.Id)!.Notes);
        Assert.True(repo.ExistsRobloxUser(156));
        Assert.False(repo.ExistsRobloxUser(156, account.Id));

        using var c = db.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT NotesProtected FROM Accounts WHERE Id = $id";
        cmd.Parameters.AddWithValue("$id", account.Id);
        var blob = (byte[])cmd.ExecuteScalar()!;
        Assert.DoesNotContain("reconocible", Encoding.UTF8.GetString(blob));

        cmd.CommandText = "PRAGMA table_info(Accounts)";
        cmd.Parameters.Clear();
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            string column = r.GetString(1).ToLowerInvariant();
            Assert.DoesNotContain("password", column);
            Assert.DoesNotContain("cookie", column);
            Assert.DoesNotContain("token", column);
        }
    }

    [Fact]
    public void Instances_AssociationAndLimitHistory_Persist()
    {
        var db = NewDb();
        var instances = new InstanceRepository(db);
        var accounts = new AccountRepository(db, new ProtectedDataService());
        var limits = new ResourceLimitRepository(db);
        var identity = new ProcessIdentity(4242, 133_000_000_000_000_000, @"C:\R\RobloxPlayerBeta.exe");

        var record = instances.GetOrCreate(identity);
        Assert.Equal(record.Id, instances.GetOrCreate(identity).Id); // same identity → same row
        var account = accounts.Insert(new Account { Username = "alt_account" });
        instances.SetAccount(record.Id, account.Id);
        Assert.Single(instances.GetByAccount(account.Id, activeOnly: true));

        limits.Add(new ResourceLimitRecord { InstanceId = record.Id, ProcessMemoryLimitBytes = 1, AffinityMask = ulong.MaxValue, Status = LimitRecordStatus.Applied });
        limits.Add(new ResourceLimitRecord { InstanceId = record.Id, Status = LimitRecordStatus.Removed });
        Assert.Equal(LimitRecordStatus.Removed, limits.GetLatest(record.Id)!.Status);
        Assert.Equal(ulong.MaxValue, limits.GetHistory(record.Id).Last().AffinityMask);

        accounts.Delete(account.Id); // FK: ON DELETE SET NULL
        instances.MarkExited(identity);
        Assert.Empty(instances.GetByAccount(account.Id, activeOnly: false));
        Assert.Equal(0, instances.CloseStale(Array.Empty<ProcessIdentity>()));
    }

    [Fact]
    public void PerformanceHistory_AddAndPurge()
    {
        var repo = new PerformanceHistoryRepository(NewDb());
        var now = DateTime.UtcNow;
        repo.AddRange(new[]
        {
            new PerformanceSample { TimestampUtc = now.AddDays(-10), Pid = 1, WorkingSetMb = 1, PrivateMb = 1, CpuPercent = 1 },
            new PerformanceSample { TimestampUtc = now, Pid = 1, WorkingSetMb = 2, PrivateMb = 2, CpuPercent = 2, Fps = 60 },
        });
        Assert.Equal(2, repo.Count());
        Assert.Equal(1, repo.PurgeOlderThan(now.AddDays(-7)));
        Assert.Equal(1, repo.Count());
    }

    [Fact]
    public void IncompatibleDatabase_IsBackedUp_NotDeleted()
    {
        using (var c = new SqliteConnection($"Data Source={_dbPath}"))
        {
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "CREATE TABLE Accounts (Foo TEXT); INSERT INTO Accounts VALUES ('keep me');";
            cmd.ExecuteNonQuery();
        }

        AppDatabase.ClearPools();
        var db = new AppDatabase(_dbPath);
        db.MigrateOrRecover(out string? backup);

        Assert.NotNull(backup);
        Assert.True(File.Exists(backup));
        Assert.Equal(Migrations.All.Max(m => m.Version), db.GetSchemaVersion());
        Assert.Equal(5, new ProfileRepository(db).GetAll().Count);

        db.MigrateOrRecover(out string? second);
        Assert.Null(second); // compatible now: no further backups
    }

    public void Dispose()
    {
        AppDatabase.ClearPools();
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}
