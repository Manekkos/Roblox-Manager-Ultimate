namespace RobloxManager.Core.Processes;

/// <summary>Order in which the anti-AFK visits the Roblox windows.</summary>
public static class AntiAfkPlanner
{
    /// <summary>Shortest and longest pause between rounds (Roblox disconnects after 20 minutes without input).</summary>
    public const int MinIntervalSeconds = 30;
    public const int MaxIntervalSeconds = 18 * 60;

    public static int ClampInterval(int seconds) => Math.Clamp(seconds, MinIntervalSeconds, MaxIntervalSeconds);

    /// <summary>
    /// Windows in the same order as the Accounts page (<paramref name="accountOrder"/>); several windows of the same
    /// account by start time; windows without an account go last, oldest first. Items without a window are skipped.
    /// </summary>
    public static List<T> Order<T>(IReadOnlyList<long> accountOrder, IEnumerable<T> items, Func<T, long?> accountOf,
        Func<T, DateTime> startedAt, Func<T, bool> hasWindow)
    {
        var position = new Dictionary<long, int>();
        for (int i = 0; i < accountOrder.Count; i++)
        {
            position.TryAdd(accountOrder[i], i);
        }

        return items
            .Where(hasWindow)
            .OrderBy(i => accountOf(i) is { } id && position.TryGetValue(id, out int p) ? p : int.MaxValue)
            .ThenBy(startedAt)
            .ToList();
    }
}
