using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace RobloxManager.Core.Processes;

public sealed record JoinInfo(long PlaceId, string JobId, DateTime AtUtc);

/// <summary>What the Roblox client's own log says about one instance (read-only; the client is never touched).</summary>
public sealed class RobloxLogState
{
    public RobloxLogState(string path) => Path = path;

    public string Path { get; }
    public long Offset { get; internal set; }
    public JoinInfo? LastJoin { get; internal set; }
    public DateTime? LastDisconnectUtc { get; internal set; }
    public string? LastDisconnectText { get; internal set; }

    /// <summary>The window got a close request (X / Alt+F4 / SC_CLOSE) — Roblox logs "DM notification received. Type 35".</summary>
    public DateTime? CloseRequestedUtc { get; internal set; }

    /// <summary>
    /// Real disconnection: a disconnect notice with no new "Joining game" within <paramref name="grace"/>.
    /// Server teleports also log "Connection lost / Disconnection Notification" but are followed by a join within ~1 s.
    /// </summary>
    public bool IsDisconnected(DateTime nowUtc, TimeSpan grace) =>
        LastDisconnectUtc is { } d &&
        (LastJoin is null || d > LastJoin.AtUtc) &&
        CloseRequestedUtc is null &&
        nowUtc - d >= grace;
}

/// <summary>Finds and incrementally parses the Roblox client log that belongs to a process.</summary>
public static partial class RobloxLogTracker
{
    public static string LogsDirectory =>
        System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Roblox", "logs");

    /// <summary>The client creates its log within a few seconds of starting: match by creation time.</summary>
    public static string? FindLogForProcess(DateTime processStartUtc, string? directory = null)
    {
        var dir = new DirectoryInfo(directory ?? LogsDirectory);
        if (!dir.Exists)
        {
            return null;
        }

        return dir.EnumerateFiles("*_Player_*_last.log")
            .Where(f => !f.Name.Contains("CrashHandler", StringComparison.OrdinalIgnoreCase))
            .Select(f => (File: f, Delta: (f.CreationTimeUtc - processStartUtc).TotalSeconds))
            .Where(x => x.Delta is > -10 and < 30)
            .OrderBy(x => Math.Abs(x.Delta))
            .Select(x => x.File.FullName)
            .FirstOrDefault();
    }

    /// <summary>The place and server (JobId) the instance started at <paramref name="processStartUtc"/> is in now, from its log.</summary>
    public static JoinInfo? ReadCurrentServer(DateTime processStartUtc)
    {
        try
        {
            if (FindLogForProcess(processStartUtc) is not { } path)
            {
                return null;
            }

            var state = new RobloxLogState(path);
            Update(state);
            return state.LastJoin;
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Reads only what was appended since the last call (the file stays shared with Roblox).</summary>
    public static void Update(RobloxLogState state)
    {
        using var stream = new FileStream(state.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (stream.Length < state.Offset)
        {
            state.Offset = 0; // rotated
        }

        // Logs can reach tens of MB: process in bounded chunks. Only complete lines are consumed;
        // a half-written last line is re-read on the next call.
        const int ChunkSize = 4 * 1024 * 1024;
        byte[] buffer = new byte[ChunkSize];
        while (state.Offset < stream.Length)
        {
            stream.Seek(state.Offset, SeekOrigin.Begin);
            int read = 0;
            while (read < buffer.Length)
            {
                int n = stream.Read(buffer, read, buffer.Length - read);
                if (n == 0)
                {
                    break;
                }

                read += n;
            }

            if (read == 0)
            {
                return;
            }

            int lastNewline = Array.LastIndexOf(buffer, (byte)'\n', read - 1);
            if (lastNewline < 0)
            {
                if (read == buffer.Length)
                {
                    state.Offset += read; // absurdly long line: skip it rather than stall forever
                    continue;
                }

                return; // incomplete trailing line
            }

            string text = Encoding.UTF8.GetString(buffer, 0, lastNewline + 1);
            foreach (string raw in text.Split('\n'))
            {
                ParseLine(state, raw.TrimEnd('\r'));
            }

            state.Offset += lastNewline + 1;
            if (read < buffer.Length)
            {
                return; // reached the end of what was written so far
            }
        }
    }

    internal static void ParseLine(RobloxLogState state, string line)
    {
        // fast reject: the client writes hundreds of thousands of mutex-wait lines
        if (line.Length < 30 || line.Contains("WndProcessCheck", StringComparison.Ordinal))
        {
            return;
        }

        DateTime at = ParseTimestamp(line);
        var join = JoinRegex().Match(line);
        if (join.Success)
        {
            state.LastJoin = new JoinInfo(long.Parse(join.Groups[2].Value, CultureInfo.InvariantCulture), join.Groups[1].Value, at);
            state.LastDisconnectUtc = null;
            state.LastDisconnectText = null;
            return;
        }

        if (line.Contains("Disconnection Notification. Reason:", StringComparison.Ordinal) ||
            line.Contains("Client has been disconnected with reason:", StringComparison.Ordinal))
        {
            state.LastDisconnectUtc = at;
            state.LastDisconnectText = line[(line.IndexOf("] ", StringComparison.Ordinal) + 2)..];
            return;
        }

        if (line.Contains("DM notification received. Type 35", StringComparison.Ordinal))
        {
            state.CloseRequestedUtc = at;
        }
    }

    private static DateTime ParseTimestamp(string line)
    {
        int comma = line.IndexOf(',');
        return comma > 0 && DateTime.TryParse(line[..comma], CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var t)
            ? t
            : DateTime.UtcNow;
    }

    [GeneratedRegex(@"! Joining game '([0-9a-fA-F-]{36})' place (\d+)")]
    private static partial Regex JoinRegex();
}
