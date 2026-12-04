using System.Runtime.InteropServices;

namespace RobloxManager.Core.Native;

/// <summary>
/// Minimal DXGI interop through raw COM vtables (no extra dependencies).
/// IDXGIFactory1 vtable: IUnknown(0-2) IDXGIObject(3-6) IDXGIFactory(7-11) EnumAdapters1=12.
/// IDXGIAdapter1 vtable: IUnknown(0-2) IDXGIObject(3-6) IDXGIAdapter(7-9) GetDesc1=10.
/// </summary>
internal static unsafe class DxgiNative
{
    private const uint DXGI_ADAPTER_FLAG_SOFTWARE = 2;
    private static readonly Guid IID_IDXGIFactory1 = new("770aae78-f26f-4dba-a829-253c83d1b387");

    [DllImport("dxgi.dll")]
    private static extern int CreateDXGIFactory1(in Guid riid, out IntPtr factory);

    [StructLayout(LayoutKind.Sequential)]
    private struct DXGI_ADAPTER_DESC1
    {
        public fixed char Description[128];
        public uint VendorId;
        public uint DeviceId;
        public uint SubSysId;
        public uint Revision;
        public nuint DedicatedVideoMemory;
        public nuint DedicatedSystemMemory;
        public nuint SharedSystemMemory;
        public uint LuidLowPart;
        public int LuidHighPart;
        public uint Flags;
    }

    public sealed record DxgiAdapter(
        string Description,
        uint VendorId,
        uint DeviceId,
        long DedicatedVideoMemory,
        long SharedSystemMemory,
        uint LuidLowPart,
        int LuidHighPart)
    {
        /// <summary>LUID in the format used by the Windows GPU performance counters: 0xHHHHHHHH_0xLLLLLLLL.</summary>
        public string LuidKey => $"0x{LuidHighPart:X8}_0x{LuidLowPart:X8}";
    }

    public static List<DxgiAdapter> EnumerateHardwareAdapters()
    {
        var list = new List<DxgiAdapter>();
        int hr = CreateDXGIFactory1(IID_IDXGIFactory1, out IntPtr factory);
        if (hr < 0 || factory == IntPtr.Zero)
        {
            return list;
        }

        try
        {
            void** factoryVtbl = *(void***)factory;
            var enumAdapters1 = (delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)factoryVtbl[12];

            for (uint index = 0; index < 32; index++)
            {
                IntPtr adapter;
                hr = enumAdapters1(factory, index, &adapter);
                if (hr < 0 || adapter == IntPtr.Zero)
                {
                    break; // DXGI_ERROR_NOT_FOUND ends the enumeration
                }

                try
                {
                    void** adapterVtbl = *(void***)adapter;
                    var getDesc1 = (delegate* unmanaged[Stdcall]<IntPtr, DXGI_ADAPTER_DESC1*, int>)adapterVtbl[10];
                    DXGI_ADAPTER_DESC1 desc;
                    if (getDesc1(adapter, &desc) >= 0 && (desc.Flags & DXGI_ADAPTER_FLAG_SOFTWARE) == 0)
                    {
                        string name = new string(desc.Description).TrimEnd('\0');
                        list.Add(new DxgiAdapter(
                            name,
                            desc.VendorId,
                            desc.DeviceId,
                            (long)desc.DedicatedVideoMemory,
                            (long)desc.SharedSystemMemory,
                            desc.LuidLowPart,
                            desc.LuidHighPart));
                    }
                }
                finally
                {
                    Marshal.Release(adapter);
                }
            }
        }
        finally
        {
            Marshal.Release(factory);
        }

        return list;
    }
}
