using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using RobloxManager.Core.Models;

namespace RobloxManager.Core.Sync;

/// <summary>
/// Everything that roams with an app profile: settings and resource profiles. Roblox accounts and sessions are
/// deliberately NOT part of it.
/// </summary>
public sealed class PortableConfig
{
    public int FormatVersion { get; set; } = 1;
    public DateTime UpdatedUtc { get; set; }
    public string AppVersion { get; set; } = string.Empty;
    public PortableSettings Settings { get; set; } = new();
    public List<PortableProfile> Profiles { get; set; } = new();
    public string? DefaultProfileName { get; set; }
}

public sealed class PortableSettings
{
    public int RefreshIntervalMs { get; set; }
    public string TargetProcessNames { get; set; } = AppSettings.DefaultTargetProcess;
    public bool AutoApplyDefaultProfile { get; set; }
    public bool RemoveLimitsOnExit { get; set; }
    public bool HistoryEnabled { get; set; }
    public int HistoryIntervalSeconds { get; set; }
    public int HistoryRetentionDays { get; set; }
    public bool GpuMonitoringEnabled { get; set; }
    public bool FpsMonitoringEnabled { get; set; }
    public bool VendorGpuAdaptersEnabled { get; set; }
    public int MemoryWarningPercent { get; set; }
    public long? DefaultPlaceId { get; set; }
    public bool ConfirmBeforeClosingInstances { get; set; }
    public bool MultiInstanceEnabled { get; set; }
    public int LaunchDelaySeconds { get; set; }
    public bool DiscordRichPresenceEnabled { get; set; } = true;
    public bool DiscordShowStats { get; set; } = true;

    public static PortableSettings From(AppSettings s) => new()
    {
        RefreshIntervalMs = s.RefreshIntervalMs,
        TargetProcessNames = s.TargetProcessNames,
        AutoApplyDefaultProfile = s.AutoApplyDefaultProfile,
        RemoveLimitsOnExit = s.RemoveLimitsOnExit,
        HistoryEnabled = s.HistoryEnabled,
        HistoryIntervalSeconds = s.HistoryIntervalSeconds,
        HistoryRetentionDays = s.HistoryRetentionDays,
        GpuMonitoringEnabled = s.GpuMonitoringEnabled,
        FpsMonitoringEnabled = s.FpsMonitoringEnabled,
        VendorGpuAdaptersEnabled = s.VendorGpuAdaptersEnabled,
        MemoryWarningPercent = s.MemoryWarningPercent,
        DefaultPlaceId = s.DefaultPlaceId,
        ConfirmBeforeClosingInstances = s.ConfirmBeforeClosingInstances,
        MultiInstanceEnabled = s.MultiInstanceEnabled,
        LaunchDelaySeconds = s.LaunchDelaySeconds,
        DiscordRichPresenceEnabled = s.DiscordRichPresenceEnabled,
        DiscordShowStats = s.DiscordShowStats,
    };

    /// <summary>Copies the roaming values onto local settings (machine-local values such as DefaultProfileId are mapped separately).</summary>
    public void ApplyTo(AppSettings s)
    {
        s.RefreshIntervalMs = RefreshIntervalMs > 0 ? RefreshIntervalMs : s.RefreshIntervalMs;
        s.TargetProcessNames = string.IsNullOrWhiteSpace(TargetProcessNames) ? s.TargetProcessNames : TargetProcessNames;
        s.AutoApplyDefaultProfile = AutoApplyDefaultProfile;
        s.RemoveLimitsOnExit = RemoveLimitsOnExit;
        s.HistoryEnabled = HistoryEnabled;
        s.HistoryIntervalSeconds = HistoryIntervalSeconds > 0 ? HistoryIntervalSeconds : s.HistoryIntervalSeconds;
        s.HistoryRetentionDays = HistoryRetentionDays > 0 ? HistoryRetentionDays : s.HistoryRetentionDays;
        s.GpuMonitoringEnabled = GpuMonitoringEnabled;
        s.FpsMonitoringEnabled = FpsMonitoringEnabled;
        s.VendorGpuAdaptersEnabled = VendorGpuAdaptersEnabled;
        s.MemoryWarningPercent = MemoryWarningPercent > 0 ? MemoryWarningPercent : s.MemoryWarningPercent;
        s.DefaultPlaceId = DefaultPlaceId;
        s.ConfirmBeforeClosingInstances = ConfirmBeforeClosingInstances;
        s.MultiInstanceEnabled = MultiInstanceEnabled;
        s.LaunchDelaySeconds = LaunchDelaySeconds > 0 ? LaunchDelaySeconds : s.LaunchDelaySeconds;
        s.DiscordRichPresenceEnabled = DiscordRichPresenceEnabled;
        s.DiscordShowStats = DiscordShowStats;
    }
}

public sealed class PortableProfile
{
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public int? MemoryLimitMb { get; set; }
    public MemoryLimitMode MemoryMode { get; set; }
    public int? JobMemoryLimitMb { get; set; }
    public int? WorkingSetMaxMb { get; set; }
    public double? CpuLimitPercent { get; set; }
    public ulong? AffinityMask { get; set; }
    public bool IncludeChildProcesses { get; set; }
    public bool BackgroundLightMode { get; set; }
    public bool MonitorGpu { get; set; }
    public bool MonitorFps { get; set; }

    public static PortableProfile From(ResourceProfile p) => new()
    {
        Name = p.Name,
        Description = p.Description,
        MemoryLimitMb = p.MemoryLimitMb,
        MemoryMode = p.MemoryMode,
        JobMemoryLimitMb = p.JobMemoryLimitMb,
        WorkingSetMaxMb = p.WorkingSetMaxMb,
        CpuLimitPercent = p.CpuLimitPercent,
        AffinityMask = p.AffinityMask,
        IncludeChildProcesses = p.IncludeChildProcesses,
        BackgroundLightMode = p.BackgroundLightMode,
        MonitorGpu = p.MonitorGpu,
        MonitorFps = p.MonitorFps,
    };

    public void ApplyTo(ResourceProfile p)
    {
        p.Name = Name;
        p.Description = Description;
        p.MemoryLimitMb = MemoryLimitMb;
        p.MemoryMode = MemoryMode;
        p.JobMemoryLimitMb = JobMemoryLimitMb;
        p.WorkingSetMaxMb = WorkingSetMaxMb;
        p.CpuLimitPercent = CpuLimitPercent;
        p.AffinityMask = AffinityMask;
        p.IncludeChildProcesses = IncludeChildProcesses;
        p.BackgroundLightMode = BackgroundLightMode;
        p.MonitorGpu = MonitorGpu;
        p.MonitorFps = MonitorFps;
    }
}

/// <summary>On-disk envelope of an app profile file (.rmuprofile). Only Name/UpdatedUtc are readable without the password.</summary>
public sealed class PortableEnvelope
{
    public string Format { get; set; } = "roblox-manager-ultimate-profile";
    public int Version { get; set; } = 1;
    public string Name { get; set; } = string.Empty;
    public DateTime UpdatedUtc { get; set; }
    public int Iterations { get; set; }
    public string Salt { get; set; } = string.Empty;
    public string Nonce { get; set; } = string.Empty;
    public string Tag { get; set; } = string.Empty;
    public string Data { get; set; } = string.Empty;
}

public sealed class WrongPasswordException() : Exception(L.T("Contraseña incorrecta (o el archivo está dañado)."));

/// <summary>
/// Password-based encryption for app profile files: PBKDF2-SHA256 (600 000 iterations) → AES-256-GCM.
/// The password never leaves the PC and is never stored; only the derived key is kept locally under DPAPI.
/// </summary>
public static class PortableProfileCrypto
{
    public const int Iterations = 600_000;
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    public static byte[] NewSalt() => RandomNumberGenerator.GetBytes(16);

    public static byte[] DeriveKey(string password, byte[] salt, int iterations = Iterations) =>
        Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, iterations, HashAlgorithmName.SHA256, 32);

    public static string Seal(string name, PortableConfig config, byte[] key, byte[] salt, int iterations = Iterations)
    {
        byte[] plain = JsonSerializer.SerializeToUtf8Bytes(config, Json);
        byte[] nonce = RandomNumberGenerator.GetBytes(12);
        byte[] cipher = new byte[plain.Length];
        byte[] tag = new byte[16];
        using (var aes = new AesGcm(key, 16))
        {
            aes.Encrypt(nonce, plain, cipher, tag, Encoding.UTF8.GetBytes(name.ToLowerInvariant()));
        }

        CryptographicOperations.ZeroMemory(plain);
        var envelope = new PortableEnvelope
        {
            Name = name,
            UpdatedUtc = config.UpdatedUtc,
            Iterations = iterations,
            Salt = Convert.ToBase64String(salt),
            Nonce = Convert.ToBase64String(nonce),
            Tag = Convert.ToBase64String(tag),
            Data = Convert.ToBase64String(cipher),
        };
        return JsonSerializer.Serialize(envelope, Json);
    }

    public static PortableEnvelope ReadEnvelope(string json)
    {
        var envelope = JsonSerializer.Deserialize<PortableEnvelope>(json) ?? throw new InvalidDataException(L.T("Archivo de perfil vacío."));
        if (envelope.Format != "roblox-manager-ultimate-profile" || envelope.Version != 1)
        {
            throw new InvalidDataException(L.T("No es un archivo de perfil de Roblox Manager Ultimate compatible."));
        }

        return envelope;
    }

    public static PortableConfig Open(PortableEnvelope envelope, byte[] key)
    {
        byte[] cipher = Convert.FromBase64String(envelope.Data);
        byte[] plain = new byte[cipher.Length];
        try
        {
            using var aes = new AesGcm(key, 16);
            aes.Decrypt(Convert.FromBase64String(envelope.Nonce), cipher, Convert.FromBase64String(envelope.Tag), plain,
                Encoding.UTF8.GetBytes(envelope.Name.ToLowerInvariant()));
        }
        catch (AuthenticationTagMismatchException)
        {
            throw new WrongPasswordException();
        }

        try
        {
            return JsonSerializer.Deserialize<PortableConfig>(plain) ?? throw new InvalidDataException(L.T("Perfil vacío."));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
        }
    }

    public static PortableConfig OpenWithPassword(PortableEnvelope envelope, string password, out byte[] key)
    {
        key = DeriveKey(password, Convert.FromBase64String(envelope.Salt), envelope.Iterations);
        return Open(envelope, key);
    }
}
