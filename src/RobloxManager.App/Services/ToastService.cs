using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.Input;

namespace RobloxManager.App.Services;

public enum ToastKind
{
    Info,
    Success,
    Warning,
    Error,
}

public sealed class ToastItem
{
    public required string Title { get; init; }
    public required string Message { get; init; }
    public ToastKind Kind { get; init; }

    public string Glyph => Kind switch
    {
        ToastKind.Success => "",
        ToastKind.Warning => "",
        ToastKind.Error => "",
        _ => "",
    };

    public string StatusKey => Kind switch
    {
        ToastKind.Success => "ok",
        ToastKind.Warning => "warn",
        ToastKind.Error => "error",
        _ => "info",
    };
}

/// <summary>In-app notifications (bottom-right). Thread-safe: may be called from worker threads.</summary>
public sealed class ToastService
{
    private readonly Dispatcher _dispatcher;

    public ToastService(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
        DismissCommand = new RelayCommand<ToastItem>(t =>
        {
            if (t is not null)
            {
                Toasts.Remove(t);
            }
        });
    }

    public ObservableCollection<ToastItem> Toasts { get; } = new();

    public RelayCommand<ToastItem> DismissCommand { get; }

    public void Show(string title, string message, ToastKind kind = ToastKind.Info, int seconds = 6)
    {
        void Add()
        {
            var toast = new ToastItem { Title = title, Message = message, Kind = kind };
            Toasts.Add(toast);
            while (Toasts.Count > 4)
            {
                Toasts.RemoveAt(0);
            }

            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(seconds) };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                Toasts.Remove(toast);
            };
            timer.Start();
        }

        if (_dispatcher.CheckAccess())
        {
            Add();
        }
        else if (!_dispatcher.HasShutdownStarted)
        {
            _dispatcher.BeginInvoke(Add);
        }
    }
}
