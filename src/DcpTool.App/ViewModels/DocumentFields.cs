using CommunityToolkit.Mvvm.ComponentModel;
using DcpTool.App.Localisation;
using DcpTool.Core.Export;
using DcpTool.Core.Model;

namespace DcpTool.App.ViewModels;

/// <summary>
/// The fields of one document in the fold-out of the programme strip ("Felder für das Abnahmeprotokoll"), from its
/// description in <see cref="DocumentCatalog"/>. Edits are written straight through to the DCP, like <see cref="DcpHeader"/>.
/// </summary>
public sealed partial class DocumentSection : ObservableObject
{
    public DocumentSection(DocumentDescriptor document, Dcp dcp, Action changed, TimeProvider time)
    {
        Document = document;
        Fields = [.. document.Fields.Select(f => new DocumentFieldRow(this, f, dcp, changed, time))];
    }

    public DocumentDescriptor Document { get; }

    public string Title => Loc.Get(Document.SectionKey);

    public IReadOnlyList<DocumentFieldRow> Fields { get; }

    /// <summary>
    /// Set by "Konfigurieren" on the export page: the required fields that are still empty are marked red, each until it
    /// is filled in. Starts off for every DCP that is opened.
    /// </summary>
    [ObservableProperty] private bool _isMarking;

    partial void OnIsMarkingChanged(bool value) => Refresh();

    /// <summary>Something in the DCP changed: the values taken from it and the marks follow.</summary>
    public void Refresh()
    {
        foreach (var field in Fields)
        {
            field.Refresh();
        }
    }
}

/// <summary>One field of a <see cref="DocumentSection"/>: an input, a tick, or a value taken from the DCP (read-only).</summary>
public sealed class DocumentFieldRow : ObservableObject
{
    private readonly DocumentSection _section;
    private readonly Dcp _dcp;
    private readonly Action _changed;
    private readonly TimeProvider _time;

    internal DocumentFieldRow(DocumentSection section, DocumentField field, Dcp dcp, Action changed, TimeProvider time)
    {
        _section = section;
        Field = field;
        _dcp = dcp;
        _changed = changed;
        _time = time;
    }

    public DocumentField Field { get; }

    public string Label => Loc.Get(Field.LabelKey);

    public string? Info => Field.InfoKey is { } key ? Loc.Get(key) : null;

    /// <summary>Taken from the DCP: shown read-only, so the user sees what goes into the document.</summary>
    public bool IsDerived => Field.IsDerived;

    public bool IsYesNo => !IsDerived && Field.Kind == FieldKind.YesNo;

    /// <summary>A text or date the user types.</summary>
    public bool IsInput => !IsDerived && !IsYesNo;

    /// <summary>The date format, or what the document gets while the field is empty (Titel: Titolo italiano).</summary>
    public string Placeholder => Field.Kind == FieldKind.Date ? Loc.Get("Strip_DatePlaceholder") : Field.Fallback?.Invoke(_dcp)?.Trim() ?? "";

    /// <summary>What was entered, or for a derived field what goes into the document. A date that can't be read is refused.</summary>
    public string Value
    {
        get => IsDerived ? Field.Value(_dcp, DateOnly.FromDateTime(_time.GetLocalNow().DateTime)) : Field.Entered(_dcp);
        set
        {
            var text = (value ?? "").Trim();
            if (IsDerived || (Field.Kind == FieldKind.Date && !TryDate(ref text)) || text == Field.Entered(_dcp))
            {
                OnPropertyChanged(); // nothing to change: show the value again
                return;
            }

            Field.Set(_dcp, text);
            OnPropertyChanged();
            _changed();
        }
    }

    public bool IsChecked
    {
        get => Field.Entered(_dcp) == DocumentField.Yes;
        set
        {
            if (!IsYesNo || value == IsChecked)
            {
                return;
            }

            Field.Set(_dcp, value ? DocumentField.Yes : "");
            OnPropertyChanged();
            _changed();
        }
    }

    /// <summary>Required and still empty, after "Konfigurieren": drawn red.</summary>
    public bool IsMarked => _section.IsMarking && Field.IsMissing(_dcp);

    internal void Refresh()
    {
        if (IsDerived)
        {
            OnPropertyChanged(nameof(Value));
        }

        OnPropertyChanged(nameof(Placeholder));
        OnPropertyChanged(nameof(IsMarked));
    }

    // Typed as in the strip ("14.3.", "14/3/26"), kept as dd.MM.yyyy
    private bool TryDate(ref string text)
    {
        if (!DateText.TryParse(text, _time, out var date))
        {
            return false;
        }

        text = DocumentField.FormatDate(date);
        return true;
    }
}

/// <summary>
/// A document on the export page: its name, the line below it (what it is, or when it was exported), its template, and
/// whether its button exports it or leads to its empty required fields ("Konfigurieren"). Filled by the main view model.
/// </summary>
public sealed partial class DocumentExport(IDocumentExporter exporter) : ObservableObject
{
    public IDocumentExporter Exporter { get; } = exporter;

    public DocumentDescriptor Document => Exporter.Document;

    public string Name => Loc.Get(Document.NameKey);

    /// <summary>The file exported last while this DCP is open, and when.</summary>
    internal (string Path, DateTime At)? LastExport { get; set; }

    [ObservableProperty] private string _meta = "";
    [ObservableProperty] private bool _isExported;
    [ObservableProperty] private bool _hasCustomTemplate;

    /// <summary>A required field of the document is empty: the button reads "Konfigurieren".</summary>
    [ObservableProperty] private bool _needsConfiguration;

    [ObservableProperty] private string _actionText = "";

    /// <summary>The empty required fields, as the tip of "Konfigurieren"; null while the document can be exported.</summary>
    [ObservableProperty] private string? _actionTip;
}
