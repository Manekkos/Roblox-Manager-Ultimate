using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using RobloxManager.App.ViewModels;
using RobloxManager.Core.Models;

namespace RobloxManager.App.Services;

/// <summary>
/// Shared UI-thread state used by every page: live instances, accounts, profiles and settings.
/// All mutations happen on the dispatcher thread.
/// </summary>
public sealed partial class AppStore : ObservableObject
{
    private readonly Dictionary<string, InstanceItemViewModel> _byKey = new();

    public ObservableCollection<InstanceItemViewModel> Instances { get; } = new();

    public ObservableCollection<Account> Accounts { get; } = new();

    public ObservableCollection<ResourceProfile> Profiles { get; } = new();

    [ObservableProperty] private AppSettings _settings = new();
    [ObservableProperty] private MonitoringSnapshot? _latest;

    public event EventHandler<MonitoringSnapshot>? SnapshotApplied;

    public InstanceItemViewModel? Find(string key) => _byKey.GetValueOrDefault(key);

    public void ApplySnapshot(MonitoringSnapshot snapshot, IReadOnlyDictionary<string, InstanceRecord> records)
    {
        var liveKeys = snapshot.Instances.Select(i => i.Process.Identity.Key).ToHashSet();
        foreach (var gone in Instances.Where(i => !liveKeys.Contains(i.Key)).ToList())
        {
            Instances.Remove(gone);
            _byKey.Remove(gone.Key);
        }

        int number = 1;
        foreach (var metrics in snapshot.Instances)
        {
            string key = metrics.Process.Identity.Key;
            if (!_byKey.TryGetValue(key, out var item))
            {
                item = new InstanceItemViewModel(metrics.Process.Identity);
                _byKey[key] = item;
                Instances.Add(item);
            }

            item.Number = number++;
            if (records.TryGetValue(key, out var record))
            {
                item.RecordId = record.Id;
                item.Label = record.Label;
                item.AccountId = record.AccountId;
                item.ProfileId = record.ProfileId;
            }

            item.AccountName = item.AccountId is { } aid && Accounts.FirstOrDefault(a => a.Id == aid) is { } acc
                ? acc.Title
                : L.T("Sin cuenta asociada");
            item.ProfileName = item.ProfileId is { } pid && Profiles.FirstOrDefault(p => p.Id == pid) is { } prof
                ? prof.Name
                : L.T("Sin perfil");

            item.Update(metrics, Settings.MemoryWarningPercent, snapshot.FpsStatus);
        }

        Latest = snapshot;
        SnapshotApplied?.Invoke(this, snapshot);
    }

    public void ReplaceAccounts(IEnumerable<Account> accounts)
    {
        Accounts.Clear();
        foreach (var a in accounts)
        {
            Accounts.Add(a);
        }
    }

    public void ReplaceProfiles(IEnumerable<ResourceProfile> profiles)
    {
        Profiles.Clear();
        foreach (var p in profiles)
        {
            Profiles.Add(p);
        }
    }
}
