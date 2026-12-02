using System.Globalization;
using DcpTool.Core.Model;

namespace DcpTool.Core.Export;

/// <summary>
/// The documents DCP Tool exports, in the order the app shows them, and the rules for their entered values: which belong
/// to the programme (kept in presets, passed on to the next episode) and which to one episode.
/// <para>
/// Labels with the prefix <c>Form_</c> are the form's own terms: they read the same in every language, like the RAI
/// terms (Titolo, Autori …) elsewhere in the app.
/// </para>
/// </summary>
public static class DocumentCatalog
{
    public const string AbnahmeprotokollId = "abnahmeprotokoll";
    public const string DcpFormId = "dcp-form";

    // Keys of the Abnahmeprotokoll's stored values: they are in users' files, never rename them
    private const string UntertitelVorKey = "abnahme.untertitel-vor";
    private const string ProduktionKey = "abnahme.produktion";

    /// <summary>
    /// The acceptance record of a programme for RAI Südtirol: a table of labels and values, filled by label text. Its
    /// Originaltöne and Pressetext are left empty, for the user to fill in by hand.
    /// </summary>
    public static DocumentDescriptor Abnahmeprotokoll { get; } = new()
    {
        Id = AbnahmeprotokollId,
        NameKey = "Docs_AbnahmeName",
        DescriptionKey = "Docs_AbnahmeMeta",
        SectionKey = "Docs_AbnahmeFields",
        TemplateFileName = "abnahmeprotokoll.docx",
        FileNameSuffix = "Abnahmeprotokoll",
        Fields =
        [
            new DocumentField
            {
                Key = "abnahme.titel", LabelKey = "Form_Titel", InfoKey = "Info_AbnahmeTitel", Scope = FieldScope.Series,
                TemplateLabel = "TITEL", Fallback = d => d.TitoloItaliano,
            },
            new DocumentField
            {
                Key = UntertitelVorKey, LabelKey = "Field_UntertitelVor", InfoKey = "Info_UntertitelVor", Scope = FieldScope.Series,
            },
            new DocumentField
            {
                Key = "abnahme.untertitel", LabelKey = "Form_Untertitel", InfoKey = "Info_Derived", TemplateLabel = "UNTERTITEL",
                Derive = (d, _) => Untertitel(d),
            },
            new DocumentField
            {
                Key = "abnahme.dauer", LabelKey = "Form_Dauer", InfoKey = "Info_Derived", TemplateLabel = "DAUER",
                Derive = (d, _) => Dauer(d.Durata),
            },
            new DocumentField
            {
                Key = "abnahme.text", LabelKey = "Form_Text", InfoKey = "Info_AbnahmeText", Scope = FieldScope.Episode, Required = true,
                TemplateLabel = "TEXT",
            },
            new DocumentField
            {
                Key = "abnahme.regie", LabelKey = "Form_Regie", Scope = FieldScope.Series, Required = true, TemplateLabel = "REGIE",
            },
            new DocumentField
            {
                Key = ProduktionKey, LabelKey = "Form_Produktion", Scope = FieldScope.Series, Required = true,
            },
            new DocumentField
            {
                Key = "abnahme.produktion-jahr", LabelKey = "Form_ProduktionJahr", InfoKey = "Info_Derived", TemplateLabel = "PRODUKTION/JAHR",
                Derive = (d, _) => Join("   ", Stored(d, ProduktionKey), Year(d)),
            },
            new DocumentField
            {
                Key = "abnahme.trailer", LabelKey = "Form_Trailer", InfoKey = "Info_Trailer", Scope = FieldScope.Episode,
                Kind = FieldKind.YesNo, YesNoText = ("Ja", "Nein"), TemplateLabel = "TRAILER",
            },
            new DocumentField
            {
                Key = "abnahme.sprecher", LabelKey = "Form_Sprecher", InfoKey = "Info_EpisodeField", Scope = FieldScope.Episode,
                Required = true, TemplateLabel = "SPRECHER",
            },
            new DocumentField
            {
                Key = "abnahme.sendungen", LabelKey = "Form_Sendungen", InfoKey = "Info_Derived", TemplateLabel = "SENDUNGEN",
                Derive = (d, _) => DocumentField.FormatDate(d.DataTrasmissione),
            },
            new DocumentField
            {
                Key = "abnahme.redaktion", LabelKey = "Form_Redaktion", Scope = FieldScope.Series, Required = true, TemplateLabel = "REDAKTION",
            },
            new DocumentField
            {
                Key = "abnahme.datum", LabelKey = "Form_BozenAm", InfoKey = "Info_ExportDate", TemplateLabel = "Bozen, am",
                Placement = TemplatePlacement.AfterParagraphLabel, Derive = (_, today) => DocumentField.FormatDate(today),
            },
        ],
    };

    /// <summary>
    /// RAI's paper form "Allegato B" (the music list). Its fields are typed properties of <see cref="Dcp"/>, read by
    /// <c>DocxExporter</c>, which places them itself: the form's labels are more varied than one cell after another.
    /// </summary>
    public static DocumentDescriptor DcpForm { get; } = new()
    {
        Id = DcpFormId,
        NameKey = "Docs_DcpFormName",
        DescriptionKey = "Docs_DcpFormMeta",
        SectionKey = "Docs_DcpFormFields",
        TemplateFileName = "allegato-b.docx",
        FileNameSuffix = "Allegato B",
        Fields =
        [
            new DocumentField
            {
                Key = "dcp.fornitore", LabelKey = "Form_Fornitore", InfoKey = "Info_FormOnly", Scope = FieldScope.Series, Required = true,
                Get = d => d.Fornitore, Put = (d, v) => d.Fornitore = v,
            },
            new DocumentField
            {
                Key = "dcp.compilatore", LabelKey = "Form_Compilatore", InfoKey = "Info_FormOnly", Scope = FieldScope.Series, Required = true,
                Get = d => d.Compilatore, Put = (d, v) => d.Compilatore = v,
            },
            new DocumentField
            {
                Key = "dcp.legale-rappresentante", LabelKey = "Form_LegaleRappresentante", InfoKey = "Info_FormOnly", Scope = FieldScope.Series,
                Required = true, Get = d => d.LegaleRappresentante, Put = (d, v) => d.LegaleRappresentante = v,
            },
            new DocumentField
            {
                Key = "dcp.numero-contratto", LabelKey = "Form_NumeroContratto", InfoKey = "Info_FormOnly", Scope = FieldScope.Series,
                Get = d => d.NumeroContratto, Put = (d, v) => d.NumeroContratto = v,
            },
            new DocumentField
            {
                Key = "dcp.data-contratto", LabelKey = "Form_DataContratto", InfoKey = "Info_FormOnly", Scope = FieldScope.Series,
                Kind = FieldKind.Date, Get = d => DocumentField.FormatDate(d.DataContratto), Put = (d, v) => d.DataContratto = DocumentField.ParseDate(v),
            },
            new DocumentField
            {
                Key = "dcp.responsabile-rai", LabelKey = "Form_ResponsabileRai", InfoKey = "Info_FormOnly", Scope = FieldScope.Series,
                Get = d => d.ResponsabileRai, Put = (d, v) => d.ResponsabileRai = v,
            },
        ],
    };

    /// <summary>Every document, in the order of the fold-out's sections and the export page.</summary>
    public static IReadOnlyList<DocumentDescriptor> All { get; } = [Abnahmeprotokoll, DcpForm];

    public static DocumentDescriptor? Find(string id) => All.FirstOrDefault(d => d.Id == id);

    /// <summary>The scope of a value in <see cref="Dcp.DocumentFields"/>; null for a key no document describes.</summary>
    public static FieldScope? ScopeOf(string key) =>
        All.SelectMany(d => d.Fields).FirstOrDefault(f => f.Source == FieldSource.Stored && f.Key == key)?.Scope;

    /// <summary>
    /// The values of <paramref name="values"/> that belong to the programme: what a preset made of a DCP keeps and the
    /// next episode starts with. Episode values are left out, and so are keys no document describes (written by a newer
    /// version), whose scope is unknown.
    /// </summary>
    public static Dictionary<string, string> SeriesValues(IReadOnlyDictionary<string, string> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        return values.Where(v => ScopeOf(v.Key) == FieldScope.Series).ToDictionary(v => v.Key, v => v.Value, StringComparer.Ordinal);
    }

    /// <summary>"Das Kinderfernsehen pt. 32/2026": the text before "pt.", the Puntata in two digits, the broadcast year.</summary>
    public static string Untertitel(Dcp dcp)
    {
        ArgumentNullException.ThrowIfNull(dcp);
        var episode = dcp.Puntata is { } puntata
            ? "pt. " + puntata.ToString("00", CultureInfo.InvariantCulture) + (Year(dcp) is { Length: > 0 } year ? "/" + year : "")
            : "";
        return Join(" ", Stored(dcp, UntertitelVorKey), episode);
    }

    /// <summary>The programme's length as the Abnahmeprotokoll writes it: minutes‘seconds“, e.g. 15‘08“; empty for none.</summary>
    public static string Dauer(TimeSpan durata) =>
        durata <= TimeSpan.Zero ? "" : string.Create(CultureInfo.InvariantCulture, $"{(long)durata.TotalMinutes}‘{durata.Seconds:00}“");

    private static string Year(Dcp dcp) => dcp.DataTrasmissione?.Year.ToString(CultureInfo.InvariantCulture) ?? "";

    private static string Stored(Dcp dcp, string key) => dcp.DocumentFields.TryGetValue(key, out var value) ? value?.Trim() ?? "" : "";

    private static string Join(string separator, params string[] parts) => string.Join(separator, parts.Where(p => p.Length > 0));
}
