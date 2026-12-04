using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RobloxManager.App.Controls;
using RobloxManager.App.Services;
using RobloxManager.App.Views;
using RobloxManager.Data.Repositories;

namespace RobloxManager.App.ViewModels;

public sealed class PlaytimeRow
{
    public required long AccountId { get; init; }
    public required string Title { get; init; }
    public string? Subtitle { get; init; }
    public string? AvatarPath { get; init; }
    public long TotalSeconds { get; init; }
    public long RecentSeconds { get; init; }
    public string TotalText => PlaytimeViewModel.Hours(TotalSeconds);
    public string RecentText => RecentSeconds > 0 ? L.F("{0} en las últimas 2 semanas", PlaytimeViewModel.Hours(RecentSeconds)) : L.T("Sin actividad en 2 semanas");
    public string LastPlayedText { get; init; } = L.T("Nunca");
    public double Share { get; init; }
    public bool PlayingNow { get; init; }

    /// <summary>The account was removed from the manager; its hours are kept.</summary>
    public bool IsRemoved { get; init; }

    public int Rank { get; init; }
}

/// <summary>Data for the shareable image.</summary>
public sealed class ShareCardData
{
    public required string TotalText { get; init; }
    public required string RecentText { get; init; }
    public required string FooterText { get; init; }
    public required string AccountsText { get; init; }
    public required IReadOnlyList<PlaytimeRow> Rows { get; init; }
    public int HiddenCount { get; init; }
    public bool HasHidden => HiddenCount > 0;
}

/// <summary>Playtime: total across all accounts, per account, last two weeks, and a shareable snapshot.</summary>
public sealed partial class PlaytimeViewModel : ObservableObject
{
    private static CultureInfo Es => L.Culture;

    private readonly PlaytimeRepository _repo;
    private readonly PlaytimeTracker _tracker;
    private readonly ToastService _toasts;
    private readonly Dispatcher _dispatcher;
    private DateTime _lastRefresh = DateTime.MinValue;

    public PlaytimeViewModel(AppStore store, PlaytimeRepository repo, PlaytimeTracker tracker, ToastService toasts, Dispatcher dispatcher)
    {
        Store = store;
        _repo = repo;
        _tracker = tracker;
        _toasts = toasts;
        _dispatcher = dispatcher;
        tracker.Changed += () =>
        {
            if (DateTime.UtcNow - _lastRefresh > TimeSpan.FromSeconds(5))
            {
                _dispatcher.BeginInvoke(Refresh);
            }
        };
    }

    public AppStore Store { get; }

    public ObservableCollection<PlaytimeRow> Rows { get; } = new();

    public SeriesBuffer DailySeries { get; } = new(14);

    public static string SnapshotsFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), L.T("Roblox Manager Ultimate"));

    [ObservableProperty] private string _totalText = "0 h";
    [ObservableProperty] private string _recentText = "0 h";
    [ObservableProperty] private string _accountsText = string.Empty;
    [ObservableProperty] private string _topText = string.Empty;
    [ObservableProperty] private bool _hideUsernames = true;
    [ObservableProperty] private BitmapSource? _lastSnapshot;
    [ObservableProperty] private string? _lastSnapshotPath;

    public static string Hours(long seconds)
    {
        if (seconds < 3600)
        {
            return $"{Math.Max(0, seconds / 60)} min";
        }

        double h = seconds / 3600.0;
        return (h >= 100 ? h.ToString("N0", Es) : h.ToString("0.#", Es)) + " h";
    }

    public void Refresh()
    {
        _lastRefresh = DateTime.UtcNow;
        var summary = _repo.GetSummary(DateTime.Now).ToDictionary(p => p.AccountId);
        var pending = _tracker.PendingSeconds();
        var playing = Store.Instances.Where(i => i.StatusKey is "running" or "notresponding").Select(i => i.AccountId).OfType<long>().ToHashSet();

        var rows = PlaytimeRanking.Build(Store.Accounts.ToList(), _repo.GetRemovedAccounts(), summary, pending)
            .OrderByDescending(x => x.Total).ToList();

        long total = rows.Sum(r => r.Total);
        long max = Math.Max(1, rows.Count == 0 ? 1 : rows.Max(r => r.Total));
        Rows.Clear();
        int rank = 1;
        foreach (var r in rows)
        {
            bool isPlaying = r.AccountId is { } id && playing.Contains(id);
            Rows.Add(new PlaytimeRow
            {
                AccountId = r.AccountId ?? 0,
                Title = r.Title,
                Subtitle = "@" + r.Username,
                AvatarPath = r.AvatarPath,
                TotalSeconds = r.Total,
                RecentSeconds = r.Recent,
                LastPlayedText = isPlaying ? L.T("Jugando ahora") : r.LastPlayed is { } d ? L.F("Última vez: {0:dd/MM/yyyy}", d) : L.T("Sin datos todavía"),
                Share = (double)r.Total / max,
                PlayingNow = isPlaying,
                IsRemoved = r.AccountId is null,
                Rank = rank++,
            });
        }

        TotalText = Hours(total);
        RecentText = Hours(rows.Sum(r => r.Recent));
        AccountsText = L.Plural(rows.Count, "{0} cuenta", "{0} cuentas");
        TopText = rows.FirstOrDefault(r => r.Total > 0) is { } top ? L.F("La más jugada: {0} ({1})", top.Title, Hours(top.Total)) : L.T("Aún no hay horas registradas");
        DailySeries.ReplaceAll(_repo.GetDaily(DateTime.Now, 14).Select(d => d.Seconds / 3600.0));
    }

    [RelayCommand]
    private void Share()
    {
        var data = BuildShareData();
        try
        {
            var image = RenderCard(data);
            Directory.CreateDirectory(SnapshotsFolder);
            string path = Path.Combine(SnapshotsFolder, $"horas-roblox-{DateTime.Now:yyyyMMdd-HHmmss}.png");
            SavePng(image, path);
            CopyToClipboard(image, path);
            LastSnapshot = image;
            LastSnapshotPath = path;
            _toasts.Show(L.T("Instantánea copiada"), L.T("Pégala en Discord o WhatsApp con Ctrl+V. También se guardó en Imágenes\\Roblox Manager Ultimate."), ToastKind.Success, 8);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            _toasts.Show(L.T("No se pudo crear la imagen"), ex.Message, ToastKind.Error, 8);
        }
    }

    internal static void SavePng(BitmapSource image, string path)
    {
        using var file = File.Create(path);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        encoder.Save(file);
    }

    internal ShareCardData BuildShareData()
    {
        Refresh();
        const int MaxRows = 8;
        var rows = Rows.Take(MaxRows).Select(r => new PlaytimeRow
        {
            AccountId = r.AccountId,
            Title = r.Title,
            Subtitle = HideUsernames ? null : r.Subtitle,
            AvatarPath = r.AvatarPath,
            TotalSeconds = r.TotalSeconds,
            RecentSeconds = r.RecentSeconds,
            LastPlayedText = r.LastPlayedText,
            Share = r.Share,
            PlayingNow = r.PlayingNow,
            IsRemoved = r.IsRemoved,
            Rank = r.Rank,
        }).ToList();

        return new ShareCardData
        {
            TotalText = TotalText,
            RecentText = RecentText,
            AccountsText = AccountsText,
            Rows = rows,
            HiddenCount = Math.Max(0, Rows.Count - MaxRows),
            FooterText = L.F("Roblox Manager Ultimate · {0:dd/MM/yyyy}", DateTime.Now),
        };
    }

    /// <summary>Renders the share card off-screen at 2x for a crisp image.</summary>
    internal static BitmapSource RenderCard(ShareCardData data)
    {
        var card = new PlaytimeShareCard { DataContext = data };
        card.Measure(new Size(900, double.PositiveInfinity));
        card.Arrange(new Rect(new Point(0, 0), card.DesiredSize));
        card.UpdateLayout();
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(card.ActualWidth * 2), (int)Math.Ceiling(card.ActualHeight * 2), 192, 192, PixelFormats.Pbgra32);
        bitmap.Render(card);
        bitmap.Freeze();
        return bitmap;
    }

    private static void CopyToClipboard(BitmapSource image, string pngPath)
    {
        var data = new DataObject();
        data.SetImage(image); // bitmap for apps such as Discord, WhatsApp, Paint
        data.SetData("PNG", new MemoryStream(File.ReadAllBytes(pngPath)));
        data.SetFileDropList(new System.Collections.Specialized.StringCollection { pngPath });
        for (int attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                Clipboard.SetDataObject(data, copy: true);
                return;
            }
            catch (System.Runtime.InteropServices.COMException) when (attempt < 2)
            {
                Thread.Sleep(100); // clipboard briefly locked by another app
            }
        }
    }

    [RelayCommand]
    private void OpenSnapshotsFolder()
    {
        Directory.CreateDirectory(SnapshotsFolder);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{SnapshotsFolder}\"") { UseShellExecute = true })?.Dispose();
    }
}
