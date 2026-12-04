using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace RobloxManager.Core.Gpu;

/// <summary>
/// Optional NVIDIA adapter using NVML (nvml.dll, installed with the NVIDIA driver). Loaded dynamically:
/// if the DLL is missing nothing happens and <see cref="IsAvailable"/> is false.
/// </summary>
public sealed unsafe class NvmlProvider : IGpuVendorProvider
{
    private const int NVML_SUCCESS = 0;
    private const int NVML_TEMPERATURE_GPU = 0;

    [StructLayout(LayoutKind.Sequential)]
    private struct NvmlUtilization
    {
        public uint Gpu;
        public uint Memory;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NvmlMemory
    {
        public ulong Total;
        public ulong Free;
        public ulong Used;
    }

    private readonly ILogger _logger;
    private readonly IntPtr _library;
    private readonly List<(IntPtr Handle, string Name)> _devices = new();
    private readonly delegate* unmanaged[Cdecl]<int> _shutdown;
    private readonly delegate* unmanaged[Cdecl]<IntPtr, int, uint*, int> _getTemperature;
    private readonly delegate* unmanaged[Cdecl]<IntPtr, uint*, int> _getPower;
    private readonly delegate* unmanaged[Cdecl]<IntPtr, NvmlUtilization*, int> _getUtilization;
    private readonly delegate* unmanaged[Cdecl]<IntPtr, NvmlMemory*, int> _getMemory;
    private bool _disposed;

    public NvmlProvider(ILogger? logger = null)
    {
        _logger = logger ?? NullLogger.Instance;
        if (!TryLoad(out _library))
        {
            return;
        }

        try
        {
            var init = (delegate* unmanaged[Cdecl]<int>)Export("nvmlInit_v2");
            var getCount = (delegate* unmanaged[Cdecl]<uint*, int>)Export("nvmlDeviceGetCount_v2");
            var getHandle = (delegate* unmanaged[Cdecl]<uint, IntPtr*, int>)Export("nvmlDeviceGetHandleByIndex_v2");
            var getName = (delegate* unmanaged[Cdecl]<IntPtr, byte*, uint, int>)Export("nvmlDeviceGetName");
            _shutdown = (delegate* unmanaged[Cdecl]<int>)Export("nvmlShutdown");
            _getTemperature = (delegate* unmanaged[Cdecl]<IntPtr, int, uint*, int>)Export("nvmlDeviceGetTemperature");
            _getPower = (delegate* unmanaged[Cdecl]<IntPtr, uint*, int>)Export("nvmlDeviceGetPowerUsage");
            _getUtilization = (delegate* unmanaged[Cdecl]<IntPtr, NvmlUtilization*, int>)Export("nvmlDeviceGetUtilizationRates");
            _getMemory = (delegate* unmanaged[Cdecl]<IntPtr, NvmlMemory*, int>)Export("nvmlDeviceGetMemoryInfo");

            if (init() != NVML_SUCCESS)
            {
                NativeLibrary.Free(_library);
                _library = IntPtr.Zero;
                return;
            }

            uint count = 0;
            if (getCount(&count) == NVML_SUCCESS)
            {
                byte* nameBuffer = stackalloc byte[96];
                for (uint i = 0; i < count; i++)
                {
                    IntPtr device;
                    if (getHandle(i, &device) != NVML_SUCCESS)
                    {
                        continue;
                    }

                    string name = getName(device, nameBuffer, 96) == NVML_SUCCESS
                        ? Marshal.PtrToStringUTF8((IntPtr)nameBuffer) ?? "NVIDIA GPU"
                        : "NVIDIA GPU";
                    _devices.Add((device, name));
                }
            }

            _logger.LogInformation("NVML disponible: {Count} GPU(s) NVIDIA", _devices.Count);
        }
        catch (EntryPointNotFoundException ex)
        {
            _logger.LogWarning("NVML incompatible: {Message}", ex.Message);
            NativeLibrary.Free(_library);
            _library = IntPtr.Zero;
        }
    }

    public string Name => "NVIDIA NVML";

    public bool IsAvailable => _library != IntPtr.Zero && _devices.Count > 0 && !_disposed;

    public IReadOnlyList<VendorGpuReading> Read()
    {
        if (!IsAvailable)
        {
            return Array.Empty<VendorGpuReading>();
        }

        var list = new List<VendorGpuReading>(_devices.Count);
        foreach (var (device, name) in _devices)
        {
            uint temp = 0, power = 0;
            NvmlUtilization util;
            NvmlMemory mem;
            bool hasTemp = _getTemperature(device, NVML_TEMPERATURE_GPU, &temp) == NVML_SUCCESS;
            bool hasPower = _getPower(device, &power) == NVML_SUCCESS;
            bool hasUtil = _getUtilization(device, &util) == NVML_SUCCESS;
            bool hasMem = _getMemory(device, &mem) == NVML_SUCCESS;

            list.Add(new VendorGpuReading
            {
                Name = name,
                TemperatureC = hasTemp ? temp : null,
                PowerWatts = hasPower ? power / 1000.0 : null,
                UtilizationPercent = hasUtil ? util.Gpu : null,
                MemoryUsedBytes = hasMem ? (long)mem.Used : null,
                MemoryTotalBytes = hasMem ? (long)mem.Total : null,
            });
        }

        return list;
    }

    private IntPtr Export(string name) => NativeLibrary.GetExport(_library, name);

    private static bool TryLoad(out IntPtr library)
    {
        string system = Path.Combine(Environment.SystemDirectory, "nvml.dll");
        string nvsmi = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "NVIDIA Corporation", "NVSMI", "nvml.dll");
        foreach (string candidate in new[] { system, nvsmi })
        {
            if (File.Exists(candidate) && NativeLibrary.TryLoad(candidate, out library))
            {
                return true;
            }
        }

        library = IntPtr.Zero;
        return false;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_library != IntPtr.Zero)
        {
            try
            {
                _shutdown();
            }
            finally
            {
                NativeLibrary.Free(_library);
            }
        }
    }
}
