using System.Runtime.InteropServices;

namespace RobloxManager.Core.Processes;

/// <summary>A connected monitor.</summary>
/// <param name="Id">Stable identifier (device path of the physical monitor; the GDI name when Windows gives none).</param>
/// <param name="Number">1, 2, 3… in the order of Windows' display names.</param>
/// <param name="Name">Model name reported by the monitor ("" when it reports none, e.g. some laptop panels).</param>
/// <param name="Bounds">Whole screen, in physical pixels (Width × Height is the resolution in use).</param>
/// <param name="WorkArea">Screen minus the taskbar, in physical pixels.</param>
/// <param name="RefreshRate">Hz, 0 when unknown.</param>
public sealed record ScreenMonitor(string Id, int Number, string Name, ScreenRect Bounds, ScreenRect WorkArea, bool IsPrimary, int RefreshRate);

/// <summary>Lists the connected monitors (EnumDisplayMonitors for the geometry, QueryDisplayConfig for the model names).</summary>
public static class ScreenMonitors
{
    public static IReadOnlyList<ScreenMonitor> All()
    {
        var found = new List<(string Device, ScreenRect Bounds, ScreenRect Work, bool Primary)>();
        MonitorEnumProc callback = (IntPtr monitor, IntPtr _, IntPtr _, IntPtr _) =>
        {
            var info = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>(), szDevice = string.Empty };
            if (GetMonitorInfo(monitor, ref info))
            {
                found.Add((info.szDevice, info.rcMonitor.ToRect(), info.rcWork.ToRect(), (info.dwFlags & MONITORINFOF_PRIMARY) != 0));
            }

            return true;
        };
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, callback, IntPtr.Zero);
        GC.KeepAlive(callback);

        var targets = Targets();
        return found
            .OrderBy(m => DeviceNumber(m.Device))
            .ThenBy(m => m.Device, StringComparer.OrdinalIgnoreCase)
            .Select((m, index) =>
            {
                targets.TryGetValue(m.Device, out var target);
                string id = string.IsNullOrEmpty(target.Path) ? m.Device : target.Path;
                return new ScreenMonitor(id, index + 1, target.Name ?? string.Empty, m.Bounds, m.Work, m.Primary, RefreshRateOf(m.Device));
            })
            .ToList();
    }

    /// <summary>The monitor with that id, or null when none is chosen ("") or it is not connected now.</summary>
    public static ScreenMonitor? Find(IReadOnlyList<ScreenMonitor> monitors, string? id) =>
        string.IsNullOrEmpty(id) ? null : monitors.FirstOrDefault(m => string.Equals(m.Id, id, StringComparison.OrdinalIgnoreCase));

    /// <summary>"\\.\DISPLAY12" → 12.</summary>
    internal static int DeviceNumber(string device)
    {
        int start = device.Length;
        while (start > 0 && char.IsAsciiDigit(device[start - 1]))
        {
            start--;
        }

        return int.TryParse(device.AsSpan(start), out int number) ? number : int.MaxValue;
    }

    private static int RefreshRateOf(string device)
    {
        var mode = new DEVMODE { dmSize = (ushort)Marshal.SizeOf<DEVMODE>() };
        // 0 and 1 mean "the hardware's default rate".
        return EnumDisplaySettings(device, ENUM_CURRENT_SETTINGS, ref mode) && mode.dmDisplayFrequency > 1 ? (int)mode.dmDisplayFrequency : 0;
    }

    /// <summary>GDI display name → model name and device path of the physical monitor. Empty if Windows can't tell.</summary>
    private static Dictionary<string, (string Name, string Path)> Targets()
    {
        var result = new Dictionary<string, (string, string)>(StringComparer.OrdinalIgnoreCase);
        for (int attempt = 0; attempt < 3; attempt++) // the topology can change between the two calls
        {
            if (GetDisplayConfigBufferSizes(QDC_ONLY_ACTIVE_PATHS, out uint pathCount, out uint modeCount) != 0)
            {
                return result;
            }

            var paths = new DISPLAYCONFIG_PATH_INFO[pathCount];
            var modes = new DISPLAYCONFIG_MODE_INFO[modeCount];
            int error = QueryDisplayConfig(QDC_ONLY_ACTIVE_PATHS, ref pathCount, paths, ref modeCount, modes, IntPtr.Zero);
            if (error == ERROR_INSUFFICIENT_BUFFER)
            {
                continue;
            }

            if (error != 0)
            {
                return result;
            }

            for (int i = 0; i < pathCount; i++)
            {
                var source = new DISPLAYCONFIG_SOURCE_DEVICE_NAME
                {
                    header = new() { type = 1, size = (uint)Marshal.SizeOf<DISPLAYCONFIG_SOURCE_DEVICE_NAME>(), adapterId = paths[i].sourceAdapterId, id = paths[i].sourceId },
                };
                var target = new DISPLAYCONFIG_TARGET_DEVICE_NAME
                {
                    header = new() { type = 2, size = (uint)Marshal.SizeOf<DISPLAYCONFIG_TARGET_DEVICE_NAME>(), adapterId = paths[i].targetAdapterId, id = paths[i].targetId },
                };
                if (DisplayConfigGetDeviceInfo(ref source) == 0 && DisplayConfigGetDeviceInfo(ref target) == 0)
                {
                    // Mirrored monitors share a source: the first one names it.
                    result.TryAdd(source.viewGdiDeviceName, (target.monitorFriendlyDeviceName.Trim(), target.monitorDevicePath));
                }
            }

            return result;
        }

        return result;
    }

    private const uint MONITORINFOF_PRIMARY = 1;
    private const int ENUM_CURRENT_SETTINGS = -1;
    private const uint QDC_ONLY_ACTIVE_PATHS = 2;
    private const int ERROR_INSUFFICIENT_BUFFER = 122;

    private delegate bool MonitorEnumProc(IntPtr monitor, IntPtr hdc, IntPtr rect, IntPtr data);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left, Top, Right, Bottom;

        public readonly ScreenRect ToRect() => new(Left, Top, Right - Left, Bottom - Top);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MONITORINFOEX
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szDevice;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DEVMODE
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
        public ushort dmSpecVersion, dmDriverVersion, dmSize, dmDriverExtra;
        public uint dmFields;
        public int dmPositionX, dmPositionY;
        public uint dmDisplayOrientation, dmDisplayFixedOutput;
        public short dmColor, dmDuplex, dmYResolution, dmTTOption, dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
        public ushort dmLogPixels;
        public uint dmBitsPerPel, dmPelsWidth, dmPelsHeight, dmDisplayFlags, dmDisplayFrequency;
        public uint dmICMMethod, dmICMIntent, dmMediaType, dmDitherType, dmReserved1, dmReserved2, dmPanningWidth, dmPanningHeight;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LUID
    {
        public uint LowPart;
        public int HighPart;
    }

    [StructLayout(LayoutKind.Explicit, Size = 72)]
    private struct DISPLAYCONFIG_PATH_INFO
    {
        [FieldOffset(0)] public LUID sourceAdapterId;
        [FieldOffset(8)] public uint sourceId;
        [FieldOffset(20)] public LUID targetAdapterId;
        [FieldOffset(28)] public uint targetId;
    }

    [StructLayout(LayoutKind.Explicit, Size = 64)]
    private struct DISPLAYCONFIG_MODE_INFO
    {
        [FieldOffset(0)] public uint infoType;
        [FieldOffset(16)] public ulong alignment; // the native union holds 64-bit values
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_DEVICE_INFO_HEADER
    {
        public uint type;
        public uint size;
        public LUID adapterId;
        public uint id;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DISPLAYCONFIG_SOURCE_DEVICE_NAME
    {
        public DISPLAYCONFIG_DEVICE_INFO_HEADER header;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string viewGdiDeviceName;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DISPLAYCONFIG_TARGET_DEVICE_NAME
    {
        public DISPLAYCONFIG_DEVICE_INFO_HEADER header;
        public uint flags;
        public uint outputTechnology;
        public ushort edidManufactureId;
        public ushort edidProductCodeId;
        public uint connectorInstance;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string monitorFriendlyDeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string monitorDevicePath;
    }

    [DllImport("user32.dll")] private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc callback, IntPtr data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetMonitorInfoW")]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFOEX info);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "EnumDisplaySettingsW")]
    private static extern bool EnumDisplaySettings(string device, int mode, ref DEVMODE devMode);
    [DllImport("user32.dll")] private static extern int GetDisplayConfigBufferSizes(uint flags, out uint pathCount, out uint modeCount);
    [DllImport("user32.dll")]
    private static extern int QueryDisplayConfig(uint flags, ref uint pathCount, [Out] DISPLAYCONFIG_PATH_INFO[] paths, ref uint modeCount,
        [Out] DISPLAYCONFIG_MODE_INFO[] modes, IntPtr topology);
    [DllImport("user32.dll", EntryPoint = "DisplayConfigGetDeviceInfo")]
    private static extern int DisplayConfigGetDeviceInfo(ref DISPLAYCONFIG_SOURCE_DEVICE_NAME info);
    [DllImport("user32.dll", EntryPoint = "DisplayConfigGetDeviceInfo")]
    private static extern int DisplayConfigGetDeviceInfo(ref DISPLAYCONFIG_TARGET_DEVICE_NAME info);
}
