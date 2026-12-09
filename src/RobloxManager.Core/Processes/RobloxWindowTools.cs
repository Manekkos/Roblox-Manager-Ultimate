using System.Runtime.InteropServices;

namespace RobloxManager.Core.Processes;

/// <summary>A rectangle in physical screen pixels.</summary>
public readonly record struct ScreenRect(int X, int Y, int Width, int Height);

/// <summary>
/// Window helpers for the Roblox windows the app already tracks: tile them in a grid and label each one with its account.
/// Only standard window messages (the same as dragging a window or Windows "Snap"); nothing is injected into Roblox.
/// </summary>
public static class RobloxWindowTools
{
    /// <summary>
    /// Grid for <paramref name="count"/> windows inside <paramref name="area"/>: the number of columns that gives each window the
    /// biggest 16:9 picture, filled row by row (left to right, top to bottom). Cells share the leftover pixels so the grid
    /// covers the whole area.
    /// </summary>
    public static IReadOnlyList<ScreenRect> Layout(int count, ScreenRect area)
    {
        if (count <= 0 || area.Width <= 0 || area.Height <= 0)
        {
            return Array.Empty<ScreenRect>();
        }

        int bestColumns = 1;
        double bestArea = -1;
        for (int columns = 1; columns <= count; columns++)
        {
            int rows = (count + columns - 1) / columns;
            double w = (double)area.Width / columns;
            double h = (double)area.Height / rows;
            double pictureW = Math.Min(w, h * 16 / 9);
            double pictureArea = pictureW * pictureW * 9 / 16;
            if (pictureArea > bestArea + 0.5)
            {
                bestArea = pictureArea;
                bestColumns = columns;
            }
        }

        int bestRows = (count + bestColumns - 1) / bestColumns;
        var result = new List<ScreenRect>(count);
        for (int i = 0; i < count; i++)
        {
            int row = i / bestColumns;
            int column = i % bestColumns;
            int x0 = area.X + area.Width * column / bestColumns;
            int x1 = area.X + area.Width * (column + 1) / bestColumns;
            int y0 = area.Y + area.Height * row / bestRows;
            int y1 = area.Y + area.Height * (row + 1) / bestRows;
            result.Add(new ScreenRect(x0, y0, x1 - x0, y1 - y0));
        }

        return result;
    }

    /// <summary>Work area (screen minus the taskbar) of the monitor that shows <paramref name="window"/>, in physical pixels.</summary>
    public static ScreenRect WorkAreaOf(IntPtr window)
    {
        IntPtr monitor = MonitorFromWindow(window, MONITOR_DEFAULTTOPRIMARY);
        var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (monitor != IntPtr.Zero && GetMonitorInfo(monitor, ref info))
        {
            return new ScreenRect(info.rcWork.Left, info.rcWork.Top, info.rcWork.Right - info.rcWork.Left, info.rcWork.Bottom - info.rcWork.Top);
        }

        return new ScreenRect(0, 0, 1920, 1040);
    }

    /// <summary>
    /// Restores each window (if minimized or maximized) and moves it into its cell, in the given order, without taking the focus.
    /// The invisible resize border of Windows 10/11 is compensated so the visible windows touch each other.
    /// Returns how many windows were moved.
    /// </summary>
    public static int Arrange(IReadOnlyList<IntPtr> windows, ScreenRect area)
    {
        var cells = Layout(windows.Count, area);
        int moved = 0;
        for (int i = 0; i < windows.Count; i++)
        {
            IntPtr window = windows[i];
            if (!IsWindow(window) || IsHungAppWindow(window))
            {
                continue;
            }

            if (IsIconic(window) || IsZoomed(window))
            {
                ShowWindow(window, SW_SHOWNOACTIVATE);
            }

            var cell = cells[i];
            var (left, top, right, bottom) = InvisibleBorder(window);
            if (SetWindowPos(window, IntPtr.Zero, cell.X - left, cell.Y - top, cell.Width + left + right, cell.Height + top + bottom,
                    SWP_NOZORDER | SWP_NOACTIVATE | SWP_NOOWNERZORDER))
            {
                moved++;
            }
        }

        return moved;
    }

    /// <summary>Current title of a window ("" if it has none or no longer exists).</summary>
    public static string GetTitle(IntPtr window)
    {
        int length = GetWindowTextLength(window);
        if (length <= 0)
        {
            return string.Empty;
        }

        var buffer = new char[length + 1];
        int read = GetWindowText(window, buffer, buffer.Length);
        return new string(buffer, 0, Math.Max(0, read));
    }

    /// <summary>Changes the title shown in the taskbar and Alt+Tab. Gives up after 300 ms if the window is not responding.</summary>
    public static bool SetTitle(IntPtr window, string title)
    {
        if (!IsWindow(window))
        {
            return false;
        }

        return SendMessageTimeout(window, WM_SETTEXT, IntPtr.Zero, title, SMTO_ABORTIFHUNG | SMTO_NORMAL, 300, out _) != IntPtr.Zero;
    }

    /// <summary>Title the app gives a Roblox window that belongs to an account.</summary>
    public static string TitleFor(string accountName) => $"Roblox · {accountName}";

    private static (int Left, int Top, int Right, int Bottom) InvisibleBorder(IntPtr window)
    {
        if (!GetWindowRect(window, out var outer) ||
            DwmGetWindowAttribute(window, DWMWA_EXTENDED_FRAME_BOUNDS, out var visible, Marshal.SizeOf<RECT>()) != 0)
        {
            return (0, 0, 0, 0);
        }

        static int Clamp(int v) => Math.Clamp(v, 0, 32);
        return (Clamp(visible.Left - outer.Left), Clamp(visible.Top - outer.Top), Clamp(outer.Right - visible.Right), Clamp(outer.Bottom - visible.Bottom));
    }

    private const int SW_SHOWNOACTIVATE = 4;
    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_NOOWNERZORDER = 0x0200;
    private const uint MONITOR_DEFAULTTOPRIMARY = 1;
    private const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;
    private const uint WM_SETTEXT = 0x000C;
    private const uint SMTO_NORMAL = 0x0000;
    private const uint SMTO_ABORTIFHUNG = 0x0002;

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool IsZoomed(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool IsHungAppWindow(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int cmd);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hWnd, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetMonitorInfoW")]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hWnd, int attribute, out RECT value, int size);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetWindowTextLengthW")]
    private static extern int GetWindowTextLength(IntPtr hWnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetWindowTextW")]
    private static extern int GetWindowText(IntPtr hWnd, char[] text, int max);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "SendMessageTimeoutW")]
    private static extern IntPtr SendMessageTimeout(IntPtr hWnd, uint msg, IntPtr wParam, string lParam, uint flags, uint timeout, out IntPtr result);
}
