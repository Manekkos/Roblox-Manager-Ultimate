using RobloxManager.Core.Models;
using RobloxManager.Core.Sync;
using RobloxManager.Data.Repositories;

namespace RobloxManager.Data;

/// <summary>Builds and applies roaming configuration (settings + resource profiles; never Roblox accounts).</summary>
public static class PortableConfigApplier
{
    public static PortableConfig Build(ProfileRepository profiles, AppSettings settings, string appVersion)
    {
        var all = profiles.GetAll();
        return new PortableConfig
        {
            UpdatedUtc = DateTime.UtcNow,
            AppVersion = appVersion,
            Settings = PortableSettings.From(settings),
            Profiles = all.Select(PortableProfile.From).ToList(),
            DefaultProfileName = all.FirstOrDefault(p => p.Id == settings.DefaultProfileId)?.Name,
        };
    }

    /// <summary>
    /// Profiles are matched by name, so existing ids — and the accounts that use them on this PC — are kept.
    /// replace=true also deletes local custom profiles that no longer exist in the roaming copy.
    /// Returns the new local settings (already saved).
    /// </summary>
    public static AppSettings Apply(PortableConfig config, ProfileRepository profiles, SettingsRepository settingsRepo, AppSettings current, bool replace)
    {
        var local = profiles.GetAll();
        foreach (var remote in config.Profiles.Where(p => !string.IsNullOrWhiteSpace(p.Name)))
        {
            var existing = local.FirstOrDefault(p => p.Name.Equals(remote.Name, StringComparison.OrdinalIgnoreCase));
            if (existing is not null)
            {
                remote.ApplyTo(existing);
                profiles.Update(existing);
            }
            else
            {
                var created = new ResourceProfile();
                remote.ApplyTo(created);
                profiles.Insert(created);
            }
        }

        if (replace)
        {
            var names = config.Profiles.Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var p in local.Where(p => !p.IsBuiltIn && !names.Contains(p.Name)))
            {
                profiles.Delete(p.Id);
            }
        }

        var settings = current.Clone();
        config.Settings.ApplyTo(settings);
        settings.DefaultProfileId = config.DefaultProfileName is { } dn
            ? profiles.GetAll().FirstOrDefault(p => p.Name.Equals(dn, StringComparison.OrdinalIgnoreCase))?.Id
            : null;
        settingsRepo.Save(settings);
        return settings;
    }
}
