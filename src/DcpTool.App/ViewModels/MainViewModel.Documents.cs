using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DcpTool.App.Localisation;
using DcpTool.App.Services;
using DcpTool.Core.Export;
using DcpTool.Core.Model;
using DcpTool.Core.Validation;

namespace DcpTool.App.ViewModels;

/// <summary>
/// The documents (<see cref="DocumentCatalog"/>): their fields in the fold-out of the programme strip, one section each,
/// and on the export page one row each with its export button and its template ("Vorlage ersetzen…"). A document with
/// an empty required field can't be exported: its button reads "Konfigurieren" and leads to that field.
/// </summary>
public sealed partial class MainViewModel
{
    /// <summary>The documents on the export page, in the order of <see cref="DocumentCatalog.All"/>.</summary>
    public IReadOnlyList<DocumentExport> DocumentExports { get; }

    /// <summary>The fields of each document for the open DCP, in the fold-out below the general fields.</summary>
    [ObservableProperty] private IReadOnlyList<DocumentSection> _documentSections;

    /// <summary>The folder of the user's own templates, one file per document. Set once at start; null: built-in templates only.</summary>
    public string? TemplateFolder { get; set; }

    /// <summary>Set by the view: scrolls the fold-out to a document's section and puts the cursor into its first marked field.</summary>
    public Action<DocumentSection>? ShowDocumentSection { get; set; }

    private List<DocumentSection> CreateSections(Dcp dcp) =>
        [.. DocumentCatalog.All.Select(d => new DocumentSection(d, dcp, OnChanged, _time))];

    private string? TemplatePath(DocumentExport doc) =>
        TemplateFolder is { } folder ? Path.Combine(folder, doc.Document.TemplateFileName) : null;

    private bool HasCustomTemplate(DocumentExport doc) => TemplatePath(doc) is { } path && File.Exists(path);

    /// <summary>The DCP or a template changed: the values taken from the DCP, the marks and the export page follow.</summary>
    private void OnDocumentsChanged()
    {
        foreach (var section in DocumentSections)
        {
            section.Refresh();
        }

        foreach (var doc in DocumentExports)
        {
            var missing = doc.Document.MissingFields(_dcp);
            var custom = HasCustomTemplate(doc);
            doc.NeedsConfiguration = missing.Count > 0;
            doc.ActionText = Loc.Get(missing.Count > 0 ? "Docs_Configure" : "Docs_Export");
            doc.ActionTip = missing.Count > 0 ? Loc.Format("Docs_ConfigureTip", string.Join(", ", missing.Select(f => Loc.Get(f.LabelKey)))) : null;
            doc.HasCustomTemplate = custom;
            doc.IsExported = doc.LastExport is not null;
            doc.Meta = doc.LastExport is { } done
                ? Loc.Format("Docs_ExportedAt", WhenText(done.At), done.At.ToString("HH:mm", CultureInfo.InvariantCulture))
                : Loc.Get(doc.Document.DescriptionKey) + (custom ? " · " + Loc.Get("Docs_OwnTemplate") : "");
        }
    }

    /// <summary>
    /// The button of a document: exports it, or, while a required field of it is empty, opens the fold-out at its
    /// section with the empty fields marked ("Konfigurieren"). Missing DCP data that blocks every document (Durata, the
    /// broadcast date) is the check's to report, in the console.
    /// </summary>
    [RelayCommand]
    private Task ExportDocument(DocumentExport? doc) => doc is null ? Task.CompletedTask : RunUserActionAsync(() => ExportDocumentAsync(doc));

    private async Task ExportDocumentAsync(DocumentExport doc)
    {
        // A preset is never exported: its episodes are
        if (IsPreset)
        {
            return;
        }

        CommitPendingEdits?.Invoke();
        SyncLines();
        if (doc.Document.MissingFields(_dcp).Count > 0)
        {
            ConfigureDocument(doc);
            return;
        }

        var issues = DcpValidator.Validate(_dcp, ValidationPurpose.Document);
        var errors = issues.Where(i => i.IsError).ToList();
        if (errors.Count > 0)
        {
            RunCheck(manual: false);
            Report(ConsoleLevel.Error, "Status_NotExportedProblems", errors.Count);
            return;
        }

        var name = string.IsNullOrWhiteSpace(_dcp.TitoloItaliano) ? "DCP" : _dcp.TitoloItaliano.Trim();
        if (_dcp.Puntata is { } p)
        {
            name += $" {p:00}";
        }

        var exporter = doc.Exporter;
        var folder = FilePath is { } current ? Path.GetDirectoryName(current) : _settings.LastDocumentFolder;
        var path = await _dialogs.PickSave(Loc.Get("Docs_Export"), Sanitize(name + " " + doc.Document.FileNameSuffix), exporter.FileExtension,
            Loc.Get("Picker_WordDocument"), folder);
        if (path is null)
        {
            return;
        }

        try
        {
            // Into memory first: a failing export must not leave a broken (or truncated older) document behind
            DocumentExportResult result;
            using (var buffer = new MemoryStream())
            {
                using var template = HasCustomTemplate(doc) ? File.OpenRead(TemplatePath(doc)!) : null;
                result = exporter.Export(_dcp, buffer, template);
                await File.WriteAllBytesAsync(path, buffer.ToArray());
            }

            doc.LastExport = (path, Now);
            OnDocumentsChanged();

            // The document opens at once in Word (or whatever opens .docx files); if it can't, the status says where it is
            SetStatus(OpenDocument(path) ? "Status_Exported" : "Status_ExportedNotOpened", Path.GetFileName(path), path);
            ReportMissingLabels(doc, result);

            // The check's warnings are about the music list, so they go with the DCP form; those the console lists
            // already (from the check) are not repeated
            if (doc.Document.Id == DocumentCatalog.DcpFormId)
            {
                foreach (var text in issues.Where(i => !i.IsError).Select(IssueText).Where(t => ConsoleLines.All(l => l.Message != t)))
                {
                    ReportText(ConsoleLevel.Warning, text, quiet: true);
                }
            }
        }
        catch (Exception ex) when (ex is ExportException or IOException or UnauthorizedAccessException)
        {
            Report(ConsoleLevel.Error, "Msg_ExportFailed", ex.Message);
        }
    }

    /// <summary>The user's template lacks some labels: their values are not in the document.</summary>
    private void ReportMissingLabels(DocumentExport doc, DocumentExportResult result)
    {
        if (result.MissingLabels.Count > 0)
        {
            var labels = string.Join(", ", result.MissingLabels.Select(l => $"„{l}“"));
            Report(ConsoleLevel.Warning, "Docs_LabelsMissing", doc.Name, labels);
        }
    }

    /// <summary>"Konfigurieren": the fold-out opens at the document's section, its empty required fields marked red.</summary>
    private void ConfigureDocument(DocumentExport doc)
    {
        var section = DocumentSections.First(s => s.Document == doc.Document);
        section.IsMarking = true;
        IsStripExpanded = true;
        ShowDocumentSection?.Invoke(section);
    }

    [RelayCommand]
    private void OpenExportedDocument(DocumentExport? doc)
    {
        if (doc?.LastExport is { } done && File.Exists(done.Path) && !OpenDocument(done.Path))
        {
            Report(ConsoleLevel.Warning, "Status_ExportedNotOpened", Path.GetFileName(done.Path), done.Path);
        }
    }

    [RelayCommand]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1822", Justification = "A command: [RelayCommand] needs an instance method")]
    private void ShowExportedDocument(DocumentExport? doc)
    {
        if (doc?.LastExport is { } done)
        {
            FileManager.Reveal(done.Path);
        }
    }

    /// <summary>
    /// "Vorlage ersetzen…": another Word file is used for this document from now on. It is tried with this DCP first, so a
    /// file the export cannot fill is refused right away; labels it lacks are named, and their values left out.
    /// </summary>
    [RelayCommand]
    private async Task ReplaceTemplate(DocumentExport? doc)
    {
        if (doc is null || TemplatePath(doc) is not { } target)
        {
            return;
        }

        var file = await _dialogs.PickFile(Loc.Format("Picker_Template", doc.Name), Loc.Get("Picker_WordDocument"), "*" + doc.Exporter.FileExtension,
            _settings.LastDocumentFolder);
        if (file is null)
        {
            return;
        }

        try
        {
            SyncLines();
            DocumentExportResult result;
            using (var template = File.OpenRead(file))
            using (var trial = new MemoryStream())
            {
                result = doc.Exporter.Export(_dcp, trial, template);
            }

            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: true);
            SetStatus("Status_TemplateReplaced", doc.Name, Path.GetFileName(file));
            ReportMissingLabels(doc, result);
        }
        catch (Exception ex) when (ex is ExportException or IOException or UnauthorizedAccessException)
        {
            Report(ConsoleLevel.Error, "Status_TemplateRefused", Path.GetFileName(file), ex.Message);
        }

        OnDocumentsChanged();
    }

    [RelayCommand]
    private void UseOriginalTemplate(DocumentExport? doc)
    {
        if (doc is null || !HasCustomTemplate(doc))
        {
            return;
        }

        try
        {
            File.Delete(TemplatePath(doc)!);
            SetStatus("Status_TemplateOriginal", doc.Name);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Report(ConsoleLevel.Error, "Status_FileProblem", ex.Message);
        }

        OnDocumentsChanged();
    }
}
