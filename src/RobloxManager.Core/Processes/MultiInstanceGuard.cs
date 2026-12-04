using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace RobloxManager.Core.Processes;

public enum MultiInstanceState
{
    Disabled,
    Active,

    /// <summary>A Roblox client already owns the singleton object: close Roblox (including the tray icon) first.</summary>
    BlockedByRunningRoblox,
    Failed,
}

/// <summary>
/// Allows several Roblox clients at once the same way common multi-instance tools do: this process creates and
/// keeps the client's named singleton mutex before Roblox starts, so each new client believes it is the first one.
/// Nothing is injected into Roblox and no Roblox handles are touched. Roblox does not officially support running
/// several clients, and the object name may change with client updates.
/// The mutex is owned by the thread that called <see cref="Enable"/>; call Enable/Disable from the UI thread.
/// </summary>
public sealed class MultiInstanceGuard : IDisposable
{
    public const string MutexName = "ROBLOX_singletonMutex";

    private readonly ILogger _logger;
    private readonly string _name;
    private Mutex? _mutex;

    public MultiInstanceGuard(ILogger? logger = null, string mutexName = MutexName)
    {
        _logger = logger ?? NullLogger.Instance;
        _name = mutexName;
    }

    public MultiInstanceState State { get; private set; } = MultiInstanceState.Disabled;

    public bool IsActive => State == MultiInstanceState.Active;

    public MultiInstanceState Enable()
    {
        if (IsActive)
        {
            return State;
        }

        try
        {
            var mutex = new Mutex(true, _name, out bool createdNew);
            bool owned = createdNew;
            if (!createdNew)
            {
                try
                {
                    owned = mutex.WaitOne(0);
                }
                catch (AbandonedMutexException)
                {
                    owned = true; // previous owner exited without releasing it
                }
            }

            if (!owned)
            {
                mutex.Dispose();
                State = MultiInstanceState.BlockedByRunningRoblox;
                _logger.LogInformation("Multi-instancia bloqueada: un cliente de Roblox ya posee {Name}", MutexName);
                return State;
            }

            _mutex = mutex;
            State = MultiInstanceState.Active;
            _logger.LogInformation("Multi-instancia activa ({Name} retenido)", MutexName);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or WaitHandleCannotBeOpenedException or IOException)
        {
            State = MultiInstanceState.Failed;
            _logger.LogWarning(ex, "No se pudo activar la multi-instancia");
        }

        return State;
    }

    public void Disable()
    {
        if (_mutex is not null)
        {
            try
            {
                _mutex.ReleaseMutex();
            }
            catch (ApplicationException)
            {
                // called from a different thread than Enable: disposing still frees our handle
            }

            _mutex.Dispose();
            _mutex = null;
        }

        State = MultiInstanceState.Disabled;
    }

    public void Dispose() => Disable();
}
