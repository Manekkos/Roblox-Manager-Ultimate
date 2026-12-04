using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using RobloxManager.App.Services;
using RobloxManager.App.ViewModels;

namespace RobloxManager.App.Views;

/// <summary>PasswordBox cannot be data-bound by design, so passwords are passed from code-behind and cleared right after use.</summary>
public partial class AppAccountView : UserControl
{
    public AppAccountView()
    {
        InitializeComponent();
    }

    private AppAccountViewModel? Vm => DataContext as AppAccountViewModel;

    private async void Login_Click(object sender, RoutedEventArgs e)
    {
        if (Vm is null)
        {
            return;
        }

        string password = LoginPassword.Password;
        LoginPassword.Clear();
        await Vm.LoginAsync(password);
    }

    private void LoginPassword_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            Login_Click(sender, e);
        }
    }

    private async void Create_Click(object sender, RoutedEventArgs e)
    {
        if (Vm is null)
        {
            return;
        }

        string password = NewPassword.Password, repeat = NewPasswordRepeat.Password;
        NewPassword.Clear();
        NewPasswordRepeat.Clear();
        await Vm.CreateAsync(password, repeat);
    }

    private async void Import_Click(object sender, RoutedEventArgs e)
    {
        if (Vm is null)
        {
            return;
        }

        var dialog = new OpenFileDialog { Filter = L.F("Perfil de Roblox Manager Ultimate (*{0})|*{1}", AppProfileService.Extension, AppProfileService.Extension) };
        if (dialog.ShowDialog() != true)
        {
            return;
        }

        var prompt = new PasswordPrompt(L.T("Contraseña de la copia"), L.F("Introduce la contraseña de «{0}».", System.IO.Path.GetFileName(dialog.FileName)))
        {
            Owner = Window.GetWindow(this),
        };
        if (prompt.ShowDialog() == true)
        {
            await Vm.ImportAsync(dialog.FileName, prompt.Password);
        }
    }

    private async void Export_Click(object sender, RoutedEventArgs e)
    {
        if (Vm is null)
        {
            return;
        }

        var dialog = new SaveFileDialog
        {
            Filter = L.F("Perfil de Roblox Manager Ultimate (*{0})|*{1}", AppProfileService.Extension, AppProfileService.Extension),
            FileName = (Vm.ProfileName ?? "mi-configuracion") + AppProfileService.Extension,
        };
        if (dialog.ShowDialog() != true)
        {
            return;
        }

        var prompt = new PasswordPrompt(L.T("Proteger la copia"), L.T("Elige una contraseña (mín. 8 caracteres) para cifrar esta copia."))
        {
            Owner = Window.GetWindow(this),
        };
        if (prompt.ShowDialog() == true)
        {
            await Vm.ExportAsync(dialog.FileName, prompt.Password);
        }
    }
}
