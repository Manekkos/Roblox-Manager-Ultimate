using System.Windows;
using RobloxManager.App.Views;

namespace RobloxManager.App.Services;

/// <summary>Styled modal dialogs. Must be called on the UI thread.</summary>
public sealed class DialogService
{
    public bool Confirm(string title, string message, string confirmText = "Aceptar", bool danger = false)
    {
        var dialog = new ConfirmDialog(title, message, confirmText, "Cancelar", danger)
        {
            Owner = Application.Current.MainWindow is { IsLoaded: true } w ? w : null,
        };
        return dialog.ShowDialog() == true;
    }

    public void Info(string title, string message)
    {
        var dialog = new ConfirmDialog(title, message, "Entendido", null, false)
        {
            Owner = Application.Current.MainWindow is { IsLoaded: true } w ? w : null,
        };
        dialog.ShowDialog();
    }
}
