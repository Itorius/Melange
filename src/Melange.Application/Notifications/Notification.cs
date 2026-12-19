namespace Melange.Application.Notifications;

public enum NotificationSeverity
{
    Info,
    Success,
    Warning,
    Error,
}

/// <summary>Something the user should know: a result, a warning, or what went wrong.</summary>
/// <param name="Severity">How much it matters; errors and warnings stay until dismissed.</param>
/// <param name="Title">One line saying what happened.</param>
/// <param name="Message">More detail, if any.</param>
/// <param name="Time">When it was posted.</param>
public sealed record Notification(NotificationSeverity Severity, string Title, string? Message, DateTimeOffset Time)
{
    /// <summary>Whether it goes away by itself after <see cref="NotificationCenter.ToastDuration"/>.</summary>
    public bool ExpiresByItself => Severity is NotificationSeverity.Info or NotificationSeverity.Success;

    /// <summary>A command the notification offers as a button, such as opening the settings; null for none.</summary>
    public NotificationAction? Action { get; init; }

    public bool HasAction => Action is not null;
}

/// <summary>A button on a notification that runs an app command.</summary>
/// <param name="Label">The button's text, such as "Open settings".</param>
/// <param name="CommandId">The command it runs, such as <c>app.settings</c>.</param>
public sealed record NotificationAction(string Label, string CommandId);
