using System.Globalization;
using Microsoft.Extensions.Logging;
using RobloxManager.Core.Discord;
using RobloxManager.Core.Models;
using RobloxManager.Data.Repositories;

namespace RobloxManager.App.Services;

/// <summary>Keeps the user's Discord status ("Playing Roblox Manager Ultimate") up to date.</summary>
public sealed class DiscordPresenceService : IDisposable
{
    /// <summary>
    /// Application id of the official Discord application for this app (discord.com/developers → Application ID).
    /// Public by design: Discord uses it only to show the app name and logo. Users can override it in Settings.
    /// </summary>
    public const string BuiltInApplicationId = "1578488702781493480";

    /// <summary>Fixed credit of the app's creator, shown on every user's Discord status (not user-editable).</summary>
    public const string OwnerCredit = "Owner: [NVS] Manekkos";

    /// <summary>Optional "Download" button shown on the Discord status (must be https).</summary>
    public const string DownloadUrl = "https://github.com/Manekkos/Roblox-Manager-Ultimate/releases/latest";

    private readonly AppStore _store;
    private readonly PlaytimeRepository _playtime;
    private readonly PlaytimeTracker _tracker;
    private readonly ILogger<DiscordPresenceService> _logger;
    private readonly DateTimeOffset _startedAt = DateTimeOffset.UtcNow;
    private DiscordRichPresence? _rpc;
    private System.Threading.Timer? _timer;

    public DiscordPresenceService(AppStore store, PlaytimeRepository playtime, PlaytimeTracker tracker, ILogger<DiscordPresenceService> logger)
    {
        _store = store;
        _playtime = playtime;
        _tracker = tracker;
        _logger = logger;
    }

    public event Action<string>? StatusChanged;

    public string Status => _rpc?.Status ?? "Desactivado.";

    public string EffectiveApplicationId =>
        string.IsNullOrWhiteSpace(_store.Settings.DiscordApplicationId) ? BuiltInApplicationId : _store.Settings.DiscordApplicationId.Trim();

    public void Start()
    {
        _timer = new System.Threading.Timer(_ => Update(), null, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(15));
    }

    /// <summary>Applies settings changes immediately (enable/disable, application id, stats).</summary>
    public void Refresh() => Task.Run(Update);

    private void Update()
    {
        try
        {
            var settings = _store.Settings;
            if (!settings.DiscordRichPresenceEnabled || string.IsNullOrWhiteSpace(EffectiveApplicationId))
            {
                if (_rpc is not null)
                {
                    _rpc.StatusChanged -= OnRpcStatus;
                    _rpc.Dispose();
                    _rpc = null;
                }

                StatusChanged?.Invoke(!settings.DiscordRichPresenceEnabled
                    ? "Desactivado."
                    : L.T("Falta el Application ID de Discord (Settings → Discord)."));
                return;
            }

            if (_rpc is null)
            {
                _rpc = new DiscordRichPresence(EffectiveApplicationId, _logger);
                _rpc.StatusChanged += OnRpcStatus;
            }
            else
            {
                _rpc.SetClientId(EffectiveApplicationId);
            }

            _rpc.SetActivity(BuildActivity(settings));
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "No se pudo actualizar la presencia de Discord");
        }
    }

    private void OnRpcStatus(string status) => StatusChanged?.Invoke(status);

    internal DiscordActivity BuildActivity(AppSettings settings)
    {
        string version = typeof(DiscordPresenceService).Assembly.GetName().Version?.ToString(3) ?? string.Empty;
        string? details = null, state = null;
        if (settings.DiscordShowStats)
        {
            int accounts = _store.Accounts.Count;
            int open = _store.Latest?.Instances.Count(i => i.Process.Status is InstanceStatus.Running or InstanceStatus.NotResponding) ?? 0;
            long seconds = _playtime.GetSummary(DateTime.Now).Sum(p => p.TotalSeconds) + _tracker.PendingSeconds().Values.Sum();
            details = accounts == 1 ? L.T("Gestionando 1 cuenta de Roblox") : L.F("Gestionando {0} cuentas de Roblox", accounts);
            state = (open == 0 ? L.T("Sin instancias abiertas") : open == 1 ? L.T("1 instancia jugando") : L.F("{0} instancias jugando", open)) +
                    L.F(" · {0:0.#} h en total", seconds / 3600.0);
        }
        else
        {
            details = L.T("Gestor de cuentas y recursos para Roblox");
        }

        var buttons = string.IsNullOrEmpty(DownloadUrl)
            ? Array.Empty<DiscordButton>()
            : new[] { new DiscordButton(L.T("Descargar la app"), DownloadUrl) };

        return new DiscordActivity
        {
            Details = details,
            State = state,
            Start = _startedAt,
            LargeImageKey = "logo",
            LargeImageText = L.F("Roblox Manager Ultimate v{0} · {1}", version, OwnerCredit),
            SmallImageKey = "badge",
            SmallImageText = OwnerCredit,
            Buttons = buttons,
        };
    }

    public void Dispose()
    {
        _timer?.Dispose();
        if (_rpc is not null)
        {
            _rpc.StatusChanged -= OnRpcStatus;
            _rpc.Dispose();
        }
    }
}
