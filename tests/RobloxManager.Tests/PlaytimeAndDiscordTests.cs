using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using RobloxManager.Core.Discord;
using RobloxManager.Core.Models;
using RobloxManager.Core.Security;
using RobloxManager.Data;
using RobloxManager.Data.Repositories;

namespace RobloxManager.Tests;

public sealed class PlaytimeAndDiscordTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "rmu-play-" + Guid.NewGuid().ToString("N"));

    public PlaytimeAndDiscordTests() => Directory.CreateDirectory(_dir);

    [Fact]
    public void Playtime_AccumulatesPerAccountAndDay_WithTwoWeekWindow()
    {
        var db = new AppDatabase(Path.Combine(_dir, "p.db"));
        db.MigrateOrRecover(out _);
        var accounts = new AccountRepository(db, new ProtectedDataService());
        var main = accounts.Insert(new Account { Username = "main" });
        var alt = accounts.Insert(new Account { Username = "alt" });
        var repo = new PlaytimeRepository(db);
        var today = new DateTime(2026, 12, 4, 20, 0, 0);

        repo.Add(new Dictionary<long, long> { [main.Id] = 3600, [alt.Id] = 600 }, today);
        repo.Add(new Dictionary<long, long> { [main.Id] = 1800 }, today); // same day: summed
        repo.Add(new Dictionary<long, long> { [main.Id] = 7200 }, today.AddDays(-30)); // older than two weeks
        repo.Add(new Dictionary<long, long> { [999] = 100 }, today); // unknown account: ignored, no crash

        var summary = repo.GetSummary(today).ToDictionary(s => s.AccountId);
        Assert.Equal(3600 + 1800 + 7200, summary[main.Id].TotalSeconds);
        Assert.Equal(3600 + 1800, summary[main.Id].LastTwoWeeksSeconds);
        Assert.Equal(new DateOnly(2026, 12, 4), summary[main.Id].LastPlayed);
        Assert.Equal(600, summary[alt.Id].TotalSeconds);
        Assert.False(summary.ContainsKey(999));

        var daily = repo.GetDaily(today, 14);
        Assert.Equal(14, daily.Count);
        Assert.Equal(new DateOnly(2026, 12, 4), daily[^1].Day);
        Assert.Equal(3600 + 1800 + 600, daily[^1].Seconds);

        accounts.Delete(alt.Id); // hours are permanent: kept after removing the account
        Assert.Equal(600, repo.GetSummary(today).Single(s => s.AccountId == alt.Id).TotalSeconds);
    }

    [Fact]
    public void Playtime_IsPermanent_SurvivesAccountRemoval_AndCannotBeDeletedOrLowered()
    {
        var db = new AppDatabase(Path.Combine(_dir, "perm.db"));
        db.MigrateOrRecover(out _);
        var accounts = new AccountRepository(db, new ProtectedDataService());
        var main = accounts.Insert(new Account { Username = "main", RobloxUserId = 111 });
        var alt = accounts.Insert(new Account { Username = "alt", DisplayName = "Alt Farm", RobloxUserId = 222 });
        var repo = new PlaytimeRepository(db);
        var today = new DateTime(2026, 12, 4, 20, 0, 0);
        repo.Add(new Dictionary<long, long> { [main.Id] = 7200, [alt.Id] = 3600 }, today);

        // Removing an account keeps its hours and archives its name.
        accounts.Delete(alt.Id);
        var removed = Assert.Single(repo.GetRemovedAccounts());
        Assert.Equal(alt.Id, removed.AccountId);
        Assert.Equal("Alt Farm", removed.Title);
        Assert.Equal(7200 + 3600, repo.GetSummary(today).Sum(s => s.TotalSeconds));

        // The database itself refuses to delete or lower hours.
        using (var c = db.Open())
        {
            Assert.ThrowsAny<Microsoft.Data.Sqlite.SqliteException>(() => c.Execute("DELETE FROM Playtime"));
            Assert.ThrowsAny<Microsoft.Data.Sqlite.SqliteException>(() => c.Execute("UPDATE Playtime SET Seconds = 0"));
            c.Execute("UPDATE Playtime SET Seconds = Seconds + 1 WHERE AccountId = $a", null, ("$a", main.Id)); // increasing is fine
        }

        Assert.Equal(7200 + 1 + 3600, repo.GetSummary(today).Sum(s => s.TotalSeconds));

        // Ranking: the removed account keeps its own line...
        var summary = repo.GetSummary(today).ToDictionary(s => s.AccountId);
        var noPending = new Dictionary<long, long>();
        var entries = PlaytimeRanking.Build(accounts.GetAll(), repo.GetRemovedAccounts(), summary, noPending);
        Assert.Equal(2, entries.Count);
        var orphan = Assert.Single(entries, e => e.AccountId is null);
        Assert.Equal(("Alt Farm", 3600L), (orphan.Title, orphan.Total));

        // ...and is merged back when the same Roblox user is added again.
        var again = accounts.Insert(new Account { Username = "alt", RobloxUserId = 222 });
        repo.Add(new Dictionary<long, long> { [again.Id] = 60 }, today);
        summary = repo.GetSummary(today).ToDictionary(s => s.AccountId);
        entries = PlaytimeRanking.Build(accounts.GetAll(), repo.GetRemovedAccounts(), summary, noPending);
        Assert.Equal(2, entries.Count);
        Assert.DoesNotContain(entries, e => e.AccountId is null);
        Assert.Equal(3600 + 60, entries.Single(e => e.AccountId == again.Id).Total);
        Assert.Equal(7200 + 1 + 3600 + 60, entries.Sum(e => e.Total));
    }

    [Fact]
    public void Migration7_BackfillsPlaytimeFromPerformanceHistory()
    {
        var db = new AppDatabase(Path.Combine(_dir, "m.db"));
        long accountId;
        using (var c = db.Open())
        {
            foreach (var m in Migrations.All.Where(m => m.Version <= 6))
            {
                using var cmd = c.CreateCommand();
                cmd.CommandText = m.Sql + $"; PRAGMA user_version = {m.Version};";
                cmd.ExecuteNonQuery();
            }

            // Inserted with the v6 columns (the repository writes columns added by later migrations).
            accountId = Convert.ToInt64(c.Scalar("INSERT INTO Accounts (Username, CreatedAtUtc, UpdatedAtUtc) VALUES ('farmer', 0, 0); SELECT last_insert_rowid();"));
        }

        var instances = new InstanceRepository(db);
        var instance = instances.GetOrCreate(new ProcessIdentity(100, 1, @"C:\R\RobloxPlayerBeta.exe"));
        instances.SetAccount(instance.Id, accountId);
        var orphan = instances.GetOrCreate(new ProcessIdentity(200, 2, @"C:\R\RobloxPlayerBeta.exe")); // no account: not counted
        var history = new PerformanceHistoryRepository(db);
        var t = DateTime.UtcNow.AddHours(-2);
        history.AddRange(Enumerable.Range(0, 360).Select(i => new PerformanceSample { TimestampUtc = t.AddSeconds(i * 10), InstanceId = instance.Id, Pid = 100 }).ToList());
        history.AddRange(Enumerable.Range(0, 50).Select(i => new PerformanceSample { TimestampUtc = t.AddSeconds(i * 10), InstanceId = orphan.Id, Pid = 200 }).ToList());

        db.Migrate(); // applies migration 7 with the backfill
        var summary = new PlaytimeRepository(db).GetSummary(DateTime.Now);
        Assert.Equal(3600, summary.Single().TotalSeconds); // 360 samples × 10 s
        Assert.Equal(accountId, summary.Single().AccountId);
    }

    [Fact]
    public void DiscordFrame_IsOpcodeLengthJson_LittleEndian()
    {
        byte[] frame = DiscordRichPresence.EncodeFrame(1, "{\"a\":\"ñ\"}");
        Assert.Equal(1, BinaryPrimitives.ReadInt32LittleEndian(frame));
        int length = BinaryPrimitives.ReadInt32LittleEndian(frame.AsSpan(4));
        Assert.Equal(frame.Length - 8, length);
        Assert.Equal("{\"a\":\"ñ\"}", Encoding.UTF8.GetString(frame, 8, length));
    }

    [Fact]
    public void DiscordActivity_JsonHasExpectedShape_AndSanitizesButtons()
    {
        var start = DateTimeOffset.FromUnixTimeSeconds(1_764_800_000);
        string json = DiscordRichPresence.BuildSetActivity(new DiscordActivity
        {
            Details = "Gestionando 5 cuentas de Roblox",
            State = new string('x', 200),
            Start = start,
            LargeImageKey = "logo",
            LargeImageText = "Roblox Manager Ultimate",
            Buttons = new[]
            {
                new DiscordButton("Descargar la app", "https://example.com/download"),
                new DiscordButton("Inseguro", "http://example.com"),
                new DiscordButton("Otro", "https://example.com/2"),
                new DiscordButton("Tercero", "https://example.com/3"),
            },
        }, pid: 4242, nonce: "n1");

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        Assert.Equal("SET_ACTIVITY", root.GetProperty("cmd").GetString());
        Assert.Equal("n1", root.GetProperty("nonce").GetString());
        var args = root.GetProperty("args");
        Assert.Equal(4242, args.GetProperty("pid").GetInt32());
        var activity = args.GetProperty("activity");
        Assert.Equal("Gestionando 5 cuentas de Roblox", activity.GetProperty("details").GetString());
        Assert.Equal(128, activity.GetProperty("state").GetString()!.Length); // Discord limit
        Assert.Equal(1_764_800_000, activity.GetProperty("timestamps").GetProperty("start").GetInt64());
        Assert.Equal("logo", activity.GetProperty("assets").GetProperty("large_image").GetString());
        var buttons = activity.GetProperty("buttons").EnumerateArray().ToList();
        Assert.Equal(2, buttons.Count); // max 2, https only
        Assert.All(buttons, b => Assert.StartsWith("https://", b.GetProperty("url").GetString()));

        string clear = DiscordRichPresence.BuildSetActivity(null, 1, "n2");
        Assert.Equal(JsonValueKind.Null, JsonDocument.Parse(clear).RootElement.GetProperty("args").GetProperty("activity").ValueKind);
    }

    [Fact]
    public void DiscordClient_WithoutApplicationId_ReportsIt_AndDisposesCleanly()
    {
        using var rpc = new DiscordRichPresence(string.Empty);
        rpc.SetActivity(new DiscordActivity { Details = "x" });
        Thread.Sleep(300);
        Assert.False(rpc.IsConnected);
        Assert.Contains("Application ID", rpc.Status);
    }

    public void Dispose()
    {
        AppDatabase.ClearPools();
        try
        {
            Directory.Delete(_dir, true);
        }
        catch (IOException)
        {
        }
    }
}
