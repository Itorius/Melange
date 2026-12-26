using Melange.Application.Notifications;

namespace Melange.Application.Tests;

public sealed class NotificationCenterTests
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 18, 9, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public void Info_and_success_toasts_leave_by_themselves_but_warnings_and_errors_stay()
    {
        var clock = new Clock();
        var center = new NotificationCenter(clock);
        var info = center.Info("Opened tran.raw");
        center.Success("Simulation finished");
        var warning = center.Warning("Model not found", "Using the default model.");
        var error = center.Error("Could not open tran.net");

        clock.Now += NotificationCenter.ToastDuration - TimeSpan.FromSeconds(1);
        center.ExpireDue();
        Assert.Equal(4, center.Toasts.Count);

        clock.Now += TimeSpan.FromSeconds(1);
        center.ExpireDue();
        Assert.Equal([warning, error], center.Toasts);
        Assert.Equal(4, center.History.Count);
        Assert.Same(error, center.History[0]);
        Assert.Same(info, center.History[^1]);
        Assert.Equal(clock.Now - NotificationCenter.ToastDuration, info.Time);
    }

    [Fact]
    public void Dismissing_keeps_the_history_and_withdrawing_does_not()
    {
        var center = new NotificationCenter();
        var first = center.Error("First");
        var second = center.Error("Second");

        center.Dismiss(first);
        center.Withdraw(second);

        Assert.Empty(center.Toasts);
        Assert.Equal([first], center.History);
    }

    [Fact]
    public void Unread_counts_until_the_list_is_seen()
    {
        var center = new NotificationCenter();
        var changes = 0;
        center.UnreadCountChanged += (_, _) => changes++;

        center.Info("One");
        center.Warning("Two");
        Assert.Equal(2, center.UnreadCount);

        center.MarkAllRead();
        center.MarkAllRead();
        Assert.Equal(0, center.UnreadCount);
        Assert.Equal(3, changes);
    }

    [Fact]
    public void Dismissing_or_withdrawing_takes_one_off_the_unread_count()
    {
        var clock = new Clock();
        var center = new NotificationCenter(clock);
        var changes = 0;
        var info = center.Info("One");
        var warning = center.Warning("Two");
        var error = center.Error("Three");
        center.UnreadCountChanged += (_, _) => changes++;

        center.Dismiss(warning);
        center.Dismiss(warning);
        Assert.Equal(2, center.UnreadCount);
        center.Withdraw(error);
        Assert.Equal(1, center.UnreadCount);
        Assert.Equal(2, changes);

        // Gone by itself, it was perhaps not seen.
        clock.Now += NotificationCenter.ToastDuration;
        center.ExpireDue();
        Assert.Empty(center.Toasts);
        Assert.Equal(1, center.UnreadCount);

        center.MarkAllRead();
        center.Dismiss(info);
        Assert.Equal(0, center.UnreadCount);
    }

    [Fact]
    public void History_keeps_the_newest()
    {
        var center = new NotificationCenter();
        for (var i = 0; i < NotificationCenter.HistoryLimit + 5; i++)
        {
            center.Info($"Note {i}");
        }

        Assert.Equal(NotificationCenter.HistoryLimit, center.History.Count);
        Assert.Equal($"Note {NotificationCenter.HistoryLimit + 4}", center.History[0].Title);

        center.Clear();
        Assert.Empty(center.History);
        Assert.Empty(center.Toasts);
        Assert.Equal(0, center.UnreadCount);
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public void A_notification_needs_a_title(string title) =>
        Assert.ThrowsAny<ArgumentException>(() => new NotificationCenter().Info(title));
}
