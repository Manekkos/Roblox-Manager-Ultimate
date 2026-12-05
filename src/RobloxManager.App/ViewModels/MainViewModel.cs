using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RobloxManager.App.Services;
using RobloxManager.Core.Security;

namespace RobloxManager.App.ViewModels;

public enum Page
{
    Dashboard,
    Accounts,
    Instances,
    Playtime,
    ResourceManager,
    Profiles,
    AppAccount,
    Settings,
}

/// <summary>Navigation parameter: open the Resource Manager on an instance and start the minimal-config optimizer.</summary>
public sealed record OptimizeRequest(InstanceItemViewModel Item);

/// <summary>Navigation state shared by the shell and page view models.</summary>
public sealed partial class MainNavigation : ObservableObject
{
    [ObservableProperty] private Page _current = Page.Dashboard;

    public event Action<Page, object?>? Navigated;

    public void NavigateTo(Page page, object? parameter = null)
    {
        Current = page;
        Navigated?.Invoke(page, parameter);
    }
}

public sealed partial class MainViewModel : ObservableObject
{
    private readonly Dictionary<Page, object> _pages;

    public MainViewModel(
        MainNavigation navigation, ToastService toasts, AppStore store,
        DashboardViewModel dashboard, AccountsViewModel accounts, InstancesViewModel instances,
        ResourceManagerViewModel resources, ProfilesViewModel profiles, SettingsViewModel settings, AppAccountViewModel appAccount, PlaytimeViewModel playtime,
        UpdateViewModel updates, AntiAfkViewModel antiAfk)
    {
        Updates = updates;
        AntiAfk = antiAfk;
        Navigation = navigation;
        Toasts = toasts;
        Store = store;
        AppAccount = appAccount;
        _pages = new Dictionary<Page, object>
        {
            [Page.Dashboard] = dashboard,
            [Page.Accounts] = accounts,
            [Page.Instances] = instances,
            [Page.ResourceManager] = resources,
            [Page.Profiles] = profiles,
            [Page.Settings] = settings,
            [Page.AppAccount] = appAccount,
            [Page.Playtime] = playtime,
        };

        navigation.Navigated += (page, parameter) =>
        {
            CurrentPage = _pages[page];
            OnPropertyChanged(nameof(SelectedPage));
            if (parameter is InstanceItemViewModel item && page == Page.ResourceManager)
            {
                resources.SelectedInstance = item;
            }
            else if (parameter is OptimizeRequest request && page == Page.ResourceManager)
            {
                resources.SelectedInstance = request.Item;
                resources.StartOptimizerCommand.Execute(null);
            }
        };
        _currentPage = dashboard;
    }

    public MainNavigation Navigation { get; }

    public ToastService Toasts { get; }

    public AppStore Store { get; }

    public AppAccountViewModel AppAccount { get; }

    public bool IsElevated { get; } = ElevationHelper.IsElevated;

    public string ElevationText => IsElevated ? L.T("Administrador") : L.T("Usuario estándar");

    /// <summary>New-version notice in the sidebar.</summary>
    public UpdateViewModel Updates { get; }

    /// <summary>Anti-AFK switch in the sidebar.</summary>
    public AntiAfkViewModel AntiAfk { get; }

    public string VersionText => $"v{typeof(MainViewModel).Assembly.GetName().Version?.ToString(3)}";

    [ObservableProperty] private object _currentPage;

    /// <summary>Two-way bound to the sidebar radio buttons (as the enum name).</summary>
    public string SelectedPage
    {
        get => Navigation.Current.ToString();
        set
        {
            if (Enum.TryParse<Page>(value, out var page) && page != Navigation.Current)
            {
                Navigation.NavigateTo(page);
            }
        }
    }

    [RelayCommand]
    private void Navigate(string page)
    {
        if (Enum.TryParse<Page>(page, out var p))
        {
            Navigation.NavigateTo(p);
        }
    }
}
