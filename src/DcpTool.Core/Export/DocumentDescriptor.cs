using System.Globalization;
using DcpTool.Core.Model;

namespace DcpTool.Core.Export;

/// <summary>Whether an entered value belongs to the programme or to one episode.</summary>
public enum FieldScope
{
    /// <summary>
    /// The same for every episode (Regie, Fornitore …): a preset made of a DCP keeps it, and new episodes start with it.
    /// </summary>
    Series,

    /// <summary>
    /// Belongs to one episode (Sprecher, Trailer …): a preset made of a DCP and the next episode of a DCP leave it out.
    /// A preset can still hold one (filled in its edit mode); episodes started from that preset then start with it.
    /// </summary>
    Episode,
}

/// <summary>Where a field's value comes from.</summary>
public enum FieldSource
{
    /// <summary>Entered by the user and kept in <see cref="Dcp.DocumentFields"/> under the field's key.</summary>
    Stored,

    /// <summary>
    /// Entered by the user and kept in a typed property of <see cref="Dcp"/>: the fields of the paper form that existed
    /// before the documents were described, and which the exporters read as they are.
    /// </summary>
    Property,

    /// <summary>Taken from the DCP (Durata, Data trasmissione …) or the export date: shown read-only, never entered.</summary>
    Derived,
}

/// <summary>What kind of value a field holds, for its input.</summary>
public enum FieldKind
{
    Text,

    /// <summary>dd.MM.yyyy.</summary>
    Date,

    /// <summary>A tick: stored as <see cref="DocumentField.Yes"/>, or nothing for no.</summary>
    YesNo,
}

/// <summary>Where a field's value goes in the document's template.</summary>
public enum TemplatePlacement
{
    /// <summary>Into the cell after the table cell with the label (<c>REGIE</c> | value).</summary>
    NextCell,

    /// <summary>After the label at the start of a paragraph (<c>Bozen, am</c> date).</summary>
    AfterParagraphLabel,
}

/// <summary>
/// One field of a document: what the user enters for it or what the DCP gives, and where it goes in the template.
/// The texts are keys of the app's resources (Strings.resx), so the field is shown in the UI language.
/// <para>
/// Set <see cref="Derive"/> for a value taken from the DCP, <see cref="Get"/> and <see cref="Put"/> for a typed property
/// of <see cref="Dcp"/>, neither for a value kept in <see cref="Dcp.DocumentFields"/>.
/// </para>
/// </summary>
public sealed class DocumentField
{
    /// <summary>The value of a ticked <see cref="FieldKind.YesNo"/> field.</summary>
    public const string Yes = "true";

    /// <summary>
    /// Identifies the field. For a <see cref="FieldSource.Stored"/> field it is the key in <see cref="Dcp.DocumentFields"/>,
    /// written to users' files: never rename it.
    /// </summary>
    public required string Key { get; init; }

    /// <summary>Resource key of the label.</summary>
    public required string LabelKey { get; init; }

    /// <summary>Resource key of the explanation behind the label's question mark; null for none.</summary>
    public string? InfoKey { get; init; }

    /// <summary>Programme or episode. Only matters for entered fields: a derived one follows the DCP.</summary>
    public FieldScope Scope { get; init; } = FieldScope.Episode;

    public FieldKind Kind { get; init; } = FieldKind.Text;

    /// <summary>The document can't be exported while this field is empty (the export button reads "Konfigurieren").</summary>
    public bool Required { get; init; }

    /// <summary>The label in the template next to which the value goes; null for a field that is only part of another one.</summary>
    public string? TemplateLabel { get; init; }

    public TemplatePlacement Placement { get; init; } = TemplatePlacement.NextCell;

    /// <summary>What the document says for an empty entered field (Titel: Titolo italiano). Also the input's placeholder.</summary>
    public Func<Dcp, string>? Fallback { get; init; }

    /// <summary>What the document says for a ticked and an unticked <see cref="FieldKind.YesNo"/> field.</summary>
    public (string Yes, string No) YesNoText { get; init; } = ("Yes", "No");

    /// <summary>The value from the DCP and the export date (the second argument): a derived field.</summary>
    public Func<Dcp, DateOnly, string>? Derive { get; init; }

    /// <summary>Reads a typed property of <see cref="Dcp"/> as text (a date as dd.MM.yyyy).</summary>
    public Func<Dcp, string>? Get { get; init; }

    /// <summary>Writes the text into the typed property <see cref="Get"/> reads.</summary>
    public Action<Dcp, string>? Put { get; init; }

    public FieldSource Source => Derive is not null ? FieldSource.Derived : Get is not null ? FieldSource.Property : FieldSource.Stored;

    public bool IsDerived => Source == FieldSource.Derived;

    /// <summary>What the user entered; empty for a derived field and for nothing entered.</summary>
    public string Entered(Dcp dcp)
    {
        ArgumentNullException.ThrowIfNull(dcp);
        return Source switch
        {
            FieldSource.Stored => dcp.DocumentFields.TryGetValue(Key, out var value) ? value ?? "" : "",
            FieldSource.Property => Get!(dcp) ?? "",
            _ => "",
        };
    }

    /// <summary>
    /// Enters <paramref name="value"/>, without the spaces around it. Empty text removes a stored value, so a DCP keeps
    /// only what was entered. A derived field can't be entered.
    /// </summary>
    public void Set(Dcp dcp, string? value)
    {
        ArgumentNullException.ThrowIfNull(dcp);
        var text = (value ?? "").Trim();
        switch (Source)
        {
            case FieldSource.Stored when text.Length == 0:
                dcp.DocumentFields.Remove(Key);
                break;
            case FieldSource.Stored:
                dcp.DocumentFields[Key] = text;
                break;
            case FieldSource.Property when Put is not null:
                Put(dcp, text);
                break;
            default:
                throw new InvalidOperationException($"The field {Key} can't be entered.");
        }
    }

    /// <summary>What goes into the document. <paramref name="today"/> is the export date.</summary>
    public string Value(Dcp dcp, DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(dcp);
        if (Derive is not null)
        {
            return Derive(dcp, today);
        }

        var entered = Entered(dcp).Trim();
        if (Kind == FieldKind.YesNo)
        {
            return entered == Yes ? YesNoText.Yes : YesNoText.No;
        }

        return entered.Length == 0 && Fallback is not null ? Fallback(dcp).Trim() : entered;
    }

    /// <summary>A required field the user hasn't filled in yet.</summary>
    public bool IsMissing(Dcp dcp) => Required && !IsDerived && Entered(dcp).Trim().Length == 0;

    /// <summary>dd.MM.yyyy, the date format of the forms; empty for none.</summary>
    public static string FormatDate(DateOnly? date) => date?.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture) ?? "";

    /// <summary>The date of <see cref="FormatDate"/>; null for empty or other text.</summary>
    public static DateOnly? ParseDate(string? text) =>
        DateOnly.TryParseExact(text?.Trim(), "dd.MM.yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;
}

/// <summary>
/// A document DCP Tool exports (the paper form "Allegato B", the Abnahmeprotokoll): its name, its template and its
/// fields. A new document is a description in <see cref="DocumentCatalog"/> and a template, nothing more on <see cref="Dcp"/>.
/// </summary>
public sealed class DocumentDescriptor
{
    /// <summary>Stable identifier.</summary>
    public required string Id { get; init; }

    /// <summary>Resource key of the document's name, e.g. "Musikliste (Allegato B)".</summary>
    public required string NameKey { get; init; }

    /// <summary>Resource key of the line below the name on the export page.</summary>
    public required string DescriptionKey { get; init; }

    /// <summary>Resource key of the heading of its fields in the fold-out, e.g. "Felder für das Abnahmeprotokoll".</summary>
    public required string SectionKey { get; init; }

    /// <summary>The file name the user's own template is kept under in the app's data folder.</summary>
    public required string TemplateFileName { get; init; }

    /// <summary>Appended to the programme and episode in the name suggested for the exported file.</summary>
    public required string FileNameSuffix { get; init; }

    /// <summary>In the order the fold-out shows them.</summary>
    public required IReadOnlyList<DocumentField> Fields { get; init; }

    /// <summary>The required fields that are still empty in <paramref name="dcp"/>.</summary>
    public IReadOnlyList<DocumentField> MissingFields(Dcp dcp) => [.. Fields.Where(f => f.IsMissing(dcp))];
}
