using System.Windows;
using System.Windows.Input;

namespace RobloxManager.App.Views;

public partial class ConfirmDialog : Window
{
    public ConfirmDialog(string title, string message, string confirmText, string? cancelText, bool danger)
    {
        InitializeComponent();
        TitleBlock.Text = title;
        MessageBlock.Text = message;
        ConfirmButton.Content = confirmText;
        if (cancelText is null)
        {
            CancelButton.Visibility = Visibility.Collapsed;
        }
        else
        {
            CancelButton.Content = cancelText;
        }

        if (danger)
        {
            ConfirmButton.Style = (Style)FindResource("DangerButton");
            IconBlock.Text = "";
            IconBlock.Foreground = (System.Windows.Media.Brush)FindResource("WarningBrush");
        }

        MouseLeftButtonDown += (_, e) =>
        {
            if (e.ButtonState == MouseButtonState.Pressed)
            {
                DragMove();
            }
        };
    }

    private void Confirm_Click(object sender, RoutedEventArgs e) => DialogResult = true;

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
