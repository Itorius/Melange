using Avalonia;
using Avalonia.Headless;

[assembly: AssemblyFixture(typeof(Melange.App.Tests.HeadlessStarter))]

namespace Melange.App.Tests;

/// <summary>
/// One headless Avalonia session for the whole test run. Avalonia allows a single application per
/// process, and its objects may only be touched on the session's UI thread: run test bodies
/// through <c>RunAsync</c>. Frames are really rendered (Skia), so screenshots can be taken.
/// </summary>
internal static class Headless
{
    /// <summary>Starts the session; <see cref="HeadlessStarter"/> calls it before any test runs.</summary>
    public static void Start() => _ = Session.Value;

    private static readonly Lazy<HeadlessUnitTestSession> Session = new(() => HeadlessUnitTestSession.StartNew(typeof(Headless)));

    // The Func<Task<TResult>> overload keeps the session's dispatcher running until the test's task
    // completes; a plain Func<Task> binds to Dispatch<TResult>(Func<TResult>), which returns at the
    // test's first await and never runs the rest.
    public static Task RunAsync(Func<Task> test) => Session.Value.Dispatch(async () =>
    {
        await test();
        return true;
    }, CancellationToken.None);

    public static Task RunAsync(Action test) => Session.Value.Dispatch(test, CancellationToken.None);

    // Found by HeadlessUnitTestSession through the type passed to StartNew.
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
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
