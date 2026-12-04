using System.Diagnostics;
using RobloxManager.Core.Models;
using RobloxManager.Core.Processes;

namespace RobloxManager.Tests.Support;

/// <summary>
/// Launches the harmless TestHost helper (our own process) as a stand-in for a Roblox instance.
/// All destructive limit tests target ONLY this process.
/// </summary>
public sealed class HostProcess : IDisposable
{
    public const string ExecutableName = "RobloxManager.TestHost.exe";

    private readonly Process _process;

    private HostProcess(Process process)
    {
        _process = process;
        Identity = ProcessHelpers.TryGetIdentity(process.Id) ?? throw new InvalidOperationException("No se pudo leer la identidad del TestHost.");
    }

    public ProcessIdentity Identity { get; }

    public int Pid => _process.Id;

    public Process Process => _process;

    public static string ExecutablePath
    {
        get
        {
            string local = Path.Combine(AppContext.BaseDirectory, ExecutableName);
            if (File.Exists(local) && File.Exists(Path.ChangeExtension(local, ".dll")))
            {
                return local;
            }

            // tests/RobloxManager.Tests/bin/<cfg>/<tfm>/ → tests/RobloxManager.TestHost/bin/<cfg>/<tfm>/
            var baseDir = new DirectoryInfo(AppContext.BaseDirectory);
            string tfm = baseDir.Name;
            string cfg = baseDir.Parent!.Name;
            string testsDir = baseDir.Parent!.Parent!.Parent!.Parent!.FullName;
            string path = Path.Combine(testsDir, "RobloxManager.TestHost", "bin", cfg, tfm, ExecutableName);
            return File.Exists(path) ? path : throw new FileNotFoundException("Compila RobloxManager.TestHost antes de ejecutar las pruebas.", path);
        }
    }

    public static HostProcess Start()
    {
        var psi = new ProcessStartInfo(ExecutablePath)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        var process = Process.Start(psi)!;
        string? ready = ReadLine(process, TimeSpan.FromSeconds(20));
        if (ready != "READY")
        {
            process.Kill();
            throw new InvalidOperationException($"TestHost no arrancó (salida: {ready}).");
        }

        return new HostProcess(process);
    }

    public string Send(string command, int timeoutSeconds = 60)
    {
        _process.StandardInput.WriteLine(command);
        _process.StandardInput.Flush();
        return ReadLine(_process, TimeSpan.FromSeconds(timeoutSeconds)) ?? throw new TimeoutException($"Sin respuesta a '{command}'.");
    }

    private static string? ReadLine(Process process, TimeSpan timeout)
    {
        var task = process.StandardOutput.ReadLineAsync();
        return task.Wait(timeout) ? task.Result : null;
    }

    public void Kill()
    {
        if (!_process.HasExited)
        {
            _process.Kill();
            _process.WaitForExit(5000);
        }
    }

    public void Dispose()
    {
        try
        {
            Kill();
        }
        catch (InvalidOperationException)
        {
        }

        _process.Dispose();
    }
}

/// <summary>Process-touching tests run sequentially so CPU measurements are not disturbed by each other.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class ProcessCollection
{
    public const string Name = "Processes";
}
