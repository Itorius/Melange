using Avalonia;
using Avalonia.Headless;

namespace Melange.App.Tests;

/// <summary>
/// One headless Avalonia session for the whole test run. Avalonia allows a single application per
/// process, and its objects may only be touched on the session's UI thread: run test bodies
/// through <c>RunAsync</c>.
/// </summary>
internal static class Headless
{
    private static readonly Lazy<HeadlessUnitTestSession> Session = new(() => HeadlessUnitTestSession.StartNew(typeof(Headless)));

    public static Task RunAsync(Func<Task> test) => Session.Value.Dispatch(test, CancellationToken.None);

    public static Task RunAsync(Action test) => Session.Value.Dispatch(() => { test(); return Task.CompletedTask; }, CancellationToken.None);

    // Found by HeadlessUnitTestSession through the type passed to StartNew.
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = true });
}
