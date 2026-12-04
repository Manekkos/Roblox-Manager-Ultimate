using System.Collections.ObjectModel;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using RobloxManager.App.Services;

namespace RobloxManager.App.ViewModels;

/// <summary>App account page: create / sign in to a password-protected profile that roams settings and profiles.</summary>
public sealed partial class AppAccountViewModel : ObservableObject
{
    private readonly AppProfileService _service;
    private readonly ToastService _toasts;
    private readonly DialogService _dialogs;
    private readonly SettingsViewModel _settingsVm;
    private readonly ProfilesViewModel _profilesVm;
    private readonly AccountsViewModel _accountsVm;
    private readonly Dispatcher _dispatcher;

    public AppAccountViewModel(AppProfileService service, ToastService toasts, DialogService dialogs, SettingsViewModel settingsVm,
        ProfilesViewModel profilesVm, AccountsViewModel accountsVm, Dispatcher dispatcher)
    {
        _service = service;
        _toasts = toasts;
        _dialogs = dialogs;
        _settingsVm = settingsVm;
        _profilesVm = profilesVm;
        _accountsVm = accountsVm;
        _dispatcher = dispatcher;
        service.StatusChanged += s => _dispatcher.BeginInvoke(() => Apply(s));
        Apply(service.Status);
        RefreshProfiles();
    }

    public ObservableCollection<string> FoundProfiles { get; } = new();

    [ObservableProperty] private bool _isLoggedIn;
    [ObservableProperty] private string? _profileName;
    [ObservableProperty] private string _folder = string.Empty;
    [ObservableProperty] private string? _filePath;
    [ObservableProperty] private string _lastSyncText = L.T("Nunca");
    [ObservableProperty] private string? _statusMessage;
    [ObservableProperty] private bool _statusOk = true;
    [ObservableProperty] private bool _isCloudFolder;
    [ObservableProperty] private string _newName = string.Empty;
    [ObservableProperty] private string? _loginName;
    [ObservableProperty] private bool _isBusy;

    /// <summary>Short text for the sidebar card.</summary>
    [ObservableProperty] private string _sidebarText = L.T("Sin sesión · toca para crear tu perfil");

    private void Apply(AppProfileStatus s)
    {
        IsLoggedIn = s.LoggedIn;
        ProfileName = s.Name;
        Folder = s.Folder;
        FilePath = s.FilePath;
        LastSyncText = s.LastSyncUtc is { } t ? t.ToLocalTime().ToString(L.T("dd/MM/yyyy HH:mm:ss")) : L.T("Nunca");
        StatusMessage = s.Message;
        StatusOk = s.Ok;
        IsCloudFolder = AppProfileService.IsCloudFolder(s.Folder);
        SidebarText = s.LoggedIn ? $"{s.Name} · {(s.Ok ? L.T("sincronizado") : L.T("error de sincronización"))}" : L.T("Sin sesión · toca para crear tu perfil");
    }

    public void RefreshProfiles()
    {
        FoundProfiles.Clear();
        foreach (string name in _service.FindProfiles())
        {
            FoundProfiles.Add(name);
        }

        LoginName ??= FoundProfiles.FirstOrDefault();
    }

    private void ReloadEverything()
    {
        _settingsVm.Load();
        _settingsVm.ApplyRuntime(_settingsVm.Store.Settings);
        _profilesVm.Reload();
        _accountsVm.Reload();
    }

    public async Task CreateAsync(string password, string repeat)
    {
        if (password != repeat)
        {
            _toasts.Show(L.T("Las contraseñas no coinciden"), L.T("Escribe la misma contraseña dos veces."), ToastKind.Warning);
            return;
        }

        IsBusy = true;
        try
        {
            string name = NewName;
            var s = await Task.Run(() => _service.Create(name, password));
            _toasts.Show(s.Ok ? L.T("Perfil creado") : L.T("No se pudo crear"), s.Message, s.Ok ? ToastKind.Success : ToastKind.Warning, 8);
            RefreshProfiles();
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task LoginAsync(string password)
    {
        if (string.IsNullOrWhiteSpace(LoginName))
        {
            _toasts.Show(L.T("Elige un perfil"), L.T("No hay perfiles en la carpeta seleccionada. Crea uno o cambia de carpeta."), ToastKind.Info);
            return;
        }

        IsBusy = true;
        try
        {
            string name = LoginName;
            var s = await Task.Run(() => _service.Login(name, password)); // PBKDF2 takes ~0.5 s: off the UI thread
            if (s.Ok)
            {
                ReloadEverything();
            }

            _toasts.Show(s.Ok ? L.T("Sesión iniciada") : L.T("No se pudo iniciar sesión"), s.Message, s.Ok ? ToastKind.Success : ToastKind.Warning, 8);
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task ImportAsync(string file, string password)
    {
        IsBusy = true;
        try
        {
            var s = await Task.Run(() => _service.LoginFromFile(file, password, remember: false));
            if (s.Ok)
            {
                ReloadEverything();
            }

            _toasts.Show(s.Ok ? L.T("Copia importada") : L.T("No se pudo importar"), s.Message, s.Ok ? ToastKind.Success : ToastKind.Warning, 8);
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task ExportAsync(string file, string password)
    {
        IsBusy = true;
        try
        {
            var s = await Task.Run(() => _service.Export(file, password));
            _toasts.Show(s.Ok ? L.T("Copia exportada") : L.T("No se pudo exportar"), s.Message, s.Ok ? ToastKind.Success : ToastKind.Warning, 8);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task SyncNowAsync()
    {
        IsBusy = true;
        try
        {
            bool pulled = await Task.Run(_service.PullIfNewer);
            if (pulled)
            {
                ReloadEverything();
            }

            var s = await Task.Run(_service.PushNow);
            _toasts.Show(s.Ok ? L.T("Sincronizado") : L.T("Error al sincronizar"), s.Message, s.Ok ? ToastKind.Success : ToastKind.Warning, 5);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void Logout()
    {
        if (_dialogs.Confirm(L.T("Cerrar sesión"), L.T("Tu perfil seguirá guardado en la nube. Este PC dejará de sincronizarse hasta que vuelvas a iniciar sesión. ¿Continuar?"), L.T("Cerrar sesión")))
        {
            _service.Logout();
        }
    }

    [RelayCommand]
    private void ChangeFolder()
    {
        var dialog = new OpenFolderDialog { Title = L.T("Carpeta donde guardar tu perfil (OneDrive, Google Drive, Dropbox…)"), InitialDirectory = Folder };
        if (dialog.ShowDialog() == true)
        {
            _service.SetFolder(dialog.FolderName);
            LoginName = null;
            RefreshProfiles();
        }
    }

    [RelayCommand]
    private void ResetFolder()
    {
        _service.SetFolder(AppProfileService.DefaultFolder);
        LoginName = null;
        RefreshProfiles();
    }

    [RelayCommand]
    private void RefreshList() => RefreshProfiles();
}
