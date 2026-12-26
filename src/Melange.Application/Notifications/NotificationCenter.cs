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

    /// <summary>Posted since the list was last opened, and not dismissed.</summary>
    private readonly HashSet<Notification> _unread = new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// How many notifications the user has not dealt with: posted since the list was last opened, and not dismissed. One
    /// that left the screen by itself still counts.
    /// </summary>
    public int UnreadCount => _unread.Count;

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

        _unread.Add(notification);
        UnreadCountChanged?.Invoke(this, EventArgs.Empty);
        return notification;
    }

    public Notification Info(string title, string? message = null) => Post(NotificationSeverity.Info, title, message);

    public Notification Success(string title, string? message = null) => Post(NotificationSeverity.Success, title, message);

    public Notification Warning(string title, string? message = null) => Post(NotificationSeverity.Warning, title, message);

    public Notification Error(string title, string? message = null) => Post(NotificationSeverity.Error, title, message);

    /// <summary>Takes a notification off the screen, and out of the unread count; it stays in <see cref="History"/>.</summary>
    public void Dismiss(Notification notification)
    {
        Toasts.Remove(notification);
        MarkRead(notification);
    }

    /// <summary>Takes a notification away entirely, as when what it reported no longer holds.</summary>
    public void Withdraw(Notification notification)
    {
        Toasts.Remove(notification);
        History.Remove(notification);
        MarkRead(notification);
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
    public void MarkAllRead()
    {
        if (_unread.Count > 0)
        {
            _unread.Clear();
            UnreadCountChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public void Clear()
    {
        Toasts.Clear();
        History.Clear();
        MarkAllRead();
    }

    private void MarkRead(Notification notification)
    {
        if (_unread.Remove(notification))
        {
            UnreadCountChanged?.Invoke(this, EventArgs.Empty);
        }
    }
}
