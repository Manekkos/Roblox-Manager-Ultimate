using System.Windows.Controls;
using System.Windows.Input;
using RobloxManager.App.ViewModels;

namespace RobloxManager.App.Views;

public partial class DashboardView : UserControl
{
    public DashboardView()
    {
        InitializeComponent();
    }

    private void Instances_Click(object sender, MouseButtonEventArgs e)
    {
        if (DataContext is DashboardViewModel vm)
        {
            vm.OpenInstancesCommand.Execute(null);
        }
    }
}
