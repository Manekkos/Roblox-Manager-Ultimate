using System.Net.Http.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace RobloxManager.Core.Accounts;

public sealed record RobloxUserInfo(long Id, string Name, string DisplayName);

/// <summary>
/// Read-only access to Roblox's PUBLIC, unauthenticated web endpoints (users / thumbnails).
/// No credentials, cookies or tokens are ever sent: these return only public profile data.
/// </summary>
public sealed class RobloxPublicApi : IDisposable
{
    private readonly HttpClient _http;
    private readonly ILogger _logger;

    public RobloxPublicApi(ILogger? logger = null, HttpMessageHandler? handler = null)
    {
        _logger = logger ?? NullLogger.Instance;
        _http = handler is null ? new HttpClient() : new HttpClient(handler);
        _http.Timeout = TimeSpan.FromSeconds(10);
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("RobloxManagerUltimate/1.0");
    }

    /// <summary>Resolves a username to its public user id / display name. Returns null if it does not exist.</summary>
    public async Task<RobloxUserInfo?> ResolveUsernameAsync(string username, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(username))
        {
            return null;
        }

        var body = new UsernamesRequest([username.Trim()], false);
        using var response = await _http.PostAsJsonAsync("https://users.roblox.com/v1/usernames/users", body, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var payload = await response.Content.ReadFromJsonAsync<DataEnvelope<UserDto>>(ct).ConfigureAwait(false);
        var user = payload?.Data?.FirstOrDefault();
        return user is null ? null : new RobloxUserInfo(user.Id, user.Name ?? username, user.DisplayName ?? user.Name ?? username);
    }

    public async Task<RobloxUserInfo?> GetUserAsync(long userId, CancellationToken ct = default)
    {
        using var response = await _http.GetAsync($"https://users.roblox.com/v1/users/{userId}", ct).ConfigureAwait(false);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return null;
        }

        response.EnsureSuccessStatusCode();
        var user = await response.Content.ReadFromJsonAsync<UserDto>(ct).ConfigureAwait(false);
        return user is null ? null : new RobloxUserInfo(user.Id, user.Name ?? string.Empty, user.DisplayName ?? user.Name ?? string.Empty);
    }

    /// <summary>Public avatar headshot URL from thumbnails.roblox.com, or null when not available yet.</summary>
    public async Task<string?> GetAvatarHeadshotUrlAsync(long userId, CancellationToken ct = default)
    {
        string url = $"https://thumbnails.roblox.com/v1/users/avatar-headshot?userIds={userId}&size=150x150&format=Png&isCircular=false";
        var payload = await _http.GetFromJsonAsync<DataEnvelope<ThumbnailDto>>(url, ct).ConfigureAwait(false);
        var thumb = payload?.Data?.FirstOrDefault(t => t.TargetId == userId);
        return thumb is { State: "Completed" } && !string.IsNullOrEmpty(thumb.ImageUrl) ? thumb.ImageUrl : null;
    }

    /// <summary>Downloads an avatar image to <paramref name="destinationPath"/>. Only rbxcdn.com HTTPS hosts are accepted.</summary>
    public async Task<bool> DownloadAvatarAsync(string imageUrl, string destinationPath, CancellationToken ct = default)
    {
        if (!Uri.TryCreate(imageUrl, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
            !uri.Host.EndsWith(".rbxcdn.com", StringComparison.OrdinalIgnoreCase))
        {
            _logger.LogWarning("URL de avatar rechazada (host no permitido): {Host}", uri?.Host);
            return false;
        }

        var bytes = await _http.GetByteArrayAsync(uri, ct).ConfigureAwait(false);
        if (bytes.Length is 0 or > 5 * 1024 * 1024)
        {
            return false;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);
        string temp = destinationPath + ".tmp";
        await File.WriteAllBytesAsync(temp, bytes, ct).ConfigureAwait(false);
        File.Move(temp, destinationPath, overwrite: true);
        return true;
    }

    public void Dispose() => _http.Dispose();

    private sealed record UsernamesRequest(
        [property: JsonPropertyName("usernames")] string[] Usernames,
        [property: JsonPropertyName("excludeBannedUsers")] bool ExcludeBannedUsers);

    private sealed class DataEnvelope<T>
    {
        [JsonPropertyName("data")]
        public List<T>? Data { get; set; }
    }

    private sealed class UserDto
    {
        [JsonPropertyName("id")]
        public long Id { get; set; }

        [JsonPropertyName("name")]
        public string? Name { get; set; }

        [JsonPropertyName("displayName")]
        public string? DisplayName { get; set; }
    }

    private sealed class ThumbnailDto
    {
        [JsonPropertyName("targetId")]
        public long TargetId { get; set; }

        [JsonPropertyName("state")]
        public string? State { get; set; }

        [JsonPropertyName("imageUrl")]
        public string? ImageUrl { get; set; }
    }
}
