using System.Runtime.InteropServices;

namespace RobloxManager.Core.Native;

/// <summary>Performance Data Helper (pdh.dll) interop used for the Windows GPU counters.</summary>
internal static class PdhNative
{
    public const uint PDH_FMT_LARGE = 0x00000400;
    public const uint PDH_FMT_DOUBLE = 0x00000200;
    public const uint PDH_FMT_NOCAP100 = 0x00008000;

    public const uint PDH_CSTATUS_VALID_DATA = 0x00000000;
    public const uint PDH_CSTATUS_NEW_DATA = 0x00000001;
    public const uint PDH_MORE_DATA = 0x800007D2;

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    public static extern uint PdhOpenQueryW(string? dataSource, IntPtr userData, out SafePdhQueryHandle query);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    public static extern uint PdhAddEnglishCounterW(SafePdhQueryHandle query, string fullCounterPath, IntPtr userData, out IntPtr counter);

    [DllImport("pdh.dll")]
    public static extern uint PdhCollectQueryData(SafePdhQueryHandle query);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    public static extern uint PdhGetFormattedCounterArrayW(IntPtr counter, uint format, ref uint bufferSize, out uint itemCount, IntPtr itemBuffer);

    [DllImport("pdh.dll")]
    public static extern uint PdhCloseQuery(IntPtr query);

    [StructLayout(LayoutKind.Explicit)]
    public struct PDH_FMT_COUNTERVALUE_DOUBLE
    {
        [FieldOffset(0)] public uint CStatus;
        [FieldOffset(8)] public double Value;
    }

    [DllImport("pdh.dll")]
    public static extern uint PdhGetFormattedCounterValue(IntPtr counter, uint format, out uint type, out PDH_FMT_COUNTERVALUE_DOUBLE value);

    /// <summary>Reads a single-instance counter as double; 0 when unavailable.</summary>
    public static double ReadSingle(IntPtr counter)
    {
        if (counter == IntPtr.Zero)
        {
            return 0;
        }

        uint status = PdhGetFormattedCounterValue(counter, PDH_FMT_DOUBLE | PDH_FMT_NOCAP100, out _, out var value);
        return status == 0 && (value.CStatus == PDH_CSTATUS_VALID_DATA || value.CStatus == PDH_CSTATUS_NEW_DATA) ? value.Value : 0;
    }

    /// <summary>
    /// Reads a wildcard counter as instance-name → value. Layout of PDH_FMT_COUNTERVALUE_ITEM_W on x64:
    /// [0] LPWSTR szName, [8] DWORD CStatus (+4 pad), [16] 8-byte union (double / LONGLONG).
    /// </summary>
    public static Dictionary<string, double> ReadCounterArray(IntPtr counter, bool asLarge)
    {
        var result = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        uint format = asLarge ? PDH_FMT_LARGE : (PDH_FMT_DOUBLE | PDH_FMT_NOCAP100);

        for (int attempt = 0; attempt < 3; attempt++)
        {
            uint size = 0;
            uint status = PdhGetFormattedCounterArrayW(counter, format, ref size, out _, IntPtr.Zero);
            if (status != PDH_MORE_DATA || size == 0)
            {
                return result; // no instances or no data yet
            }

            IntPtr buffer = Marshal.AllocHGlobal((int)size);
            try
            {
                status = PdhGetFormattedCounterArrayW(counter, format, ref size, out uint count, buffer);
                if (status == PDH_MORE_DATA)
                {
                    continue; // instance set grew between calls, retry
                }

                if (status != 0)
                {
                    return result;
                }

                const int itemSize = 24;
                for (int i = 0; i < count; i++)
                {
                    IntPtr item = buffer + (i * itemSize);
                    string? name = Marshal.PtrToStringUni(Marshal.ReadIntPtr(item));
                    uint cstatus = (uint)Marshal.ReadInt32(item, 8);
                    if (name is null || (cstatus != PDH_CSTATUS_VALID_DATA && cstatus != PDH_CSTATUS_NEW_DATA))
                    {
                        continue;
                    }

                    long raw = Marshal.ReadInt64(item, 16);
                    double value = asLarge ? raw : BitConverter.Int64BitsToDouble(raw);
                    result[name] = result.TryGetValue(name, out double existing) ? existing + value : value;
                }

                return result;
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }

        return result;
    }
}
