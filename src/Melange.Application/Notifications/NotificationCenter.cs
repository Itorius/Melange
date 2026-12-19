using System.Collections.ObjectModel;

namespace Melange.Application.Notifications;

/// <summary>
/// The app's notifications. <see cref="Toasts"/> are the ones shown now; info and success toasts
/// leave after <see cref="ToastDuration"/>, warnings and errors stay until dismissed.
/// <see cref="History"/> keeps the latest <see cref="HistoryLimit"/> for the notification list.
/// Not thread-safe: post from the UI thread. The UI calls <see cref="ExpireDue"/> on a timer.
/// </summary>
public sealed class NotificationCenter(TimeProvider time)
{
    public const int HistoryLimit = 50;

    public static TimeSpan ToastDuration { get; } = TimeSpan.FromSeconds(6);

    private readonly TimeProvider _time = time ?? throw new ArgumentNullException(nameof(time));

    public NotificationCenter()
        : this(TimeProvider.System)
    {
    }

    /// <summary>Shown now, oldest first.</summary>
    public ObservableCollection<Notification> Toasts { get; } = [];

    /// <summary>Every recent notification, newest first.</summary>
    public ObservableCollection<Notification> History { get; } = [];

    /// <summary>Notifications posted since the list was last opened.</summary>
    public int UnreadCount { get; private set; }

    /// <summary>Raised when <see cref="UnreadCount"/> changes.</summary>
    public event EventHandler? UnreadCountChanged;

    public Notification Post(NotificationSeverity severity, string title, string? message = null, NotificationAction? action = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        var notification = new Notification(severity, title, message, _time.GetUtcNow()) { Action = action };
        Toasts.Add(notification);
        History.Insert(0, notification);
        while (History.Count > HistoryLimit)
        {
            History.RemoveAt(History.Count - 1);
        }

        SetUnread(UnreadCount + 1);
        return notification;
    }

    public Notification Info(string title, string? message = null) => Post(NotificationSeverity.Info, title, message);

    public Notification Success(string title, string? message = null) => Post(NotificationSeverity.Success, title, message);

    public Notification Warning(string title, string? message = null) => Post(NotificationSeverity.Warning, title, message);

    public Notification Error(string title, string? message = null) => Post(NotificationSeverity.Error, title, message);

    /// <summary>Takes a notification off the screen; it stays in <see cref="History"/>.</summary>
    public void Dismiss(Notification notification) => Toasts.Remove(notification);

    /// <summary>Takes a notification away entirely, as when what it reported no longer holds.</summary>
    public void Withdraw(Notification notification)
    {
        Toasts.Remove(notification);
        History.Remove(notification);
    }

    /// <summary>Removes the toasts whose time is up.</summary>
    public void ExpireDue()
    {
        var now = _time.GetUtcNow();
        foreach (var toast in Toasts.Where(t => t.ExpiresByItself && now - t.Time >= ToastDuration).ToList())
        {
            Toasts.Remove(toast);
        }
    }

    /// <summary>The user has seen the list.</summary>
    public void MarkAllRead() => SetUnread(0);

    public void Clear()
    {
        Toasts.Clear();
        History.Clear();
        SetUnread(0);
    }

    private void SetUnread(int count)
    {
        if (UnreadCount != count)
        {
            UnreadCount = count;
            UnreadCountChanged?.Invoke(this, EventArgs.Empty);
        }
    }
}
