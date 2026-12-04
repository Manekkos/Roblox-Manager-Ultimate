using System.Windows;
using System.Windows.Controls;
using RobloxManager.App.ViewModels;

namespace RobloxManager.App.Views;

public partial class InstancesView : UserControl
{
    public InstancesView()
    {
        InitializeComponent();
    }

    private void ClearAccount_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is InstancesViewModel vm)
        {
            vm.ConfigAccount = null;
        }
    }
}
