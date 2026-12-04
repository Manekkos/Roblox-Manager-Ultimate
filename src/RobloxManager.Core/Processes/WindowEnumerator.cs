using System.Text;
using RobloxManager.Core.Native;

namespace RobloxManager.Core.Processes;

public sealed record WindowInfo(IntPtr Handle, string Title, bool IsHung, bool IsMinimized);

/// <summary>Finds the main top-level window of a set of processes (one EnumWindows pass).</summary>
public static class WindowEnumerator
{
    public static Dictionary<int, WindowInfo> FindMainWindows(IReadOnlySet<int> pids)
    {
        var result = new Dictionary<int, WindowInfo>();
        if (pids.Count == 0)
        {
            return result;
        }

        NativeMethods.EnumWindowsProc callback = (hWnd, _) =>
        {
            NativeMethods.GetWindowThreadProcessId(hWnd, out uint pid);
            if (!pids.Contains((int)pid) || !NativeMethods.IsWindowVisible(hWnd) ||
                NativeMethods.GetWindow(hWnd, NativeMethods.GW_OWNER) != IntPtr.Zero)
            {
                return true;
            }

            string title = GetTitle(hWnd);
            // Prefer the window with a title (the game window is titled "Roblox").
            if (!result.TryGetValue((int)pid, out var existing) || (existing.Title.Length == 0 && title.Length > 0))
            {
                result[(int)pid] = new WindowInfo(hWnd, title, NativeMethods.IsHungAppWindow(hWnd), NativeMethods.IsIconic(hWnd));
            }

            return true;
        };

        NativeMethods.EnumWindows(callback, IntPtr.Zero);
        GC.KeepAlive(callback);
        return result;
    }

    private static string GetTitle(IntPtr hWnd)
    {
        int length = NativeMethods.GetWindowTextLength(hWnd);
        if (length <= 0)
        {
            return string.Empty;
        }

        var sb = new StringBuilder(length + 1);
        NativeMethods.GetWindowText(hWnd, sb, sb.Capacity);
        return sb.ToString();
    }

    /// <summary>PID that owns the window with the keyboard focus (0 if none).</summary>
    public static int ForegroundProcessId()
    {
        IntPtr hWnd = NativeMethods.GetForegroundWindow();
        if (hWnd == IntPtr.Zero)
        {
            return 0;
        }

        NativeMethods.GetWindowThreadProcessId(hWnd, out uint pid);
        return (int)pid;
    }

    /// <summary>Restores and brings a window to the foreground. Returns false if the window no longer exists.</summary>
    public static bool Focus(IntPtr hWnd)
    {
        if (hWnd == IntPtr.Zero || !NativeMethods.IsWindow(hWnd))
        {
            return false;
        }

        if (NativeMethods.IsIconic(hWnd))
        {
            NativeMethods.ShowWindow(hWnd, NativeMethods.SW_RESTORE);
        }

        return NativeMethods.SetForegroundWindow(hWnd);
    }
}
