using DcpTool.App.ViewModels;
using DcpTool.Core.Model;
using DcpTool.Core.Persistence;
using DcpTool.Core.Rai;
using Xunit;

namespace DcpTool.App.Tests;

/// <summary>
/// The upload as the user sees it, and above all the one automatic save: whatever RAI saved (all of it or a part)
/// must end up in the .dcp file at once, or the next upload creates a second DCP at RAI.
/// </summary>
public class UploadTests
{
    private static Task Upload(MainViewModel vm) => vm.UploadCommand.ExecuteAsync(null);

    private static UploadRecord? RecordInFile(string path) => DcpFile.Load(path).Dcp.Upload;

    /// <summary>The snapshot as written now; the DCP is restored from it at the next start after a crash.</summary>
    private static Dcp? Snapshot(Harness h) => h.Recovery.TryRead()?.Dcp;

    private static Func<Dcp, CancellationToken, Task<UploadResult>> Throws(Exception ex) => (_, _) => Task.FromException<UploadResult>(ex);

    [Fact]
    public Task CompleteUploadIsWrittenToTheOpenFile() => Ui.Run(async () =>
    {
        using var h = new Harness();
        var path = h.WriteDcp(Harness.UploadableDcp(), "elsewhere/Kompass 12.dcp");
        var vm = await h.StartWith(path);

        await Upload(vm);

        Assert.Equal(1, h.Rai.Uploads);
        var record = RecordInFile(path);
        Assert.NotNull(record);
        Assert.True(record.Complete);
        Assert.Equal("178811100", record.Codice);
        Assert.Equal(path, vm.FilePath);
        Assert.False(vm.IsDirty);
        Assert.True(vm.IsUploaded);
        Assert.True(h.Dialogs.BrowserShown); // the DCP's page at RAI opens after a complete upload
    });

    [Fact]
    public Task NewDcpGoesIntoTheLibraryWithoutAsking() => Ui.Run(async () =>
    {
        using var h = new Harness();
        h.Recovery.Write(Harness.UploadableDcp(titolo: "Kompass", puntata: 12), filePath: null, hasUnsavedChanges: true);
        await h.Vm.InitializeAsync([]);
        Assert.Null(h.Vm.FilePath);

        await Upload(h.Vm);

        // Where Speichern puts a new DCP: <library>/<Sendung>/<year>/...
        var saved = Assert.Single(Directory.GetFiles(h.LibraryFolder!, "*.dcp", SearchOption.AllDirectories));
        Assert.Equal(Path.Combine(h.LibraryFolder!, "Kompass", "2026"), Path.GetDirectoryName(saved));
        Assert.Equal(saved, h.Vm.FilePath);
        Assert.True(RecordInFile(saved)?.Complete);
        Assert.False(h.Vm.IsDirty);
        Assert.DoesNotContain(h.Dialogs.Asked, a => a.StartsWith("PickSave", StringComparison.Ordinal));
    });

    [Fact]
    public Task WithoutLibraryTheUserPicksTheFile() => Ui.Run(async () =>
    {
        using var h = new Harness(library: false);
        h.Recovery.Write(Harness.UploadableDcp(), filePath: null, hasUnsavedChanges: true);
        var target = h.Dir.File("picked.dcp");
        h.Dialogs.AnswerPickSave(target);
        await h.Vm.InitializeAsync([]);

        await Upload(h.Vm);

        Assert.Contains(h.Dialogs.Asked, a => a.StartsWith("PickSave", StringComparison.Ordinal));
        Assert.True(RecordInFile(target)?.Complete);
        Assert.Equal(target, h.Vm.FilePath);
        Assert.False(h.Vm.IsDirty);
    });

    [Fact]
    public Task WhenTheFileCannotBeWrittenTheUserPicksAnother() => Ui.Run(async () =>
    {
        using var h = new Harness();
        var path = h.WriteDcp(Harness.UploadableDcp(), "elsewhere/Kompass 12.dcp");
        var vm = await h.StartWith(path);

        // Something now stands where the file was, so it can't be written (on every system)
        File.Delete(path);
        Directory.CreateDirectory(path);
        var other = h.Dir.File("other.dcp");
        h.Dialogs.AnswerPickSave(other);

        await Upload(vm);

        Assert.True(RecordInFile(other)?.Complete);
        Assert.Equal(other, vm.FilePath);
        Assert.False(vm.IsDirty);
        Assert.Contains("Warning", h.Console, StringComparison.Ordinal);
    });

    [Fact]
    public Task RecordStaysInTheDcpAndTheSnapshotWhenTheUserCancelsTheSave() => Ui.Run(async () =>
    {
        using var h = new Harness(library: false);
        h.Recovery.Write(Harness.UploadableDcp(), filePath: null, hasUnsavedChanges: true);
        h.Dialogs.AnswerPickSave(null);
        await h.Vm.InitializeAsync([]);
        h.Rai.Upload = Throws(new RaiException(RaiErrorKind.SessionExpired, "Session expired")
        {
            PartialUpload = FakeRai.Record(4, complete: false),
        });

        await Upload(h.Vm);

        // Not in a file: the DCP stays unsaved, and a crash now must not lose the record
        Assert.Null(h.Vm.FilePath);
        Assert.True(h.Vm.IsDirty);
        var snapshot = Snapshot(h);
        Assert.NotNull(snapshot?.Upload);
        Assert.Equal(4, snapshot.Upload.LinesSaved);
        Assert.False(snapshot.Upload.Complete);
        Assert.True(h.Vm.IsUploadFailed);
        Assert.Contains(h.Vm.ConsoleLines, l => l.IsError);
    });

    [Fact]
    public Task PartlyRejectedUploadIsSavedAndNamesTheRejectedSongs() => Ui.Run(async () =>
    {
        using var h = new Harness();
        var path = h.WriteDcp(Harness.UploadableDcp(lines: 8), "elsewhere/Kompass 12.dcp");
        var vm = await h.StartWith(path);
        h.Rai.Upload = Throws(new RaiException(RaiErrorKind.FormRejected, "RAI rejected the DCP")
        {
            PortalMessages = ["L'edizione dell'opera 6 non è valida", "L'edizione dell'opera 7 non è valida"],
            PartialUpload = FakeRai.Record(4, complete: false),
        });

        await Upload(vm);

        var record = RecordInFile(path);
        Assert.NotNull(record);
        Assert.Equal((4, false), (record.LinesSaved, record.Complete));
        Assert.False(vm.IsDirty);
        Assert.True(vm.IsUploadFailed);
        Assert.Contains("RAI: L'edizione dell'opera 6 non è valida (Song 6)", h.Console, StringComparison.Ordinal);
        Assert.Contains("RAI: L'edizione dell'opera 7 non è valida (Song 7)", h.Console, StringComparison.Ordinal);
        Assert.False(h.Dialogs.BrowserShown);
    });

    [Fact]
    public Task CancelAfterRaiSavedPartKeepsAndSavesThatPart() => Ui.Run(async () =>
    {
        using var h = new Harness();
        var path = h.WriteDcp(Harness.UploadableDcp(lines: 5), "elsewhere/Kompass 12.dcp");
        var vm = await h.StartWith(path);
        h.Rai.Upload = Throws(new RaiException(RaiErrorKind.Cancelled, "Upload cancelled after 4 of 5 lines")
        {
            PartialUpload = FakeRai.Record(4, complete: false),
        });

        await Upload(vm);

        // Saved like any partial upload, so the next upload continues that DCP at RAI
        var record = RecordInFile(path);
        Assert.NotNull(record);
        Assert.Equal((4, false, "178811100"), (record.LinesSaved, record.Complete, record.Codice));
        Assert.False(vm.IsDirty);

        // The user asked for it: a warning that says how far it got, no failure
        Assert.False(vm.IsUploadFailed);
        Assert.DoesNotContain(vm.ConsoleLines, l => l.IsError);
        Assert.Contains(vm.ConsoleLines, l => l.IsWarning && l.Message.Contains("4 of 5", StringComparison.Ordinal));
        Assert.True(vm.HasPartialUploadNote);
        Assert.False(h.Dialogs.BrowserShown);
    });

    [Fact]
    public Task CancelBeforeRaiSavedAnythingSavesNothing() => Ui.Run(async () =>
    {
        using var h = new Harness();
        var path = h.WriteDcp(Harness.UploadableDcp(), "elsewhere/Kompass 12.dcp");
        var vm = await h.StartWith(path);
        var before = File.GetLastWriteTimeUtc(path);
        h.Rai.Upload = Throws(new OperationCanceledException());

        await Upload(vm);

        Assert.Null(RecordInFile(path));
        Assert.Equal(before, File.GetLastWriteTimeUtc(path));
        Assert.False(vm.IsDirty);
        Assert.False(vm.IsUploadFailed);
        Assert.Contains(vm.ConsoleLines, l => l.IsWarning);
        Assert.False(vm.IsBusy);
    });

    [Fact]
    public Task UnexpectedErrorBecomesAFailureInsteadOfACrash() => Ui.Run(async () =>
    {
        using var h = new Harness();
        var path = h.WriteDcp(Harness.UploadableDcp(), "elsewhere/Kompass 12.dcp");
        var vm = await h.StartWith(path);
        h.Rai.Upload = Throws(new UriFormatException("Invalid URI: The hostname could not be parsed."));

        await Upload(vm); // must not throw: the command's exception would end in the app's crash handler

        Assert.True(vm.IsUploadFailed);
        Assert.Contains("hostname could not be parsed", vm.UploadFailureText, StringComparison.Ordinal);
        Assert.False(vm.IsBusy);
        Assert.False(vm.IsUploading);
        Assert.Null(RecordInFile(path));
    });

    [Fact]
    public Task SecondCompleteUploadAsksFirstAndCancelSendsNothing() => Ui.Run(async () =>
    {
        using var h = new Harness();
        var dcp = Harness.UploadableDcp();
        dcp.Upload = FakeRai.Record(5, complete: true);
        var path = h.WriteDcp(dcp, "elsewhere/Kompass 12.dcp");
        var vm = await h.StartWith(path);
        h.Dialogs.AnswerConfirm(false);

        await Upload(vm);

        Assert.Equal(0, h.Rai.Uploads);
        Assert.Contains(h.Dialogs.Asked, a => a.StartsWith("Confirm", StringComparison.Ordinal));
    });

    [Fact]
    public Task DcpWithErrorsIsNotSent() => Ui.Run(async () =>
    {
        using var h = new Harness();
        var dcp = Harness.UploadableDcp();
        dcp.Lines[2].Autori = [];
        var vm = await h.StartWith(h.WriteDcp(dcp, "elsewhere/Kompass 12.dcp"));

        await Upload(vm);

        Assert.Equal(0, h.Rai.Uploads);
        Assert.Contains(vm.ConsoleLines, l => l.IsError && l.Message.Contains("Song 3", StringComparison.Ordinal));
    });

    [Fact]
    public Task WithoutPasswordNothingIsSentAndTheFailureLeadsToTheSettings() => Ui.Run(async () =>
    {
        using var h = new Harness();
        h.Credentials.DeletePassword("tester");
        var vm = await h.StartWith(h.WriteDcp(Harness.UploadableDcp(), "elsewhere/Kompass 12.dcp"));

        await Upload(vm);

        Assert.Equal(0, h.Rai.Uploads);
        Assert.True(vm.IsUploadFailed);
        Assert.False(vm.CanForgetUpload);
    });
}
