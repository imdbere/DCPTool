using DcpTool.Core.Model;

namespace DcpTool.Core.Export;

/// <summary>Writes a DCP as one of the documents of <see cref="DocumentCatalog"/> (the music list on the paper form "Allegato B" as .docx, ...).</summary>
public interface IDocumentExporter
{
    /// <summary>The document this exporter writes.</summary>
    DocumentDescriptor Document { get; }

    /// <summary>With the dot, e.g. <c>.docx</c>.</summary>
    string FileExtension { get; }

    /// <summary>
    /// Writes the document. Every line of the DCP must appear in it, however many there are. A label the template lacks
    /// leaves its value out and is named in the result. Throws <see cref="ExportException"/> when the document can't be
    /// produced (not a Word document, none of the document's labels, no music rows).
    /// </summary>
    /// <param name="template">A replacement for the built-in template (the user's own version of the form); null for the built-in one.</param>
    DocumentExportResult Export(Dcp dcp, Stream output, Stream? template = null);
}

/// <param name="MissingLabels">The template's labels that were not found: their values are not in the document.</param>
public sealed record DocumentExportResult(IReadOnlyList<string> MissingLabels)
{
    /// <summary>Everything went into the document.</summary>
    public static DocumentExportResult Complete { get; } = new([]);
}

/// <summary>A document could not be produced. The message is meant for the user.</summary>
public sealed class ExportException(string message, Exception? inner = null) : Exception(message, inner);
