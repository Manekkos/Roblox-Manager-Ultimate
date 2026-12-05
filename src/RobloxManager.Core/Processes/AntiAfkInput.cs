using System.Runtime.InteropServices;

namespace RobloxManager.Core.Processes;

/// <summary>What the anti-AFK sends to each Roblox window.</summary>
public enum AntiAfkAction
{
    /// <summary>Right mouse click in the middle of the window (turns the camera for an instant; does not press buttons).</summary>
    RightClick,

    /// <summary>Space bar (the character jumps once).</summary>
    Space,

    /// <summary>Several left clicks in the middle of the window (may press a game button that is right in the middle).</summary>
    LeftClicks,
}

/// <summary>
/// Real user input for the anti-AFK: Roblox only counts input that reaches its window while it is in the foreground,
/// so each window is brought to the front for a moment, receives one click/key press through SendInput (the same path
/// as a physical mouse/keyboard) and then the previous window, the cursor position and a minimized state are restored.
/// Nothing is injected into Roblox; it is the same as the user clicking the window.
/// </summary>
public static class AntiAfkInput
{
    public const int DefaultClicks = 3;
    public const int MaxClicks = 10;

    public static int ClampClicks(int clicks) => Math.Clamp(clicks, 1, MaxClicks);

    /// <summary>Milliseconds since the last keyboard/mouse input on this PC (from any program, including ours).</summary>
    public static uint MillisecondsSinceLastInput()
    {
        var info = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf<LASTINPUTINFO>() };
        return GetLastInputInfo(ref info) ? unchecked((uint)Environment.TickCount - info.dwTime) : 0;
    }

    /// <summary>Tick (Environment.TickCount) of the last keyboard/mouse input.</summary>
    public static uint LastInputTick()
    {
        var info = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf<LASTINPUTINFO>() };
        return GetLastInputInfo(ref info) ? info.dwTime : 0;
    }

    /// <summary>
    /// Brings <paramref name="window"/> to the front, sends <paramref name="action"/> and puts everything back.
    /// Returns false if the window is gone or could not be activated (nothing is sent to another window).
    /// </summary>
    /// <param name="clicks">How many left clicks for <see cref="AntiAfkAction.LeftClicks"/> (1-10).</param>
    public static bool Nudge(IntPtr window, AntiAfkAction action, int clicks = DefaultClicks)
    {
        if (window == IntPtr.Zero || !IsWindow(window))
        {
            return false;
        }

        IntPtr previous = GetForegroundWindow();
        GetCursorPos(out POINT cursor);
        bool wasMinimized = IsIconic(window);

        try
        {
            if (wasMinimized)
            {
                ShowWindow(window, SW_RESTORE);
                Thread.Sleep(250);
            }

            if (!Activate(window))
            {
                return false;
            }

            Thread.Sleep(120);
            if (GetForegroundWindow() != window)
            {
                return false; // never send the click/key to whatever else is in front
            }

            switch (action)
            {
                case AntiAfkAction.Space:
                    SendKey(SpaceScanCode);
                    break;
                default:
                    if (!GetWindowRect(window, out RECT r) || r.Right <= r.Left || r.Bottom <= r.Top)
                    {
                        return false;
                    }

                    SetCursorPos(r.Left + (r.Right - r.Left) / 2, r.Top + (r.Bottom - r.Top) / 2);
                    Thread.Sleep(40);
                    if (action == AntiAfkAction.LeftClicks)
                    {
                        int count = ClampClicks(clicks);
                        for (int i = 0; i < count; i++)
                        {
                            if (GetForegroundWindow() != window)
                            {
                                break; // the user switched windows: stop clicking
                            }

                            SendMouse(MOUSEEVENTF_LEFTDOWN);
                            Thread.Sleep(50);
                            SendMouse(MOUSEEVENTF_LEFTUP);
                            Thread.Sleep(180); // slower than a double click
                        }
                    }
                    else
                    {
                        SendMouse(MOUSEEVENTF_RIGHTDOWN);
                        Thread.Sleep(60);
                        SendMouse(MOUSEEVENTF_RIGHTUP);
                    }

                    break;
            }

            Thread.Sleep(120);
            return true;
        }
        finally
        {
            if (wasMinimized && IsWindow(window))
            {
                ShowWindow(window, SW_MINIMIZE);
            }

            SetCursorPos(cursor.X, cursor.Y);
            if (previous != IntPtr.Zero && previous != window && IsWindow(previous))
            {
                Activate(previous);
            }
        }
    }

    /// <summary>
    /// SetForegroundWindow only works for the process that produced the last input event, so a zero-distance mouse
    /// move is sent first (invisible, no click). Falls back to attaching to the foreground thread's input.
    /// </summary>
    private static bool Activate(IntPtr window)
    {
        if (GetForegroundWindow() == window)
        {
            return true;
        }

        SendMouse(MOUSEEVENTF_MOVE);
        if (SetForegroundWindow(window) && GetForegroundWindow() == window)
        {
            return true;
        }

        uint foregroundThread = GetWindowThreadProcessId(GetForegroundWindow(), out _);
        uint thisThread = GetCurrentThreadId();
        bool attached = foregroundThread != 0 && foregroundThread != thisThread && AttachThreadInput(thisThread, foregroundThread, true);
        try
        {
            BringWindowToTop(window);
            SetForegroundWindow(window);
        }
        finally
        {
            if (attached)
            {
                AttachThreadInput(thisThread, foregroundThread, false);
            }
        }

        return GetForegroundWindow() == window;
    }

    private const ushort SpaceScanCode = 0x39;

    private static void SendKey(ushort scanCode)
    {
        var down = new INPUT { type = INPUT_KEYBOARD, u = new InputUnion { ki = new KEYBDINPUT { wScan = scanCode, dwFlags = KEYEVENTF_SCANCODE } } };
        var up = new INPUT { type = INPUT_KEYBOARD, u = new InputUnion { ki = new KEYBDINPUT { wScan = scanCode, dwFlags = KEYEVENTF_SCANCODE | KEYEVENTF_KEYUP } } };
        SendInput(1, new[] { down }, Marshal.SizeOf<INPUT>());
        Thread.Sleep(70);
        SendInput(1, new[] { up }, Marshal.SizeOf<INPUT>());
    }

    private static void SendMouse(uint flags)
    {
        var input = new INPUT { type = INPUT_MOUSE, u = new InputUnion { mi = new MOUSEINPUT { dwFlags = flags } } };
        SendInput(1, new[] { input }, Marshal.SizeOf<INPUT>());
    }

    private const int SW_RESTORE = 9;
    private const int SW_MINIMIZE = 6;
    private const uint INPUT_MOUSE = 0;
    private const uint INPUT_KEYBOARD = 1;
    private const uint MOUSEEVENTF_MOVE = 0x0001;
    private const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
    private const uint MOUSEEVENTF_LEFTUP = 0x0004;
    private const uint MOUSEEVENTF_RIGHTDOWN = 0x0008;
    private const uint MOUSEEVENTF_RIGHTUP = 0x0010;
    private const uint KEYEVENTF_KEYUP = 0x0002;
    private const uint KEYEVENTF_SCANCODE = 0x0008;

    [StructLayout(LayoutKind.Sequential)]
    private struct LASTINPUTINFO
    {
        public uint cbSize;
        public uint dwTime;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        public InputUnion u;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public MOUSEINPUT mi;
        [FieldOffset(0)] public KEYBDINPUT ki;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [DllImport("user32.dll")] private static extern bool GetLastInputInfo(ref LASTINPUTINFO info);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool BringWindowToTop(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int cmd);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT point);
    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
    [DllImport("user32.dll")] private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool attach);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll", SetLastError = true)] private static extern uint SendInput(uint count, INPUT[] inputs, int size);
}
