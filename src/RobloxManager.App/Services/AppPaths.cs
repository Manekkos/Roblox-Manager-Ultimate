using System.IO;

namespace RobloxManager.App.Services;

/// <summary>Per-user data locations (%LOCALAPPDATA%\RobloxManagerUltimate). Never inside Program Files.</summary>
public sealed class AppPaths
{
    public AppPaths(string? root = null)
    {
        Root = root ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RobloxManagerUltimate");
        Directory.CreateDirectory(Root);
        Directory.CreateDirectory(LogsDirectory);
        Directory.CreateDirectory(AvatarsDirectory);
    }

    public string Root { get; }

    public string DatabasePath => Path.Combine(Root, "data.db");

    public string LogsDirectory => Path.Combine(Root, "logs");

    public string AvatarsDirectory => Path.Combine(Root, "avatars");
}
