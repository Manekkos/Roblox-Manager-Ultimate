using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RobloxManager.App.Services;
using RobloxManager.Core.Limits;
using RobloxManager.Core.Models;
using RobloxManager.Data.Repositories;

namespace RobloxManager.App.ViewModels;

public sealed partial class ProfilesViewModel : ObservableObject
{
    private readonly ProfileRepository _repo;
    private readonly SettingsRepository _settingsRepo;
    private readonly LimitWorkflow _workflow;
    private readonly DialogService _dialogs;
    private readonly ToastService _toasts;

    public ProfilesViewModel(AppStore store, ProfileRepository repo, SettingsRepository settingsRepo, LimitWorkflow workflow,
        DialogService dialogs, ToastService toasts, AppProfileService appProfile)
    {
        Store = store;
        _repo = repo;
        _settingsRepo = settingsRepo;
        _workflow = workflow;
        _dialogs = dialogs;
        _toasts = toasts;
        _appProfile = appProfile;
    }

    private readonly AppProfileService _appProfile;

    public AppStore Store { get; }

    public LimitEditorViewModel Editor { get; } = new();

    [ObservableProperty] private ResourceProfile? _selected;
    [ObservableProperty] private string _editName = string.Empty;
    [ObservableProperty] private string? _editDescription;
    [ObservableProperty] private bool _editMonitorGpu = true;
    [ObservableProperty] private bool _editMonitorFps = true;
    [ObservableProperty] private bool _isDefault;
    [ObservableProperty] private bool _autoApply;
    [ObservableProperty] private InstanceItemViewModel? _targetInstance;
    [ObservableProperty] private bool _isBusy;

    public string Summary => Selected is null ? string.Empty : Describe(Selected);

    partial void OnSelectedChanged(ResourceProfile? value)
    {
        if (value is null)
        {
            return;
        }

        EditName = value.Name;
        EditDescription = value.Description;
        EditMonitorGpu = value.MonitorGpu;
        EditMonitorFps = value.MonitorFps;
        Editor.LoadFromProfile(value);
        IsDefault = Store.Settings.DefaultProfileId == value.Id;
        AutoApply = Store.Settings.AutoApplyDefaultProfile;
        OnPropertyChanged(nameof(Summary));
    }

    public void Reload()
    {
        long? selectedId = Selected?.Id;
        Store.ReplaceProfiles(_repo.GetAll());
        Selected = Store.Profiles.FirstOrDefault(p => p.Id == selectedId) ?? Store.Profiles.FirstOrDefault();
    }

    public static string Describe(ResourceProfile p)
    {
        var parts = new List<string>
        {
            p.WorkingSetMaxMb is { } ws ? L.F("RAM {0} MB", ws) : L.T("RAM sin límite"),
            p.CpuLimitPercent is { } c ? $"CPU {c:0.##} %" : L.T("CPU sin límite"),
        };
        if (p.BackgroundLightMode)
        {
            parts.Add(L.T("modo ligero"));
        }

        if (p.MemoryLimitMb is { } m && p.MemoryMode == MemoryLimitMode.Hard)
        {
            parts.Add(L.F("comprometida {0} MB (estricto)", m));
        }
        if (p.AffinityMask is { } mask)
        {
            parts.Add(L.F("{0} núcleos", System.Numerics.BitOperations.PopCount(mask)));
        }

        return string.Join(" · ", parts);
    }

    [RelayCommand]
    private void Create()
    {
        string name = L.T("Nuevo perfil");
        for (int i = 2; _repo.NameExists(name); i++)
        {
            name = L.F("Nuevo perfil {0}", i);
        }

        var profile = _repo.Insert(new ResourceProfile { Name = name, MemoryMode = MemoryLimitMode.Hard, Description = L.T("Perfil personalizado.") });
        Reload();
        Selected = Store.Profiles.FirstOrDefault(p => p.Id == profile.Id);
        _appProfile.MarkDirty();
        _toasts.Show(L.T("Perfil creado"), name, ToastKind.Success, 3);
    }

    [RelayCommand]
    private void Duplicate()
    {
        if (Selected is null)
        {
            return;
        }

        var copy = _repo.Duplicate(Selected.Id);
        Reload();
        Selected = Store.Profiles.FirstOrDefault(p => p.Id == copy.Id);
        _appProfile.MarkDirty();
        _toasts.Show(L.T("Perfil duplicado"), copy.Name, ToastKind.Success, 3);
    }

    [RelayCommand]
    private void Save()
    {
        if (Selected is null)
        {
            return;
        }

        string name = EditName.Trim();
        if (name.Length == 0 || name.Length > 60)
        {
            _toasts.Show(L.T("Nombre no válido"), L.T("El nombre debe tener entre 1 y 60 caracteres."), ToastKind.Warning);
            return;
        }

        if (_repo.NameExists(name, Selected.Id))
        {
            _toasts.Show(L.T("Nombre en uso"), L.T("Ya existe un perfil con ese nombre."), ToastKind.Warning);
            return;
        }

        var profile = Selected.Clone();
        if (!Editor.WriteToProfile(profile))
        {
            _toasts.Show(L.T("Revisa los valores"), Editor.ValidationError ?? L.T("Valores no válidos."), ToastKind.Warning);
            return;
        }

        profile.Name = name;
        profile.Description = EditDescription;
        profile.MonitorGpu = EditMonitorGpu;
        profile.MonitorFps = EditMonitorFps;
        _repo.Update(profile);

        var settings = Store.Settings.Clone();
        if (IsDefault)
        {
            settings.DefaultProfileId = profile.Id;
        }
        else if (settings.DefaultProfileId == profile.Id)
        {
            settings.DefaultProfileId = null;
        }

        settings.AutoApplyDefaultProfile = AutoApply && settings.DefaultProfileId is not null;
        _settingsRepo.Save(settings);
        Store.Settings = settings;

        Reload();
        _appProfile.MarkDirty();
        _toasts.Show(L.T("Perfil guardado"), profile.Name, ToastKind.Success, 3);
    }

    [RelayCommand]
    private void Delete()
    {
        if (Selected is null)
        {
            return;
        }

        if (Selected.IsBuiltIn)
        {
            _toasts.Show(L.T("Perfil predefinido"), L.T("Los perfiles predefinidos no se pueden eliminar, pero sí editar o duplicar."), ToastKind.Info);
            return;
        }

        if (!_dialogs.Confirm(L.T("Eliminar perfil"), L.F("¿Eliminar el perfil «{0}»? Las instancias que lo usan conservan los límites ya aplicados.", Selected.Name), L.T("Eliminar"), danger: true))
        {
            return;
        }

        if (Store.Settings.DefaultProfileId == Selected.Id)
        {
            var settings = Store.Settings.Clone();
            settings.DefaultProfileId = null;
            settings.AutoApplyDefaultProfile = false;
            _settingsRepo.Save(settings);
            Store.Settings = settings;
        }

        _repo.Delete(Selected.Id);
        Selected = null;
        Reload();
        _appProfile.MarkDirty();
    }

    [RelayCommand]
    private async Task ApplyToInstanceAsync()
    {
        if (Selected is null || TargetInstance is not { } instance)
        {
            _toasts.Show(L.T("Selecciona una instancia"), L.T("Elige la instancia a la que aplicar el perfil."), ToastKind.Info);
            return;
        }

        var request = Selected.ToRequest();
        if (ResourceLimiter.Validate(request) is { } error)
        {
            _toasts.Show(L.T("Perfil no válido"), error, ToastKind.Warning);
            return;
        }

        IsBusy = true;
        try
        {
            await _workflow.ApplyAsync(instance, request, Selected.Id);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task ApplyToAllAsync()
    {
        if (Selected is null || Store.Instances.Count == 0)
        {
            return;
        }

        if (!_dialogs.Confirm("Aplicar a todas", L.F("¿Aplicar «{0}» a las {1} instancias activas?", Selected.Name, Store.Instances.Count)))
        {
            return;
        }

        IsBusy = true;
        try
        {
            foreach (var instance in Store.Instances.ToList())
            {
                await _workflow.ApplyAsync(instance, Selected.ToRequest(), Selected.Id);
            }
        }
        finally
        {
            IsBusy = false;
        }
    }
}
