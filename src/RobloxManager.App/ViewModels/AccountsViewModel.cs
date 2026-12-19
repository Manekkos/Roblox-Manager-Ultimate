using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RobloxManager.App.Services;
using RobloxManager.Core.Accounts;
using RobloxManager.Core.Models;
using RobloxManager.Core.Processes;
using RobloxManager.Data.Repositories;

namespace RobloxManager.App.ViewModels;

public sealed partial class AccountItemViewModel : ObservableObject
{
    public AccountItemViewModel(Account model) => Model = model;

    public Account Model { get; private set; }

    public long Id => Model.Id;

    public string Title => Model.Title;

    public string Subtitle => Model.RobloxUserId is { } id ? $"@{Model.Username} · ID {id}" : $"@{Model.Username}";

    public string? AvatarPath => Model.AvatarCachePath;

    public bool CanLaunch => Model.HasSession;

    public string SessionKey => !Model.HasSession ? "muted" : Model.SessionState == SessionState.Expired ? "error" : "ok";

    public string SessionText => !Model.HasSession
        ? L.T("Sin sesión")
        : Model.SessionState == SessionState.Expired ? L.T("Sesión caducada") : L.T("Sesión guardada");

    public string LastLaunchText => Model.LastLaunchUtc is { } t ? L.F("Última vez: {0:dd/MM HH:mm}", t.ToLocalTime()) : L.T("Nunca lanzada");

    /// <summary>1-based position in the full Accounts order (the order the anti-AFK and "Organizar ventanas" follow).</summary>
    public int Position { get; init; }

    [ObservableProperty] private bool _isChecked;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _instancesText = string.Empty;
    [ObservableProperty] private int _activeInstances;
    [ObservableProperty] private string _profileName = L.T("Sin perfil");
}

/// <summary>
/// Account manager: sign in once through the official roblox.com login, keep the session (DPAPI-encrypted),
/// and launch Roblox as any saved account — one or many at a time — with each account's RAM/CPU profile.
/// </summary>
public sealed partial class AccountsViewModel : ObservableObject
{
    private readonly AccountRepository _repo;
    private readonly AccountLauncher _launcher;
    private readonly InstanceService _instances;
    private readonly DialogService _dialogs;
    private readonly ToastService _toasts;

    public AccountsViewModel(AppStore store, AccountRepository repo, AccountLauncher launcher, InstanceService instances,
        DialogService dialogs, ToastService toasts, RobloxWindowsViewModel windows)
    {
        Store = store;
        Windows = windows;
        _repo = repo;
        _launcher = launcher;
        _instances = instances;
        _dialogs = dialogs;
        _toasts = toasts;
        store.SnapshotApplied += (_, _) => UpdateAssociations();
    }

    public AppStore Store { get; }

    /// <summary>"Abrir en": the monitor for the Roblox windows.</summary>
    public RobloxWindowsViewModel Windows { get; }

    public ObservableCollection<AccountItemViewModel> Items { get; } = new();

    public ObservableCollection<InstanceItemViewModel> SelectedInstances { get; } = new();

    public bool RobloxInstalled { get; } = AccountLauncher.IsPlayerProtocolRegistered();

    [ObservableProperty] private AccountItemViewModel? _selected;
    [ObservableProperty] private bool _isEditorOpen;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _search = string.Empty;
    [ObservableProperty] private string _targetText = string.Empty;
    [ObservableProperty] private string _jobIdText = string.Empty;
    [ObservableProperty] private string? _launchStatus;

    // editor
    [ObservableProperty] private string? _editAlias;
    [ObservableProperty] private string? _editNotes;
    [ObservableProperty] private string _editDefaultPlace = string.Empty;
    [ObservableProperty] private ResourceProfile? _editProfile;
    [ObservableProperty] private InstanceItemViewModel? _joinFromInstance;
    [ObservableProperty] private InstanceItemViewModel? _instanceToAssign;

    public int CheckedCount => Items.Count(i => i.IsChecked);

    partial void OnSelectedChanged(AccountItemViewModel? value)
    {
        if (value is null)
        {
            IsEditorOpen = false;
            return;
        }

        EditAlias = value.Model.Alias;
        EditNotes = value.Model.Notes;
        EditDefaultPlace = value.Model.DefaultPlaceId?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
        EditProfile = value.Model.ProfileId is { } pid ? Store.Profiles.FirstOrDefault(p => p.Id == pid) : null;
        IsEditorOpen = true;
        UpdateAssociations();
    }

    partial void OnSearchChanged(string value) => Reload();

    /// <summary>"Join the server of…": reads the place and JobId the chosen instance is in from its Roblox log.</summary>
    partial void OnJoinFromInstanceChanged(InstanceItemViewModel? value)
    {
        if (value is null)
        {
            return;
        }

        var identity = value.Identity;
        string who = value.AccountId is null ? value.DisplayName : value.AccountName;
        Task.Run(() => RobloxLogTracker.ReadCurrentServer(identity.CreationTimeUtc)).ContinueWith(t =>
        {
            if (t.Result is { } join)
            {
                TargetText = join.PlaceId.ToString(CultureInfo.InvariantCulture);
                JobIdText = join.JobId;
                LaunchStatus = L.F("Destino: el servidor de {0} (place {1}). Marca las cuentas y pulsa «Jugar con las marcadas».", who, join.PlaceId);
            }
            else
            {
                _toasts.Show(L.T("Servidor no encontrado"), L.F("No se encontró en el registro de Roblox en qué servidor está {0}. Espera a que termine de entrar al juego.", who), ToastKind.Warning, 8);
            }
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    public void Reload()
    {
        var accounts = _repo.GetAll();
        Store.ReplaceAccounts(accounts);
        long? selectedId = Selected?.Id;
        var checkedIds = Items.Where(i => i.IsChecked).Select(i => i.Id).ToHashSet();
        var positions = accounts.Select((a, i) => (a.Id, Position: i + 1)).ToDictionary(x => x.Id, x => x.Position);
        Items.Clear();
        foreach (var account in accounts.Where(Matches))
        {
            var item = new AccountItemViewModel(account) { IsChecked = checkedIds.Contains(account.Id), Position = positions[account.Id] };
            item.ProfileName = account.ProfileId is { } pid && Store.Profiles.FirstOrDefault(p => p.Id == pid) is { } p ? p.Name : L.T("Sin perfil");
            item.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(AccountItemViewModel.IsChecked))
                {
                    OnPropertyChanged(nameof(CheckedCount));
                }
            };
            Items.Add(item);
        }

        OnPropertyChanged(nameof(CheckedCount));
        if (selectedId is { } id)
        {
            Selected = Items.FirstOrDefault(i => i.Id == id);
        }

        UpdateAssociations();
    }

    private bool Matches(Account a) =>
        string.IsNullOrWhiteSpace(Search) ||
        a.Username.Contains(Search, StringComparison.OrdinalIgnoreCase) ||
        (a.Alias?.Contains(Search, StringComparison.OrdinalIgnoreCase) ?? false) ||
        (a.DisplayName?.Contains(Search, StringComparison.OrdinalIgnoreCase) ?? false);

    private void UpdateAssociations()
    {
        foreach (var item in Items)
        {
            var active = Store.Instances.Where(i => i.AccountId == item.Id).ToList();
            item.ActiveInstances = active.Count;
            item.InstancesText = active.Count == 0 ? string.Empty : L.F("● Jugando ({0})", active.Count);
        }

        var current = Selected is null ? new List<InstanceItemViewModel>() : Store.Instances.Where(i => i.AccountId == Selected.Id).ToList();
        if (!current.SequenceEqual(SelectedInstances))
        {
            SelectedInstances.Clear();
            foreach (var i in current)
            {
                SelectedInstances.Add(i);
            }
        }
    }

    // ---------------- Order ----------------

    [RelayCommand]
    private void SortByName()
    {
        if (!_dialogs.Confirm(L.T("Ordenar por nombre"),
                L.T("Las cuentas se ordenarán por su nombre (Alt 2 antes que Alt 10) y se perderá el orden que pusiste con las flechas. El antikick y «Organizar ventanas» seguirán el nuevo orden."),
                L.T("Ordenar")))
        {
            return;
        }

        _repo.SortByName();
        Reload();
        _instances.RefreshNow();
    }

    [RelayCommand]
    private void MoveUp(AccountItemViewModel? item) => Move(item, -1);

    [RelayCommand]
    private void MoveDown(AccountItemViewModel? item) => Move(item, +1);

    /// <summary>Swaps the account with its visible neighbour and saves the new order for everything that follows it.</summary>
    private void Move(AccountItemViewModel? item, int direction)
    {
        if (item is null)
        {
            return;
        }

        int index = Items.IndexOf(item);
        int target = index + direction;
        if (index < 0 || target < 0 || target >= Items.Count)
        {
            return;
        }

        var order = Store.Accounts.Select(a => a.Id).ToList();
        long neighbour = Items[target].Id;
        order.Remove(item.Id);
        int at = order.IndexOf(neighbour);
        order.Insert(direction < 0 ? at : at + 1, item.Id);
        _repo.SetOrder(order);
        Reload();
        _instances.RefreshNow();
    }

    // ---------------- Sign in ----------------

    [RelayCommand]
    private async Task AddAccountAsync()
    {
        var (account, error) = await _launcher.SignInAsync();
        if (error is not null)
        {
            _toasts.Show(L.T("No se guardó la cuenta"), error, ToastKind.Warning, 8);
            return;
        }

        if (account is null)
        {
            return; // cancelled
        }

        Reload();
        Selected = Items.FirstOrDefault(i => i.Id == account.Id);
        _toasts.Show(L.T("Cuenta añadida"), L.F("{0} (@{1}). Ya puedes jugar sin volver a iniciar sesión.", account.Title, account.Username), ToastKind.Success);
    }

    [RelayCommand]
    private async Task ReloginAsync(AccountItemViewModel? item)
    {
        item ??= Selected;
        if (item is null)
        {
            return;
        }

        var (account, error) = await _launcher.SignInAsync(item.Model);
        if (error is not null)
        {
            _toasts.Show(L.T("Cuenta distinta"), error, ToastKind.Warning, 8);
            return;
        }

        if (account is not null)
        {
            Reload();
            _toasts.Show(L.T("Sesión renovada"), account.Title, ToastKind.Success, 3);
        }
    }

    [RelayCommand]
    private async Task CheckSessionsAsync()
    {
        IsBusy = true;
        try
        {
            var (valid, expired) = await _launcher.ValidateSessionsAsync(Items.Select(i => i.Model).ToList());
            Reload();
            _toasts.Show(L.T("Sesiones comprobadas"), L.F("{0} válidas · {1} caducadas", valid, expired), expired > 0 ? ToastKind.Warning : ToastKind.Success);
        }
        finally
        {
            IsBusy = false;
        }
    }

    // ---------------- Launch ----------------

    private bool TryGetTarget(AccountItemViewModel item, out JoinTarget? target)
    {
        target = null;
        string text = TargetText.Trim();
        if (text.Length == 0 && item.Model.DefaultPlaceId is { } accountPlace)
        {
            text = accountPlace.ToString(CultureInfo.InvariantCulture);
        }

        if (text.Length == 0 && Store.Settings.DefaultPlaceId is { } defaultPlace)
        {
            text = defaultPlace.ToString(CultureInfo.InvariantCulture);
        }

        if (text.Length == 0)
        {
            return true; // no target → open the Roblox app home
        }

        target = RobloxLaunchUri.TryParseTarget(text, JobIdText);
        if (target is null)
        {
            _toasts.Show(L.T("Destino no válido"), L.T("Escribe un Place ID o pega el enlace del juego (roblox.com/games/…) o de un servidor privado."), ToastKind.Warning);
            return false;
        }

        return true;
    }

    [RelayCommand]
    private async Task LaunchAsync(AccountItemViewModel? item)
    {
        item ??= Selected;
        if (item is null || !TryGetTarget(item, out var target))
        {
            return;
        }

        if (IsInGame(item) && !_dialogs.Confirm(L.T("Esta cuenta ya está jugando"),
                L.F("{0} ya tiene una ventana de Roblox abierta. Si la abres otra vez, Roblox expulsará la partida que ya tienes. ¿Abrirla de todos modos?", item.Title),
                L.T("Abrir otra vez")))
        {
            return;
        }

        item.IsBusy = true;
        try
        {
            var result = await _launcher.LaunchAsync(item.Model, target);
            LaunchStatus = result.Message;
            _toasts.Show(result.Success ? L.T("Abriendo Roblox") : L.T("No se pudo abrir"), result.Message, result.Success ? ToastKind.Success : ToastKind.Error, 8);
            if (!result.Success)
            {
                Reload();
            }
        }
        finally
        {
            item.IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task LaunchCheckedAsync()
    {
        var marked = Items.Where(i => i.IsChecked && i.CanLaunch).ToList();
        if (marked.Count == 0)
        {
            _toasts.Show(L.T("Ninguna cuenta marcada"), L.T("Marca las casillas de las cuentas (con sesión guardada) que quieres abrir."), ToastKind.Info);
            return;
        }

        // Accounts already in a game are skipped: opening them again would make Roblox kick the running game.
        var list = marked.Where(i => !IsInGame(i)).ToList();
        int skipped = marked.Count - list.Count;
        if (list.Count == 0)
        {
            _toasts.Show(L.T("Ya están jugando"), L.T("Todas las cuentas marcadas ya tienen su ventana de Roblox abierta."), ToastKind.Info);
            return;
        }

        IsBusy = true;
        int ok = 0;
        try
        {
            for (int i = 0; i < list.Count; i++)
            {
                var item = list[i];
                if (!TryGetTarget(item, out var target))
                {
                    return;
                }

                LaunchStatus = L.F("Abriendo {0}/{1}: {2}…", i + 1, list.Count, item.Title);
                item.IsBusy = true;
                var result = await _launcher.LaunchAsync(item.Model, target);
                item.IsBusy = false;
                if (result.Success)
                {
                    ok++;
                }
                else
                {
                    _toasts.Show(L.F("{0}: no se pudo abrir", item.Title), result.Message, ToastKind.Error, 8);
                }

                if (i < list.Count - 1)
                {
                    await Task.Delay(TimeSpan.FromSeconds(Math.Clamp(Store.Settings.LaunchDelaySeconds, 2, 60)));
                }
            }

            LaunchStatus = L.F("{0} de {1} cuentas lanzadas.", ok, list.Count)
                           + (skipped > 0 ? " " + L.Plural(skipped, "{0} ya estaba jugando y no se ha vuelto a abrir.", "{0} ya estaban jugando y no se han vuelto a abrir.") : string.Empty);
            _toasts.Show(L.T("Lanzamiento múltiple"), LaunchStatus, ok == list.Count ? ToastKind.Success : ToastKind.Warning);
        }
        finally
        {
            IsBusy = false;
            Reload();
        }
    }

    /// <summary>The account has a Roblox client with a game window (a client only in the tray is not playing).</summary>
    private bool IsInGame(AccountItemViewModel item) =>
        Store.Instances.Any(i => i.AccountId == item.Id && i.WindowHandle != IntPtr.Zero);

    [RelayCommand]
    private void ToggleCheckAll()
    {
        bool check = Items.Any(i => !i.IsChecked);
        foreach (var item in Items)
        {
            item.IsChecked = check && item.CanLaunch;
        }
    }

    // ---------------- Editor ----------------

    [RelayCommand]
    private void Save()
    {
        if (Selected is not { } item)
        {
            return;
        }

        long? place = null;
        if (!string.IsNullOrWhiteSpace(EditDefaultPlace))
        {
            place = RobloxLaunchUri.TryParseTarget(EditDefaultPlace)?.PlaceId;
            if (place is null)
            {
                _toasts.Show(L.T("Place ID no válido"), L.T("Escribe un número o pega el enlace del juego."), ToastKind.Warning);
                return;
            }
        }

        var account = item.Model;
        account.Alias = string.IsNullOrWhiteSpace(EditAlias) ? null : EditAlias.Trim();
        account.Notes = string.IsNullOrWhiteSpace(EditNotes) ? null : EditNotes;
        account.DefaultPlaceId = place;
        account.ProfileId = EditProfile?.Id;
        _repo.Update(account);
        Reload();
        _instances.RefreshNow();
        _toasts.Show(L.T("Cuenta guardada"), account.Title, ToastKind.Success, 3);
    }

    [RelayCommand]
    private void ClearProfile() => EditProfile = null;

    [RelayCommand]
    private async Task RefreshAvatarAsync()
    {
        if (Selected is not { } item)
        {
            return;
        }

        IsBusy = true;
        try
        {
            await _launcher.RefreshAvatarAsync(item.Model);
            _repo.Update(item.Model);
            Reload();
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void ForgetSession()
    {
        if (Selected is not { } item || !item.Model.HasSession)
        {
            return;
        }

        if (!_dialogs.Confirm(L.T("Olvidar sesión"), L.F("Se borrará la sesión guardada de «{0}». Tendrás que volver a iniciar sesión para jugar con ella.", item.Title), L.T("Olvidar sesión"), danger: true))
        {
            return;
        }

        _repo.ClearSession(item.Id);
        Reload();
    }

    [RelayCommand]
    private void Delete()
    {
        if (Selected is not { } item)
        {
            return;
        }

        if (!_dialogs.Confirm(L.T("Eliminar cuenta"), L.F("¿Quitar «{0}» del gestor? Se borran su sesión guardada y sus datos locales (sus horas jugadas se conservan en Horas jugadas); tu cuenta de Roblox no se ve afectada.", item.Title), L.T("Eliminar"), danger: true))
        {
            return;
        }

        _repo.Delete(item.Id);
        if (item.AvatarPath is { } path && File.Exists(path))
        {
            try
            {
                File.Delete(path);
            }
            catch (IOException)
            {
            }
        }

        Selected = null;
        IsEditorOpen = false;
        Reload();
        _instances.RefreshNow();
    }

    [RelayCommand]
    private async Task AssignInstanceAsync()
    {
        if (Selected is not { } account || InstanceToAssign is not { } instance)
        {
            return;
        }

        await _instances.AssignAccountAsync(instance, account.Id);
        InstanceToAssign = null;
        UpdateAssociations();
    }

    [RelayCommand]
    private async Task UnassignInstanceAsync(InstanceItemViewModel? instance)
    {
        if (instance is null)
        {
            return;
        }

        await _instances.AssignAccountAsync(instance, null);
        UpdateAssociations();
    }

    [RelayCommand]
    private void CloseEditor()
    {
        IsEditorOpen = false;
        Selected = null;
    }
}
