using System.Globalization;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Threading;
using Xunit;

namespace DcpTool.App.Tests;

/// <summary>
/// The app's own <see cref="App"/> (its styles and resources) on Avalonia's headless platform, drawn with Skia like the
/// real app, so a test can look at the pixels of a window (<c>CaptureRenderedFrame</c>), e.g. in the dark theme.
/// </summary>
public static class TestApp
{
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>().UseSkia().WithInterFont().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}

/// <summary>
/// Runs test code on the UI thread of one headless Avalonia app shared by the whole test run. Avalonia.Headless.XUnit
/// (12.1) is built for xunit.v3 3.x and can't discover facts under 4.x, so the tests are plain <c>[Fact]</c>s that
/// hand their body to <see cref="Run(Func{Task}, string)"/>. The view model needs that thread: its timers post their
/// work to the dispatcher, and <see cref="Progress{T}"/> reports to the thread that created it.
/// </summary>
internal static class Ui
{
    private static readonly HeadlessUnitTestSession Session =
        HeadlessUnitTestSession.StartNew(typeof(TestApp), AvaloniaTestIsolationLevel.PerAssembly);

    /// <param name="test">The test body.</param>
    /// <param name="language">
    /// The UI language for the texts ("en", "de", "it"). The dates and numbers follow the language too, so a test runs the
    /// same under CI's <c>--culture it-IT</c> as on a German machine.
    /// </param>
    public static Task Run(Func<Task> test, string language = "en") =>
        Session.Dispatch(async () =>
        {
            var (ui, formats) = (CultureInfo.CurrentUICulture, CultureInfo.CurrentCulture);
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(language);
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(language switch { "de" => "de-DE", "it" => "it-IT", _ => "en-GB" });
            try
            {
                await test();
                return true;
            }
            finally
            {
                (CultureInfo.CurrentUICulture, CultureInfo.CurrentCulture) = (ui, formats);
            }
        }, TestContext.Current.CancellationToken);

    public static Task Run(Action test, string language = "en") => Run(() =>
    {
        test();
        return Task.CompletedTask;
    }, language);

    /// <summary>Runs what was posted to the UI thread, e.g. the work of a timer that just fired.</summary>
    public static void Flush() => Dispatcher.UIThread.RunJobs();

    /// <summary>Lets background work (a library scan on the thread pool) finish and its continuation run on the UI thread.</summary>
    public static async Task Until(Func<bool> condition, string what)
    {
        for (var i = 0; i < 500 && !condition(); i++)
        {
            await Task.Delay(10, TestContext.Current.CancellationToken);
            Flush();
        }

        Assert.True(condition(), "Timed out waiting for: " + what);
    }
}
