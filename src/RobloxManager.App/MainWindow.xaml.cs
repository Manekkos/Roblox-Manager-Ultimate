using System.Windows;
using RobloxManager.App.ViewModels;

namespace RobloxManager.App;

public partial class MainWindow : Window
{
    public MainWindow(MainViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
        StateChanged += (_, _) => UpdateMaximizedState();

        // Developer diagnostic: RMU_SNAPSHOT_DIR=<folder> renders every page to PNG (used for automated UI checks).
        if (Environment.GetEnvironmentVariable("RMU_SNAPSHOT_DIR") is { Length: > 0 } dir)
        {
            Loaded += async (_, _) => await SnapshotPagesAsync(viewModel, dir);
        }
    }

    private async Task SnapshotPagesAsync(MainViewModel vm, string dir)
    {
        System.IO.Directory.CreateDirectory(dir);
        await Task.Delay(4000);
        foreach (var page in Enum.GetValues<Page>())
        {
            vm.Navigation.NavigateTo(page);
            await Task.Delay(1500);
            SaveSnapshot(System.IO.Path.Combine(dir, $"{(int)page}-{page}.png"));

            // Long pages: one more picture per screen further down.
            if (FindScrollViewer(this) is { ScrollableHeight: > 0 } scroll)
            {
                for (int part = 2; scroll.VerticalOffset < scroll.ScrollableHeight && part <= 6; part++)
                {
                    scroll.ScrollToVerticalOffset(scroll.VerticalOffset + scroll.ViewportHeight * 0.9);
                    await Task.Delay(400);
                    SaveSnapshot(System.IO.Path.Combine(dir, $"{(int)page}-{page}-{part}.png"));
                }

                scroll.ScrollToTop();
            }
        }

        vm.Navigation.NavigateTo(Page.Dashboard);

        // The shareable playtime card (rendered off-screen; the clipboard is not touched).
        var playtime = (PlaytimeViewModel)App.Services.GetService(typeof(PlaytimeViewModel))!;
        PlaytimeViewModel.SavePng(PlaytimeViewModel.RenderCard(playtime.BuildShareData()), System.IO.Path.Combine(dir, "8-ShareCard.png"));

        // Also check that the official login page loads in the embedded browser (nothing is typed or saved).
        var launcher = (Services.AccountLauncher)App.Services.GetService(typeof(Services.AccountLauncher))!;
        var client = (Core.Accounts.RobloxSessionClient)App.Services.GetService(typeof(Core.Accounts.RobloxSessionClient))!;
        var login = new Views.LoginWindow(client, launcher.WebViewTempRoot, null) { Owner = this };
        login.Show();
        await Task.Delay(9000);
        await login.CapturePreviewAsync(System.IO.Path.Combine(dir, "9-LoginWebView.png"));
        login.Close();
    }

    private void SaveSnapshot(string path)
    {
        var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(this);
        var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap(
            (int)(ActualWidth * dpi.DpiScaleX), (int)(ActualHeight * dpi.DpiScaleY), dpi.PixelsPerInchX, dpi.PixelsPerInchY,
            System.Windows.Media.PixelFormats.Pbgra32);
        bmp.Render(this);
        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
        using var file = System.IO.File.Create(path);
        encoder.Save(file);
    }

    /// <summary>The page's main scroll area (the largest visible ScrollViewer that can scroll vertically).</summary>
    private static System.Windows.Controls.ScrollViewer? FindScrollViewer(DependencyObject root)
    {
        System.Windows.Controls.ScrollViewer? best = null;
        var stack = new Stack<DependencyObject>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var node = stack.Pop();
            if (node is System.Windows.Controls.ScrollViewer { IsVisible: true, ScrollableHeight: > 0 } sv &&
                (best is null || sv.ActualHeight * sv.ActualWidth > best.ActualHeight * best.ActualWidth))
            {
                best = sv;
            }

            for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(node); i++)
            {
                stack.Push(System.Windows.Media.VisualTreeHelper.GetChild(node, i));
            }
        }

        return best;
    }

    /// <summary>With "keep in the tray" on, the X hides the window instead of closing the app.</summary>
    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (!App.ExitRequested && KeepsInTray())
        {
            e.Cancel = true;
            GoToTray();
            return;
        }

        base.OnClosing(e);
    }

    private static bool KeepsInTray() =>
        App.Services.GetService(typeof(Services.AppStore)) is Services.AppStore { Settings.KeepInTray: true };

    private void GoToTray()
    {
        Hide();
        (App.Services.GetService(typeof(Services.TrayService)) as Services.TrayService)?.WentToTray();
    }

    private void UpdateMaximizedState()
    {
        if (WindowState == WindowState.Minimized && KeepsInTray() && IsVisible)
        {
            GoToTray();
            return;
        }

        // With a custom chrome a maximized window overhangs the screen by the resize border.
        Root.Margin = WindowState == WindowState.Maximized ? new Thickness(7) : new Thickness(0);
        MaxButton.Content = WindowState == WindowState.Maximized ? "" : "";
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void Maximize_Click(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
