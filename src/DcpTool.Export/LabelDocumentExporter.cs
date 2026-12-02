using DcpTool.Core.Export;
using DcpTool.Core.Model;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Wordprocessing;

namespace DcpTool.Export;

/// <summary>
/// Fills a document that is a table of labels and values, such as the Abnahmeprotokoll, from its description: every field
/// that names a <see cref="DocumentField.TemplateLabel"/> goes into the cell after the cell with that label (or after the
/// label that starts a paragraph, "Bozen, am"), in that cell's own font. Labels are compared without case and spaces, so
/// a template the user reworked keeps working as long as its labels stay; a label it lacks leaves that value out and is
/// reported. A template with none of them is refused: it is not this document.
/// </summary>
/// <param name="document">The description of the document.</param>
/// <param name="templateResource">The built-in template's resource name in this assembly.</param>
/// <param name="time">The clock that gives the export date. <see cref="TimeProvider.System"/> by default.</param>
public sealed class LabelDocumentExporter(DocumentDescriptor document, string templateResource, TimeProvider? time = null) : IDocumentExporter
{
    public DocumentDescriptor Document { get; } = document ?? throw new ArgumentNullException(nameof(document));
    public string FileExtension => ".docx";

    public DocumentExportResult Export(Dcp dcp, Stream output, Stream? template = null)
    {
        ArgumentNullException.ThrowIfNull(dcp);
        ArgumentNullException.ThrowIfNull(output);

        var today = DateOnly.FromDateTime((time ?? TimeProvider.System).GetLocalNow().DateTime);
        var fields = Document.Fields.Where(f => f.TemplateLabel is not null).ToList();
        var missing = new List<string>();
        using var buffer = WordTemplate.Load(template, templateResource);
        using (var doc = WordTemplate.Open(buffer))
        {
            var body = WordTemplate.BodyOf(doc);

            // Value cells already filled: a label is never looked for in one, so a value such as a title "Text" is not
            // taken for the label TEXT
            var filled = new HashSet<TableCell>(ReferenceEqualityComparer.Instance);
            foreach (var field in fields)
            {
                var label = field.TemplateLabel!;
                var value = field.Value(dcp, today);
                var done = field.Placement == TemplatePlacement.AfterParagraphLabel
                    ? FillParagraph(body, label, value)
                    : FillCell(body, label, value, filled);
                if (!done)
                {
                    missing.Add(label);
                }
            }

            if (missing.Count == fields.Count)
            {
                throw new ExportException($"The template has none of the fields of this document ({string.Join(", ", missing)}).");
            }

            doc.Save();
        }

        buffer.Position = 0;
        buffer.CopyTo(output);
        return new DocumentExportResult(missing);
    }

    private static bool FillCell(Body body, string label, string value, HashSet<TableCell> filled)
    {
        foreach (var row in body.Descendants<TableRow>())
        {
            // The row's own cells, also those in a content control, not those of a table inside a cell
            var cells = row.Descendants<TableCell>().Where(c => c.Ancestors<TableRow>().FirstOrDefault() == row).ToList();
            for (var i = 0; i + 1 < cells.Count; i++)
            {
                if (!filled.Contains(cells[i]) && SameLabel(cells[i].InnerText, label))
                {
                    Write(cells[i + 1], value);
                    filled.Add(cells[i + 1]);
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>The paragraph (outside the tables) that starts with the label gets the value after it: "Bozen, am 02.12.2026".</summary>
    private static bool FillParagraph(Body body, string label, string value)
    {
        foreach (var paragraph in body.Descendants<Paragraph>().Where(p => !p.Ancestors<TableCell>().Any()))
        {
            var text = paragraph.InnerText.TrimStart();
            if (text.StartsWith(label, StringComparison.OrdinalIgnoreCase))
            {
                // The label as the template writes it, then the value; whatever followed it is replaced
                var runProperties = paragraph.Descendants<RunProperties>().FirstOrDefault()?.CloneNode(true);
                foreach (var child in paragraph.ChildElements.Where(c => c is not ParagraphProperties).ToList())
                {
                    child.Remove();
                }

                paragraph.Append(NewRun(runProperties, text[..label.Length] + " " + value));
                return true;
            }
        }

        return false;
    }

    /// <summary>Labels are compared without case, spaces and a colon at the end: "Produktion / Jahr:" is PRODUKTION/JAHR.</summary>
    private static bool SameLabel(string text, string label) =>
        string.Equals(Squeeze(text).TrimEnd(':'), Squeeze(label), StringComparison.OrdinalIgnoreCase);

    private static string Squeeze(string text) => string.Concat(text.Where(c => !char.IsWhiteSpace(c)));

    /// <summary>
    /// Replaces the cell's text by the value, in the cell's own look: the first paragraph's layout and the first run's font
    /// (an emptied template cell keeps one empty run for that), else the font of its paragraph mark.
    /// </summary>
    private static void Write(TableCell cell, string value)
    {
        var first = cell.Elements<Paragraph>().FirstOrDefault();
        var paragraphProperties = first?.ParagraphProperties?.CloneNode(true);
        var runProperties = first?.Descendants<RunProperties>().FirstOrDefault()?.CloneNode(true)
                            ?? FromMark(first?.ParagraphProperties?.ParagraphMarkRunProperties);
        foreach (var paragraph in cell.Elements<Paragraph>().ToList())
        {
            paragraph.Remove();
        }

        var written = new Paragraph();
        if (paragraphProperties is not null)
        {
            written.Append(paragraphProperties);
        }

        written.Append(NewRun(runProperties, value));
        cell.Append(written);
    }

    private static Run NewRun(OpenXmlElement? runProperties, string text)
    {
        var run = new Run();
        if (runProperties is not null)
        {
            run.Append(runProperties);
        }

        run.Append(new Text(FormTable.Clean(text.Replace("\r\n", " "))) { Space = SpaceProcessingModeValues.Preserve });
        return run;
    }

    // The paragraph mark's font as a run's: the same elements, without the revision marks only a paragraph mark can have
    private static RunProperties? FromMark(ParagraphMarkRunProperties? mark) =>
        mark is null ? null
            : new RunProperties(mark.ChildElements.Where(e => e.LocalName is not ("ins" or "del" or "moveFrom" or "moveTo")).Select(e => e.CloneNode(true)));
}
