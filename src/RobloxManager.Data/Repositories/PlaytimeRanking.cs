using RobloxManager.Core.Models;

namespace RobloxManager.Data.Repositories;

/// <summary>One line of the playtime ranking. <see cref="AccountId"/> is null for an account that was removed from the manager.</summary>
public sealed record PlaytimeEntry(long? AccountId, string Title, string Username, string? AvatarPath, long Total, long Recent, DateOnly? LastPlayed);

public static class PlaytimeRanking
{
    /// <summary>
    /// Combines the hours of the current accounts with those of removed accounts (hours are permanent). A removed account
    /// whose Roblox user was added again is merged into the new entry; the rest keep their own line, marked as removed.
    /// </summary>
    public static List<PlaytimeEntry> Build(
        IReadOnlyList<Account> accounts,
        IReadOnlyList<RemovedPlaytimeAccount> removed,
        IReadOnlyDictionary<long, AccountPlaytime> summary,
        IReadOnlyDictionary<long, long> pending)
    {
        var activeByUser = accounts.Where(a => a.RobloxUserId is not null).GroupBy(a => a.RobloxUserId!.Value).ToDictionary(g => g.Key, g => g.First().Id);
        var extraIds = new Dictionary<long, List<long>>(); // active account id -> removed account ids merged into it
        var orphanGroups = new Dictionary<string, List<RemovedPlaytimeAccount>>();
        foreach (var r in removed)
        {
            if (r.RobloxUserId is { } uid && activeByUser.TryGetValue(uid, out var activeId))
            {
                (extraIds.TryGetValue(activeId, out var list) ? list : extraIds[activeId] = new List<long>()).Add(r.AccountId);
            }
            else
            {
                string key = r.RobloxUserId is { } u ? $"u{u}" : $"a{r.AccountId}";
                (orphanGroups.TryGetValue(key, out var list) ? list : orphanGroups[key] = new List<RemovedPlaytimeAccount>()).Add(r);
            }
        }

        (long Total, long Recent, DateOnly? Last) Sum(IEnumerable<long> ids)
        {
            long total = 0, recent = 0;
            DateOnly? last = null;
            foreach (long id in ids)
            {
                long extra = pending.GetValueOrDefault(id);
                if (summary.TryGetValue(id, out var p))
                {
                    total += p.TotalSeconds;
                    recent += p.LastTwoWeeksSeconds;
                    if (p.LastPlayed is { } d && (last is null || d > last))
                    {
                        last = d;
                    }
                }

                total += extra;
                recent += extra;
            }

            return (total, recent, last);
        }

        var entries = new List<PlaytimeEntry>();
        foreach (var a in accounts)
        {
            var ids = new List<long> { a.Id };
            if (extraIds.TryGetValue(a.Id, out var merged))
            {
                ids.AddRange(merged);
            }

            var s = Sum(ids);
            entries.Add(new PlaytimeEntry(a.Id, a.Title, a.Username, a.AvatarCachePath, s.Total, s.Recent, s.Last));
        }

        foreach (var group in orphanGroups.Values)
        {
            var s = Sum(group.Select(g => g.AccountId));
            if (s.Total <= 0)
            {
                continue;
            }

            var latest = group.OrderByDescending(g => g.AccountId).First();
            entries.Add(new PlaytimeEntry(null, latest.Title, latest.Username, null, s.Total, s.Recent, s.Last));
        }

        return entries;
    }

}
