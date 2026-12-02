using DcpTool.App.ViewModels;
using DcpTool.Core.Model;
using DcpTool.Core.Persistence;
using Xunit;

namespace DcpTool.App.Tests;

/// <summary>
/// The start after a crash or a killed process: the recovery snapshot is the safety net and may hold the only copy
/// of unsaved work. The decision itself is <see cref="RestorePlan"/> (tested as a table in <see cref="CoreDecisionTests"/>);
/// these tests check that the window does what the plan says.
/// </summary>
public class StartupTests
{
    private static Dcp Named(string titolo) => Harness.UploadableDcp(titolo: titolo);

    [Fact]
    public Task NormalStartIsANewCleanDcp() => Ui.Run(async () =>
    {
        using var h = new Harness();

        await h.Vm.InitializeAsync([]);

        Assert.Null(h.Vm.FilePath);
        Assert.False(h.Vm.IsDirty);
        Assert.Empty(h.Vm.Lines);
        Assert.Empty(h.Dialogs.Asked);
        Assert.Equal("", h.Vm.Header.DataTrasmissione); // no broadcast date until the user enters one
        Assert.Equal("", h.Vm.Header.Durata);
    });

    [Fact]
    public Task FileArgumentWithUnsavedWorkAsksAndCanKeepTheWork() => Ui.Run(async () =>
    {
        using var h = new Harness();
        var file = h.WriteDcp(Named("From the file"), "elsewhere/a.dcp");
        h.Recovery.Write(Named("Unsaved work"), filePath: null, hasUnsavedChanges: true);
        h.Dialogs.AnswerConfirm(false); // "keep the unsaved work"

        await h.Vm.InitializeAsync([file]);

        Assert.Single(h.Dialogs.Asked, a => a.StartsWith("Confirm", StringComparison.Ordinal));
        Assert.Equal("Unsaved work", h.Vm.Header.TitoloItaliano);
        Assert.True(h.Vm.IsDirty);
        Assert.Null(h.Vm.FilePath);
    });

    [Fact]
    public Task FileArgumentWithUnsavedWorkAsksAndCanOpenTheFile() => Ui.Run(async () =>
    {
        using var h = new Harness();
        var file = h.WriteDcp(Named("From the file"), "elsewhere/a.dcp");
        h.Recovery.Write(Named("Unsaved work"), filePath: null, hasUnsavedChanges: true);
        h.Dialogs.AnswerConfirm(true);

        await h.Vm.InitializeAsync([file]);

        Assert.Equal("From the file", h.Vm.Header.TitoloItaliano);
        Assert.Equal(file, h.Vm.FilePath);
        Assert.False(h.Vm.IsDirty);
    });

    [Fact]
    public Task FileArgumentWithACleanSnapshotOpensWithoutAsking() => Ui.Run(async () =>
    {
        using var h = new Harness();
        var other = h.WriteDcp(Named("Other"), "elsewhere/other.dcp");
        var file = h.WriteDcp(Named("From the file"), "elsewhere/a.dcp");
        h.Recovery.Write(Named("Other"), filePath: other, hasUnsavedChanges: false);

        await h.Vm.InitializeAsync([file]);

        Assert.Empty(h.Dialogs.Asked);
        Assert.Equal(file, h.Vm.FilePath);
    });

    [Fact]
    public Task CleanSnapshotOpensItsFileWhichMayHaveChangedSince() => Ui.Run(async () =>
    {
        using var h = new Harness();
        var file = h.WriteDcp(Named("Changed outside the app"), "elsewhere/a.dcp");
        h.Recovery.Write(Named("As the app last saw it"), filePath: file, hasUnsavedChanges: false);

        await h.Vm.InitializeAsync([]);

        Assert.Equal("Changed outside the app", h.Vm.Header.TitoloItaliano);
        Assert.Equal(file, h.Vm.FilePath);
        Assert.False(h.Vm.IsDirty);
        Assert.DoesNotContain(h.Vm.ConsoleLines, l => l.Level != ConsoleLevel.Info);
    });

    [Fact]
    public Task UnsavedSnapshotIsRestoredAndSaid() => Ui.Run(async () =>
    {
        using var h = new Harness();
        var file = h.WriteDcp(Named("Saved"), "elsewhere/a.dcp");
        h.Clock.Advance(TimeSpan.FromDays(3650)); // the snapshot is newer than the file
        h.Recovery.Write(Named("Unsaved"), filePath: file, hasUnsavedChanges: true);

        await h.Vm.InitializeAsync([]);

        Assert.Equal("Unsaved", h.Vm.Header.TitoloItaliano);
        Assert.Equal(file, h.Vm.FilePath);
        Assert.True(h.Vm.IsDirty);
        var warning = Assert.Single(h.Vm.ConsoleLines, l => l.IsWarning);
        Assert.DoesNotContain("a.dcp", warning.Message, StringComparison.Ordinal); // "recovered", not "changed outside"
    });

    [Fact]
    public Task UnsavedSnapshotOfAFileChangedSinceKeepsOurVersionAndWarns() => Ui.Run(async () =>
    {
        using var h = new Harness();
        var file = h.WriteDcp(Named("Changed outside the app"), "elsewhere/a.dcp");
        // The clock starts long before the file was written: the file is newer than the snapshot
        h.Recovery.Write(Named("Unsaved"), filePath: file, hasUnsavedChanges: true);

        await h.Vm.InitializeAsync([]);

        Assert.Equal("Unsaved", h.Vm.Header.TitoloItaliano);
        Assert.True(h.Vm.IsDirty);
        Assert.Equal("Changed outside the app", DcpFile.Load(file).Dcp.TitoloItaliano);
        Assert.Contains(h.Vm.ConsoleLines, l => l.IsWarning && l.Message.Contains("a.dcp", StringComparison.Ordinal));
    });

    [Fact]
    public Task UntouchedNewDcpIsNotMarkedAsChanged() => Ui.Run(async () =>
    {
        using var h = new Harness();
        h.Recovery.Write(new Dcp(), filePath: null, hasUnsavedChanges: true);

        await h.Vm.InitializeAsync([]);

        Assert.False(h.Vm.IsDirty);
        Assert.Empty(h.Vm.ConsoleLines);
        Assert.True(await h.Vm.ConfirmCloseAsync()); // and nothing to ask about when leaving it
    });

    [Fact]
    public Task FirstStartOpensTheWelcome() => Ui.Run(async () =>
    {
        using var h = new Harness();
        h.Settings.WelcomeShown = false;

        await h.Vm.InitializeAsync([]);

        Assert.True(h.Vm.IsGuidePage);
        Assert.True(h.Settings.WelcomeShown);
        Assert.True(File.Exists(h.Paths.SettingsFile));
    });
}
