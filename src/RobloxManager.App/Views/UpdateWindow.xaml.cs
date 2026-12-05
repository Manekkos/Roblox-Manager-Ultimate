using System.Windows;
using System.Windows.Input;
using RobloxManager.Core.Updates;

namespace RobloxManager.App.Views;

/// <summary>What the user decided in <see cref="UpdateWindow"/>.</summary>
public enum UpdateDecision
{
    /// <summary>Closed without deciding (or the download was cancelled / failed).</summary>
    None,
    Rejected,

    /// <summary>The installer was downloaded and verified: <see cref="UpdateWindow.InstallerPath"/> is ready to run.</summary>
    Downloaded,

    /// <summary>Portable copy: the release page was opened instead.</summary>
    OpenedPage,
}

/// <summary>Shows what a new version adds and lets the user accept (download + install) or reject it.</summary>
public partial class UpdateWindow : Window
{
    private readonly ReleaseInfo _release;
    private readonly AppUpdater _updater;
    private readonly bool _installed;
    private CancellationTokenSource? _download;

    public UpdateWindow(ReleaseInfo release, AppUpdater updater, bool installedCopy)
    {
        InitializeComponent();
        _release = release;
        _updater = updater;
        _installed = installedCopy;

        TitleBlock.Text = L.F("Novedades de la versión {0}", release.Version.ToString(3));
        SubtitleBlock.Text = L.F("Tienes la {0} · {1:N1} MB", AppUpdater.CurrentVersion.ToString(3), release.AssetSize / 1048576.0);
        NotesBlock.Text = AppUpdater.NotesForLanguage(release.Notes, L.IsEnglish);
        if (_installed)
        {
            FootnoteBlock.Text = L.T("La app se cerrará para instalarla y se volverá a abrir sola. Tus cuentas, ajustes y horas se conservan.");
        }
        else
        {
            AcceptButton.Content = L.T("Abrir la descarga");
            FootnoteBlock.Text = L.T("Esta copia es portable: descarga el ZIP nuevo desde GitHub y sustitúyela.");
        }

        MouseLeftButtonDown += (_, e) =>
        {
            if (e.ButtonState == MouseButtonState.Pressed && _download is null)
            {
                DragMove();
            }
        };
        Closing += (_, _) => _download?.Cancel();
    }

    public UpdateDecision Decision { get; private set; }

    public string? InstallerPath { get; private set; }

    private async void Accept_Click(object sender, RoutedEventArgs e)
    {
        if (!_installed)
        {
            Core.Processes.RobloxLauncher.OpenUrl(_release.PageUrl.AbsoluteUri, string.Empty);
            Decision = UpdateDecision.OpenedPage;
            Close();
            return;
        }

        AcceptButton.IsEnabled = false;
        RejectButton.Content = L.T("Cancelar");
        ErrorText.Visibility = Visibility.Collapsed;
        ProgressPanel.Visibility = Visibility.Visible;
        ProgressText.Text = L.T("Descargando la actualización…");
        Progress.Value = 0;

        _download = new CancellationTokenSource();
        var progress = new Progress<double>(p =>
        {
            Progress.Value = p * 100;
            ProgressText.Text = L.F("Descargando la actualización… {0:0} %", p * 100);
        });

        try
        {
            InstallerPath = await _updater.DownloadAsync(_release, progress, _download.Token);
            ProgressText.Text = L.T("Descarga verificada. Instalando…");
            Decision = UpdateDecision.Downloaded;
            Close();
        }
        catch (OperationCanceledException)
        {
            // window closed or "Cancel" pressed
        }
        catch (UpdateException ex)
        {
            ErrorText.Text = ex.Message;
            ErrorText.Visibility = Visibility.Visible;
            ProgressPanel.Visibility = Visibility.Collapsed;
            AcceptButton.IsEnabled = true;
            AcceptButton.Content = L.T("Reintentar");
            RejectButton.Content = L.T("Rechazar");
        }
        finally
        {
            _download?.Dispose();
            _download = null;
        }
    }

    private void Reject_Click(object sender, RoutedEventArgs e)
    {
        if (_download is not null)
        {
            _download.Cancel(); // "Cancel" during the download: keep the offer, just stop
            Close();
            return;
        }

        Decision = UpdateDecision.Rejected;
        Close();
    }
}
