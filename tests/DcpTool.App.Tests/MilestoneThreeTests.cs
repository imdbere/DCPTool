using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using DcpTool.App.Localisation;
using DcpTool.App.ViewModels;
using DcpTool.App.Views;
using DcpTool.Core.Export;
using DcpTool.Core.Model;
using DcpTool.Core.Persistence;
using DcpTool.Core.Settings;
using Xunit;

namespace DcpTool.App.Tests;

/// <summary>
/// Milestone 3 of doc/roadmap-after-user-test.md: the Abnahmeprotokoll next to the music list, the documents' fields in the
/// fold-out of the programme strip, "Konfigurieren", a template per document, and the company profile in the programme.
/// </summary>
public sealed class MilestoneThreeTests
{
    private static readonly string[] CompanyKeys = ["dcp.fornitore", "dcp.compilatore", "dcp.legale-rappresentante"];

    private static CompanyProfile Company() => new() { Fornitore = "Beispiel Film GmbH", Compilatore = "Anna Muster", LegaleRappresentante = "Karl Muster" };

    /// <summary>An uploadable episode with everything the Abnahmeprotokoll needs except <paramref name="without"/>.</summary>
    private static Dcp Episode(params string[] without)
    {
        var dcp = Harness.UploadableDcp(lines: 2);
        dcp.Sendung = "Kompass";
        dcp.DocumentFields = new(StringComparer.Ordinal)
        {
            ["abnahme.text"] = "Anna Muster",
            ["abnahme.regie"] = "Jean de la Tour",
            ["abnahme.produktion"] = "Beispiel Film",
            ["abnahme.sprecher"] = "Karl Muster",
            ["abnahme.redaktion"] = "Maria Beispiel",
        };
        foreach (var key in without)
        {
            dcp.DocumentFields.Remove("abnahme." + key);
        }

        return dcp;
    }

    private static DocumentExport Abnahme(MainViewModel vm) => vm.DocumentExports.Single(d => d.Document == DocumentCatalog.Abnahmeprotokoll);
    private static DocumentExport DcpForm(MainViewModel vm) => vm.DocumentExports.Single(d => d.Document == DocumentCatalog.DcpForm);
    private static DocumentSection Section(MainViewModel vm, DocumentDescriptor document) => vm.DocumentSections.Single(s => s.Document == document);
    private static DocumentFieldRow Row(MainViewModel vm, string key) => vm.DocumentSections.SelectMany(s => s.Fields).Single(f => f.Field.Key == key);

    private static async Task<(Harness H, MainViewModel Vm)> Start(Dcp dcp, CompanyProfile? company = null)
    {
        var h = new Harness();
        h.Settings.Company = company ?? Company();
        var vm = await h.StartWith(h.WriteDcp(dcp, "library/Kompass/2026/Kompass 12.dcp"));
        return (h, vm);
    }

    // ---------------------------------------------------------------- the fold-out

    [Fact]
    public Task TheFoldOutHasTheGeneralFieldsThenOneSectionPerDocument() => Ui.Run(async () =>
    {
        var (h, vm) = await Start(Episode());
        using var _ = h;
        var window = new MainWindow { DataContext = vm, Width = 1280, Height = 800 };
        window.Show();
        try
        {
            vm.ToggleStripCommand.Execute(null);
            Ui.Flush();
            window.UpdateLayout();

            Assert.Equal([Loc.Get("Docs_AbnahmeFields"), Loc.Get("Docs_DcpFormFields")], vm.DocumentSections.Select(s => s.Title));
            var scroll = window.GetVisualDescendants().OfType<ScrollViewer>().Single(s => s.Name == "FieldsScroll");
            double Top(Visual v) => v.TranslatePoint(default, (Visual)scroll.Content!)!.Value.Y;
            var texts = scroll.GetVisualDescendants().OfType<TextBlock>().Where(t => t.Text is { Length: > 0 }).ToList();
            TextBlock Text(string text) => texts.First(t => t.Text == text);

            // The general fields first, then the Abnahmeprotokoll's, then the music list's (which took the paper-form-only ones)
            Assert.True(Top(Text("Matricola")) < Top(Text(Loc.Get("Docs_AbnahmeFields"))));
            Assert.True(Top(Text(Loc.Get("Docs_AbnahmeFields"))) < Top(Text("Regie")));
            Assert.True(Top(Text("Regie")) < Top(Text(Loc.Get("Docs_DcpFormFields"))));
            Assert.True(Top(Text(Loc.Get("Docs_DcpFormFields"))) < Top(Text("Numero contratto")));
            Assert.Single(texts, t => t.Text == "Numero contratto");
            Assert.Contains(texts, t => t.Text == "Fornitore del Programma");

            // What the document takes from the DCP is shown read-only: text, not an input
            var derived = scroll.GetVisualDescendants().OfType<Border>().Where(b => b.Classes.Contains("derived") && b.IsEffectivelyVisible)
                .Select(b => ((SelectableTextBlock)b.Child!).Text).ToList();
            Assert.Equal(5, derived.Count);
            Assert.Contains("pt. 12/2026", derived);
            Assert.Contains("25‘00“", derived);
            Assert.Contains("Beispiel Film   2026", derived);
            Assert.Contains("14.03.2026", derived);
            Assert.All(vm.DocumentSections.SelectMany(s => s.Fields).Where(f => f.IsDerived), f => Assert.False(f.IsInput));
        }
        finally
        {
            window.Close();
            Ui.Flush();
        }
    });

    [Fact]
    public Task EditingAFieldWritesTheDcpAndWhatIsTakenFromItFollows() => Ui.Run(async () =>
    {
        var (h, vm) = await Start(Episode("regie"));
        using var _ = h;
        var untertitel = Row(vm, "abnahme.untertitel");
        var changes = new List<string?>();
        untertitel.PropertyChanged += (_, e) => changes.Add(e.PropertyName);

        Row(vm, "abnahme.regie").Value = " Jean de la Tour ";
        Row(vm, "abnahme.untertitel-vor").Value = "Das Magazin";
        vm.Header.Puntata = "13";
        Row(vm, "abnahme.trailer").IsChecked = true;
        Row(vm, "dcp.data-contratto").Value = "3.12.25";
        Row(vm, "dcp.numero-contratto").Value = "12/00";

        Assert.True(vm.IsDirty);
        Assert.Equal("Das Magazin pt. 13/2026", untertitel.Value);
        Assert.Contains(nameof(DocumentFieldRow.Value), changes);
        Assert.Equal("03.12.2025", Row(vm, "dcp.data-contratto").Value);

        // A date that can't be read is refused, the old one stays
        Row(vm, "dcp.data-contratto").Value = "31.02.";
        Assert.Equal("03.12.2025", Row(vm, "dcp.data-contratto").Value);

        await vm.SaveCommand.ExecuteAsync(null);
        var saved = DcpFile.Load(vm.FilePath!).Dcp;
        Assert.Equal(("Jean de la Tour", "Das Magazin", DocumentField.Yes), (saved.DocumentFields["abnahme.regie"], saved.DocumentFields["abnahme.untertitel-vor"], saved.DocumentFields["abnahme.trailer"]));
        Assert.Equal((new DateOnly(2025, 12, 3), "12/00"), (saved.DataContratto, saved.NumeroContratto));
    });

    [Fact]
    public Task TypingTheSameValueAgainChangesNothing() => Ui.Run(async () =>
    {
        var (h, vm) = await Start(Episode());
        using var _ = h;
        Row(vm, "abnahme.regie").Value = "Jean de la Tour";
        Row(vm, "dcp.fornitore").Value = "Beispiel Film GmbH";
        Row(vm, "abnahme.dauer").Value = "99:99";
        Assert.False(vm.IsDirty);
    });

    // ---------------------------------------------------------------- Konfigurieren

    [Fact]
    public Task KonfigurierenLeadsToTheEmptyRequiredFields() => Ui.Run(async () =>
    {
        var (h, vm) = await Start(Episode("text", "sprecher"));
        using var _ = h;
        DocumentSection? shown = null;
        vm.ShowDocumentSection = s => shown = s;
        h.AbnahmeExporter.Allowed = true;
        vm.Page = AppPage.Export;

        var abnahme = Abnahme(vm);
        Assert.True(abnahme.NeedsConfiguration);
        Assert.Equal(Loc.Get("Docs_Configure"), abnahme.ActionText);
        Assert.Equal(Loc.Format("Docs_ConfigureTip", "Text, Sprecher"), abnahme.ActionTip);
        Assert.Equal(Loc.Get("Docs_Export"), DcpForm(vm).ActionText);

        await vm.ExportDocumentCommand.ExecuteAsync(abnahme);

        // No export, no dialog: the fold-out at the document's section, its empty required fields marked
        Assert.Empty(h.Dialogs.Asked);
        Assert.Empty(h.AbnahmeExporter.Exports);
        Assert.True(vm.IsStripExpanded);
        Assert.Same(Section(vm, DocumentCatalog.Abnahmeprotokoll), shown);
        Assert.Equal(["abnahme.text", "abnahme.sprecher"], vm.DocumentSections.SelectMany(s => s.Fields).Where(f => f.IsMarked).Select(f => f.Field.Key));
        Assert.False(Section(vm, DocumentCatalog.DcpForm).IsMarking);

        // Each mark goes when its field is filled; the button reads Exportieren once all are
        Row(vm, "abnahme.text").Value = "Anna Muster";
        Assert.Equal(["abnahme.sprecher"], vm.DocumentSections.SelectMany(s => s.Fields).Where(f => f.IsMarked).Select(f => f.Field.Key));
        Assert.Equal(Loc.Get("Docs_Configure"), abnahme.ActionText);
        Row(vm, "abnahme.sprecher").Value = "Karl Muster";
        Assert.DoesNotContain(vm.DocumentSections.SelectMany(s => s.Fields), f => f.IsMarked);
        Assert.Equal((false, Loc.Get("Docs_Export"), null), (abnahme.NeedsConfiguration, abnahme.ActionText, abnahme.ActionTip));

        var target = h.Dir.File("Kompass 12 Acceptance report.docx");
        h.Dialogs.AnswerPickSave(target);
        await vm.ExportDocumentCommand.ExecuteAsync(abnahme);
        Assert.Equal(["PickSave: Kompass 12 Acceptance report"], h.Dialogs.Asked);
        Assert.Equal("Karl Muster", Assert.Single(h.AbnahmeExporter.Exports).Dcp.DocumentFields["abnahme.sprecher"]);
        Assert.Equal([target], h.OpenedDocuments);
    });

    /// <summary>The view: the fold-out scrolls to the section, the empty required fields are framed red, the cursor is in the first.</summary>
    [Fact]
    public Task KonfigurierenScrollsToTheSectionAndFramesTheFieldsRed() => Ui.Run(async () =>
    {
        var (h, vm) = await Start(Episode("regie"), new CompanyProfile());
        using var _ = h;
        var window = new MainWindow { DataContext = vm, Width = 1280, Height = 700 };
        window.Show();
        try
        {
            vm.Page = AppPage.Export;
            Ui.Flush();
            await vm.ExportDocumentCommand.ExecuteAsync(DcpForm(vm));
            Ui.Flush();
            window.UpdateLayout();

            // The fold-out scrolled down to the music list's section (the last one, so as far as it goes): its heading and
            // its marked fields are in sight
            var scroll = window.GetVisualDescendants().OfType<ScrollViewer>().Single(s => s.Name == "FieldsScroll");
            Assert.True(scroll.Extent.Height > scroll.Viewport.Height, "the fold-out is taller than its room");
            Assert.True(scroll.Offset.Y > 0, $"offset {scroll.Offset.Y}");
            var heading = scroll.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == Loc.Get("Docs_DcpFormFields"));
            Assert.InRange(heading.TranslatePoint(default, scroll)!.Value.Y, -1, scroll.Viewport.Height);

            // The music list's three company fields, not the Abnahmeprotokoll's empty Regie: only that document was configured
            var marked = scroll.GetVisualDescendants().OfType<TextBox>().Where(t => t.Classes.Contains("missing")).ToList();
            Assert.Equal(["Fornitore del Programma", "Compilatore", "Legale rappresentante"],
                marked.Select(t => Avalonia.Automation.AutomationProperties.GetName(t)));
            Assert.All(marked, t => Assert.InRange(t.TranslatePoint(new Point(0, t.Bounds.Height), scroll)!.Value.Y, 0, scroll.Viewport.Height + 1));
            Assert.Same(marked[0], window.FocusManager?.GetFocusedElement());

            // Typing into the field and leaving it removes its frame
            marked[0].Text = "Beispiel Film GmbH";
            marked[1].Focus();
            Ui.Flush();
            Assert.DoesNotContain("missing", marked[0].Classes);
            Assert.Contains("missing", marked[1].Classes);
            Assert.Equal("Beispiel Film GmbH", Row(vm, "dcp.fornitore").Value);
        }
        finally
        {
            h.Dialogs.AnswerSave(SaveChoice.DontSave);
            window.Close();
            Ui.Flush();
        }
    });

    // ---------------------------------------------------------------- export of each document

    [Fact]
    public Task EachDocumentIsExportedByItsOwnExporterAndOpens() => Ui.Run(async () =>
    {
        var (h, vm) = await Start(Episode());
        using var _ = h;
        h.Exporter.Allowed = true;
        h.AbnahmeExporter.Allowed = true;
        h.AbnahmeExporter.MissingLabels.Add("SPRECHER");
        var abnahme = h.Dir.File("out", "a.docx");
        var form = h.Dir.File("out", "b.docx");
        Directory.CreateDirectory(Path.GetDirectoryName(abnahme)!);

        h.Dialogs.AnswerPickSave(abnahme).AnswerPickSave(form);
        await vm.ExportDocumentCommand.ExecuteAsync(Abnahme(vm));
        await vm.ExportDocumentCommand.ExecuteAsync(DcpForm(vm));

        // The suggested file names carry the documents' names, in the UI language
        Assert.Equal(["PickSave: Kompass 12 Abnahmeprotokoll", "PickSave: Kompass 12 Musikliste"], h.Dialogs.Asked);
        Assert.Equal([abnahme, form], h.OpenedDocuments);
        Assert.Single(h.AbnahmeExporter.Exports);
        Assert.Single(h.Exporter.Exports);
        Assert.Equal("Beispiel Film GmbH", h.Exporter.Exports[0].Dcp.Fornitore);
        Assert.All(vm.DocumentExports, d => Assert.True(d.IsExported));

        // The template lacked a label: the console says which, and that it is not in the document
        Assert.Contains($"Warning: {Loc.Format("Docs_LabelsMissing", Abnahme(vm).Name, "„SPRECHER“")}", h.Console, StringComparison.Ordinal);
    }, "de");

    [Fact]
    public Task MissingDcpDataStaysTheChecksToReport() => Ui.Run(async () =>
    {
        var dcp = Episode();
        dcp.Durata = TimeSpan.Zero;
        var (h, vm) = await Start(dcp);
        using var _ = h;

        Assert.False(Abnahme(vm).NeedsConfiguration);
        await vm.ExportDocumentCommand.ExecuteAsync(Abnahme(vm));

        Assert.Empty(h.Dialogs.Asked);
        Assert.True(vm.IsConsoleExpanded);
        Assert.Contains("Error: " + Loc.Get("Issue_DurataMissing"), h.Console, StringComparison.Ordinal);
    });

    [Fact]
    public Task EachDocumentHasItsOwnTemplate() => Ui.Run(async () =>
    {
        var (h, vm) = await Start(Episode());
        using var _ = h;
        vm.TemplateFolder = h.Dir.File("appdata", "templates");
        h.Exporter.Allowed = true;
        h.AbnahmeExporter.Allowed = true;
        var mine = h.Dir.File("Mein Abnahmeprotokoll.docx");
        File.WriteAllText(mine, "my Abnahmeprotokoll");

        h.Dialogs.AnswerPickFile(mine);
        await vm.ReplaceTemplateCommand.ExecuteAsync(Abnahme(vm));

        Assert.Equal("my Abnahmeprotokoll", File.ReadAllText(Path.Combine(vm.TemplateFolder, "abnahmeprotokoll.docx")));
        Assert.Equal((true, false), (Abnahme(vm).HasCustomTemplate, DcpForm(vm).HasCustomTemplate));
        Assert.Equal(Loc.Format("Status_TemplateReplaced", Abnahme(vm).Name, "Mein Abnahmeprotokoll.docx"), vm.StatusText);
        Assert.EndsWith(Loc.Get("Docs_OwnTemplate"), Abnahme(vm).Meta, StringComparison.Ordinal);

        // Each export gets its own: the user's for the Abnahmeprotokoll, the built-in one for the music list
        h.Dialogs.AnswerPickSave(h.Dir.File("a.docx")).AnswerPickSave(h.Dir.File("b.docx"));
        await vm.ExportDocumentCommand.ExecuteAsync(Abnahme(vm));
        await vm.ExportDocumentCommand.ExecuteAsync(DcpForm(vm));
        Assert.Equal(["my Abnahmeprotokoll", "my Abnahmeprotokoll"], h.AbnahmeExporter.Exports.Select(e => e.Template)); // the trial, then the export
        Assert.Null(Assert.Single(h.Exporter.Exports).Template);

        // Back to the original
        vm.UseOriginalTemplateCommand.Execute(Abnahme(vm));
        Assert.False(File.Exists(Path.Combine(vm.TemplateFolder, "abnahmeprotokoll.docx")));
        Assert.False(Abnahme(vm).HasCustomTemplate);
    });

    [Fact]
    public Task ATemplateTheExportCannotFillIsRefused() => Ui.Run(async () =>
    {
        var (h, vm) = await Start(Episode());
        using var _ = h;
        vm.TemplateFolder = h.Dir.File("appdata", "templates");
        h.Exporter.Allowed = true;
        h.Exporter.Refuse = "The template is not a Word document (.docx).";
        var mine = h.Dir.File("notes.docx");
        File.WriteAllText(mine, "notes");

        h.Dialogs.AnswerPickFile(mine);
        await vm.ReplaceTemplateCommand.ExecuteAsync(DcpForm(vm));

        Assert.False(DcpForm(vm).HasCustomTemplate);
        Assert.False(Directory.Exists(vm.TemplateFolder));
        Assert.Contains("Error: " + Loc.Format("Status_TemplateRefused", "notes.docx", h.Exporter.Refuse), h.Console, StringComparison.Ordinal);
    });

    // ---------------------------------------------------------------- the company profile

    [Fact]
    public Task TheCompanyProfileMovesFromTheSettingsToTheProgramme() => Ui.Run(async () =>
    {
        // A DCP written before: it takes the settings' values, without becoming unsaved
        var (h, vm) = await Start(Episode());
        using var _ = h;
        Assert.Equal(["Beispiel Film GmbH", "Anna Muster", "Karl Muster"],
            CompanyKeys.Select(k => Row(vm, k).Value));
        Assert.False(vm.IsDirty);
        Assert.False(DcpForm(vm).NeedsConfiguration);

        // Saved with the DCP at the next Speichern
        Row(vm, "dcp.compilatore").Value = "Maria Beispiel";
        await vm.SaveCommand.ExecuteAsync(null);
        var file = DcpFile.Load(vm.FilePath!).Dcp;
        Assert.Equal(("Beispiel Film GmbH", "Maria Beispiel", "Karl Muster"), (file.Fornitore, file.Compilatore, file.LegaleRappresentante));

        // A DCP with values of its own keeps them, whatever the settings say
        var own = Episode();
        own.Fornitore = "Own GmbH";
        await vm.OpenFileAsync(h.WriteDcp(own, "library/Kompass/2026/Kompass 13.dcp"));
        Assert.Equal(["Own GmbH", "", ""], CompanyKeys.Select(k => Row(vm, k).Value));
        Assert.True(DcpForm(vm).NeedsConfiguration);

        // A new DCP starts with the settings' values
        h.Settings.Company.Fornitore = "Other GmbH";
        await vm.NewDcpCommand.ExecuteAsync(null);
        Assert.Equal(("Other GmbH", "Anna Muster"), (Row(vm, "dcp.fornitore").Value, Row(vm, "dcp.compilatore").Value));
    });

    [Fact]
    public Task TheSettingsPageNoLongerShowsTheCompanyProfile() => Ui.Run(async () =>
    {
        using var h = new Harness();
        h.Settings.Company = Company();
        var vm = await h.StartWith(h.WriteDcp(Episode(), "library/a.dcp"));
        var window = new MainWindow { DataContext = vm, Width = 1280, Height = 800 };
        window.Show();
        try
        {
            vm.OpenSettingsCommand.Execute(null);
            Ui.Flush();
            window.UpdateLayout();
            var settings = window.GetVisualDescendants().OfType<SettingsView>().Single();
            var texts = settings.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
            Assert.Contains(Loc.Get("Settings_DefaultSede"), texts);
            Assert.DoesNotContain("Fornitore del Programma", texts);
            Assert.DoesNotContain("Compilatore", texts);
            Assert.DoesNotContain(settings.GetVisualDescendants().OfType<TextBox>(), t => t.Text == "Beispiel Film GmbH");
        }
        finally
        {
            window.Close();
            Ui.Flush();
        }
    });

    // ---------------------------------------------------------------- new episodes

    /// <summary>"The second episode of a programme needs only the episode fields to be typed."</summary>
    [Fact]
    public Task TheNextEpisodeNeedsOnlyTheEpisodeFields() => Ui.Run(async () =>
    {
        var (h, vm) = await Start(Episode());
        using var _ = h;
        await Ui.Until(() => vm.Recent.Any(r => r.IsCurrent), "the recent list");

        await vm.StartNextEpisodeCommand.ExecuteAsync(vm.Recent.First(r => r.IsCurrent));

        Assert.Equal("13", vm.Header.Puntata);
        Assert.Equal(Loc.Format("Docs_ConfigureTip", "Text, Sprecher"), Abnahme(vm).ActionTip);
        Assert.Equal(("Jean de la Tour", "Beispiel Film GmbH"), (Row(vm, "abnahme.regie").Value, Row(vm, "dcp.fornitore").Value));
        Assert.False(DcpForm(vm).NeedsConfiguration);
    });
}
