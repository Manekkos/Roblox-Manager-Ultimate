namespace RobloxManager.Core.Models;

/// <summary>
/// Stable identity of a process: PID alone is not enough because Windows reuses PIDs.
/// PID + creation time (FILETIME, UTC) + full executable path identify an instance unambiguously.
/// </summary>
public readonly struct ProcessIdentity : IEquatable<ProcessIdentity>
{
    public ProcessIdentity(int pid, long creationTimeFileTime, string executablePath)
    {
        Pid = pid;
        CreationTimeFileTime = creationTimeFileTime;
        ExecutablePath = executablePath ?? string.Empty;
    }

    public int Pid { get; }

    /// <summary>Process creation time as a UTC FILETIME (100 ns ticks since 1601).</summary>
    public long CreationTimeFileTime { get; }

    public string ExecutablePath { get; }

    public DateTime CreationTimeUtc => CreationTimeFileTime > 0 ? DateTime.FromFileTimeUtc(CreationTimeFileTime) : DateTime.MinValue;

    public string ExecutableName => Path.GetFileName(ExecutablePath);

    /// <summary>Compact key used for dictionaries, job names and the database.</summary>
    public string Key => $"{Pid}:{CreationTimeFileTime}";

    public bool IsEmpty => Pid == 0 && CreationTimeFileTime == 0;

    public bool Equals(ProcessIdentity other) =>
        Pid == other.Pid &&
        CreationTimeFileTime == other.CreationTimeFileTime &&
        string.Equals(ExecutablePath, other.ExecutablePath, StringComparison.OrdinalIgnoreCase);

    public override bool Equals(object? obj) => obj is ProcessIdentity other && Equals(other);

    public override int GetHashCode() =>
        HashCode.Combine(Pid, CreationTimeFileTime, StringComparer.OrdinalIgnoreCase.GetHashCode(ExecutablePath));

    public static bool operator ==(ProcessIdentity left, ProcessIdentity right) => left.Equals(right);

    public static bool operator !=(ProcessIdentity left, ProcessIdentity right) => !left.Equals(right);

    public override string ToString() => $"PID {Pid} ({ExecutableName}, {CreationTimeUtc:O})";
}
