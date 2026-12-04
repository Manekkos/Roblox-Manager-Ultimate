using Microsoft.Win32.SafeHandles;

namespace RobloxManager.Core.Native;

/// <summary>Owns a Job Object handle. Closing the last handle does NOT kill member processes
/// (KILL_ON_JOB_CLOSE is never set by this application).</summary>
internal sealed class SafeJobHandle : SafeHandleZeroOrMinusOneIsInvalid
{
    public SafeJobHandle() : base(true) { }

    protected override bool ReleaseHandle() => NativeMethods.CloseHandle(handle);
}

/// <summary>Owns a Toolhelp32 snapshot handle.</summary>
internal sealed class SafeSnapshotHandle : SafeHandleZeroOrMinusOneIsInvalid
{
    public SafeSnapshotHandle() : base(true) { }

    protected override bool ReleaseHandle() => NativeMethods.CloseHandle(handle);
}

/// <summary>Owns a PDH query handle (counters are released with the query).</summary>
internal sealed class SafePdhQueryHandle : SafeHandleZeroOrMinusOneIsInvalid
{
    public SafePdhQueryHandle() : base(true) { }

    protected override bool ReleaseHandle() => PdhNative.PdhCloseQuery(handle) == 0;
}
