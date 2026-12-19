using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using RobloxManager.Core.Processes;

namespace RobloxManager.App.Services;

/// <summary>Shows each monitor's number on it for a moment (like "Identify" in Windows settings), without taking the focus.</summary>
public static class MonitorIdentifier
{
    private static readonly List<Window> Open = new();
    private static DispatcherTimer? _timer;

    public static void Show(IReadOnlyList<ScreenMonitor> monitors, Func<ScreenMonitor, string> describe)
    {
        CloseAll();
        foreach (var monitor in monitors)
        {
            var text = new StackPanel();
            text.Children.Add(new TextBlock { Text = monitor.Number.ToString(L.Culture), FontSize = 96, FontWeight = FontWeights.Bold, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center });
            text.Children.Add(new TextBlock { Text = describe(monitor), FontSize = 16, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center });
            var window = new Window
            {
                WindowStyle = WindowStyle.None,
                ResizeMode = ResizeMode.NoResize,
                AllowsTransparency = true,
                Background = Brushes.Transparent,
                Topmost = true,
                ShowInTaskbar = false,
                ShowActivated = false,
                IsHitTestVisible = false,
                Focusable = false,
                SizeToContent = SizeToContent.WidthAndHeight,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Content = new Border
                {
                    Background = new SolidColorBrush(Color.FromArgb(0xEE, 0x15, 0x1A, 0x24)),
                    BorderBrush = Application.Current.TryFindResource("AccentBrush") as Brush ?? Brushes.DodgerBlue,
                    BorderThickness = new Thickness(2),
                    CornerRadius = new CornerRadius(18),
                    Padding = new Thickness(36, 12, 36, 22),
                    Child = text,
                },
            };
            // Physical pixels: monitors can have different scales, so WPF's Left/Top are not reliable here.
            window.SourceInitialized += (_, _) =>
                SetWindowPos(new WindowInteropHelper(window).Handle, IntPtr.Zero, monitor.Bounds.X + 48, monitor.Bounds.Y + 48, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
            Open.Add(window);
            window.Show();
        }

        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        _timer.Tick += (_, _) => CloseAll();
        _timer.Start();
    }

    private static void CloseAll()
    {
        _timer?.Stop();
        _timer = null;
        foreach (var window in Open)
        {
            window.Close();
        }

        Open.Clear();
    }

    private const uint SWP_NOSIZE = 0x0001, SWP_NOZORDER = 0x0004, SWP_NOACTIVATE = 0x0010;

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);
}
