using System.Diagnostics;
using RobloxManager.Core.Limits;
using RobloxManager.Core.Models;
using RobloxManager.Core.Processes;
using RobloxManager.Tests.Support;

namespace RobloxManager.Tests;

[Collection(ProcessCollection.Name)]
public sealed class ErrorRecoveryTests
{
    [Fact]
    public void Apply_ToExitedProcess_FailsGracefully()
    {
        var host = HostProcess.Start();
        var identity = host.Identity;
        host.Dispose();
        using var limiter = new ResourceLimiter();

        var result = limiter.Apply(identity, new ResourceLimitRequest { CpuRatePercent = 10 });

        Assert.False(result.Success);
        Assert.NotEmpty(result.Operations);
        Assert.All(result.Operations, o => Assert.False(string.IsNullOrWhiteSpace(o.Message)));
    }

    [Fact]
    public void Apply_WithWrongCreationTime_IsRejected_AsRecycledPid()
    {
        using var host = HostProcess.Start();
        using var limiter = new ResourceLimiter();
        var forged = new ProcessIdentity(host.Pid, host.Identity.CreationTimeFileTime + 1, host.Identity.ExecutablePath);

        var result = limiter.Apply(forged, new ResourceLimitRequest { CpuRatePercent = 10 });

        Assert.False(result.Success);
        Assert.Equal("Verificar identidad", result.Operations.Single().Operation);
        Assert.False(limiter.HasJob(host.Identity));
    }

    [Fact]
    public void Apply_ToCriticalOrOwnProcess_IsRefused()
    {
        using var limiter = new ResourceLimiter();
        using var self = Process.GetCurrentProcess();
        var own = ProcessHelpers.TryGetIdentity(self.Id)!.Value;
        var explorer = new ProcessIdentity(9999, 1, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"));
        var system = new ProcessIdentity(4, 1, "System");

        foreach (var identity in new[] { own, explorer, system })
        {
            var result = limiter.Apply(identity, new ResourceLimitRequest { CpuRatePercent = 10 });
            Assert.False(result.Success);
            Assert.Equal("Validación", result.Operations.Single().Operation);
        }
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(150.0)]
    [InlineData(double.NaN)]
    public void Validate_RejectsInvalidCpu(double cpu) =>
        Assert.NotNull(ResourceLimiter.Validate(new ResourceLimitRequest { CpuRatePercent = cpu }));

    [Fact]
    public void Validate_RejectsInvalidAffinityAndTinyMemory()
    {
        Assert.NotNull(ResourceLimiter.Validate(new ResourceLimitRequest { AffinityMask = 0 }));
        Assert.NotNull(ResourceLimiter.Validate(new ResourceLimitRequest { ProcessMemoryLimitBytes = 1024 }));
        if (ProcessHelpers.LogicalProcessorCount < 64)
        {
            Assert.NotNull(ResourceLimiter.Validate(new ResourceLimitRequest { AffinityMask = 1UL << 63 }));
        }

        Assert.Null(ResourceLimiter.Validate(new ResourceLimitRequest { CpuRatePercent = 30, ProcessMemoryLimitBytes = 4096L * 1024 * 1024 }));
    }

    [Fact]
    public void Remove_OnUnmanagedInstance_IsHarmless()
    {
        using var host = HostProcess.Start();
        using var limiter = new ResourceLimiter();
        var result = limiter.Remove(host.Identity);
        Assert.True(result.Success);
    }

    [Fact]
    public void Launcher_RefusesToCloseNonTargetOrCriticalProcesses()
    {
        using var host = HostProcess.Start();
        var notAllowed = RobloxLauncher.ForceTerminate(host.Identity, new[] { "RobloxPlayerBeta.exe" });
        Assert.False(notAllowed.Success);
        Assert.False(host.Process.HasExited);

        var explorer = new ProcessIdentity(9999, 1, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"));
        Assert.False(RobloxLauncher.ForceTerminate(explorer, new[] { "explorer.exe" }).Success);
    }

    [Fact]
    public void Launcher_ForceTerminate_WorksOnlyForVerifiedAllowedTarget()
    {
        using var host = HostProcess.Start();
        var forged = new ProcessIdentity(host.Pid, host.Identity.CreationTimeFileTime - 1, host.Identity.ExecutablePath);
        Assert.False(RobloxLauncher.ForceTerminate(forged, new[] { HostProcess.ExecutableName }).Success);
        Assert.False(host.Process.HasExited);

        var ok = RobloxLauncher.ForceTerminate(host.Identity, new[] { HostProcess.ExecutableName });
        Assert.True(ok.Success, ok.Message);
        Assert.True(host.Process.WaitForExit(5000));
    }
}
