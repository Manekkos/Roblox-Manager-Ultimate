using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace RobloxManager.Core.Accounts;

public sealed record SessionUser(long Id, string Name, string DisplayName);

public sealed record TicketResult(string? Ticket, string? RotatedSession, bool SessionInvalid, string? Error)
{
    public bool Success => Ticket is not null;
}

/// <summary>
/// Uses a saved Roblox session (the .ROBLOSECURITY cookie that roblox.com set when the user signed in through the
/// official login page) to talk to Roblox's own endpoints, exactly like the website does:
///  • users/authenticated → who the session belongs to (and whether it is still valid);
///  • auth/v1/authentication-ticket → the one-time ticket the Roblox client needs to start a game.
/// The session is only ever sent to *.roblox.com over HTTPS and is never logged.
/// </summary>
public sealed class RobloxSessionClient : IDisposable
{
    public const string CookieName = ".ROBLOSECURITY";

    private readonly HttpClient _http;
    private readonly ILogger _logger;

    public RobloxSessionClient(ILogger? logger = null, HttpMessageHandler? handler = null)
    {
        _logger = logger ?? NullLogger.Instance;
        _http = new HttpClient(handler ?? new SocketsHttpHandler { UseCookies = false, AllowAutoRedirect = false })
        {
            Timeout = TimeSpan.FromSeconds(15),
        };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("RobloxManagerUltimate/1.1");
    }

    /// <summary>Returns the account behind the session, or null when the session is no longer valid.</summary>
    public async Task<SessionUser?> GetAuthenticatedUserAsync(string session, CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://users.roblox.com/v1/users/authenticated");
        AddSession(request, session);
        using var response = await _http.SendAsync(request, ct).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            return null;
        }

        response.EnsureSuccessStatusCode();
        var user = await response.Content.ReadFromJsonAsync<UserDto>(ct).ConfigureAwait(false);
        return user is null ? null : new SessionUser(user.Id, user.Name ?? string.Empty, user.DisplayName ?? user.Name ?? string.Empty);
    }

    /// <summary>
    /// Requests an authentication ticket. Roblox protects the endpoint with a CSRF token: the first call returns
    /// 403 + x-csrf-token, the second call (with the token) returns the ticket in the rbx-authentication-ticket header.
    /// </summary>
    public async Task<TicketResult> GetAuthenticationTicketAsync(string session, CancellationToken ct = default)
    {
        string? csrf = null;
        string? rotated = null;
        for (int attempt = 0; attempt < 2; attempt++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "https://auth.roblox.com/v1/authentication-ticket")
            {
                Content = JsonContent.Create(new { }),
            };
            AddSession(request, rotated ?? session);
            request.Headers.Referrer = new Uri("https://www.roblox.com/");
            request.Headers.TryAddWithoutValidation("Origin", "https://www.roblox.com");
            request.Headers.TryAddWithoutValidation("RBXAuthenticationNegotiation", "1");
            if (csrf is not null)
            {
                request.Headers.TryAddWithoutValidation("x-csrf-token", csrf);
            }

            using var response = await _http.SendAsync(request, ct).ConfigureAwait(false);
            rotated = ExtractRotatedSession(response) ?? rotated;

            if (response.StatusCode == HttpStatusCode.Unauthorized)
            {
                return new TicketResult(null, rotated, true, L.T("La sesión guardada ya no es válida (Roblox la cerró o caducó). Vuelve a iniciar sesión."));
            }

            if (response.StatusCode == HttpStatusCode.Forbidden && csrf is null &&
                response.Headers.TryGetValues("x-csrf-token", out var tokens))
            {
                csrf = tokens.FirstOrDefault();
                continue;
            }

            if (response.IsSuccessStatusCode && response.Headers.TryGetValues("rbx-authentication-ticket", out var tickets) &&
                tickets.FirstOrDefault() is { Length: > 0 } ticket)
            {
                return new TicketResult(ticket, rotated, false, null);
            }

            _logger.LogWarning("authentication-ticket respondió {Status}", (int)response.StatusCode);
            return new TicketResult(null, rotated, false, L.F("Roblox no entregó el ticket de inicio (HTTP {0}).", (int)response.StatusCode));
        }

        return new TicketResult(null, rotated, false, L.T("Roblox no entregó el token CSRF necesario."));
    }

    private static void AddSession(HttpRequestMessage request, string session)
    {
        if (string.IsNullOrWhiteSpace(session) || session.Contains(';') || session.Contains('\n'))
        {
            throw new ArgumentException(L.T("Sesión no válida."), nameof(session));
        }

        request.Headers.TryAddWithoutValidation("Cookie", $"{CookieName}={session}");
    }

    /// <summary>Roblox occasionally rotates the session cookie; when it does, the new value must be stored.</summary>
    internal static string? ExtractRotatedSession(HttpResponseMessage response)
    {
        if (!response.Headers.TryGetValues("Set-Cookie", out var cookies))
        {
            return null;
        }

        foreach (string cookie in cookies)
        {
            if (cookie.StartsWith(CookieName + "=", StringComparison.Ordinal))
            {
                string value = cookie[(CookieName.Length + 1)..].Split(';')[0];
                return value.Length > 0 ? value : null;
            }
        }

        return null;
    }

    public void Dispose() => _http.Dispose();

    private sealed class UserDto
    {
        [JsonPropertyName("id")]
        public long Id { get; set; }

        [JsonPropertyName("name")]
        public string? Name { get; set; }

        [JsonPropertyName("displayName")]
        public string? DisplayName { get; set; }
    }
}
