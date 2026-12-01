using DcpTool.App.ViewModels;
using DcpTool.Core.Library;
using DcpTool.Core.Persistence;
using Xunit;

namespace DcpTool.App.Tests;

/// <summary>
/// The right-click menu of a recent DCP in the drawer and Löschen… in the ▾ of Speichern: the same actions, for any DCP of
/// the list or for the open one.
/// </summary>
public class RecentMenuTests
{
    /// <summary>Two DCPs in the library, the first one open; files are "deleted" into a list instead of the Recycle Bin.</summary>
    private static async Task<(string Open, string Other, List<string> Deleted)> Library(Harness h)
    {
        var open = h.WriteDcp(Harness.UploadableDcp(titolo: "Kompass", puntata: 12), "library/Kompass/2026/Kompass 12.dcp");
        var other = h.WriteDcp(Harness.UploadableDcp(lines: 3, titolo: "Musei", puntata: 3), "library/Musei/2026/Musei 3.dcp");
        var deleted = new List<string>();
        h.Vm.DeleteFile = path =>
        {
            deleted.Add(path);
            File.Delete(path);
        };
        await h.StartWith(open);
        await Ui.Until(() => h.Vm.Recent.Count >= 2, "the library scan");
        return (open, other, deleted);
    }

    private static RecentItem Item(Harness h, string path) => h.Vm.Recent.Single(r => r.Path == path);

    [Fact]
    public Task DeletingAnotherDcpAsksAndKeepsTheOpenOne() => Ui.Run(async () =>
    {
        using var h = new Harness();
        var (open, other, deleted) = await Library(h);
        h.Dialogs.AnswerConfirm(true);

        await h.Vm.DeleteRecentCommand.ExecuteAsync(Item(h, other));

        Assert.Equal([other], deleted);
        Assert.Contains("Confirm: Delete DCP", h.Dialogs.Asked);
        Assert.Equal(open, h.Vm.FilePath);
        await Ui.Until(() => h.Vm.Recent.All(r => r.Path != other), "the list without the file");
    });

    [Fact]
    public Task NoMeansNothingIsDeleted() => Ui.Run(async () =>
    {
        using var h = new Harness();
        var (_, other, deleted) = await Library(h);
        h.Dialogs.AnswerConfirm(false);

        await h.Vm.DeleteRecentCommand.ExecuteAsync(Item(h, other));

        Assert.Empty(deleted);
        Assert.True(File.Exists(other));
    });

    [Fact]
    public Task DeletingTheOpenDcpClosesItWithoutAskingToSave() => Ui.Run(async () =>
    {
        using var h = new Harness();
        var (open, _, deleted) = await Library(h);
        h.Vm.Header.TitoloItaliano = "Kompass edited"; // unsaved changes are gone with the file
        h.Dialogs.AnswerConfirm(true);

        await h.Vm.DeleteDocumentCommand.ExecuteAsync(null);

        Assert.Equal([open], deleted);
        Assert.Null(h.Vm.FilePath);
        Assert.False(h.Vm.IsDirty);
        Assert.Empty(h.Vm.Lines);
        Assert.DoesNotContain(h.Dialogs.Asked, a => a.StartsWith("AskToSave", StringComparison.Ordinal));
    });

    [Fact]
    public Task CopyAsNewWorksOnADcpThatIsNotOpen() => Ui.Run(async () =>
    {
        using var h = new Harness();
        var (_, other, _) = await Library(h);

        await h.Vm.CopyRecentAsNewCommand.ExecuteAsync(Item(h, other));

        Assert.Null(h.Vm.FilePath);
        Assert.True(h.Vm.IsDirty);
        Assert.Equal("Musei", h.Vm.Header.TitoloItaliano);
        Assert.Equal(3, h.Vm.Lines.Count);
    });

    [Fact]
    public Task SaveAsPresetTakesTheProgrammeOfTheChosenDcp() => Ui.Run(async () =>
    {
        using var h = new Harness();
        var (open, other, _) = await Library(h);

        h.Vm.SaveRecentAsPresetCommand.Execute(Item(h, other));
        Assert.True(h.Vm.IsPresetEditorOpen);
        Assert.Equal("Musei", h.Vm.PresetEditorText);
        h.Vm.CommitPresetEditorCommand.Execute(null);

        var preset = DcpFile.Load(new DcpLibrary(h.LibraryFolder!).PresetPath("Musei")).Dcp;
        Assert.Equal("Musei", preset.TitoloItaliano);
        Assert.Empty(preset.Lines);
        Assert.Equal(open, h.Vm.FilePath); // the open DCP stays open
        Assert.Equal("Kompass", h.Vm.Header.TitoloItaliano);
    });

    [Fact]
    public Task TheGuideShowsEveryChapterAboveTheText() => Ui.Run(() =>
    {
        using var h = new Harness();

        var chapters = h.Vm.Guide.Chapters;

        Assert.Equal([GuideWay.WelcomeId, GuideWay.TimelineId, GuideWay.MusicmediaId, GuideWay.ArtlistId, GuideWay.OtherId],
            chapters.Select(c => c.Id));
        return Task.CompletedTask;
    });
}
