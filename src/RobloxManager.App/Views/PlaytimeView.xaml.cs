using System.Windows;
using System.Windows.Controls;
using RobloxManager.App.ViewModels;

namespace RobloxManager.App.Views;

public partial class PlaytimeView : UserControl
{
    public PlaytimeView()
    {
        InitializeComponent();
    }

    private void OnLoaded(object sender, RoutedEventArgs e) => (DataContext as PlaytimeViewModel)?.Refresh();
}
