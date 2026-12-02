using DcpTool.Core.Export;

namespace DcpTool.Export;

/// <summary>The exporter of every document in <see cref="DocumentCatalog"/>, each with its built-in template.</summary>
public static class DocumentExporters
{
    /// <summary>The built-in template of the Abnahmeprotokoll: the RAI Südtirol form with every value cell empty.</summary>
    public const string AbnahmeprotokollTemplate = "DcpTool.Export.abnahmeprotokoll-template.docx";

    /// <param name="time">The clock that gives the export date ("Bozen, am …"). <see cref="TimeProvider.System"/> by default.</param>
    public static IReadOnlyList<IDocumentExporter> CreateDefault(TimeProvider? time = null) =>
    [
        new LabelDocumentExporter(DocumentCatalog.Abnahmeprotokoll, AbnahmeprotokollTemplate, time),
        new DocxExporter(),
    ];
}
