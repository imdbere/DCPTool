using DcpTool.Core.Library;
using DcpTool.Core.Model;
using DcpTool.Core.Persistence;
using Xunit;

namespace DcpTool.App.Tests;

/// <summary>The open file changed outside the app, and new episodes started from the drawer.</summary>
public class LibraryViewModelTests
{
    /// <summary>Rewrites the open file as another program would, with a modified time clearly after the app's own.</summary>
    private static void ChangeOutside(string path, string titolo, int minutes = 5)
    {
        DcpFile.Save(path, Harness.UploadableDcp(titolo: titolo));
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(minutes));
    }

    [Fact]
    public Task CleanDcpIsReloadedWhenItsFileChanged() => Ui.Run(async () =>
    {
        using var h = new Harness();
        var path = h.WriteDcp(Harness.UploadableDcp(titolo: "Before"), "elsewhere/a.dcp");
        var vm = await h.StartWith(path);
        ChangeOutside(path, "After");

        vm.OnWindowActivated();

        Assert.Equal("After", vm.Header.TitoloItaliano);
        Assert.False(vm.IsDirty);
        Assert.DoesNotContain(vm.ConsoleLines, l => l.IsWarning || l.IsError);
    });

    [Fact]
    public Task UnsavedChangesAreKeptAndTheWarningComesOncePerChange() => Ui.Run(async () =>
    {
        using var h = new Harness();
        var path = h.WriteDcp(Harness.UploadableDcp(titolo: "Before"), "elsewhere/a.dcp");
        var vm = await h.StartWith(path);
        vm.Header.TitoloItaliano = "Ours";
        ChangeOutside(path, "Theirs");

        vm.OnWindowActivated();
        vm.OnWindowActivated();

        Assert.Equal("Ours", vm.Header.TitoloItaliano);
        Assert.True(vm.IsDirty);
        Assert.Single(vm.ConsoleLines, l => l.IsWarning);

        ChangeOutside(path, "Theirs again", minutes: 10);
        vm.OnWindowActivated();
        Assert.Equal(2, vm.ConsoleLines.Count(l => l.IsWarning));
        Assert.Equal("Ours", vm.Header.TitoloItaliano);
    });

    [Fact]
    public Task DeletedFileIsReportedOnceAndTheDcpStays() => Ui.Run(async () =>
    {
        using var h = new Harness();
        var path = h.WriteDcp(Harness.UploadableDcp(titolo: "Kept"), "elsewhere/a.dcp");
        var vm = await h.StartWith(path);
        File.Delete(path);

        vm.OnWindowActivated();
        vm.OnWindowActivated();

        Assert.Single(vm.ConsoleLines, l => l.IsWarning && l.Message.Contains("a.dcp", StringComparison.Ordinal));
        Assert.Equal("Kept", vm.Header.TitoloItaliano);
        Assert.Equal(path, vm.FilePath);
    });

    [Fact]
    public Task UnreadableChangeKeepsTheDcpAndWarnsOnce() => Ui.Run(async () =>
    {
        using var h = new Harness();
        var path = h.WriteDcp(Harness.UploadableDcp(titolo: "Kept"), "elsewhere/a.dcp");
        var vm = await h.StartWith(path);
        await File.WriteAllTextAsync(path, "{ half a file", TestContext.Current.CancellationToken);
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(5));

        vm.OnWindowActivated();
        vm.OnWindowActivated();

        Assert.Equal("Kept", vm.Header.TitoloItaliano);
        Assert.Single(vm.ConsoleLines, l => l.IsWarning);
    });

    [Fact]
    public Task PresetStartsTheNextEpisodeOfItsProgrammeWithoutDate() => Ui.Run(async () =>
    {
        using var h = new Harness();
        var library = new DcpLibrary(h.LibraryFolder!);
        Dcp Episode(int puntata, int matricola) => new()
        {
            TitoloItaliano = "Kompass",
            Puntata = puntata,
            Uorg = 9016,
            Matricola = matricola,
            DataTrasmissione = new DateOnly(2026, 1, 1).AddDays(puntata),
        };
        h.WriteDcp(Episode(11, 1), "library/Kompass/2026/Kompass 11.dcp");
        h.WriteDcp(Episode(12, 1), "library/Kompass/2026/Kompass 12.dcp");
        h.WriteDcp(Episode(40, 2), "library/Kompass Magazin/2026/Kompass 40.dcp"); // same title, another programme
        library.SavePreset(new Dcp { TitoloItaliano = "Kompass", Uorg = 9016, Matricola = 1, Puntata = 99 }, "Kompass");
        var vm = h.Vm;
        await vm.InitializeAsync([]);
        await Ui.Until(() => vm.Presets.Count == 1 && vm.Recent.Count >= 3, "the library scan");

        await vm.StartFromPresetCommand.ExecuteAsync(vm.Presets[0]);

        Assert.Equal("13", vm.Header.Puntata);
        Assert.Equal("", vm.Header.DataTrasmissione); // entered by the user, the focus goes there
        Assert.Equal("", vm.Header.Durata);
        Assert.Null(vm.FilePath);
        Assert.False(vm.IsDirty);
    });

    /// <summary>Decided 2026-12-01: the user numbers episodes; one without a Puntata is followed by one without.</summary>
    [Fact]
    public Task TheNextEpisodeOfOneWithoutPuntataHasNone() => Ui.Run(async () =>
    {
        using var h = new Harness();
        h.WriteDcp(Harness.UploadableDcp(titolo: "Kompass", puntata: 12), "library/Kompass/2026/Kompass 12.dcp");
        var unnumbered = h.WriteDcp(Harness.UploadableDcp(titolo: "Kompass", puntata: null), "library/Kompass/2026/Kompass Spezial.dcp");
        var numbered = await h.StartWith(Path.Combine(h.LibraryFolder!, "Kompass", "2026", "Kompass 12.dcp"));
        await Ui.Until(() => numbered.Recent.Count >= 2, "the library scan");
        var item = numbered.Recent.Single(r => r.Path == unnumbered);
        Assert.Equal("Start the next episode", item.NextEpisodeTip);

        await numbered.StartNextEpisodeCommand.ExecuteAsync(item);

        Assert.Equal("", numbered.Header.Puntata);
        Assert.Equal("Kompass", numbered.Header.TitoloItaliano);
    });
}
