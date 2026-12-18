using Avalonia.Data.Converters;
using Melange.Application.Notifications;

namespace Melange.App.ViewModels;

public static class NotificationConverters
{
    /// <summary>True when the notification's severity is the converter parameter.</summary>
    public static IValueConverter Is { get; } =
        new FuncValueConverter<NotificationSeverity, NotificationSeverity, bool>((severity, wanted) => severity == wanted);

    /// <summary>The local time of day a notification was posted, for the list.</summary>
    public static IValueConverter LocalTime { get; } =
        new FuncValueConverter<DateTimeOffset, string>(time => time.ToLocalTime().ToString("t", System.Globalization.CultureInfo.CurrentCulture));

    /// <summary>True for zero, as for an empty list.</summary>
    public static IValueConverter IsZero { get; } = new FuncValueConverter<int, bool>(count => count == 0);

    /// <summary>True for more than zero.</summary>
    public static IValueConverter IsPositive { get; } = new FuncValueConverter<int, bool>(count => count > 0);

    /// <summary>The unread count on the bell; empty when there is none.</summary>
    public static IValueConverter Badge { get; } =
        new FuncValueConverter<int, string>(count => count switch { 0 => string.Empty, > 99 => "99+", _ => count.ToString(System.Globalization.CultureInfo.CurrentCulture) });
}
