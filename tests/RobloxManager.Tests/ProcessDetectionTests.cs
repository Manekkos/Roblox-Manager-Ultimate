using System.Diagnostics;
using RobloxManager.Core.Models;
using RobloxManager.Core.Processes;
using RobloxManager.Tests.Support;

namespace RobloxManager.Tests;

[Collection(ProcessCollection.Name)]
public sealed class ProcessDetectionTests
{
    [Fact]
    public void Scanner_DetectsTargetProcess_WithStableIdentity()
    {
        using var host = HostProcess.Start();
        using var scanner = new ProcessScanner(new[] { HostProcess.ExecutableName });

        var result = scanner.Scan();

        var sample = Assert.Single(result.Samples, s => s.Identity.Pid == host.Pid);
        Assert.Contains(sample.Identity, result.Added);
        Assert.Equal(host.Process.StartTime.ToUniversalTime().ToFileTimeUtc(), sample.Identity.CreationTimeFileTime);
        Assert.Equal(HostProcess.ExecutablePath, sample.Identity.ExecutablePath, ignoreCase: true);
        Assert.True(sample.WorkingSetBytes > 0);
        Assert.True(sample.PrivateBytes > 0);
        Assert.Null(sample.CpuPercent); // first sample has no delta yet

        Thread.Sleep(300);
        var second = scanner.Scan();
        Assert.Empty(second.Added);
        Assert.NotNull(Assert.Single(second.Samples, s => s.Identity.Pid == host.Pid).CpuPercent);
    }

    [Fact]
    public void Scanner_DetectsNewAndClosedInstances()
    {
        using var scanner = new ProcessScanner(new[] { HostProcess.ExecutableName });
        scanner.Scan();

        var host = HostProcess.Start();
        var afterStart = scanner.Scan();
        Assert.Contains(afterStart.Added, id => id.Pid == host.Pid);

        var identity = host.Identity;
        host.Dispose(); // kills our own helper
        var afterExit = scanner.Scan();
        Assert.Contains(identity, afterExit.Exited);
        Assert.DoesNotContain(afterExit.Samples, s => s.Identity == identity);
    }

    [Fact]
    public void Scanner_IgnoresNonTargetProcesses()
    {
        using var host = HostProcess.Start();
        using var scanner = new ProcessScanner(new[] { "RobloxPlayerBeta_does_not_exist.exe" });
        Assert.Empty(scanner.Scan().Samples);
    }

    [Fact]
    public void Scanner_DoesNotThrow_OnProtectedSystemProcesses()
    {
        // Read-only: csrss.exe is a protected process; opening it may be denied. The scanner must cope.
        using var scanner = new ProcessScanner(new[] { "csrss.exe", "System" });
        var ex = Record.Exception(() => scanner.Scan());
        Assert.Null(ex);
    }

    [Fact]
    public void Identity_DistinguishesRecycledPids()
    {
        var a = new ProcessIdentity(1234, 100, @"C:\Roblox\RobloxPlayerBeta.exe");
        var sameDifferentCase = new ProcessIdentity(1234, 100, @"c:\roblox\robloxplayerbeta.exe");
        var recycled = new ProcessIdentity(1234, 200, @"C:\Roblox\RobloxPlayerBeta.exe");

        Assert.Equal(a, sameDifferentCase);
        Assert.Equal(a.GetHashCode(), sameDifferentCase.GetHashCode());
        Assert.NotEqual(a, recycled);
        Assert.NotEqual(a.Key, recycled.Key);
    }

    [Fact]
    public void TryGetIdentity_MatchesProcessClass()
    {
        using var self = Process.GetCurrentProcess();
        var identity = ProcessHelpers.TryGetIdentity(self.Id);
        Assert.NotNull(identity);
        Assert.Equal(self.StartTime.ToUniversalTime().ToFileTimeUtc(), identity!.Value.CreationTimeFileTime);
        Assert.Null(ProcessHelpers.TryGetIdentity(int.MaxValue - 1));
    }
}
