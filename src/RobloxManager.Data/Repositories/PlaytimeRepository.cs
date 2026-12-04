using System.Globalization;

namespace RobloxManager.Data.Repositories;

public sealed record AccountPlaytime(long AccountId, long TotalSeconds, long LastTwoWeeksSeconds, DateOnly? LastPlayed);

public sealed record RemovedPlaytimeAccount(long AccountId, long? RobloxUserId, string Username, string? DisplayName, string? Alias)
{
    public string Title => string.IsNullOrWhiteSpace(Alias) ? (string.IsNullOrWhiteSpace(DisplayName) ? Username : DisplayName!) : Alias!;
}

/// <summary>Playtime: seconds played per account and local day. Permanent: rows are never deleted or reduced (enforced by triggers, migration v8).</summary>
public sealed class PlaytimeRepository(AppDatabase db)
{
    public static string DayKey(DateTime local) => local.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>Adds played seconds (one transaction for several accounts).</summary>
    public void Add(IReadOnlyDictionary<long, long> secondsByAccount, DateTime local)
    {
        if (secondsByAccount.Count == 0)
        {
            return;
        }

        using var c = db.Open();
        using var tx = c.BeginTransaction();
        foreach (var (accountId, seconds) in secondsByAccount)
        {
            if (seconds <= 0)
            {
                continue;
            }

            c.Execute("""
                INSERT INTO Playtime (AccountId, Day, Seconds) SELECT $a, $d, $s WHERE EXISTS (SELECT 1 FROM Accounts WHERE Id = $a)
                ON CONFLICT (AccountId, Day) DO UPDATE SET Seconds = Seconds + $s
                """, tx, ("$a", accountId), ("$d", DayKey(local)), ("$s", seconds));
        }

        tx.Commit();
    }

    public List<AccountPlaytime> GetSummary(DateTime todayLocal)
    {
        string since = DayKey(todayLocal.Date.AddDays(-13));
        using var c = db.Open();
        return c.Query("""
            SELECT AccountId, SUM(Seconds) AS Total,
                   SUM(CASE WHEN Day >= $since THEN Seconds ELSE 0 END) AS Recent,
                   MAX(Day) AS LastDay
            FROM Playtime GROUP BY AccountId
            """, r => new AccountPlaytime(
                r.GetInt64(0), r.GetInt64(1), r.GetInt64(2),
                DateOnly.TryParseExact(r.GetString(3), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null),
            ("$since", since));
    }

    /// <summary>Accounts removed from the manager whose hours are kept (name archived when they were deleted).</summary>
    public List<RemovedPlaytimeAccount> GetRemovedAccounts()
    {
        using var c = db.Open();
        return c.Query(
            "SELECT AccountId, RobloxUserId, Username, DisplayName, Alias FROM RemovedAccounts",
            r => new RemovedPlaytimeAccount(
                r.GetInt64(0),
                r.IsDBNull(1) ? null : r.GetInt64(1),
                r.GetString(2),
                r.IsDBNull(3) ? null : r.GetString(3),
                r.IsDBNull(4) ? null : r.GetString(4)));
    }

    /// <summary>Total seconds per day for the last <paramref name="days"/> days (all accounts), oldest first.</summary>
    public List<(DateOnly Day, long Seconds)> GetDaily(DateTime todayLocal, int days)
    {
        string since = DayKey(todayLocal.Date.AddDays(-(days - 1)));
        using var c = db.Open();
        var rows = c.Query("SELECT Day, SUM(Seconds) FROM Playtime WHERE Day >= $since GROUP BY Day", r => (r.GetString(0), r.GetInt64(1)), ("$since", since))
            .ToDictionary(x => x.Item1, x => x.Item2);
        return Enumerable.Range(0, days)
            .Select(i => todayLocal.Date.AddDays(-(days - 1) + i))
            .Select(d => (DateOnly.FromDateTime(d), rows.GetValueOrDefault(DayKey(d))))
            .ToList();
    }
}
