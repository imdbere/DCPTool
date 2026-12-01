using DcpTool.App.ViewModels;
using Xunit;

namespace DcpTool.App.Tests;

/// <summary>The view model's two timers, on the test's clock: the recovery snapshot after an edit, and the status text.</summary>
public class TimerTests
{
    [Fact]
    public Task SnapshotIsWrittenOnceTheEditsPause() => Ui.Run(async () =>
    {
        using var h = new Harness();
        await h.StartWith(h.WriteDcp(Harness.UploadableDcp(titolo: "A"), "elsewhere/a.dcp"));
        h.LetRecoveryRun();
        var half = MainViewModel.RecoveryDelay / 2;

        h.Vm.Header.TitoloItaliano = "AB";
        h.Clock.Advance(half);
        Ui.Flush();
        h.Vm.Header.TitoloItaliano = "ABC"; // typing on: the snapshot waits
        h.Clock.Advance(half + TimeSpan.FromMilliseconds(100));
        Ui.Flush();
        Assert.Equal("A", h.Recovery.TryRead()?.Dcp.TitoloItaliano);

        h.Clock.Advance(half);
        Ui.Flush();
        var snapshot = h.Recovery.TryRead();
        Assert.Equal("ABC", snapshot?.Dcp.TitoloItaliano);
        Assert.True(snapshot?.HasUnsavedChanges);
    });

    [Fact]
    public Task StatusTextGoesAwayAfterAWhileAndProblemsStayLonger() => Ui.Run(async () =>
    {
        using var h = new Harness();
        await h.StartWith(h.WriteDcp(Harness.UploadableDcp(), "elsewhere/a.dcp"));

        await h.Vm.CopyConsoleCommand.ExecuteAsync(null); // an info
        Assert.NotEmpty(h.Vm.StatusText);
        h.Clock.Advance(TimeSpan.FromSeconds(7));
        Ui.Flush();
        Assert.NotEmpty(h.Vm.StatusText);
        h.Clock.Advance(TimeSpan.FromSeconds(1));
        Ui.Flush();
        Assert.Empty(h.Vm.StatusText);

        h.Credentials.DeletePassword("tester");
        await h.Vm.UploadCommand.ExecuteAsync(null); // an error: no password
        Assert.True(h.Vm.StatusIsProblem);
        h.Clock.Advance(TimeSpan.FromSeconds(19));
        Ui.Flush();
        Assert.NotEmpty(h.Vm.StatusText);
        h.Clock.Advance(TimeSpan.FromSeconds(1));
        Ui.Flush();
        Assert.Empty(h.Vm.StatusText);
    });

    [Fact]
    public Task ANewStatusTextGetsItsFullTime() => Ui.Run(async () =>
    {
        using var h = new Harness();
        await h.StartWith(h.WriteDcp(Harness.UploadableDcp(), "elsewhere/a.dcp"));

        await h.Vm.CopyConsoleCommand.ExecuteAsync(null);
        h.Clock.Advance(TimeSpan.FromSeconds(6));
        Ui.Flush();
        await h.Vm.CopyConsoleCommand.ExecuteAsync(null);
        h.Clock.Advance(TimeSpan.FromSeconds(6));
        Ui.Flush();

        Assert.NotEmpty(h.Vm.StatusText);
    });

    [Fact]
    public Task ConsoleTimesComeFromTheClock() => Ui.Run(async () =>
    {
        using var h = new Harness();
        await h.StartWith(h.WriteDcp(Harness.UploadableDcp(), "elsewhere/a.dcp"));

        await h.Vm.CopyConsoleCommand.ExecuteAsync(null);

        Assert.Equal("10:00:00", h.Vm.ConsoleLines[^1].Time); // ManualClock starts at 10:00 UTC, its local zone
    });
}
