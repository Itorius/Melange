using Avalonia;
using Avalonia.Headless;

[assembly: AssemblyFixture(typeof(Melange.Controls.Tests.HeadlessStarter))]

namespace Melange.Controls.Tests;

/// <summary>
/// One headless Avalonia session with real Skia rendering, so frames can be captured and their
/// pixels checked. Avalonia objects may only be touched on the session's thread.
/// </summary>
internal static class Headless
{
    /// <summary>Starts the session; <see cref="HeadlessStarter"/> calls it before any test runs.</summary>
    public static void Start() => _ = Session.Value;

    private static readonly Lazy<HeadlessUnitTestSession> Session = new(() => HeadlessUnitTestSession.StartNew(typeof(Headless)));

    public static Task RunAsync(Action test) => Session.Value.Dispatch(test, CancellationToken.None);

    // Found by HeadlessUnitTestSession through the type passed to StartNew.
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<Avalonia.Application>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}

/// <summary>
/// Starts the headless session before the first test, so its thread owns Avalonia's dispatcher.
/// A test that touched Avalonia off the session first (a brush in a view model test, say) made
/// the session's start fail with "The calling thread cannot access this object because a
/// different thread owns it".
/// </summary>
public sealed class HeadlessStarter
{
    public HeadlessStarter() => Headless.Start();
}
