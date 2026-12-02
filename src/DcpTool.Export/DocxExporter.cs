using System.Globalization;
using System.Text.RegularExpressions;
using DcpTool.Core.Export;
using DcpTool.Core.Model;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Office2010.Word;
using DocumentFormat.OpenXml.Wordprocessing;

namespace DcpTool.Export;

/// <summary>
/// Fills the music list (Musikliste): RAI's paper form "Allegato B, MOD. 2017", an embedded Word template
/// (<see cref="DocumentCatalog.DcpForm"/>). Cells are found by the text of their label, so a reworked template keeps
/// working as long as the labels stay; a label it lacks leaves that value out and is reported, only the music rows are
/// indispensable. A form has <see cref="RowsPerPage"/> music rows, so it fits on one page: the template's rows are
/// trimmed to that number (or repeated up to it), more lines repeat the whole form on further pages, and the last page
/// keeps only the rows it needs. The document has max(8, lines) music rows in all.
/// </summary>
public sealed class DocxExporter : IDocumentExporter
{
    /// <summary>Music rows of one form; more would push the form onto a second page.</summary>
    internal const int RowsPerPage = 8;

    private const string TemplateResource = "DcpTool.Export.dcp-template.docx";

    public DocumentDescriptor Document => DocumentCatalog.DcpForm;
    public string FileExtension => ".docx";

    public DocumentExportResult Export(Dcp dcp, Stream output, Stream? template = null)
    {
        ArgumentNullException.ThrowIfNull(dcp);
        ArgumentNullException.ThrowIfNull(output);

        using var buffer = WordTemplate.Load(template, TemplateResource);
        var missing = new List<string>();
        using (var doc = WordTemplate.Open(buffer))
        {
            Fill(WordTemplate.BodyOf(doc), dcp, missing);
            doc.Save();
        }

        buffer.Position = 0;
        buffer.CopyTo(output);
        return new DocumentExportResult([.. missing.Distinct(StringComparer.Ordinal)]);
    }

    private static void Fill(Body body, Dcp dcp, List<string> missing)
    {
        var table = body.Elements<Table>().FirstOrDefault()
                    ?? throw new ExportException("The Word template contains no form table.");
        var intro = body.ChildElements.TakeWhile(e => e != table).OfType<Paragraph>().ToList();
        if (intro.Count == 0)
        {
            throw new ExportException("The Word template has no title paragraphs.");
        }

        var usedSdtIds = body.Descendants<SdtId>().Where(i => i.Val is not null).Select(i => i.Val!.Value).ToHashSet();
        SetMusicRowCount(table, RowsPerPage);

        var rowCount = Math.Max(RowsPerPage, dcp.Lines.Count);
        var pageCount = (rowCount + RowsPerPage - 1) / RowsPerPage;
        var pages = new List<Table> { table };
        OpenXmlElement last = table;
        for (var page = 1; page < pageCount; page++)
        {
            // Each page is a full copy of the form. The page break goes on its first paragraph, so the
            // table of the previous page needs no extra paragraph after it.
            var pageIntro = intro.Select(p => (Paragraph)p.CloneNode(true)).ToList();
            var pageTable = (Table)table.CloneNode(true);
            foreach (var p in pageIntro)
            {
                last = body.InsertAfter(p, last)!;
            }

            last = body.InsertAfter(pageTable, last)!;
            pageIntro[0].ParagraphProperties ??= new ParagraphProperties();
            pageIntro[0].ParagraphProperties!.PageBreakBefore = new PageBreakBefore();
            MakeIdsUnique(pageIntro.Cast<OpenXmlElement>().Append(pageTable), usedSdtIds);
            pages.Add(pageTable);
        }

        // The last page keeps only the rows it needs: no empty rows beyond the eighth
        SetMusicRowCount(pages[^1], rowCount - (RowsPerPage * (pageCount - 1)));

        for (var i = 0; i < pages.Count; i++)
        {
            var form = new FormTable(pages[i]);
            var first = i * RowsPerPage;
            FillPage(form, dcp, i + 1, first, dcp.Lines.Skip(first).Take(RowsPerPage).ToList());
            missing.AddRange(form.Missing);
        }
    }

    /// <summary>
    /// The music rows of the form: the rows right below the "N. progr." header with a cell for every column. Throws
    /// <see cref="ExportException"/> when there are none.
    /// </summary>
    private static List<TableRow> MusicRows(FormTable form)
    {
        var rows = form.Rows.Skip(form.FindRow("N. progr.", LabelMatch.StartsWith) + 1)
            .TakeWhile(r => FormTable.CellsOf(r).Count >= 9)
            .ToList();
        return rows.Count > 0 ? rows : throw new ExportException("The Word template has no music rows with 9 cells below \"N. progr.\".");
    }

    /// <summary>
    /// Leaves the form with <paramref name="count"/> music rows: surplus rows are removed from the end (a template, the
    /// built-in one or the user's, may have more empty rows than fit on a page), missing ones are copies of the last.
    /// </summary>
    private static void SetMusicRowCount(Table table, int count)
    {
        var rows = MusicRows(new FormTable(table));
        foreach (var surplus in rows.Skip(count))
        {
            surplus.Remove();
        }

        while (rows.Count < count)
        {
            var copy = (TableRow)rows[^1].CloneNode(true);
            rows[^1].InsertAfterSelf(copy);
            ClearIds(copy);
            rows.Add(copy);
        }
    }

    // Word wants unique paragraph ids (w14:paraId) and content control ids in a document.
    private static void MakeIdsUnique(IEnumerable<OpenXmlElement> roots, HashSet<int> usedSdtIds)
    {
        foreach (var root in roots)
        {
            ClearIds(root);
            foreach (var id in root.Descendants<SdtId>())
            {
                int next;
                do
                {
                    next = Random.Shared.Next(1, int.MaxValue);
                }
                while (!usedSdtIds.Add(next));

                id.Val = next;
            }
        }
    }

    // Paragraphs and table rows both carry a w14:paraId; a copy drops them, Word gives new ones.
    private static void ClearIds(OpenXmlElement root)
    {
        foreach (var p in root.Descendants<Paragraph>().Append(root as Paragraph).OfType<Paragraph>())
        {
            p.ParagraphId = null;
            p.TextId = null;
        }

        foreach (var r in root.Descendants<TableRow>().Append(root as TableRow).OfType<TableRow>())
        {
            r.ParagraphId = null;
            r.TextId = null;
        }
    }

    /// <param name="first">The index of the page's first line in the DCP.</param>
    private static void FillPage(FormTable form, Dcp dcp, int pageNumber, int first, List<DcpLine> lines)
    {
        var inv = CultureInfo.InvariantCulture;
        var puntata = dcp.Puntata?.ToString(inv) ?? "";
        var durata = FormatDuration(dcp.Durata);

        // First row pair: the values sit in the row below their labels.
        form.SetBelow("Fornitore del Programma", dcp.Fornitore);
        form.SetBelow("Direzione Rai Competente", RaiCodeTables.FindSede(dcp.Sede)?.PaperText ?? dcp.Sede);
        form.SetBelow("Data trasmissione Programma", FormatDate(dcp.DataTrasmissione));
        form.SetBelow("Num. Pag.", pageNumber.ToString(inv));

        form.SetAfter("Titolo italiano del", dcp.TitoloItaliano, LabelMatch.StartsWith);
        form.SetAfter("in n.", puntata, LabelMatch.Exact);
        form.SetAfter("puntate della durata di", durata, LabelMatch.StartsWith);
        form.SetAfter("Titolo originale", dcp.TitoloOriginale, LabelMatch.StartsWith);
        form.SetAfter("Sottotitolo puntata", dcp.Sottotitolo, LabelMatch.StartsWith);
        form.SetAfter("Durata puntata", durata, LabelMatch.Exact);
        form.SetAfter("Contratto n.", dcp.NumeroContratto, LabelMatch.Exact);
        form.SetAfter("del", FormatDate(dcp.DataContratto), LabelMatch.Exact);
        form.SetAfter("Uorg", dcp.Uorg?.ToString(inv) ?? "", LabelMatch.Exact);
        form.SetAfter("Matricola", dcp.Matricola?.ToString(inv) ?? "", LabelMatch.Exact);
        form.SetAfter("Puntata n.", puntata, LabelMatch.Exact);
        form.SetAfter("Nominativo Fornitore incaricato", dcp.Compilatore, LabelMatch.StartsWith);
        form.SetAfter("Responsabile Rai del Programma", dcp.ResponsabileRai, LabelMatch.StartsWith);
        form.SetAfter("legale rappresentante", dcp.LegaleRappresentante, LabelMatch.Contains);

        // A DCP without music declares that no work was used.
        form.SetCheckbox("Opere musicali", dcp.Lines.Count > 0);
        form.SetCheckbox("Nessuna opera dell", dcp.Lines.Count == 0);

        var musicRows = MusicRows(form);
        for (var i = 0; i < musicRows.Count; i++)
        {
            var cells = FormTable.CellsOf(musicRows[i]);
            FormTable.Write(cells[0], (first + i + 1).ToString(inv));
            var line = i < lines.Count ? lines[i] : null;
            string[] values = line is null
                ? new string[8].Select(_ => "").ToArray()
                :
                [
                    line.GenereSiae,
                    line.Ruolo,
                    line.Titolo,
                    string.Join(", ", line.Autori.Where(a => !a.IsEmpty).Select(a => a.FullName)),
                    line.Esecutori,
                    FormatDuration(line.Durata),
                    line.Marca + " " + line.SiglaNum,
                    // Libraries such as Sonoton have no publisher, their label stands in for it
                    string.IsNullOrEmpty(line.Edizione) ? line.Marca : line.Edizione,
                ];
            for (var c = 0; c < values.Length; c++)
            {
                FormTable.Write(cells[c + 1], values[c]);
            }
        }
    }

    internal static string FormatDuration(TimeSpan d) =>
        string.Create(CultureInfo.InvariantCulture, $"{(long)d.TotalHours:00}:{d.Minutes:00}:{d.Seconds:00}");

    private static string FormatDate(DateOnly? d) =>
        d?.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture) ?? "";
}

internal enum LabelMatch { Exact, StartsWith, Contains }

/// <summary>
/// The form's table, addressed by label text instead of row/cell numbers. A label it lacks (a user's reworked template)
/// is noted in <see cref="Missing"/> and its value left out.
/// </summary>
internal sealed class FormTable(Table table)
{
    private static readonly Regex Spaces = new(@"\s+", RegexOptions.Compiled, TimeSpan.FromSeconds(1));

    public List<TableRow> Rows { get; } = table.Elements<TableRow>().ToList();

    /// <summary>The labels that were looked for and not found, in the order they were looked for.</summary>
    public List<string> Missing { get; } = [];

    // Value cells already filled. A label lookup must never land on one: a user value such as a title
    // "del" or "Matricola" would otherwise be taken for the label and the real value written after it.
    private readonly HashSet<TableCell> _filled = new(ReferenceEqualityComparer.Instance);

    /// <summary>Cells of a row in reading order, including those wrapped in a content control (the checkboxes).</summary>
    public static List<TableCell> CellsOf(TableRow row) => row.Descendants<TableCell>().ToList();

    private static string TextOf(TableCell cell) => Spaces.Replace(cell.InnerText, " ").Trim();

    private static bool Matches(TableCell cell, string label, LabelMatch mode)
    {
        var text = TextOf(cell);
        return mode switch
        {
            LabelMatch.Exact => text.Equals(label, StringComparison.OrdinalIgnoreCase),
            LabelMatch.StartsWith => text.StartsWith(label, StringComparison.OrdinalIgnoreCase),
            _ => text.Contains(label, StringComparison.OrdinalIgnoreCase),
        };
    }

    private (int Row, int Cell)? Find(string label, LabelMatch mode)
    {
        for (var r = 0; r < Rows.Count; r++)
        {
            var cells = CellsOf(Rows[r]);
            for (var c = 0; c < cells.Count; c++)
            {
                if (!_filled.Contains(cells[c]) && Matches(cells[c], label, mode))
                {
                    return (r, c);
                }
            }
        }

        return null;
    }

    /// <summary>The row of a label the form can't do without. Throws <see cref="ExportException"/> when it is missing.</summary>
    public int FindRow(string label, LabelMatch mode) =>
        Find(label, mode)?.Row ?? throw new ExportException($"The Word template has no cell labelled \"{label}\".");

    /// <summary>Writes the value into the cell after the label. False (and noted in <see cref="Missing"/>) when there is none.</summary>
    public bool SetAfter(string label, string value, LabelMatch mode)
    {
        if (NextCell(label, mode) is not { } cell)
        {
            Missing.Add(label);
            return false;
        }

        Write(cell, value);
        _filled.Add(cell);
        return true;
    }

    /// <summary>The cell after the label's cell in its row; null when there is no such label or no cell after it.</summary>
    private TableCell? NextCell(string label, LabelMatch mode)
    {
        if (Find(label, mode) is not { } at)
        {
            return null;
        }

        var cells = CellsOf(Rows[at.Row]);
        return at.Cell + 1 < cells.Count ? cells[at.Cell + 1] : null;
    }

    /// <summary>Writes the value into the cell below the label. False (and noted in <see cref="Missing"/>) when there is none.</summary>
    public bool SetBelow(string label, string value)
    {
        if (Find(label, LabelMatch.StartsWith) is { } at)
        {
            var column = GridStart(CellsOf(Rows[at.Row]), at.Cell);
            var below = at.Row + 1 < Rows.Count ? CellsOf(Rows[at.Row + 1]) : [];
            for (var i = 0; i < below.Count; i++)
            {
                if (GridStart(below, i) == column)
                {
                    Write(below[i], value);
                    _filled.Add(below[i]);
                    return true;
                }
            }
        }

        Missing.Add(label);
        return false;
    }

    private static int GridStart(List<TableCell> cells, int index) =>
        cells.Take(index).Sum(c => c.TableCellProperties?.GridSpan?.Val?.Value ?? 1);

    /// <summary>Ticks the content-control checkbox that follows the label cell. False (and noted in <see cref="Missing"/>) when there is none.</summary>
    public bool SetCheckbox(string label, bool on)
    {
        var cell = NextCell(label, LabelMatch.StartsWith);
        var sdt = cell?.Ancestors<SdtCell>().FirstOrDefault();
        var box = sdt?.SdtProperties?.Descendants<DocumentFormat.OpenXml.Office2010.Word.Checked>().FirstOrDefault();
        if (box is null)
        {
            Missing.Add(label);
            return false;
        }

        box.Val = on ? OnOffValues.One : OnOffValues.Zero;
        var text = cell!.Descendants<Text>().FirstOrDefault();
        if (text is not null)
        {
            text.Text = on ? "☒" : "☐";
        }

        return true;
    }

    /// <summary>Replaces the cell content by one centered 8 pt paragraph (the look of the v1 export).</summary>
    public static void Write(TableCell cell, string text)
    {
        foreach (var p in cell.Elements<Paragraph>().ToList())
        {
            p.Remove();
        }

        var clean = Clean(text.Replace("\r\n", " "));
        cell.Append(new Paragraph(
            new ParagraphProperties(new Justification { Val = JustificationValues.Center }),
            new Run(
                new RunProperties(new FontSize { Val = "16" }),
                new Text(clean) { Space = SpaceProcessingModeValues.Preserve })));
    }

    /// <summary>
    /// One line of text that XML can hold. Values come from audio tags and can contain control characters
    /// (U+0001..U+001F) or half an emoji, which XML 1.0 forbids: saving would throw, or Word would refuse the file.
    /// Line breaks and other control characters become spaces, a lone surrogate the replacement character.
    /// </summary>
    internal static string Clean(string text)
    {
        var chars = text.ToCharArray();
        for (var i = 0; i < chars.Length; i++)
        {
            var c = chars[i];
            if (char.IsHighSurrogate(c) && i + 1 < chars.Length && char.IsLowSurrogate(chars[i + 1]))
            {
                i++; // a complete pair
            }
            else if (char.IsSurrogate(c) || c is '￾' or '￿')
            {
                chars[i] = '�';
            }
            else if (char.IsControl(c))
            {
                chars[i] = ' ';
            }
        }

        return new string(chars);
    }
}
