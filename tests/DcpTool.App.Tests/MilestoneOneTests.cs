using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using DcpTool.App.Localisation;
using DcpTool.App.ViewModels;
using DcpTool.App.Views;
using DcpTool.Core.Export;
using DcpTool.Core.Library;
using DcpTool.Core.Model;
using DcpTool.Core.Persistence;
using DcpTool.Core.Settings;
using Xunit;

namespace DcpTool.App.Tests;

/// <summary>Milestone 1 of doc/roadmap-after-user-test.md: the QOL improvements and bug fixes after the first user session.</summary>
public sealed class MilestoneOneTests
{
    private static Dcp Episode(int puntata) => new()
    {
        Sendung = "Kompass",
        TitoloItaliano = "Kompass",
        Puntata = puntata,
        Uorg = 9016,
        Matricola = 1,
        DataTrasmissione = new DateOnly(2026, 1, 1).AddDays(puntata),
        Durata = TimeSpan.FromMinutes(25),
    };

    private static async Task<MainViewModel> StartWithPreset(Harness h)
    {
        new DcpLibrary(h.LibraryFolder!).SavePreset(new Dcp { TitoloItaliano = "Kompass", Uorg = 9016, Matricola = 1, Durata = TimeSpan.FromMinutes(25) }, "Kompass");
        var vm = h.Vm;
        await vm.InitializeAsync([]);
        await Ui.Until(() => vm.Presets.Count == 1, "the library scan");
        return vm;
    }

    // ---------------------------------------------------------------- 1.1 and 1.2

    [Fact]
    public Task APresetGivesNoDurataAndNoDate() => Ui.Run(async () =>
    {
        using var h = new Harness();
        var vm = await StartWithPreset(h);

        await vm.StartFromPresetCommand.ExecuteAsync(vm.Presets[0]);

        Assert.Equal(("", ""), (vm.Header.DataTrasmissione, vm.Header.Durata));
    });

    [Fact]
    public Task DiscardingAndClickingThePresetAgainGivesTheSameNumber() => Ui.Run(async () =>
    {
        using var h = new Harness();
        h.WriteDcp(Episode(18), "library/Kompass/2026/Kompass 18.dcp");
        var vm = await StartWithPreset(h);

        await vm.StartFromPresetCommand.ExecuteAsync(vm.Presets[0]);
        Assert.Equal("19", vm.Header.Puntata);
        vm.Header.Sottotitolo = "changed"; // unsaved

        h.Dialogs.AnswerSave(SaveChoice.DontSave);
        await vm.StartFromPresetCommand.ExecuteAsync(vm.Presets[0]);

        Assert.Equal("19", vm.Header.Puntata);
    });

    [Fact]
    public Task DeletingTheLastEpisodeGivesItsNumberAgain() => Ui.Run(async () =>
    {
        using var h = new Harness();
        h.WriteDcp(Episode(18), "library/Kompass/2026/Kompass 18.dcp");
        var last = h.WriteDcp(Episode(19), "library/Kompass/2026/Kompass 19.dcp");
        var vm = await StartWithPreset(h);
        await Ui.Until(() => vm.Recent.Count >= 2, "the recent list");

        File.Delete(last); // in Explorer, without a scan since
        await vm.StartFromPresetCommand.ExecuteAsync(vm.Presets[0]);

        Assert.Equal("19", vm.Header.Puntata);
    });

    // ---------------------------------------------------------------- 1.3

    [Fact]
    public Task RenamingAPresetMovesTheProgrammeAndTheOpenDcpFollows() => Ui.Run(async () =>
    {
        using var h = new Harness();
        var file = h.WriteDcp(Episode(18), "library/Kompass/2026/Kompass 18.dcp");
        var vm = await StartWithPreset(h);
        await vm.OpenFileAsync(file);

        vm.BeginRenamePresetCommand.Execute(vm.Presets[0]);
        Assert.True(vm.Presets[0].IsRenaming);
        Assert.False(vm.IsNewPresetEditorOpen); // the box is in the preset's row, not below the list
        Assert.Equal("Kompass", vm.PresetEditorText);
        vm.PresetEditorText = "Kompass TV";
        vm.CommitPresetEditorCommand.Execute(null);

        var moved = Path.Combine(h.LibraryFolder!, "Kompass TV", "2026", "Kompass 18.dcp");
        Assert.False(vm.IsPresetEditorOpen);
        Assert.Equal(moved, vm.FilePath);
        Assert.False(vm.IsDirty);
        Assert.Equal("Kompass TV", DcpFile.Load(moved).Dcp.Sendung);
        Assert.Contains(moved, h.Settings.RecentFiles);
        Assert.True(File.Exists(Path.Combine(h.LibraryFolder!, "Presets", "Kompass TV.dcp")));

        // The next episode goes into the new folder
        await vm.StartNextEpisodeCommand.ExecuteAsync(vm.Recent.First(r => r.IsCurrent));
        vm.Header.DataTrasmissione = "20.01.2026";
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.StartsWith(Path.Combine(h.LibraryFolder!, "Kompass TV") + Path.DirectorySeparatorChar, vm.FilePath, StringComparison.Ordinal);
    });

    [Fact]
    public Task TheRenameBoxTakesThePlaceOfTheRowAndLeavingItCancels() => Ui.Run(async () =>
    {
        using var h = new Harness();
        var vm = await StartWithPreset(h);
        var window = new MainWindow { DataContext = vm, Width = 1280, Height = 800 };
        window.Show();
        try
        {
            vm.IsDrawerOpen = true;
            Ui.Flush();
            vm.BeginRenamePresetCommand.Execute(vm.Presets[0]);
            Ui.Flush();
            window.UpdateLayout();

            var box = window.GetVisualDescendants().OfType<TextBox>().Single(t => t.Classes.Contains("presetRename") && t.IsEffectivelyVisible);
            Assert.True(box.IsFocused);
            Assert.Equal("Kompass", box.Text);
            Assert.Equal(box.Text!.Length, box.SelectionEnd - box.SelectionStart);
            Assert.True(vm.IsPresetEditorOpen);

            // Leaving the box cancels, like Escape
            window.GetVisualDescendants().OfType<DataGrid>().First().Focus();
            Ui.Flush();
            Assert.False(vm.IsPresetEditorOpen);
            Assert.False(vm.Presets[0].IsRenaming);
        }
        finally
        {
            window.Close();
            Ui.Flush();
        }
    });

    [Fact]
    public Task RenamingIntoAnExistingFolderWarnsAndLeavesTheFolder() => Ui.Run(async () =>
    {
        using var h = new Harness();
        var file = h.WriteDcp(Episode(18), "library/Kompass/2026/Kompass 18.dcp");
        Directory.CreateDirectory(Path.Combine(h.LibraryFolder!, "Kompass TV"));
        var vm = await StartWithPreset(h);

        vm.BeginRenamePresetCommand.Execute(vm.Presets[0]);
        vm.PresetEditorText = "Kompass TV";
        vm.CommitPresetEditorCommand.Execute(null);

        Assert.True(File.Exists(file));
        Assert.True(File.Exists(Path.Combine(h.LibraryFolder!, "Presets", "Kompass TV.dcp")));
        Assert.Contains(vm.ConsoleLines, l => l.IsWarning && l.Message == Loc.Format("Status_ProgrammeFolderExists", "Kompass", "Kompass TV"));
    });

    // ---------------------------------------------------------------- 1.5

    [Fact]
    public Task RowsAreCopiedIntoAnotherDcp() => Ui.Run(async () =>
    {
        using var h = new Harness();
        var dcp = Harness.UploadableDcp(lines: 3);
        dcp.Lines[1].Origin = new LineOrigin { SourceId = "musicmedia", Timeline = "Master" };
        var vm = await h.StartWith(h.WriteDcp(dcp, "library/a.dcp"));

        await vm.CopyRowsAsync([vm.Lines[2], vm.Lines[1]]);
        Assert.True(vm.CanPasteRows);

        await vm.NewDcpCommand.ExecuteAsync(null);
        await vm.PasteRowsAtEndCommand.ExecuteAsync(null);

        Assert.Equal(["Song 2", "Song 3"], vm.Lines.Select(l => l.Titolo));
        Assert.Null(vm.Lines[0].Line.Origin); // nothing ties it to the import
        Assert.DoesNotContain(vm.Lines, l => dcp.Lines.Any(o => o.Id == l.Line.Id));
        Assert.True(vm.IsDirty);
        Assert.Equal(Loc.Format("Status_RowsPasted", 2), vm.StatusText);

        // Below the selected row
        vm.SelectedLine = vm.Lines[0];
        await vm.PasteRowsBelowCommand.ExecuteAsync(null);
        Assert.Equal(["Song 2", "Song 2", "Song 3", "Song 3"], vm.Lines.Select(l => l.Titolo));
        Assert.Equal([1, 2, 3, 4], vm.Lines.Select(l => l.Number));
    });

    [Fact]
    public Task SomethingElseOnTheClipboardStopsThePaste() => Ui.Run(async () =>
    {
        using var h = new Harness();
        h.Dialogs.ClipboardWorks = true;
        var vm = await h.StartWith(h.WriteDcp(Harness.UploadableDcp(lines: 2), "library/a.dcp"));

        await vm.CopyRowsAsync([vm.Lines[0]]);
        Assert.StartsWith("Song 1\tAnna Rossi\t\t01:01\tSonoton\t", h.Dialogs.Clipboard, StringComparison.Ordinal);

        // The clipboard as Windows gives it back: still those rows
        h.Dialogs.Clipboard = h.Dialogs.Clipboard!.Replace("\n", "\r\n", StringComparison.Ordinal);
        await vm.PasteRowsAtEndCommand.ExecuteAsync(null);
        Assert.Equal(3, vm.Lines.Count);

        h.Dialogs.Clipboard = "something else";
        await vm.PasteRowsAtEndCommand.ExecuteAsync(null);
        Assert.Equal(3, vm.Lines.Count);
        Assert.False(vm.CanPasteRows);
    });

    [Fact]
    public Task CopyAndPasteKeysInTheTable() => Ui.Run(async () =>
    {
        using var h = new Harness();
        var vm = await h.StartWith(h.WriteDcp(Harness.UploadableDcp(lines: 2), "library/a.dcp"));
        var window = new MainWindow { DataContext = vm, Width = 1280, Height = 800 };
        window.Show();
        try
        {
            Ui.Flush();
            var grid = window.GetVisualDescendants().OfType<DataGrid>().First(g => g.Name == "SongsGrid");
            Assert.Equal(DataGridSelectionMode.Extended, grid.SelectionMode);
            vm.SelectedLine = vm.Lines[1];
            Ui.Flush();
            grid.Focus();

            window.KeyPressQwerty(PhysicalKey.C, RawInputModifiers.Control);
            await Ui.Until(() => vm.CanPasteRows, "the copy");
            window.KeyPressQwerty(PhysicalKey.V, RawInputModifiers.Control);
            await Ui.Until(() => vm.Lines.Count == 3, "the paste");

            Assert.Equal(["Song 1", "Song 2", "Song 2"], vm.Lines.Select(l => l.Titolo));
        }
        finally
        {
            h.Dialogs.AnswerSave(SaveChoice.DontSave);
            window.Close();
            Ui.Flush();
        }
    });

    // ---------------------------------------------------------------- 1.4

    [Fact]
    public Task TheAddStripSitsBelowTheLastRowAndStaysInReach() => Ui.Run(async () =>
    {
        using var h = new Harness();
        var vm = await h.StartWith(h.WriteDcp(Harness.UploadableDcp(lines: 2), "library/a.dcp"));
        var window = new MainWindow { DataContext = vm, Width = 1280, Height = 800 };
        window.Show();
        try
        {
            Ui.Flush();
            window.UpdateLayout();
            var view = window.GetVisualDescendants().OfType<SongsView>().Single();
            var strip = view.GetVisualDescendants().OfType<StackPanel>().Single(p => p.Name == "AddRowStrip");
            var grid = view.GetVisualDescendants().OfType<DataGrid>().Single();
            var lastRow = grid.GetVisualDescendants().OfType<DataGridRow>().Max(r => r.TranslatePoint(new(0, r.Bounds.Height), view)!.Value.Y);
            var stripTop = strip.TranslatePoint(new(0, 0), view)!.Value.Y;
            Assert.InRange(stripTop, lastRow - 1, lastRow + 12); // directly below the last row, not at the bottom of the page

            // Many rows: the table scrolls, the strip stays inside the view
            await vm.CopyRowsAsync(vm.Lines);
            for (var i = 0; i < 20; i++)
            {
                await vm.PasteRowsAtEndCommand.ExecuteAsync(null);
            }

            Ui.Flush();
            window.UpdateLayout();
            Assert.True(strip.IsEffectivelyVisible);
            var stripBottom = strip.TranslatePoint(new(0, strip.Bounds.Height), view)!.Value.Y;
            Assert.InRange(stripBottom, 0, view.Bounds.Height);

            vm.AddLineAtEndCommand.Execute(null);
            Assert.Equal(43, vm.Lines.Count);
            Assert.Same(vm.Lines[^1], vm.SelectedLine);
        }
        finally
        {
            h.Dialogs.AnswerSave(SaveChoice.DontSave);
            window.Close();
            Ui.Flush();
        }
    });

    // ---------------------------------------------------------------- 1.6

    [Fact]
    public Task TheConsoleIsFoldedAndOpensOnAnErrorOfTheUsersAction() => Ui.Run(async () =>
    {
        using var h = new Harness();
        var dcp = Harness.UploadableDcp(lines: 2);
        dcp.Uorg = null; // a warning only
        var vm = await h.StartWith(h.WriteDcp(dcp, "library/a.dcp"));
        Assert.False(vm.IsConsoleExpanded);

        vm.Page = AppPage.Export; // checks by itself: not an action of the user
        await vm.CheckCommand.ExecuteAsync(null);
        Assert.False(vm.IsConsoleExpanded); // warnings alone don't open it

        vm.Header.DataTrasmissione = "";
        await vm.UploadCommand.ExecuteAsync(null); // refused by the check
        Assert.True(vm.IsConsoleExpanded);
        Assert.Equal(0, h.Rai.Uploads);

        // As the user leaves it, also for the next DCP
        vm.ToggleConsoleCommand.Execute(null);
        h.Dialogs.AnswerSave(SaveChoice.DontSave);
        await vm.NewDcpCommand.ExecuteAsync(null);
        Assert.False(vm.IsConsoleExpanded);
    });

    // ---------------------------------------------------------------- 1.7

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task TheExportedDocumentOpens(bool opens) => Ui.Run(async () =>
    {
        using var h = new Harness { DocumentsOpen = opens };
        h.Exporter.Allowed = true;
        h.Settings.Company = new CompanyProfile { Fornitore = "Beispiel Film GmbH", Compilatore = "Anna Muster", LegaleRappresentante = "Karl Muster" };
        var vm = await h.StartWith(h.WriteDcp(Harness.UploadableDcp(lines: 2), "library/a.dcp"));
        var target = h.Dir.File("out", "Kompass 12 Allegato B.docx");
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        h.Dialogs.AnswerPickSave(target);

        await vm.ExportDocumentCommand.ExecuteAsync(vm.DocumentExports.Single(d => d.Document == DocumentCatalog.DcpForm));

        Assert.Equal([target], h.OpenedDocuments);
        Assert.DoesNotContain(h.Dialogs.Asked, a => a.StartsWith("Message", StringComparison.Ordinal));
        Assert.Equal(opens ? Loc.Format("Status_Exported", Path.GetFileName(target)) : Loc.Format("Status_ExportedNotOpened", Path.GetFileName(target), target),
            vm.StatusText);
    });
}
