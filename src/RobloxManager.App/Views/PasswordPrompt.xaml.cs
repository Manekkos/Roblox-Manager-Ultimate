using System.Windows;

namespace RobloxManager.App.Views;

public partial class PasswordPrompt : Window
{
    public PasswordPrompt(string title, string message)
    {
        InitializeComponent();
        TitleBlock.Text = title;
        MessageBlock.Text = message;
        Loaded += (_, _) => Box.Focus();
    }

    public string Password { get; private set; } = string.Empty;

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        Password = Box.Password;
        Box.Clear();
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        Box.Clear();
        DialogResult = false;
    }
}
