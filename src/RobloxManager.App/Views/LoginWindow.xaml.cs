using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using RobloxManager.Core.Accounts;

namespace RobloxManager.App.Views;

/// <summary>
/// Official roblox.com login inside an isolated, throw-away WebView2 profile. When roblox.com sets the
/// .ROBLOSECURITY session cookie for the signed-in user, it is validated and handed back; the temporary
/// browser profile is then deleted. Passwords typed on the page are never read by this application.
/// </summary>
public partial class LoginWindow : Window
{
    private const string LoginUrl = "https://www.roblox.com/login";

    private readonly RobloxSessionClient _client;
    private readonly string _profileDir;
    private readonly DispatcherTimer _poll = new() { Interval = TimeSpan.FromSeconds(1) };
    private bool _checking;

    public LoginWindow(RobloxSessionClient client, string tempRoot, string? expectedUser)
    {
        InitializeComponent();
        _client = client;
        _profileDir = Path.Combine(tempRoot, Guid.NewGuid().ToString("N"));
        if (expectedUser is not null)
        {
            HeaderText.Text = L.F("Vuelve a iniciar sesión como {0}", expectedUser);
        }

        Loaded += async (_, _) => await InitializeAsync();
        Closed += (_, _) => Cleanup();
        _poll.Tick += async (_, _) => await CheckSessionAsync();
    }

    public string? Session { get; private set; }

    public SessionUser? User { get; private set; }

    private async Task InitializeAsync()
    {
        try
        {
            Directory.CreateDirectory(_profileDir);
            var env = await CoreWebView2Environment.CreateAsync(null, _profileDir, new CoreWebView2EnvironmentOptions { Language = "es-ES" });
            await Web.EnsureCoreWebView2Async(env);
            var core = Web.CoreWebView2;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.IsPasswordAutosaveEnabled = false;
            core.Settings.IsGeneralAutofillEnabled = false;
            core.NewWindowRequested += (_, e) =>
            {
                e.Handled = true;
                if (Uri.TryCreate(e.Uri, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps)
                {
                    core.Navigate(e.Uri);
                }
            };
            core.NavigationStarting += (_, e) =>
            {
                // Keep the login inside the browser: never let it hand off to the Roblox client or other apps.
                if (!e.Uri.StartsWith("https://", StringComparison.OrdinalIgnoreCase) && !e.Uri.StartsWith("about:", StringComparison.OrdinalIgnoreCase))
                {
                    e.Cancel = true;
                }
            };
            core.NavigationCompleted += (_, _) =>
            {
                Overlay.Visibility = Visibility.Collapsed;
                StatusText.Text = L.T("Completa el inicio de sesión (y el captcha si aparece).");
            };
            core.Navigate(LoginUrl);
            _poll.Start();
        }
        catch (WebView2RuntimeNotFoundException)
        {
            ShowError(L.T("Falta Microsoft Edge WebView2 Runtime."), L.T("Instálalo desde https://go.microsoft.com/fwlink/p/?LinkId=2124703 y vuelve a intentarlo."));
        }
        catch (Exception ex)
        {
            ShowError(L.T("No se pudo abrir el navegador integrado."), ex.Message);
        }
    }

    private async Task CheckSessionAsync()
    {
        if (_checking || Web.CoreWebView2 is null)
        {
            return;
        }

        _checking = true;
        try
        {
            var cookies = await Web.CoreWebView2.CookieManager.GetCookiesAsync("https://www.roblox.com");
            var session = cookies.FirstOrDefault(c => c.Name == RobloxSessionClient.CookieName)?.Value;
            if (string.IsNullOrEmpty(session))
            {
                return;
            }

            StatusText.Text = L.T("Sesión detectada, comprobando con Roblox…");
            var user = await _client.GetAuthenticatedUserAsync(session);
            if (user is null)
            {
                StatusText.Text = L.T("Roblox aún no ha completado el inicio de sesión…");
                return;
            }

            _poll.Stop();
            Session = session;
            User = user;
            Web.CoreWebView2.CookieManager.DeleteAllCookies();
            DialogResult = true;
        }
        catch (HttpRequestException)
        {
            StatusText.Text = L.T("Sin conexión con roblox.com; reintentando…");
        }
        finally
        {
            _checking = false;
        }
    }

    /// <summary>Developer diagnostic: saves what the embedded browser is showing.</summary>
    internal async Task<bool> CapturePreviewAsync(string path)
    {
        if (Web.CoreWebView2 is null)
        {
            return false;
        }

        await using var file = File.Create(path);
        await Web.CoreWebView2.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, file);
        return true;
    }

    private void ShowError(string title, string detail)
    {
        _poll.Stop();
        Overlay.Visibility = Visibility.Visible;
        OverlayText.Text = title;
        OverlayDetail.Text = detail;
        StatusText.Text = L.T("No disponible");
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;

    private void Cleanup()
    {
        _poll.Stop();
        try
        {
            Web.Dispose();
        }
        catch (InvalidOperationException)
        {
        }

        DeleteProfileLater(_profileDir);
    }

    /// <summary>The WebView2 browser processes release the profile a moment after closing; retry in the background.</summary>
    private static void DeleteProfileLater(string dir) => Task.Run(async () =>
    {
        for (int i = 0; i < 10 && Directory.Exists(dir); i++)
        {
            await Task.Delay(500);
            try
            {
                Directory.Delete(dir, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    });
}
