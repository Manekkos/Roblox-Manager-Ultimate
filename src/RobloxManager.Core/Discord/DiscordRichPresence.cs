using System.Buffers.Binary;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace RobloxManager.Core.Discord;

public sealed record DiscordButton(string Label, string Url);

public sealed record DiscordActivity
{
    public string? Details { get; init; }
    public string? State { get; init; }
    public DateTimeOffset? Start { get; init; }
    public string LargeImageKey { get; init; } = "logo";
    public string? LargeImageText { get; init; }
    public string? SmallImageKey { get; init; }
    public string? SmallImageText { get; init; }
    public IReadOnlyList<DiscordButton> Buttons { get; init; } = Array.Empty<DiscordButton>();
}

/// <summary>
/// Discord Rich Presence over Discord's local IPC (named pipe \\.\pipe\discord-ipc-N), no third-party library.
/// Shows "Playing &lt;application name&gt;" with the application's art assets in the user's profile.
/// The application (name + logo) is registered once at discord.com/developers; its id is public, not a secret.
/// Runs on its own background thread and reconnects automatically when Discord is started/closed.
/// </summary>
public sealed class DiscordRichPresence : IDisposable
{
    private const int OpHandshake = 0, OpFrame = 1, OpClose = 2, OpPing = 3, OpPong = 4;

    private readonly ILogger _logger;
    private readonly AutoResetEvent _wake = new(false);
    private readonly Thread _thread;
    private readonly object _gate = new();
    private string _clientId;
    private DiscordActivity? _desired;
    private bool _dirty;
    private volatile bool _disposed;
    private NamedPipeClientStream? _pipe;

    public DiscordRichPresence(string clientId, ILogger? logger = null)
    {
        _clientId = clientId;
        _logger = logger ?? NullLogger.Instance;
        _thread = new Thread(Loop) { IsBackground = true, Name = "DiscordRichPresence" };
        _thread.Start();
    }

    public bool IsConnected { get; private set; }

    // Status is kept as its Spanish source text (the logic below compares prefixes) and translated when read.
    private string _statusKey = L.N("Esperando a Discord…");

    public string Status => L.T(_statusKey);

    public event Action<string>? StatusChanged;

    /// <summary>Changing the application id reconnects with the new one.</summary>
    public void SetClientId(string clientId)
    {
        lock (_gate)
        {
            if (clientId == _clientId)
            {
                return;
            }

            _clientId = clientId;
            _dirty = true;
        }

        Disconnect();
        _wake.Set();
    }

    public void SetActivity(DiscordActivity? activity)
    {
        lock (_gate)
        {
            if (Equals(activity, _desired))
            {
                return;
            }

            _desired = activity;
            _dirty = true;
        }

        _wake.Set();
    }

    public void Clear() => SetActivity(null);

    private void Loop()
    {
        while (!_disposed)
        {
            try
            {
                if (!IsConnected && !TryConnect())
                {
                    // TryConnect already reported a missing/rejected id; otherwise Discord simply is not running
                    if (!_statusKey.StartsWith("Falta", StringComparison.Ordinal) && !_statusKey.StartsWith("Discord rechazó", StringComparison.Ordinal))
                    {
                        SetStatus(L.N("Discord no está abierto (se conectará solo al abrirlo)."));
                    }

                    _wake.WaitOne(TimeSpan.FromSeconds(15));
                    continue;
                }

                DiscordActivity? activity;
                bool dirty;
                lock (_gate)
                {
                    activity = _desired;
                    dirty = _dirty;
                    _dirty = false;
                }

                if (dirty)
                {
                    Send(OpFrame, BuildSetActivity(activity, Environment.ProcessId, Guid.NewGuid().ToString()));
                    ReadResponse();
                    SetStatus(activity is null ? L.N("Conectado a Discord (estado oculto).") : L.N("Mostrándose en tu perfil de Discord."));
                }

                // Keep the connection alive: answer pings, notice when Discord closes.
                _wake.WaitOne(TimeSpan.FromSeconds(10));
                if (IsConnected && _pipe is { } pipe && !pipe.IsConnected)
                {
                    Disconnect();
                }
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException or TimeoutException or JsonException)
            {
                _logger.LogDebug("Discord RPC: {Message}", ex.Message);
                Disconnect();
                lock (_gate)
                {
                    _dirty = true; // resend the activity after reconnecting
                }
            }
        }
    }

    private bool TryConnect()
    {
        string clientId;
        lock (_gate)
        {
            clientId = _clientId;
        }

        if (string.IsNullOrWhiteSpace(clientId) || !clientId.All(char.IsDigit))
        {
            SetStatus(L.N("Falta el Application ID de Discord."));
            return false;
        }

        if (_statusKey.StartsWith("Falta", StringComparison.Ordinal))
        {
            SetStatus(L.N("Buscando Discord…")); // a valid id was just provided
        }

        for (int i = 0; i < 10; i++)
        {
            var pipe = new NamedPipeClientStream(".", $"discord-ipc-{i}", PipeDirection.InOut, PipeOptions.Asynchronous);
            try
            {
                pipe.Connect(300);
            }
            catch (Exception ex) when (ex is TimeoutException or IOException)
            {
                pipe.Dispose();
                continue;
            }

            _pipe = pipe;
            try
            {
                Send(OpHandshake, JsonSerializer.Serialize(new { v = 1, client_id = clientId }));
                var (op, json) = ReadFrame(TimeSpan.FromSeconds(5));
                if (op == OpClose || !json.Contains("\"READY\"", StringComparison.Ordinal))
                {
                    SetStatus(L.N("Discord rechazó la conexión: revisa el Application ID."));
                    _logger.LogWarning("Discord RPC handshake rechazado: {Json}", Truncate(json));
                    Disconnect();
                    return false;
                }

                IsConnected = true;
                lock (_gate)
                {
                    _dirty = true;
                }

                _logger.LogInformation("Conectado a Discord Rich Presence (pipe {Index})", i);
                return true;
            }
            catch (Exception ex) when (ex is IOException or TimeoutException or JsonException)
            {
                Disconnect();
            }
        }

        return false;
    }

    private void ReadResponse()
    {
        for (int i = 0; i < 3; i++)
        {
            var (op, json) = ReadFrame(TimeSpan.FromSeconds(5));
            if (op == OpPing)
            {
                Send(OpPong, json);
                continue;
            }

            if (op == OpClose)
            {
                throw new IOException(L.T("Discord cerró la conexión."));
            }

            if (json.Contains("\"ERROR\"", StringComparison.Ordinal))
            {
                _logger.LogWarning("Discord RPC error: {Json}", Truncate(json));
            }

            return;
        }
    }

    private void Send(int opcode, string json)
    {
        var pipe = _pipe ?? throw new IOException(L.T("Sin conexión."));
        byte[] frame = EncodeFrame(opcode, json);
        pipe.Write(frame, 0, frame.Length);
        pipe.Flush();
    }

    private (int Op, string Json) ReadFrame(TimeSpan timeout)
    {
        var pipe = _pipe ?? throw new IOException(L.T("Sin conexión."));
        using var cts = new CancellationTokenSource(timeout);
        byte[] header = ReadExactly(pipe, 8, cts.Token);
        int op = BinaryPrimitives.ReadInt32LittleEndian(header);
        int length = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(4));
        if (length is < 0 or > 1024 * 1024)
        {
            throw new IOException(L.T("Trama de Discord no válida."));
        }

        byte[] body = ReadExactly(pipe, length, cts.Token);
        return (op, Encoding.UTF8.GetString(body));
    }

    private static byte[] ReadExactly(Stream stream, int count, CancellationToken ct)
    {
        byte[] buffer = new byte[count];
        int read = 0;
        try
        {
            while (read < count)
            {
                int n = stream.ReadAsync(buffer.AsMemory(read, count - read), ct).AsTask().GetAwaiter().GetResult();
                if (n == 0)
                {
                    throw new IOException(L.T("Discord cerró la conexión."));
                }

                read += n;
            }
        }
        catch (OperationCanceledException)
        {
            throw new TimeoutException(L.T("Discord no respondió a tiempo."));
        }

        return buffer;
    }

    /// <summary>Frame = int32 LE opcode + int32 LE length + UTF-8 JSON.</summary>
    public static byte[] EncodeFrame(int opcode, string json)
    {
        byte[] body = Encoding.UTF8.GetBytes(json);
        byte[] frame = new byte[8 + body.Length];
        BinaryPrimitives.WriteInt32LittleEndian(frame, opcode);
        BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(4), body.Length);
        body.CopyTo(frame, 8);
        return frame;
    }

    public static string BuildSetActivity(DiscordActivity? activity, int pid, string nonce)
    {
        JsonNode? activityNode = null;
        if (activity is not null)
        {
            var assets = new JsonObject { ["large_image"] = activity.LargeImageKey };
            if (activity.LargeImageText is { Length: > 0 } lt) assets["large_text"] = Limit(lt);
            if (activity.SmallImageKey is { Length: > 0 } sk) assets["small_image"] = sk;
            if (activity.SmallImageText is { Length: > 0 } st) assets["small_text"] = Limit(st);

            var node = new JsonObject { ["type"] = 0, ["assets"] = assets };
            if (activity.Details is { Length: > 0 } d) node["details"] = Limit(d);
            if (activity.State is { Length: > 0 } s) node["state"] = Limit(s);
            if (activity.Start is { } start) node["timestamps"] = new JsonObject { ["start"] = start.ToUnixTimeSeconds() };
            var buttons = activity.Buttons
                .Where(b => b.Label.Length > 0 && Uri.TryCreate(b.Url, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps)
                .Take(2)
                .Select(b => (JsonNode)new JsonObject { ["label"] = b.Label.Length > 32 ? b.Label[..32] : b.Label, ["url"] = b.Url })
                .ToArray();
            if (buttons.Length > 0) node["buttons"] = new JsonArray(buttons);
            activityNode = node;
        }

        var root = new JsonObject
        {
            ["cmd"] = "SET_ACTIVITY",
            ["args"] = new JsonObject { ["pid"] = pid, ["activity"] = activityNode },
            ["nonce"] = nonce,
        };
        return root.ToJsonString();
    }

    private static string Limit(string text) => text.Length > 128 ? text[..128] : text; // Discord field limit

    private static string Truncate(string s) => s.Length > 300 ? s[..300] : s;

    private void Disconnect()
    {
        IsConnected = false;
        var pipe = Interlocked.Exchange(ref _pipe, null);
        try
        {
            pipe?.Dispose();
        }
        catch (IOException)
        {
        }
    }

    private void SetStatus(string statusKey)
    {
        if (statusKey == _statusKey)
        {
            return;
        }

        _statusKey = statusKey;
        StatusChanged?.Invoke(Status);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            if (IsConnected)
            {
                Send(OpFrame, BuildSetActivity(null, Environment.ProcessId, Guid.NewGuid().ToString())); // clear the status
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
        }

        _disposed = true;
        _wake.Set();
        Disconnect();
        _thread.Join(TimeSpan.FromSeconds(2));
        _wake.Dispose();
    }
}
