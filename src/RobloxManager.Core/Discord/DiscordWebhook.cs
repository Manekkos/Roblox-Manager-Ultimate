using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace RobloxManager.Core.Discord;

/// <summary>
/// Posts a message to a Discord channel through a webhook URL the user created (channel → Integrations → Webhooks).
/// Only official Discord webhook addresses are accepted, mentions are disabled, and the URL is never written to the logs.
/// </summary>
public sealed class DiscordWebhook(HttpMessageHandler? handler = null) : IDisposable
{
    private static readonly string[] Hosts = { "discord.com", "discordapp.com", "ptb.discord.com", "canary.discord.com" };

    private readonly HttpClient _http = new(handler ?? new HttpClientHandler(), disposeHandler: true) { Timeout = TimeSpan.FromSeconds(15) };

    /// <summary>https://discord.com/api/webhooks/&lt;id&gt;/&lt;token&gt; (also discordapp.com, ptb and canary).</summary>
    public static bool IsValidUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort || !string.IsNullOrEmpty(uri.UserInfo) ||
            !Hosts.Contains(uri.Host, StringComparer.OrdinalIgnoreCase))
        {
            return false;
        }

        var parts = uri.AbsolutePath.Trim('/').Split('/');
        return parts.Length == 4 && parts[0] == "api" && parts[1] == "webhooks" &&
               parts[2].Length is > 0 and <= 25 && parts[2].All(char.IsAsciiDigit) &&
               parts[3].Length is >= 20 and <= 120 && parts[3].All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');
    }

    /// <summary>JSON body: plain text (max 2000 characters), fixed sender name, no @everyone/@here/user pings.</summary>
    public static string BuildPayload(string message)
    {
        if (message.Length > 2000)
        {
            message = message[..1999] + "…";
        }

        return JsonSerializer.Serialize(new
        {
            content = message,
            username = "Roblox Manager Ultimate",
            allowed_mentions = new { parse = Array.Empty<string>() },
        });
    }

    /// <summary>Returns null on success, otherwise a short reason (never containing the URL).</summary>
    public async Task<string?> SendAsync(string url, string message, CancellationToken ct = default)
    {
        if (!IsValidUrl(url))
        {
            return L.T("La dirección del webhook no es válida.");
        }

        try
        {
            using var content = new StringContent(BuildPayload(message), Encoding.UTF8, "application/json");
            using var response = await _http.PostAsync(url.Trim(), content, ct).ConfigureAwait(false);
            return response.IsSuccessStatusCode ? null : L.F("Discord respondió {0}.", (int)response.StatusCode);
        }
        catch (HttpRequestException)
        {
            return L.T("No se pudo conectar con Discord.");
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            return L.T("Discord no respondió a tiempo.");
        }
    }

    public void Dispose() => _http.Dispose();
}
