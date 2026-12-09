using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RobloxManager.App.Services;
using RobloxManager.Core.Models;
using RobloxManager.Core.Processes;

namespace RobloxManager.App.ViewModels;

public sealed partial class InstancesViewModel : ObservableObject
{
    private readonly InstanceService _service;
    private readonly LimitWorkflow _workflow;
    private readonly DialogService _dialogs;
    private readonly ToastService _toasts;
    private readonly MainNavigation _navigation;

    public InstancesViewModel(AppStore store, InstanceService service, LimitWorkflow workflow, DialogService dialogs,
        ToastService toasts, MainNavigation navigation, RobloxWindowsViewModel windows)
    {
        Windows = windows;
        Store = store;
        _service = service;
        _workflow = workflow;
        _dialogs = dialogs;
        _toasts = toasts;
        _navigation = navigation;
        store.Instances.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(HasInstances));
            if (ConfigItem is not null && !store.Instances.Contains(ConfigItem))
            {
                IsConfigOpen = false;
                ConfigItem = null;
            }
        };
    }

    public AppStore Store { get; }

    /// <summary>"Organizar ventanas" and window titles.</summary>
    public RobloxWindowsViewModel Windows { get; }

    public LimitEditorViewModel Editor { get; } = new();

    public bool HasInstances => Store.Instances.Count > 0;

    public bool ProtocolRegistered { get; } = RobloxLauncher.IsRobloxProtocolRegistered();

    [ObservableProperty] private string _placeIdText = string.Empty;
    [ObservableProperty] private bool _isConfigOpen;
    [ObservableProperty] private InstanceItemViewModel? _configItem;
    [ObservableProperty] private ResourceProfile? _configProfile;
    [ObservableProperty] private Account? _configAccount;
    [ObservableProperty] private string? _configLabel;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string? _configResultText;
    [ObservableProperty] private bool _configResultOk;

    partial void OnConfigProfileChanged(ResourceProfile? value)
    {
        if (value is not null)
        {
            Editor.LoadFromProfile(value);
        }
    }

    [RelayCommand]
    private void Launch()
    {
        long? placeId = null;
        string text = PlaceIdText.Trim();
        if (text.Length > 0)
        {
            if (!long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out long id) || id <= 0)
            {
                _toasts.Show(L.T("Place ID no válido"), L.T("Introduce solo el número de la experiencia (p. ej. 920587237)."), ToastKind.Warning);
                return;
            }

            placeId = id;
        }
        else if (Store.Settings.DefaultPlaceId is { } def)
        {
            placeId = def;
        }

        var result = RobloxLauncher.LaunchExperience(placeId);
        _toasts.Show(result.Success ? L.T("Abriendo Roblox") : L.T("No se pudo abrir"), result.Message, result.Success ? ToastKind.Info : ToastKind.Error);
    }

    [RelayCommand]
    private void OpenLogin()
    {
        var result = RobloxLauncher.OpenOfficialLogin();
        _toasts.Show(result.Success ? L.T("Login oficial") : L.T("Error"), result.Message, result.Success ? ToastKind.Info : ToastKind.Error);
    }

    [RelayCommand]
    private void Configure(InstanceItemViewModel? item)
    {
        if (item is null)
        {
            return;
        }

        ConfigItem = item;
        ConfigProfile = null;
        Editor.LoadFromState(item.Limits);
        ConfigProfile = item.ProfileId is { } pid ? Store.Profiles.FirstOrDefault(p => p.Id == pid) : null;
        if (ConfigProfile is null)
        {
            Editor.LoadFromState(item.Limits);
        }

        ConfigAccount = item.AccountId is { } aid ? Store.Accounts.FirstOrDefault(a => a.Id == aid) : null;
        ConfigLabel = item.Label;
        ConfigResultText = item.LastResultText;
        ConfigResultOk = item.LastResultOk;
        IsConfigOpen = true;
    }

    [RelayCommand]
    private void CloseConfig() => IsConfigOpen = false;

    [RelayCommand]
    private async Task ApplyConfigAsync()
    {
        if (ConfigItem is not { } item)
        {
            return;
        }

        var request = Editor.BuildRequest();
        if (request is null)
        {
            _toasts.Show(L.T("Revisa los valores"), Editor.ValidationError ?? L.T("Valores no válidos."), ToastKind.Warning);
            return;
        }

        IsBusy = true;
        try
        {
            if (item.AccountId != ConfigAccount?.Id)
            {
                await _service.AssignAccountAsync(item, ConfigAccount?.Id);
            }

            if (item.Label != ConfigLabel)
            {
                await _service.SetLabelAsync(item, ConfigLabel);
            }

            var result = await _workflow.ApplyAsync(item, request, ConfigProfile?.Id);
            if (result is not null)
            {
                ConfigResultText = result.Summary;
                ConfigResultOk = result.Success;
            }
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task RemoveLimitsAsync(InstanceItemViewModel? item)
    {
        item ??= ConfigItem;
        if (item is null)
        {
            return;
        }

        IsBusy = true;
        try
        {
            var result = await _workflow.RemoveAsync(item);
            if (item == ConfigItem)
            {
                ConfigResultText = result.Summary;
                ConfigResultOk = result.Success;
                Editor.Reset();
                ConfigProfile = null;
            }
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void Focus(InstanceItemViewModel? item)
    {
        if (item is null)
        {
            return;
        }

        if (!WindowEnumerator.Focus(item.WindowHandle))
        {
            _toasts.Show(L.T("Sin ventana"), L.T("La instancia no tiene una ventana visible."), ToastKind.Warning, 4);
        }
    }

    [RelayCommand]
    private void CloseInstance(InstanceItemViewModel? item)
    {
        if (item is null)
        {
            return;
        }

        if (Store.Settings.ConfirmBeforeClosingInstances &&
            !_dialogs.Confirm(L.T("Cerrar instancia"), L.F("¿Cerrar {0} (PID {1}) de forma normal? Roblox recibirá la misma orden que al pulsar la X.", item.DisplayName, item.Pid)))
        {
            return;
        }

        var result = _service.RequestClose(item);
        _toasts.Show(result.Success ? L.T("Cerrando") : L.T("No se pudo cerrar"), result.Message, result.Success ? ToastKind.Info : ToastKind.Warning);
    }

    /// <summary>Normal close (same as pressing the X) of every Roblox window, after one confirmation.</summary>
    [RelayCommand]
    private void CloseAll()
    {
        var open = Store.Instances.Where(i => i.WindowHandle != IntPtr.Zero).ToList();
        if (open.Count == 0)
        {
            _toasts.Show(L.T("Cerrar todas"), L.T("No hay ninguna ventana de Roblox abierta."), ToastKind.Info);
            return;
        }

        if (!_dialogs.Confirm(L.T("Cerrar todas"),
                L.Plural(open.Count, "¿Cerrar {0} ventana de Roblox? Recibirá la misma orden que al pulsar la X.",
                    "¿Cerrar las {0} ventanas de Roblox? Recibirán la misma orden que al pulsar la X."),
                L.T("Cerrar todas"), danger: true))
        {
            return;
        }

        int ok = open.Count(i => _service.RequestClose(i).Success);
        _toasts.Show(L.T("Cerrando"), L.F("Cierre pedido a {0} de {1} ventanas.", ok, open.Count), ok == open.Count ? ToastKind.Info : ToastKind.Warning);
    }

    [RelayCommand]
    private void ForceClose(InstanceItemViewModel? item)
    {
        if (item is null)
        {
            return;
        }

        if (!_dialogs.Confirm(L.T("Forzar cierre"),
                L.F("Se finalizará inmediatamente {0} (PID {1}) sin guardar. Úsalo solo si la instancia está bloqueada. ¿Continuar?", item.DisplayName, item.Pid),
                L.T("Forzar cierre"), danger: true))
        {
            return;
        }

        var result = _service.ForceTerminate(item);
        _toasts.Show(result.Success ? L.T("Instancia finalizada") : L.T("No se pudo finalizar"), result.Message, result.Success ? ToastKind.Success : ToastKind.Error);
    }

    [RelayCommand]
    private void OpenDetails(InstanceItemViewModel? item) => _navigation.NavigateTo(Page.ResourceManager, item);

    [RelayCommand]
    private void Optimize(InstanceItemViewModel? item)
    {
        if (item is not null)
        {
            _navigation.NavigateTo(Page.ResourceManager, new OptimizeRequest(item));
        }
    }

    [RelayCommand]
    private void Refresh() => _service.RefreshNow();
}
