using System.ComponentModel;
using System.Diagnostics;
using Microsoft.Win32;

namespace RobloxManager.Core.Processes;

/// <summary>
/// Opens roblox: / roblox-player: links with the Roblox client the protocol is registered to.
/// Going through the shell can show Windows' "Choose an app" dialog when the per-user choice for the protocol is
/// missing (common after Roblox updates), so the registered command is read and the client is started directly,
/// exactly as Windows would. Only Roblox's own executables are accepted; otherwise it falls back to the shell.
/// </summary>
public static class ProtocolLauncher
{
    private static readonly string[] AllowedExecutables = { "RobloxPlayerBeta.exe", "RobloxPlayerLauncher.exe" };

    public static string? GetRegisteredClient(string protocol)
    {
        foreach (var root in new[] { Registry.CurrentUser.OpenSubKey($@"Software\Classes\{protocol}\shell\open\command"), Registry.ClassesRoot.OpenSubKey($@"{protocol}\shell\open\command") })
        {
            using (root)
            {
                if (root?.GetValue(null) is not string command)
                {
                    continue;
                }

                string? exe = ParseExecutable(command);
                if (exe is not null && File.Exists(exe) &&
                    AllowedExecutables.Contains(Path.GetFileName(exe), StringComparer.OrdinalIgnoreCase))
                {
                    return exe;
                }
            }
        }

        return null;
    }

    internal static string? ParseExecutable(string command)
    {
        command = command.Trim();
        if (command.StartsWith('"'))
        {
            int end = command.IndexOf('"', 1);
            return end > 1 ? command[1..end] : null;
        }

        int exeEnd = command.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        return exeEnd > 0 ? command[..(exeEnd + 4)] : null;
    }

    /// <summary>Starts the Roblox client for the link. Returns false (with a message) if it could not be opened.</summary>
    public static (bool Success, string? Error) Open(string uri)
    {
        string protocol = uri.Split(':', 2)[0];
        string? client = GetRegisteredClient(protocol);
        try
        {
            if (client is not null)
            {
                using var _ = Process.Start(new ProcessStartInfo(client)
                {
                    UseShellExecute = false,
                    ArgumentList = { uri },
                    WorkingDirectory = Path.GetDirectoryName(client)!,
                });
            }
            else
            {
                using var _ = Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true });
            }

            return (true, null);
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            return (false, ex.Message);
        }
    }
}
