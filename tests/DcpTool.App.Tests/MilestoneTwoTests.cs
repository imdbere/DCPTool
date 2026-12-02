using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.VisualTree;
using DcpTool.App.Localisation;
using DcpTool.App.ViewModels;
using DcpTool.App.Views;
using DcpTool.Core.Import;
using DcpTool.Core.Model;
using DcpTool.Core.Persistence;
using Xunit;

namespace DcpTool.App.Tests;

/// <summary>
/// Milestone 2 of doc/roadmap-after-user-test.md, the preset system: a click on a preset opens the preset itself in view
/// mode, it is edited like a DCP (without the episode's fields), its songs are signature tunes that every new episode
/// starts with, and it is always clear which file is open.
/// </summary>
public sealed class MilestoneTwoTests
{
    private static Dcp PresetWithSiglas() => new()
    {
        TitoloItaliano = "Kompass",
        Uorg = 9016,
        Matricola = 1,
        Sede = "BZ/16",
        Rete = "TV1",
        Lines =
        [
            new DcpLine
            {
                Titolo = "Sigla Anfang", Autori = [new Autore("Anna", "Rossi")], Durata = TimeSpan.FromSeconds(15), Marca = "Sonoton",
                Origin = new LineOrigin { SourceId = "musicmedia", FilePath = @"C:\music\anfang.wav" },
            },
            new DcpLine { Titolo = "Sigla Ende", Autori = [new Autore("Anna", "Rossi")], Durata = TimeSpan.FromSeconds(12), Marca = "Sonoton" },
        ],
    };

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

    private static string PresetPath(Harness h) => Path.Combine(h.LibraryFolder!, "Presets", "Kompass.dcp");

    /// <summary>A library with the preset "Kompass" (two signature tunes) and episode 18; the app started with nothing open.</summary>
    private static async Task<MainViewModel> Start(Harness h, Dcp? preset = null)
    {
        h.WriteDcp(preset ?? PresetWithSiglas(), "library/Presets/Kompass.dcp");
        h.WriteDcp(Episode(18), "library/Kompass/2026/Kompass 18.dcp");
        var vm = h.Vm;
        await vm.InitializeAsync([]);
        await Ui.Until(() => vm.Presets.Count == 1 && vm.Recent.Count >= 2, "the library scan");
        return vm;
    }

    private static string[] LibraryFiles(Harness h) =>
        [.. Directory.GetFiles(h.LibraryFolder!, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal)];

    private static async Task Edit(MainViewModel vm)
    {
        await vm.OpenPresetCommand.ExecuteAsync(vm.Presets[0]);
        vm.EditPresetCommand.Execute(null);
        Assert.True(vm.IsPresetEdit);
    }

    [Fact]
    public Task AClickOnAPresetOpensItInViewModeAndCreatesNothing() => Ui.Run(async () =>
    {
        using var h = new Harness();
        var vm = await Start(h);
        var before = LibraryFiles(h);
        vm.Header.TitoloItaliano = "Unsaved new DCP";
        h.Dialogs.AnswerSave(SaveChoice.DontSave); // the open DCP is left as usual

        await vm.OpenPresetCommand.ExecuteAsync(vm.Presets[0]);

        Assert.Single(h.Dialogs.Asked, a => a.StartsWith("AskToSave", StringComparison.Ordinal));
        Assert.Equal(PresetPath(h), vm.FilePath);
        Assert.True(vm.IsPresetView);
        Assert.False(vm.IsDirty);
        Assert.Equal(["Sigla Anfang", "Sigla Ende"], vm.Lines.Select(l => l.Titolo));
        Assert.Equal(before, LibraryFiles(h));
        Assert.Equal(Loc.Format("Preset_Banner", "Kompass"), vm.PresetBannerText);
        Assert.True(vm.ShowPresetOverlay);

        // Highlighted among the presets, not added to the recent DCPs
        Assert.True(vm.Presets[0].IsCurrent);
        await vm.RefreshLibraryAsync();
        Assert.DoesNotContain(vm.Recent, r => r.IsCurrent);
        Assert.DoesNotContain(PresetPath(h), h.Settings.RecentFiles);

        // Nothing can be changed in view mode
        vm.AddLineAtEndCommand.Execute(null);
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.Equal(2, vm.Lines.Count);
        Assert.False(vm.IsDirty);
        Assert.Equal(before, LibraryFiles(h));
    });

    [Fact]
    public Task EditingAndSavingWritesTheSiglasWithoutTheEpisodeFields() => Ui.Run(async () =>
    {
        using var h = new Harness();
        var old = PresetWithSiglas();
        (old.Puntata, old.DataTrasmissione, old.Durata) = (7, new DateOnly(2026, 5, 5), TimeSpan.FromMinutes(25)); // an older preset
        var vm = await Start(h, old);
        await Edit(vm);
        Assert.False(vm.CanEditEpisodeFields);

        vm.AddLineAtEndCommand.Execute(null);
        vm.Lines[^1].Titolo = "Trenner";
        vm.Header.TitoloOriginale = "Kompass – Das Magazin";
        Assert.True(vm.IsDirty);
        Assert.Equal("Kompass.dcp *", vm.DocumentLabel);

        await vm.SaveAsCommand.ExecuteAsync(null); // not offered for a preset: asks nothing
        await vm.SaveCommand.ExecuteAsync(null);

        var saved = DcpFile.Load(PresetPath(h)).Dcp;
        Assert.Equal(["Sigla Anfang", "Sigla Ende", "Trenner"], saved.Lines.Select(l => l.Titolo));
        Assert.Equal("Kompass – Das Magazin", saved.TitoloOriginale);
        Assert.Equal((null, null, TimeSpan.Zero), (saved.Puntata, saved.DataTrasmissione, saved.Durata));
        Assert.Equal(("", "", ""), (vm.Header.Puntata, vm.Header.DataTrasmissione, vm.Header.Durata));
        Assert.False(vm.IsDirty);
        Assert.True(vm.IsPresetEdit);
        Assert.Equal(PresetPath(h), vm.FilePath);
        Assert.Empty(h.Dialogs.Asked);
        Assert.DoesNotContain(PresetPath(h), h.Settings.RecentFiles);
    });

    [Fact]
    public Task ANewEpisodeCopiesTheSiglasAndIsNumbered() => Ui.Run(async () =>
    {
        using var h = new Harness();
        var vm = await Start(h);
        var presetIds = DcpFile.Load(PresetPath(h)).Dcp.Lines.Select(l => l.Id).ToList();
        await vm.OpenPresetCommand.ExecuteAsync(vm.Presets[0]);

        await vm.NewEpisodeFromPresetCommand.ExecuteAsync(null);

        Assert.Null(vm.FilePath);
        Assert.False(vm.IsPreset);
        Assert.False(vm.IsDirty);
        Assert.Equal("19", vm.Header.Puntata);
        Assert.Equal(("", ""), (vm.Header.DataTrasmissione, vm.Header.Durata));
        Assert.Equal(["Sigla Anfang", "Sigla Ende"], vm.Lines.Select(l => l.Titolo));
        Assert.Empty(vm.Lines.Select(l => l.Line.Id).Intersect(presetIds));
        Assert.All(vm.Lines, l => Assert.Null(l.Line.Origin));
        Assert.Equal(Loc.Get("Doc_NewUnsaved"), vm.DocumentLabel);
        Assert.False(vm.Presets[0].IsCurrent);

        // The second episode follows the first one once that is saved
        vm.Header.DataTrasmissione = "20.01.2026";
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.Equal("Kompass 19 2026-01-20.dcp", vm.DocumentLabel);
        await Harness.StartFromPreset(vm);
        Assert.Equal("20", vm.Header.Puntata);
        Assert.Equal(2, vm.Lines.Count);
    });

    [Fact]
    public Task ExportIsBlockedForAPreset() => Ui.Run(async () =>
    {
        using var h = new Harness();
        var vm = await Start(h);
        await Edit(vm);

        Assert.Equal(Loc.Get("Area_ExportPreset"), vm.ExportAreaSubtitle);
        vm.GoExportCommand.Execute(null);
        Assert.Equal(AppPage.Songs, vm.Page);
        vm.Page = AppPage.Export;
        Assert.Equal(AppPage.Songs, vm.Page);

        await vm.UploadCommand.ExecuteAsync(null);
        await vm.CheckCommand.ExecuteAsync(null);
        await vm.ExportDocumentCommand.ExecuteAsync(null); // the fake exporter and picker would fail the test

        Assert.Equal(0, h.Rai.Uploads);
        Assert.Empty(h.Dialogs.Asked);
        Assert.Empty(vm.ConsoleLines);
    });

    [Fact]
    public Task ATimelineIsRefusedInAPreset() => Ui.Run(async () =>
    {
        var timeline = new ImportResult { Timeline = new ImportedTimeline("Master KK 11_26 v1", TimeSpan.FromSeconds(3561)) };
        timeline.NewLines.Add(new DcpLine { Titolo = "CONSISTENCY AND COHERENCE", Durata = TimeSpan.FromSeconds(43) });
        using var h = new Harness { Import = new ScriptedImport(timeline) };
        var vm = await Start(h);
        await Edit(vm);

        await vm.ImportAsync([Path.Combine(h.Dir.Path, "Master.drt")]);

        Assert.Equal(["Sigla Anfang", "Sigla Ende"], vm.Lines.Select(l => l.Titolo));
        Assert.Equal("", vm.Header.Durata);
        Assert.False(vm.IsDirty);
        Assert.False(vm.IsBusy);
        Assert.Equal([$"Message: {Loc.Get("Dlg_Import")}: {Loc.Get("Msg_PresetNoTimeline")}"], h.Dialogs.Asked);
    });

    [Fact]
    public Task LeavingEditModeWithUnsavedChangesAsksAsUsual() => Ui.Run(async () =>
    {
        using var h = new Harness();
        var vm = await Start(h);
        await Edit(vm);
        vm.Header.TitoloOriginale = "Changed";
        h.Dialogs.AnswerSave(SaveChoice.Save);

        await vm.NewDcpCommand.ExecuteAsync(null);

        Assert.Equal([$"AskToSave: {Loc.Format("Msg_SaveChanges", "Kompass.dcp")}"], h.Dialogs.Asked);
        Assert.Equal("Changed", DcpFile.Load(PresetPath(h)).Dcp.TitoloOriginale);
        Assert.Null(vm.FilePath);
        Assert.False(vm.IsPreset);
    });

    [Fact]
    public Task DoneWithUnsavedChangesAsksFirst() => Ui.Run(async () =>
    {
        using var h = new Harness();
        var vm = await Start(h);
        await Edit(vm);
        vm.Header.TitoloOriginale = "Changed";

        // Abbrechen: still editing
        h.Dialogs.AnswerSave(SaveChoice.Cancel);
        await vm.FinishPresetEditCommand.ExecuteAsync(null);
        Assert.True(vm.IsPresetEdit);
        Assert.True(vm.IsDirty);

        // Nicht speichern: view mode shows the file again
        h.Dialogs.AnswerSave(SaveChoice.DontSave);
        await vm.FinishPresetEditCommand.ExecuteAsync(null);
        Assert.True(vm.IsPresetView);
        Assert.False(vm.IsDirty);
        Assert.Equal("", vm.Header.TitoloOriginale);
        Assert.Equal("", DcpFile.Load(PresetPath(h)).Dcp.TitoloOriginale);

        // Speichern
        vm.EditPresetCommand.Execute(null);
        vm.Header.TitoloOriginale = "Changed";
        h.Dialogs.AnswerSave(SaveChoice.Save);
        await vm.FinishPresetEditCommand.ExecuteAsync(null);
        Assert.True(vm.IsPresetView);
        Assert.Equal("Changed", DcpFile.Load(PresetPath(h)).Dcp.TitoloOriginale);

        // Without changes: no question
        vm.EditPresetCommand.Execute(null);
        await vm.FinishPresetEditCommand.ExecuteAsync(null);
        Assert.True(vm.IsPresetView);
        Assert.Equal(3, h.Dialogs.Asked.Count);
    });

    [Fact]
    public Task ANewEpisodeFromUnsavedEditsAsksToSaveFirst() => Ui.Run(async () =>
    {
        using var h = new Harness();
        var vm = await Start(h);
        await Edit(vm);
        vm.Header.TitoloOriginale = "Changed";
        h.Dialogs.AnswerSave(SaveChoice.Save);

        await vm.NewEpisodeFromPresetCommand.ExecuteAsync(null);

        Assert.Single(h.Dialogs.Asked);
        Assert.Equal("Changed", vm.Header.TitoloOriginale);
        Assert.Equal("19", vm.Header.Puntata);
        Assert.False(vm.IsPreset);
    });

    [Fact]
    public Task UnsavedPresetEditsAreRecoveredInEditMode() => Ui.Run(async () =>
    {
        using var h = new Harness();
        var path = h.WriteDcp(PresetWithSiglas(), "library/Presets/Kompass.dcp");
        var edited = PresetWithSiglas();
        edited.Lines.Add(new DcpLine { Titolo = "Trenner" });
        h.Recovery.Write(edited, path, hasUnsavedChanges: true);

        await h.Vm.InitializeAsync([]);

        Assert.Equal(path, h.Vm.FilePath);
        Assert.True(h.Vm.IsPresetEdit);
        Assert.True(h.Vm.IsDirty);
        Assert.Equal(3, h.Vm.Lines.Count);
    });

    [Fact]
    public Task APresetWithoutUnsavedEditsIsRecoveredInViewMode() => Ui.Run(async () =>
    {
        using var h = new Harness();
        var path = h.WriteDcp(PresetWithSiglas(), "library/Presets/Kompass.dcp");
        h.Recovery.Write(PresetWithSiglas(), path, hasUnsavedChanges: false);

        await h.Vm.InitializeAsync([]);

        Assert.Equal(path, h.Vm.FilePath);
        Assert.True(h.Vm.IsPresetView);
    });

    [Fact]
    public Task DeletingTheOpenPresetClosesIt() => Ui.Run(async () =>
    {
        using var h = new Harness();
        var vm = await Start(h);
        var deleted = new List<string>();
        vm.DeleteFile = path =>
        {
            deleted.Add(path);
            File.Delete(path);
        };
        await Edit(vm);
        vm.Header.TitoloOriginale = "Unsaved"; // closed without asking to save, like a deleted DCP
        h.Dialogs.AnswerConfirm(true);

        await vm.DeletePresetCommand.ExecuteAsync(vm.Presets[0]);

        Assert.Equal([PresetPath(h)], deleted);
        Assert.Equal(["Confirm: " + Loc.Get("Dlg_DeletePreset")], h.Dialogs.Asked);
        Assert.Null(vm.FilePath);
        Assert.False(vm.IsPreset);
        Assert.False(vm.IsDirty);
        Assert.Empty(vm.Lines);
        await Ui.Until(() => vm.Presets.Count == 0, "the list without the preset");
    });

    [Fact]
    public Task RenamingTheOpenPresetKeepsItOpen() => Ui.Run(async () =>
    {
        using var h = new Harness();
        var vm = await Start(h);
        await vm.OpenPresetCommand.ExecuteAsync(vm.Presets[0]);

        vm.BeginRenamePresetCommand.Execute(vm.Presets[0]);
        vm.PresetEditorText = "Kompass TV";
        vm.CommitPresetEditorCommand.Execute(null);

        Assert.Equal(Path.Combine(h.LibraryFolder!, "Presets", "Kompass TV.dcp"), vm.FilePath);
        Assert.True(vm.IsPresetView);
        Assert.Equal(Loc.Format("Preset_Banner", "Kompass TV"), vm.PresetBannerText);
    });

    [Fact]
    public Task APresetDroppedOrOnTheCommandLineOpensAsAPreset() => Ui.Run(async () =>
    {
        using var h = new Harness();
        var preset = h.WriteDcp(PresetWithSiglas(), "library/Presets/Kompass.dcp");
        var episode = h.WriteDcp(Episode(18), "library/Kompass/2026/Kompass 18.dcp");
        var lookalike = h.WriteDcp(PresetWithSiglas(), "elsewhere/Presets/Kompass.dcp"); // not the library's presets folder

        // The command line (a double-click in Explorer)
        var vm = await h.StartWith(preset);
        Assert.True(vm.IsPresetView);
        Assert.DoesNotContain(preset, h.Settings.RecentFiles);

        // Dropped onto the window
        await vm.OpenFileAsync(episode);
        Assert.False(vm.IsPreset);
        await vm.OpenFileAsync(preset);
        Assert.True(vm.IsPresetView);
        await vm.OpenFileAsync(lookalike);
        Assert.False(vm.IsPreset);
        Assert.True(vm.CanEditDocument);
        Assert.Contains(lookalike, h.Settings.RecentFiles);
    });

    [Fact]
    public Task TheWindowShowsWhatIsOpen() => Ui.Run(async () =>
    {
        using var h = new Harness();
        var vm = await Start(h);
        var window = new MainWindow { DataContext = vm, Width = 1280, Height = 800 };
        window.Show();
        try
        {
            T Named<T>(string name) where T : Control => window.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);
            TextBox Field(string name) => window.GetVisualDescendants().OfType<TextBox>().Single(t => AutomationProperties.GetName(t) == name);
            void Refresh()
            {
                Ui.Flush();
                window.UpdateLayout();
            }

            // A new DCP: no banner, the file is "new, not saved"
            vm.IsStripExpanded = true;
            Refresh();
            Assert.False(Named<TextBlock>("PresetBanner").IsEffectivelyVisible);
            Assert.Equal(Loc.Get("Doc_NewUnsaved"), Named<TextBlock>("DocumentLabel").Text);
            Assert.StartsWith(Loc.Get("Doc_NewUnsaved"), window.Title, StringComparison.Ordinal);
            Assert.True(Field("Puntata").IsEffectivelyEnabled);

            // View mode: the banner, the dimmed songs, read-only fields, no export, highlighted in the drawer
            await vm.OpenPresetCommand.ExecuteAsync(vm.Presets[0]);
            Refresh();
            Assert.True(Named<TextBlock>("PresetBanner").IsEffectivelyVisible);
            Assert.Equal(Loc.Format("Preset_Banner", "Kompass"), Named<TextBlock>("PresetBanner").Text);
            Assert.Equal("Kompass.dcp", Named<TextBlock>("DocumentLabel").Text);
            Assert.True(Named<Border>("PresetOverlay").IsEffectivelyVisible);
            Assert.False(Field("Titolo italiano").IsEffectivelyEnabled);
            Assert.False(Field("Puntata").IsEffectivelyEnabled);
            Assert.False(Named<Button>("ExportCard").IsEffectivelyEnabled);
            Assert.False(Named<Button>("SaveMoreButton").IsVisible);
            var presetButton = window.GetVisualDescendants().OfType<Button>().Single(b => b.Classes.Contains("preset"));
            Assert.Contains("current", presetButton.Classes);

            // Edit mode: everything editable except the episode's fields
            vm.EditPresetCommand.Execute(null);
            Refresh();
            Assert.False(Named<Border>("PresetOverlay").IsEffectivelyVisible);
            Assert.True(Field("Titolo italiano").IsEffectivelyEnabled);
            Assert.False(Field("Puntata").IsEffectivelyEnabled);
            Assert.False(Field("Data trasmissione").IsEffectivelyEnabled);
            Assert.False(Field("Durata").IsEffectivelyEnabled);
            Assert.False(Named<Button>("ExportCard").IsEffectivelyEnabled);
            Assert.Equal(Loc.Get("Area_ExportPreset"), vm.ExportAreaSubtitle);

            vm.Header.TitoloOriginale = "Changed";
            Refresh();
            Assert.Equal("Kompass.dcp *", Named<TextBlock>("DocumentLabel").Text);
            Assert.Equal("Kompass.dcp * – DCP Tool", window.Title);
        }
        finally
        {
            h.Dialogs.AnswerSave(SaveChoice.DontSave);
            window.Close();
            Ui.Flush();
        }
    });
}
