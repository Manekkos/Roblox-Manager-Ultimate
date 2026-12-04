using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using Microsoft.Extensions.Logging;
using RobloxManager.Core.Models;
using RobloxManager.Core.Security;
using RobloxManager.Core.Sync;
using RobloxManager.Data;
using RobloxManager.Data.Repositories;

namespace RobloxManager.App.Services;

public sealed record AppProfileStatus(bool LoggedIn, string? Name, string Folder, string? FilePath, DateTime? LastSyncUtc, string Message, bool Ok);

/// <summary>
/// "App account": a password-protected profile file in the user's cloud folder (OneDrive by default) that roams
/// settings and resource profiles between installs/PCs. Roblox accounts and sessions never leave this PC.
/// No server is involved: each user's data lives in their own cloud storage, encrypted with their password.
/// </summary>
public sealed class AppProfileService : IDisposable
{
    public const string Extension = ".rmuprofile";
    private const string KeyName = "AppProfile.Name";
    private const string KeyFolder = "AppProfile.Folder";
    private const string KeySecret = "AppProfile.Key";
    private const string KeySalt = "AppProfile.Salt";
    private const string KeyIterations = "AppProfile.Iterations";
    private const string KeyLastSync = "AppProfile.LastSyncUtc";

    private readonly SettingsRepository _settings;
    private readonly ProfileRepository _profiles;
    private readonly AppStore _store;
    private readonly ILogger<AppProfileService> _logger;
    private readonly System.Windows.Threading.Dispatcher _dispatcher;
    private readonly object _gate = new();
    private System.Threading.Timer? _debounce;

    public AppProfileService(SettingsRepository settings, ProfileRepository profiles, AppStore store, ILogger<AppProfileService> logger, System.Windows.Threading.Dispatcher dispatcher)
    {
        _settings = settings;
        _profiles = profiles;
        _store = store;
        _logger = logger;
        _dispatcher = dispatcher;
    }

    public event Action<AppProfileStatus>? StatusChanged;

    public AppProfileStatus Status { get; private set; } = new(false, null, string.Empty, null, null, L.T("Sin sesión"), true);

    // ---------------- folder ----------------

    public static string DefaultFolder
    {
        get
        {
            string? oneDrive = Environment.GetEnvironmentVariable("OneDriveConsumer") ?? Environment.GetEnvironmentVariable("OneDrive");
            string root = !string.IsNullOrEmpty(oneDrive) && Directory.Exists(oneDrive)
                ? oneDrive
                : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            return Path.Combine(root, "RobloxManagerUltimate");
        }
    }

    public static bool IsCloudFolder(string folder)
    {
        string? oneDrive = Environment.GetEnvironmentVariable("OneDriveConsumer") ?? Environment.GetEnvironmentVariable("OneDrive");
        return (!string.IsNullOrEmpty(oneDrive) && folder.StartsWith(oneDrive, StringComparison.OrdinalIgnoreCase)) ||
               folder.Contains("Google Drive", StringComparison.OrdinalIgnoreCase) ||
               folder.Contains("Dropbox", StringComparison.OrdinalIgnoreCase) ||
               folder.Contains("iCloud", StringComparison.OrdinalIgnoreCase);
    }

    public string Folder => _settings.GetRaw(KeyFolder) is { Length: > 0 } f ? f : DefaultFolder;

    public void SetFolder(string folder)
    {
        _settings.SetRaw(KeyFolder, folder);
        Refresh(L.T("Carpeta cambiada."), true);
    }

    public IReadOnlyList<string> FindProfiles()
    {
        try
        {
            return Directory.Exists(Folder)
                ? Directory.GetFiles(Folder, "*" + Extension).Select(Path.GetFileNameWithoutExtension).OfType<string>().OrderBy(n => n).ToList()
                : Array.Empty<string>();
        }
        catch (IOException)
        {
            return Array.Empty<string>();
        }
    }

    private string FileFor(string name) => Path.Combine(Folder, name + Extension);

    // ---------------- session ----------------

    public bool IsLoggedIn => _settings.GetRaw(KeyName) is { Length: > 0 } && _settings.GetRaw(KeySecret) is { Length: > 0 };

    private (string Name, byte[] Key, byte[] Salt, int Iterations)? LoadSession()
    {
        string? name = _settings.GetRaw(KeyName);
        string? secret = _settings.GetRaw(KeySecret);
        string? salt = _settings.GetRaw(KeySalt);
        if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(secret) || string.IsNullOrEmpty(salt))
        {
            return null;
        }

        try
        {
            byte[] key = ProtectedData.Unprotect(Convert.FromBase64String(secret), null, DataProtectionScope.CurrentUser);
            int iterations = int.TryParse(_settings.GetRaw(KeyIterations), out int it) ? it : PortableProfileCrypto.Iterations;
            return (name, key, Convert.FromBase64String(salt), iterations);
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException)
        {
            return null;
        }
    }

    private void SaveSession(string name, byte[] key, byte[] salt, int iterations)
    {
        _settings.SetRaw(KeyName, name);
        _settings.SetRaw(KeySecret, Convert.ToBase64String(ProtectedData.Protect(key, null, DataProtectionScope.CurrentUser)));
        _settings.SetRaw(KeySalt, Convert.ToBase64String(salt));
        _settings.SetRaw(KeyIterations, iterations.ToString(CultureInfo.InvariantCulture));
    }

    public static string? ValidateName(string name) =>
        name.Length is < 3 or > 32 || !name.All(c => char.IsLetterOrDigit(c) || c is '_' or '-' or ' ')
            ? L.T("El nombre debe tener 3–32 caracteres (letras, números, espacio, _ o -).")
            : null;

    public static string? ValidatePassword(string password) =>
        password.Length < 8 ? L.T("La contraseña debe tener al menos 8 caracteres.") : null;

    /// <summary>Creates a new app profile from the current local configuration and signs in.</summary>
    public AppProfileStatus Create(string name, string password)
    {
        name = name.Trim();
        if (ValidateName(name) is { } nameError) return Fail(nameError);
        if (ValidatePassword(password) is { } passError) return Fail(passError);
        string file = FileFor(name);
        if (File.Exists(file)) return Fail(L.T("Ya existe un perfil con ese nombre en esta carpeta: usa «Iniciar sesión»."));

        byte[] salt = PortableProfileCrypto.NewSalt();
        byte[] key = PortableProfileCrypto.DeriveKey(password, salt);
        Directory.CreateDirectory(Folder);
        WriteFile(file, name, BuildConfig(), key, salt, PortableProfileCrypto.Iterations);
        SaveSession(name, key, salt, PortableProfileCrypto.Iterations);
        _logger.LogInformation("Perfil de la app creado: {Name}", name);
        return Refresh(L.F("Perfil «{0}» creado. Tus ajustes y perfiles se guardan solos en {1}.", name, Folder), true);
    }

    /// <summary>Signs in to an existing profile: its settings/profiles are merged into this PC.</summary>
    public AppProfileStatus Login(string name, string password)
    {
        string file = FileFor(name.Trim());
        if (!File.Exists(file)) return Fail(L.F("No se encontró el perfil «{0}» en {1}.", name, Folder));
        return LoginFromFile(file, password, remember: true);
    }

    public AppProfileStatus LoginFromFile(string file, string password, bool remember)
    {
        try
        {
            var envelope = PortableProfileCrypto.ReadEnvelope(File.ReadAllText(file));
            var config = PortableProfileCrypto.OpenWithPassword(envelope, password, out byte[] key);
            Import(config, replace: false);
            if (remember)
            {
                if (!string.Equals(Path.GetDirectoryName(file), Folder, StringComparison.OrdinalIgnoreCase))
                {
                    _settings.SetRaw(KeyFolder, Path.GetDirectoryName(file));
                }

                SaveSession(envelope.Name, key, Convert.FromBase64String(envelope.Salt), envelope.Iterations);
                _settings.SetRaw(KeyLastSync, envelope.UpdatedUtc.Ticks.ToString(CultureInfo.InvariantCulture));
                PushNow(); // write back the merged result
            }

            return Refresh(remember ? L.F("Sesión iniciada como «{0}». Configuración restaurada.", envelope.Name) : L.T("Copia importada."), true);
        }
        catch (WrongPasswordException ex)
        {
            return Fail(ex.Message);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or System.Text.Json.JsonException or FormatException or UnauthorizedAccessException)
        {
            return Fail(L.T("No se pudo leer el perfil: ") + ex.Message);
        }
    }

    public AppProfileStatus Logout()
    {
        foreach (string k in new[] { KeyName, KeySecret, KeySalt, KeyIterations, KeyLastSync })
        {
            _settings.SetRaw(k, null);
        }

        return Refresh(L.T("Sesión cerrada. Tu perfil sigue guardado en la nube; esta configuración local se mantiene."), true);
    }

    /// <summary>Exports a password-protected copy (for users without a cloud folder, or as a backup).</summary>
    public AppProfileStatus Export(string path, string password)
    {
        if (ValidatePassword(password) is { } passError) return Fail(passError);
        byte[] salt = PortableProfileCrypto.NewSalt();
        byte[] key = PortableProfileCrypto.DeriveKey(password, salt);
        string name = Path.GetFileNameWithoutExtension(path);
        WriteFile(path, name, BuildConfig(), key, salt, PortableProfileCrypto.Iterations);
        return Refresh(L.F("Copia exportada a {0}.", path), true);
    }

    // ---------------- sync ----------------

    /// <summary>Called after any change to settings or resource profiles: pushes to the cloud a few seconds later.</summary>
    public void MarkDirty()
    {
        if (!IsLoggedIn)
        {
            return;
        }

        lock (_gate)
        {
            _debounce?.Dispose();
            _debounce = new System.Threading.Timer(_ => PushNow(), null, TimeSpan.FromSeconds(3), Timeout.InfiniteTimeSpan);
        }
    }

    public AppProfileStatus PushNow()
    {
        var session = LoadSession();
        if (session is null)
        {
            return Status;
        }

        try
        {
            var (name, key, salt, iterations) = session.Value;
            Directory.CreateDirectory(Folder);
            var config = BuildConfig();
            WriteFile(FileFor(name), name, config, key, salt, iterations);
            _settings.SetRaw(KeyLastSync, config.UpdatedUtc.Ticks.ToString(CultureInfo.InvariantCulture));
            return Refresh("Sincronizado.", true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning("No se pudo guardar el perfil de la app: {Message}", ex.Message);
            return Refresh(L.T("No se pudo guardar en la nube: ") + ex.Message, false);
        }
    }

    /// <summary>At startup: if another PC (or a reinstall) saved a newer version, apply it here.</summary>
    public bool PullIfNewer()
    {
        var session = LoadSession();
        if (session is null)
        {
            Refresh(L.T("Sin sesión"), true);
            return false;
        }

        string file = FileFor(session.Value.Name);
        try
        {
            if (!File.Exists(file))
            {
                PushNow(); // cloud copy missing (deleted / new folder): recreate it from this PC
                return false;
            }

            var envelope = PortableProfileCrypto.ReadEnvelope(File.ReadAllText(file));
            long last = long.TryParse(_settings.GetRaw(KeyLastSync), out long t) ? t : 0;
            if (envelope.UpdatedUtc.Ticks <= last)
            {
                Refresh(L.T("Al día."), true);
                return false;
            }

            var config = PortableProfileCrypto.Open(envelope, session.Value.Key);
            Import(config, replace: true);
            _settings.SetRaw(KeyLastSync, envelope.UpdatedUtc.Ticks.ToString(CultureInfo.InvariantCulture));
            Refresh(L.F("Configuración actualizada desde la nube ({0:dd/MM HH:mm}).", envelope.UpdatedUtc.ToLocalTime()), true);
            return true;
        }
        catch (WrongPasswordException)
        {
            Refresh(L.T("La contraseña del perfil cambió en otro PC: vuelve a iniciar sesión."), false);
            return false;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or System.Text.Json.JsonException or FormatException or UnauthorizedAccessException)
        {
            Refresh(L.T("No se pudo leer el perfil de la nube: ") + ex.Message, false);
            return false;
        }
    }

    internal PortableConfig BuildConfig() =>
        PortableConfigApplier.Build(_profiles, _store.Settings, typeof(AppProfileService).Assembly.GetName().Version?.ToString(3) ?? string.Empty);

    /// <summary>Applies a roaming config (see <see cref="PortableConfigApplier.Apply"/>).</summary>
    internal void Import(PortableConfig config, bool replace)
    {
        // Decryption and database work may run on a worker thread; the UI-bound store must only change on the UI thread
        // (WPF collection views throw if their source collection changes from another thread).
        var settings = PortableConfigApplier.Apply(config, _profiles, _settings, _store.Settings, replace);
        var profiles = _profiles.GetAll();
        void UpdateStore()
        {
            _store.Settings = settings;
            _store.ReplaceProfiles(profiles);
        }

        if (_dispatcher.CheckAccess())
        {
            UpdateStore();
        }
        else
        {
            _dispatcher.Invoke(UpdateStore);
        }
    }

    private static void WriteFile(string file, string name, PortableConfig config, byte[] key, byte[] salt, int iterations)
    {
        string json = PortableProfileCrypto.Seal(name, config, key, salt, iterations);
        string tmp = file + ".tmp";
        File.WriteAllText(tmp, json);
        File.Move(tmp, file, overwrite: true);
    }

    private AppProfileStatus Fail(string message) => Refresh(message, false);

    private AppProfileStatus Refresh(string message, bool ok)
    {
        string? name = _settings.GetRaw(KeyName);
        bool loggedIn = IsLoggedIn;
        DateTime? last = long.TryParse(_settings.GetRaw(KeyLastSync), out long t) && t > 0 ? new DateTime(t, DateTimeKind.Utc) : null;
        Status = new AppProfileStatus(loggedIn, loggedIn ? name : null, Folder, loggedIn && name is not null ? FileFor(name) : null, loggedIn ? last : null, message, ok);
        StatusChanged?.Invoke(Status);
        return Status;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _debounce?.Dispose();
        }
    }
}
