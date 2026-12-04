using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Windows;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;
using RobloxManager.App.Views;
using RobloxManager.Core.Accounts;
using RobloxManager.Core.Models;
using RobloxManager.Core.Processes;
using RobloxManager.Data.Repositories;

namespace RobloxManager.App.Services;

/// <summary>
/// Signs accounts in (official login window) and launches Roblox with a saved account:
/// saved session → authentication ticket → roblox-player: URI (the same flow roblox.com uses).
/// </summary>
public sealed class AccountLauncher(
    AccountRepository accounts,
    RobloxSessionClient sessions,
    RobloxPublicApi publicApi,
    InstanceService instances,
    MultiInstanceGuard multiInstance,
    AppStore store,
    AppPaths paths,
    ILogger<AccountLauncher> logger)
{
    public string WebViewTempRoot => Path.Combine(paths.Root, "webview-tmp");

    public static bool IsPlayerProtocolRegistered()
    {
        try
        {
            using var key = Registry.ClassesRoot.OpenSubKey("roblox-player");
            return key is not null;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>Shows the official login. Returns the saved/updated account, or null if cancelled.</summary>
    public async Task<(Account? Account, string? Error)> SignInAsync(Account? relogin = null)
    {
        var window = new LoginWindow(sessions, WebViewTempRoot, relogin?.Username)
        {
            Owner = Application.Current.MainWindow is { IsLoaded: true } w ? w : null,
        };
        if (window.ShowDialog() != true || window.Session is null || window.User is null)
        {
            return (null, null);
        }

        var user = window.User;
        if (relogin?.RobloxUserId is { } expected && expected != user.Id)
        {
            return (null, L.F("Has iniciado sesión como @{0}, pero esta cuenta es @{1}. No se guardó nada.", user.Name, relogin.Username));
        }

        var account = relogin ?? accounts.GetByRobloxUserId(user.Id) ?? new Account();
        account.RobloxUserId = user.Id;
        account.Username = user.Name;
        account.DisplayName = user.DisplayName;
        account.LastVerifiedUtc = DateTime.UtcNow;
        await RefreshAvatarAsync(account);

        if (account.Id == 0)
        {
            accounts.Insert(account);
        }
        else
        {
            accounts.Update(account);
        }

        accounts.SetSession(account.Id, window.Session);
        logger.LogInformation("Sesión guardada para la cuenta {Id}", account.Id); // never log the session itself
        return (accounts.GetById(account.Id), null);
    }

    public async Task RefreshAvatarAsync(Account account)
    {
        if (account.RobloxUserId is not { } uid)
        {
            return;
        }

        try
        {
            string? url = await publicApi.GetAvatarHeadshotUrlAsync(uid);
            account.AvatarUrl = url;
            if (url is not null)
            {
                string file = Path.Combine(paths.AvatarsDirectory, $"{uid}.png");
                account.AvatarCachePath = await publicApi.DownloadAvatarAsync(url, file) ? file : account.AvatarCachePath;
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or System.Text.Json.JsonException)
        {
            logger.LogWarning("Avatar no disponible: {Message}", ex.Message);
        }
    }

    /// <summary>Checks every saved session against Roblox and updates its state.</summary>
    public async Task<(int Valid, int Expired)> ValidateSessionsAsync(IEnumerable<Account> list)
    {
        int valid = 0, expired = 0;
        foreach (var account in list.Where(a => a.HasSession))
        {
            string? session = accounts.GetSession(account.Id);
            if (session is null)
            {
                continue;
            }

            try
            {
                var user = await sessions.GetAuthenticatedUserAsync(session);
                var state = user is not null && user.Id == account.RobloxUserId ? SessionState.Valid : SessionState.Expired;
                accounts.SetSessionState(account.Id, state);
                if (state == SessionState.Valid) valid++; else expired++;
            }
            catch (HttpRequestException)
            {
                // offline: leave state unchanged
            }
        }

        return (valid, expired);
    }

    /// <summary>
    /// Launches Roblox signed in as <paramref name="account"/>. With a target it joins that place/server;
    /// without one it opens the Roblox app home screen.
    /// </summary>
    public async Task<OperationResult> LaunchAsync(Account account, JoinTarget? target)
    {
        if (!account.HasSession)
        {
            return OperationResult.Fail(L.F("{0} no tiene sesión guardada. Pulsa «Iniciar sesión».", account.Title));
        }

        if (!IsPlayerProtocolRegistered())
        {
            return OperationResult.Fail(L.T("Roblox no está instalado (falta el protocolo roblox-player). Instálalo desde roblox.com/download."));
        }

        // Must run on the UI thread (the mutex belongs to the thread that takes it) and before Roblox starts.
        if (store.Settings.MultiInstanceEnabled && !multiInstance.IsActive)
        {
            multiInstance.Enable();
        }

        string? session = await Task.Run(() => accounts.GetSession(account.Id));
        if (session is null)
        {
            accounts.SetSessionState(account.Id, SessionState.Expired);
            return OperationResult.Fail(L.F("No se pudo descifrar la sesión de {0} (¿otro usuario de Windows?). Vuelve a iniciar sesión.", account.Title));
        }

        TicketResult ticket;
        try
        {
            ticket = await sessions.GetAuthenticationTicketAsync(session);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return OperationResult.Fail(L.F("No se pudo contactar con Roblox: {0}", ex.Message));
        }

        if (ticket.RotatedSession is { } rotated && rotated != session)
        {
            accounts.SetSession(account.Id, rotated); // Roblox rotated the cookie: keep the new one
        }

        if (ticket.SessionInvalid)
        {
            accounts.SetSessionState(account.Id, SessionState.Expired);
            return OperationResult.Fail($"{account.Title}: {ticket.Error}");
        }

        if (!ticket.Success)
        {
            return OperationResult.Fail($"{account.Title}: {ticket.Error}");
        }

        long tracker = RobloxLaunchUri.NewBrowserTrackerId();
        string uri = target is null
            ? RobloxLaunchUri.BuildApp(ticket.Ticket!, DateTimeOffset.UtcNow, tracker)
            : RobloxLaunchUri.BuildPlay(ticket.Ticket!, target, DateTimeOffset.UtcNow, tracker);

        instances.RegisterPendingLaunch(account.Id, account.ProfileId);
        var (started, startError) = ProtocolLauncher.Open(uri); // direct start: avoids Windows' "Choose an app" dialog
        if (!started)
        {
            return OperationResult.Fail(L.F("Windows no pudo abrir Roblox: {0}", startError));
        }

        accounts.SetSessionState(account.Id, SessionState.Valid);
        accounts.MarkLaunched(account.Id);
        logger.LogInformation("Cuenta {Id} lanzada ({Mode})", account.Id, target is null ? "app" : $"place {target.PlaceId}");

        string warning = store.Settings.MultiInstanceEnabled && multiInstance.State == MultiInstanceState.BlockedByRunningRoblox
            ? L.T(" Aviso: Roblox ya estaba abierto antes que la app, así que la multi-instancia no está activa; cierra Roblox (también el icono de la bandeja) para abrir varias cuentas a la vez.")
            : string.Empty;
        return OperationResult.Ok((target is null ? L.F("Abriendo Roblox como {0}.", account.Title) : L.F("Entrando como {0} en el place {1}.", account.Title, target.PlaceId)) + warning);
    }
}
