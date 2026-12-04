using System.Globalization;

namespace RobloxManager.Core.Accounts;

public enum JoinKind
{
    /// <summary>Any public server of the place.</summary>
    Place,

    /// <summary>A specific server (JobId).</summary>
    Server,

    /// <summary>A private server (link code).</summary>
    PrivateServer,
}

public sealed record JoinTarget(long PlaceId, JoinKind Kind = JoinKind.Place, string? ServerJobId = null, string? PrivateLinkCode = null);

/// <summary>
/// Builds the roblox-player: URI the official website uses to start the installed client with an authentication
/// ticket (the client signs in with that ticket, so each launch can use a different saved account).
/// </summary>
public static class RobloxLaunchUri
{
    public static string BuildPlay(string ticket, JoinTarget target, DateTimeOffset now, long browserTrackerId, string locale = "es_es")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ticket);
        if (target.PlaceId <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(target), L.T("Place ID no válido."));
        }

        string tracker = browserTrackerId.ToString(CultureInfo.InvariantCulture);
        string place = target.PlaceId.ToString(CultureInfo.InvariantCulture);
        string launcher = target.Kind switch
        {
            JoinKind.Server when !string.IsNullOrWhiteSpace(target.ServerJobId) =>
                $"https://www.roblox.com/Game/PlaceLauncher.ashx?request=RequestGameJob&browserTrackerId={tracker}&placeId={place}&gameId={Uri.EscapeDataString(target.ServerJobId!.Trim())}&isPlayTogetherGame=false",
            JoinKind.PrivateServer when !string.IsNullOrWhiteSpace(target.PrivateLinkCode) =>
                $"https://www.roblox.com/Game/PlaceLauncher.ashx?request=RequestPrivateGame&browserTrackerId={tracker}&placeId={place}&linkCode={Uri.EscapeDataString(target.PrivateLinkCode!.Trim())}",
            _ =>
                $"https://www.roblox.com/Game/PlaceLauncher.ashx?request=RequestGame&browserTrackerId={tracker}&placeId={place}&isPlayTogetherGame=false",
        };

        return "roblox-player:1+launchmode:play" +
               $"+gameinfo:{ticket}" +
               $"+launchtime:{now.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture)}" +
               $"+placelauncherurl:{Uri.EscapeDataString(launcher)}" +
               $"+browsertrackerid:{tracker}" +
               $"+robloxLocale:{locale}+gameLocale:{locale}+channel:+LaunchExp:InApp";
    }

    /// <summary>Opens the Roblox app (home screen) signed in with the ticket's account, without joining a game.</summary>
    public static string BuildApp(string ticket, DateTimeOffset now, long browserTrackerId, string locale = "es_es")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ticket);
        string tracker = browserTrackerId.ToString(CultureInfo.InvariantCulture);
        return "roblox-player:1+launchmode:app" +
               $"+gameinfo:{ticket}" +
               $"+launchtime:{now.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture)}" +
               $"+browsertrackerid:{tracker}" +
               $"+robloxLocale:{locale}+gameLocale:{locale}+channel:+LaunchExp:InApp";
    }

    /// <summary>
    /// Accepts what users usually paste: a place id ("920587237"), a game link
    /// ("https://www.roblox.com/games/920587237/Adopt-Me"), or a private-server link with privateServerLinkCode=…
    /// An optional server JobId (GUID) selects a specific public server.
    /// </summary>
    public static JoinTarget? TryParseTarget(string? text, string? jobId = null)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        text = text.Trim();
        long placeId;
        string? linkCode = null;
        if (long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out placeId))
        {
            // plain id
        }
        else if (Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.Host.EndsWith("roblox.com", StringComparison.OrdinalIgnoreCase))
        {
            var segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
            int idx = Array.FindIndex(segments, s => s.Equals("games", StringComparison.OrdinalIgnoreCase));
            if (idx < 0 || idx + 1 >= segments.Length || !long.TryParse(segments[idx + 1], NumberStyles.None, CultureInfo.InvariantCulture, out placeId))
            {
                return null;
            }

            foreach (string pair in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var kv = pair.Split('=', 2);
                if (kv.Length == 2 && kv[0].Equals("privateServerLinkCode", StringComparison.OrdinalIgnoreCase))
                {
                    linkCode = Uri.UnescapeDataString(kv[1]);
                }
            }
        }
        else
        {
            return null;
        }

        if (placeId <= 0)
        {
            return null;
        }

        if (linkCode is not null)
        {
            return new JoinTarget(placeId, JoinKind.PrivateServer, PrivateLinkCode: linkCode);
        }

        return Guid.TryParse(jobId?.Trim(), out _)
            ? new JoinTarget(placeId, JoinKind.Server, ServerJobId: jobId!.Trim())
            : new JoinTarget(placeId);
    }

    public static long NewBrowserTrackerId() => Random.Shared.NextInt64(100_000_000_000, 999_999_999_999);
}
