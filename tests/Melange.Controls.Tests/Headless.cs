using Avalonia;
using Avalonia.Headless;

namespace Melange.Controls.Tests;

/// <summary>
/// One headless Avalonia session with real Skia rendering, so frames can be captured and their
/// pixels checked. Avalonia objects may only be touched on the session's thread.
/// </summary>
internal static class Headless
{
    private static readonly Lazy<HeadlessUnitTestSession> Session = new(() => HeadlessUnitTestSession.StartNew(typeof(Headless)));

    public static Task RunAsync(Action test) => Session.Value.Dispatch(() => { test(); return Task.CompletedTask; }, CancellationToken.None);

    // Found by HeadlessUnitTestSession through the type passed to StartNew.
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<Avalonia.Application>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}
