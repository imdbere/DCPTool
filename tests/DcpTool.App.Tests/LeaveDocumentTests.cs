using DcpTool.App.Views;
using DcpTool.Core.Persistence;
using Xunit;

namespace DcpTool.App.Tests;

/// <summary>
/// The prompt before another DCP replaces one with unsaved changes (Speichern / Nicht speichern / Abbrechen), which
/// closing the window and restarting for an update go through too.
/// </summary>
public class LeaveDocumentTests
{
    private static string TitleInFile(string path) => DcpFile.Load(path).Dcp.TitoloItaliano;

    /// <summary>The open file, edited and (after the recovery delay) in the snapshot.</summary>
    private static async Task<string> OpenAndEdit(Harness h)
    {
        var path = h.WriteDcp(Harness.UploadableDcp(titolo: "Kompass"), "elsewhere/Kompass 12.dcp");
        await h.StartWith(path);
        h.Vm.Header.TitoloItaliano = "Kompass edited";
        h.LetRecoveryRun();
        Assert.True(h.Vm.IsDirty);
        Assert.NotNull(h.Recovery.TryRead());
        return path;
    }

    [Fact]
    public Task NothingUnsavedNeedsNoQuestion() => Ui.Run(async () =>
    {
        using var h = new Harness();
        await h.StartWith(h.WriteDcp(Harness.UploadableDcp(), "elsewhere/a.dcp"));

        Assert.True(await h.Vm.ConfirmCloseAsync()); // ScriptedDialogs would throw on a question
        Assert.Empty(h.Dialogs.Asked);
    });

    [Fact]
    public Task SaveWritesTheFileAndLeaves() => Ui.Run(async () =>
    {
        using var h = new Harness();
        var path = await OpenAndEdit(h);
        h.Dialogs.AnswerSave(SaveChoice.Save);

        Assert.True(await h.Vm.ConfirmCloseAsync());

        Assert.Equal("Kompass edited", TitleInFile(path));
        Assert.False(h.Vm.IsDirty);
        Assert.Contains(h.Dialogs.Asked, a => a.Contains("Kompass 12.dcp", StringComparison.Ordinal));
    });

    [Fact]
    public Task DontSaveLeavesTheFileAndClearsTheSnapshot() => Ui.Run(async () =>
    {
        using var h = new Harness();
        var path = await OpenAndEdit(h);
        h.Vm.Header.Sottotitolo = "typed just before closing"; // its snapshot is still due
        h.Dialogs.AnswerSave(SaveChoice.DontSave);

        Assert.True(await h.Vm.ConfirmCloseAsync());

        Assert.Equal("Kompass", TitleInFile(path));

        // Discarded on purpose: the next start must not bring the changes back, not even from a timer still running
        Assert.Null(h.Recovery.TryRead());
        h.LetRecoveryRun();
        Assert.Null(h.Recovery.TryRead());
    });

    [Fact]
    public Task CancelKeepsEverything() => Ui.Run(async () =>
    {
        using var h = new Harness();
        var path = await OpenAndEdit(h);
        h.Dialogs.AnswerSave(SaveChoice.Cancel);

        Assert.False(await h.Vm.ConfirmCloseAsync());

        Assert.True(h.Vm.IsDirty);
        Assert.Equal(path, h.Vm.FilePath);
        Assert.Equal("Kompass edited", h.Vm.Header.TitoloItaliano);
        Assert.Equal("Kompass", TitleInFile(path));
        Assert.Equal("Kompass edited", h.Recovery.TryRead()?.Dcp.TitoloItaliano);
    });

    [Fact]
    public Task CancelOfTheNewDcpCommandStaysWithTheOpenDcp() => Ui.Run(async () =>
    {
        using var h = new Harness();
        var path = await OpenAndEdit(h);
        h.Dialogs.AnswerSave(SaveChoice.Cancel);

        await h.Vm.NewDcpCommand.ExecuteAsync(null);

        Assert.Equal(path, h.Vm.FilePath);
        Assert.Equal("Kompass edited", h.Vm.Header.TitoloItaliano);
    });

    [Fact]
    public Task NewDcpIsSavedIntoTheLibraryAndThePromptSaysWhere() => Ui.Run(async () =>
    {
        using var h = new Harness();
        h.Recovery.Write(Harness.UploadableDcp(titolo: "Kompass", puntata: 12), filePath: null, hasUnsavedChanges: true);
        await h.Vm.InitializeAsync([]);
        h.Dialogs.AnswerSave(SaveChoice.Save);

        Assert.True(await h.Vm.ConfirmCloseAsync());

        var saved = Assert.Single(Directory.GetFiles(h.LibraryFolder!, "*.dcp", SearchOption.AllDirectories));
        Assert.Equal("Kompass", TitleInFile(saved));
        var relative = Path.GetRelativePath(h.LibraryFolder!, saved);
        Assert.Contains(h.Dialogs.Asked, a => a.Contains(relative, StringComparison.Ordinal));
        Assert.DoesNotContain(h.Dialogs.Asked, a => a.StartsWith("PickSave", StringComparison.Ordinal));
    });

    [Fact]
    public Task WithoutLibraryACancelledPickerMeansStay() => Ui.Run(async () =>
    {
        using var h = new Harness(library: false);
        h.Recovery.Write(Harness.UploadableDcp(), filePath: null, hasUnsavedChanges: true);
        await h.Vm.InitializeAsync([]);
        h.Dialogs.AnswerSave(SaveChoice.Save).AnswerPickSave(null);

        Assert.False(await h.Vm.ConfirmCloseAsync());

        Assert.True(h.Vm.IsDirty);
        Assert.NotNull(h.Recovery.TryRead());
    });

    [Fact]
    public Task AFailedSaveMeansStay() => Ui.Run(async () =>
    {
        using var h = new Harness();
        var path = await OpenAndEdit(h);
        File.Delete(path);
        Directory.CreateDirectory(path); // the file can't be written now
        h.Dialogs.AnswerSave(SaveChoice.Save);

        Assert.False(await h.Vm.ConfirmCloseAsync());

        Assert.True(h.Vm.IsDirty);
        Assert.Contains(h.Dialogs.Asked, a => a.StartsWith("Message", StringComparison.Ordinal)); // the user is told why
        Assert.NotNull(h.Recovery.TryRead());
    });

    [Fact]
    public Task RestartForUpdateAsksFirstAndCancelDoesNotRestart() => Ui.Run(async () =>
    {
        using var h = new Harness();
        await OpenAndEdit(h);
        h.Dialogs.AnswerSave(SaveChoice.Cancel);

        await h.Vm.RestartForUpdateCommand.ExecuteAsync(null);

        Assert.Equal(0, h.Updates.Restarts);
        Assert.NotNull(h.Recovery.TryRead());
    });

    [Fact]
    public Task RestartForUpdateSavesThenDropsTheSnapshotThenRestarts() => Ui.Run(async () =>
    {
        using var h = new Harness();
        var path = await OpenAndEdit(h);
        h.Dialogs.AnswerSave(SaveChoice.Save);
        bool? snapshotAtRestart = null;
        h.Updates.OnRestart = () => snapshotAtRestart = h.Recovery.TryRead() is not null;

        await h.Vm.RestartForUpdateCommand.ExecuteAsync(null);

        Assert.Equal(1, h.Updates.Restarts);
        Assert.False(snapshotAtRestart); // the updated app must start fresh, not with a "recovered" DCP
        Assert.Equal("Kompass edited", TitleInFile(path));
    });
}
