using System.Globalization;
using System.Text.RegularExpressions;
using DcpTool.Core.Export;
using DcpTool.Core.Model;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using DocumentFormat.OpenXml.Wordprocessing;
using Xunit;

namespace DcpTool.Export.Tests;

public partial class DocxExporterTests
{
    private static Dcp MakeDcp(int lines)
    {
        var dcp = new Dcp
        {
            Fornitore = "Müller Produktionen GmbH",
            Compilatore = "Anna Öttl",
            LegaleRappresentante = "Karl Größer",
            TitoloItaliano = "Pensieri sul silenzio",
            TitoloOriginale = "Gedanken über Stille",
            Sottotitolo = "Süße Träume",
            Puntata = 7,
            Uorg = 9016,
            Matricola = 996851,
            DataTrasmissione = new DateOnly(2026, 1, 5),
            DataContratto = new DateOnly(2025, 12, 3),
            NumeroContratto = "12/00",
            Durata = new TimeSpan(1, 2, 3),
            Sede = "BZ/16",
            ResponsabileRai = "Brigitte Rossi",
        };
        for (var i = 1; i <= lines; i++)
        {
            dcp.Lines.Add(new DcpLine
            {
                Titolo = $"Täg Ölé {i:000}",
                Autori = [new Autore("Jörg", "Weiß"), new Autore("Ann", "Lee")],
                Esecutori = "Band Ä",
                Durata = TimeSpan.FromSeconds(60 + i),
                Marca = "Sonoton",
                SiglaNum = $"SCD {i}",
            });
        }

        return dcp;
    }

    private static byte[] Export(Dcp dcp)
    {
        using var ms = new MemoryStream();
        Assert.Empty(new DocxExporter().Export(dcp, ms).MissingLabels);
        return ms.ToArray();
    }

    private static string Norm(string s) => System.Text.RegularExpressions.Regex.Replace(s, @"\s+", " ").Trim();

    private static string CellText(TableCell c) => string.Concat(c.Descendants<Text>().Select(t => t.Text));

    private static List<List<string>> RowsOf(Table t) =>
        t.Elements<TableRow>().Select(r => r.Descendants<TableCell>().Select(CellText).ToList()).ToList();

    private static byte[] BuiltInTemplate()
    {
        using var template = typeof(DocxExporter).Assembly.GetManifestResourceStream("DcpTool.Export.dcp-template.docx")!;
        using var bytes = new MemoryStream();
        template.CopyTo(bytes);
        return bytes.ToArray();
    }

    /// <summary>The built-in template, changed by <paramref name="change"/> on its form table.</summary>
    private static MemoryStream ChangedTemplate(Action<Table> change)
    {
        var stream = new MemoryStream();
        stream.Write(BuiltInTemplate());
        using (var doc = WordprocessingDocument.Open(stream, true))
        {
            change(doc.MainDocumentPart!.Document!.Body!.Elements<Table>().First());
        }

        stream.Position = 0;
        return stream;
    }

    private static TableRow RowWith(Table table, string label) =>
        table.Elements<TableRow>().First(r => r.Descendants<TableCell>().Any(c => Norm(c.InnerText).StartsWith(label, StringComparison.Ordinal)));

    /// <summary>The value after a label cell in the same row.</summary>
    private static string After(List<List<string>> rows, string label)
    {
        var row = rows.First(r => r.Any(c => Norm(c).StartsWith(label, StringComparison.Ordinal)));
        return row[row.FindIndex(c => Norm(c).StartsWith(label, StringComparison.Ordinal)) + 1];
    }

    private static List<Table> Tables(byte[] docx)
    {
        using var doc = WordprocessingDocument.Open(new MemoryStream(docx), false);
        return doc.MainDocumentPart!.Document!.Body!.Elements<Table>().Select(t => (Table)t.CloneNode(true)).ToList();
    }

    /// <summary>The index of the first music row (below the "N. progr." header) and the number of music rows of a form.</summary>
    private static (int First, int Count) MusicRange(Table t)
    {
        var rows = t.Elements<TableRow>().ToList();
        var first = rows.FindIndex(r => r.Descendants<TableCell>().Any(c => Norm(c.InnerText).StartsWith("N. progr.", StringComparison.Ordinal))) + 1;
        return (first, rows.Skip(first).TakeWhile(r => r.Descendants<TableCell>().Count() >= 9).Count());
    }

    /// <summary>The music rows of one page (cells 0..8).</summary>
    private static List<List<string>> MusicRows(Table t)
    {
        var (first, count) = MusicRange(t);
        return RowsOf(t).Skip(first).Take(count).ToList();
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(3, 1)]
    [InlineData(8, 1)]
    [InlineData(9, 2)]
    [InlineData(11, 2)]
    [InlineData(25, 4)]
    public void PagesNumberingAndEveryTitleExactlyOnce(int lines, int pages)
    {
        var dcp = MakeDcp(lines);
        var tables = Tables(Export(dcp));

        Assert.Equal(pages, tables.Count);

        var titles = new List<string>();
        var number = 0;
        for (var p = 0; p < tables.Count; p++)
        {
            var rows = RowsOf(tables[p]);
            Assert.Equal((p + 1).ToString(CultureInfo.InvariantCulture), rows[1][3]); // Num. Pag.
            var music = MusicRows(tables[p]);

            // Eight rows a page; the last page only those it needs
            Assert.Equal(p < pages - 1 ? 8 : Math.Max(8, lines) - (8 * p), music.Count);
            foreach (var row in music)
            {
                Assert.Equal((++number).ToString(CultureInfo.InvariantCulture), row[0]);
                if (row[3].Length > 0)
                {
                    titles.Add(row[3]);
                }
            }
        }

        Assert.Equal(dcp.Lines.Select(l => l.Titolo), titles);
    }

    /// <summary>
    /// The music list fits on one page: eight music rows unless there are more lines, then one row per line. Only the
    /// music rows change: everything else of the template (the rows above and below them, the title paragraphs, the
    /// page set-up) stays as it is.
    /// </summary>
    [Theory]
    [InlineData(3, 8)]
    [InlineData(8, 8)]
    [InlineData(11, 11)]
    public void MaxOfEightAndTheLinesMusicRowsAndTheRestUnchanged(int lines, int musicRows)
    {
        var bytes = Export(MakeDcp(lines));
        var tables = Tables(bytes);
        Assert.Equal(musicRows, tables.Sum(t => MusicRows(t).Count));
        Assert.Equal(MakeDcp(lines).Lines.Select(l => l.Titolo), tables.SelectMany(MusicRows).Select(r => r[3]).Where(t => t.Length > 0));

        using var template = WordprocessingDocument.Open(new MemoryStream(BuiltInTemplate()), false);
        var templateBody = template.MainDocumentPart!.Document!.Body!;
        var form = templateBody.Elements<Table>().Single();
        var (first, count) = MusicRange(form);
        Assert.Equal(10, count);
        var templateRows = form.Elements<TableRow>().ToList();

        using var doc = WordprocessingDocument.Open(new MemoryStream(bytes), false);
        var body = doc.MainDocumentPart!.Document!.Body!;

        // The title paragraphs (one copy per page), the paragraph after the last form and the page set-up
        var intro = templateBody.Elements<Paragraph>().TakeWhile(p => p.NextSibling<Table>() is not null).Select(p => p.InnerText).ToList();
        var after = templateBody.Elements<Paragraph>().Skip(intro.Count).Select(p => p.InnerText);
        Assert.Equal(Enumerable.Repeat(intro, tables.Count).SelectMany(p => p).Concat(after), body.Elements<Paragraph>().Select(p => p.InnerText));
        Assert.Equal(templateBody.Elements<SectionProperties>().Single().OuterXml, body.Elements<SectionProperties>().Single().OuterXml);

        foreach (var table in body.Elements<Table>())
        {
            Assert.Equal(form.GetFirstChild<TableProperties>()!.OuterXml, table.GetFirstChild<TableProperties>()!.OuterXml);
            Assert.Equal(form.GetFirstChild<TableGrid>()!.OuterXml, table.GetFirstChild<TableGrid>()!.OuterXml);

            // The rows other than the music rows: the same, in the same order, with the template's labels where they had one
            var (at, n) = MusicRange(table);
            Assert.Equal(first, at);
            var rows = table.Elements<TableRow>().ToList();
            var others = rows.Take(at).Concat(rows.Skip(at + n)).ToList();
            var templateOthers = templateRows.Take(first).Concat(templateRows.Skip(first + count)).ToList();
            Assert.Equal(templateOthers.Count, others.Count);
            for (var r = 0; r < others.Count; r++)
            {
                Assert.Equal(templateOthers[r].TableRowProperties?.OuterXml, others[r].TableRowProperties?.OuterXml);
                var cells = others[r].Descendants<TableCell>().ToList();
                var templateCells = templateOthers[r].Descendants<TableCell>().ToList();
                Assert.Equal(templateCells.Count, cells.Count);
                for (var c = 0; c < cells.Count; c++)
                {
                    if (CellText(templateCells[c]).Trim().Length > 1)
                    {
                        Assert.Equal(CellText(templateCells[c]), CellText(cells[c]));
                    }
                }
            }

            // The music rows look like the template's
            foreach (var row in rows.Skip(at).Take(n))
            {
                Assert.Equal(templateRows[first + 1].TableRowProperties!.OuterXml, row.TableRowProperties!.OuterXml.Replace("495", "465", StringComparison.Ordinal));
            }
        }
    }

    /// <summary>
    /// A replaced template is trimmed and extended the same way: one with more empty music rows than fit on a page, or
    /// with fewer than eight.
    /// </summary>
    [Theory]
    [InlineData(14, 3, 8)]
    [InlineData(14, 11, 11)]
    [InlineData(5, 3, 8)]
    [InlineData(5, 11, 11)]
    public void AReplacedTemplateWithMoreOrFewerMusicRowsIsTrimmedTheSameWay(int templateRows, int lines, int musicRows)
    {
        using var template = ChangedTemplate(table =>
        {
            var (first, count) = MusicRange(table);
            var rows = table.Elements<TableRow>().ToList();
            for (var i = count; i < templateRows; i++)
            {
                rows[first + count - 1].InsertAfterSelf((TableRow)rows[first].CloneNode(true));
            }

            foreach (var row in rows.Skip(first + templateRows).Take(count - templateRows))
            {
                row.Remove();
            }
        });
        Assert.Equal(templateRows, MusicRange(Tables(template.ToArray())[0]).Count);
        template.Position = 0;
        using var output = new MemoryStream();

        Assert.Empty(new DocxExporter().Export(MakeDcp(lines), output, template).MissingLabels);

        var tables = Tables(output.ToArray());
        Assert.Equal(musicRows, tables.Sum(t => MusicRows(t).Count));
        Assert.All(tables, t => Assert.InRange(MusicRows(t).Count, 1, 8));
        Assert.Equal(Enumerable.Range(1, musicRows).Select(i => i.ToString(CultureInfo.InvariantCulture)), tables.SelectMany(MusicRows).Select(r => r[0]));
        Assert.Equal(MakeDcp(lines).Lines.Select(l => l.Titolo), tables.SelectMany(MusicRows).Select(r => r[3]).Where(t => t.Length > 0));
        Assert.Equal("Brigitte Rossi", After(RowsOf(tables[^1]), "Responsabile Rai"));
    }

    [Fact]
    public void EveryPageRepeatsTheHeader()
    {
        var tables = Tables(Export(MakeDcp(25)));
        Assert.Equal(4, tables.Count);
        foreach (var rows in tables.Select(RowsOf))
        {
            Assert.Equal(("Müller Produktionen GmbH", "05.01.2026"), (rows[1][0], rows[1][2]));
            Assert.Contains("PROG. L. TED.", rows[1][1], StringComparison.Ordinal);
            Assert.Equal("Pensieri sul silenzio", After(rows, "Titolo italiano"));
            Assert.Equal("Gedanken über Stille", After(rows, "Titolo originale"));
            Assert.Equal(("9016", "996851", "7"), (After(rows, "Uorg"), After(rows, "Matricola"), After(rows, "Puntata n.")));
            Assert.Equal("Brigitte Rossi", After(rows, "Responsabile Rai"));
        }
    }

    [Fact]
    public void FurtherPagesStartOnANewPageAndIdsStayUnique()
    {
        using var doc = WordprocessingDocument.Open(new MemoryStream(Export(MakeDcp(25))), false);
        var body = doc.MainDocumentPart!.Document!.Body!;

        var breaks = body.Elements<Paragraph>().Count(p => p.ParagraphProperties?.PageBreakBefore is not null);
        Assert.Equal(3, breaks);

        var sdtIds = body.Descendants<SdtId>().Select(i => i.Val!.Value).ToList();
        Assert.Equal(sdtIds.Count, sdtIds.Distinct().Count());
        var paraIds = body.Descendants<Paragraph>().Select(p => p.ParagraphId?.Value)
            .Concat(body.Descendants<TableRow>().Select(r => r.ParagraphId?.Value)).Where(v => v != null).ToList();
        Assert.Equal(paraIds.Count, paraIds.Distinct().Count());
    }

    [Fact]
    public void HeaderValuesAndLineCells()
    {
        var t = Tables(Export(MakeDcp(3)))[0];
        var rows = RowsOf(t);

        Assert.Equal("Müller Produktionen GmbH", rows[1][0]);
        Assert.Contains("BZ/16", rows[1][1]);
        Assert.Contains("PROG. L. TED.", rows[1][1]);
        Assert.Equal("05.01.2026", rows[1][2]);

        string After(string label)
        {
            var row = rows.First(r => r.Any(c => Norm(c) == Norm(label)));
            return row[row.FindIndex(c => Norm(c) == Norm(label)) + 1];
        }

        Assert.Equal("Pensieri sul silenzio", After(rows.SelectMany(r => r).First(x => x.StartsWith("Titolo italiano", StringComparison.Ordinal))));
        Assert.Equal("7", After("in n."));
        Assert.Equal("01:02:03", After("puntate della durata di"));
        Assert.Equal("Gedanken über Stille", After(rows.SelectMany(r => r).First(x => x.StartsWith("Titolo originale", StringComparison.Ordinal))));
        Assert.Equal("Süße Träume", After(rows.SelectMany(r => r).First(x => x.StartsWith("Sottotitolo", StringComparison.Ordinal))));
        Assert.Equal("01:02:03", After("Durata puntata"));
        Assert.Equal("12/00", After("Contratto n."));
        Assert.Equal("03.12.2025", After("del"));
        Assert.Equal("9016", After("Uorg"));
        Assert.Equal("996851", After("Matricola"));
        Assert.Equal("7", After("Puntata n."));
        Assert.Equal("Anna Öttl", After(rows.SelectMany(r => r).First(x => x.StartsWith("Nominativo Fornitore", StringComparison.Ordinal))));
        Assert.Equal("Brigitte Rossi", After(rows.SelectMany(r => r).First(x => x.StartsWith("Responsabile Rai", StringComparison.Ordinal))));
        Assert.Equal("Karl Größer", After(rows.SelectMany(r => r).First(x => x.Contains("legale rappresentante"))));

        var line = MusicRows(t)[1];
        Assert.Equal(["2", "ML", "SF", "Täg Ölé 002", "Jörg Weiß, Ann Lee", "Band Ä", "00:01:02", "Sonoton SCD 2", "Sonoton"], line);
    }

    [Fact]
    public void EmptyNumbersAndDatesStayEmptyAndUnknownSedePrintsItsCode()
    {
        var dcp = MakeDcp(1);
        dcp.Puntata = null;
        dcp.Uorg = null;
        dcp.Matricola = null;
        dcp.DataContratto = null;
        dcp.Sede = "XX/99";
        dcp.Lines[0].Edizione = "Own Publisher";
        var rows = RowsOf(Tables(Export(dcp))[0]);

        Assert.Equal("XX/99", rows[1][1]);
        var uorg = rows.First(r => r.Any(c => c.Trim() == "Uorg"));
        Assert.Equal("", uorg[uorg.FindIndex(c => c.Trim() == "Uorg") + 1]);
        var del = rows.First(r => r.Any(c => c.Trim() == "del"));
        Assert.Equal("", del[del.FindIndex(c => c.Trim() == "del") + 1]);
        Assert.Equal("Own Publisher", MusicRows(Tables(Export(dcp))[0])[0][8]);
    }

    [Theory]
    [InlineData(0, false, true)]
    [InlineData(3, true, false)]
    [InlineData(11, true, false)]
    public void Checkboxes(int lines, bool musical, bool none)
    {
        using var doc = WordprocessingDocument.Open(new MemoryStream(Export(MakeDcp(lines))), false);
        foreach (var table in doc.MainDocumentPart!.Document!.Body!.Elements<Table>())
        {
            bool State(string label)
            {
                var row = table.Elements<TableRow>().First(r => r.Descendants<TableCell>().Any(c => CellText(c).StartsWith(label, StringComparison.Ordinal)));
                var sdt = row.Elements<SdtCell>().First(s => CellText(s.Descendants<TableCell>().First()) is "☒" or "☐"
                    && s.PreviousSibling<OpenXmlElement>() is TableCell prev && CellText(prev).StartsWith(label, StringComparison.Ordinal));
                var on = sdt.SdtProperties!.Descendants<DocumentFormat.OpenXml.Office2010.Word.Checked>().Single().Val!.Value == DocumentFormat.OpenXml.Office2010.Word.OnOffValues.One;
                Assert.Equal(on ? "☒" : "☐", CellText(sdt.Descendants<TableCell>().Single()));
                return on;
            }

            Assert.Equal(musical, State("Opere musicali"));
            Assert.Equal(none, State("Nessuna opera dell"));
            Assert.False(State("Opere filmate"));
            Assert.False(State("Altre opere"));
        }
    }

    [Fact]
    public void NoSampleDataOfTheTemplateIsLeft()
    {
        var bytes = Export(new Dcp());
        using var doc = WordprocessingDocument.Open(new MemoryStream(bytes), false);
        var xml = doc.MainDocumentPart!.Document!.OuterXml;
        foreach (var w in new[] { "Penn", "Margesin", "Gedanken zur", "BARREN", "Montgomery", "9016", "996851" })
        {
            Assert.DoesNotContain(w, xml);
        }

        Assert.Empty(doc.MainDocumentPart.ImageParts);

        // Headers, footers, document properties (author, company), custom XML: every XML part of the package
        foreach (var part in doc.GetAllParts().Where(p => p.ContentType.EndsWith("xml", StringComparison.Ordinal)))
        {
            using var reader = new StreamReader(part.GetStream());
            var text = reader.ReadToEnd();
            foreach (var name in new[] { "Penn", "Margesin" })
            {
                Assert.False(text.Contains(name, StringComparison.OrdinalIgnoreCase), $"{part.Uri} contains {name}");
            }
        }

        Assert.Equal("", doc.PackageProperties.Creator ?? "");
        Assert.Equal("", doc.PackageProperties.LastModifiedBy ?? "");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(11)]
    [InlineData(25)]
    public void DocumentHasNoValidationErrorsBeyondTheTemplate(int lines)
    {
        var validator = new OpenXmlValidator(FileFormatVersions.Office2019);
        using var templateDoc = WordprocessingDocument.Open(new MemoryStream(BuiltInTemplate()), false);
        var known = validator.Validate(templateDoc, TestContext.Current.CancellationToken).Select(Where).ToHashSet();

        using var doc = WordprocessingDocument.Open(new MemoryStream(Export(MakeDcp(lines))), false);
        var fresh = validator.Validate(doc, TestContext.Current.CancellationToken).Select(Where).Where(e => !known.Contains(e)).ToList();
        Assert.Empty(fresh);
    }

    /// <summary>
    /// An error by its text and its place. The page number is left out of the place: every page is a copy of the
    /// template's form, so the template's own errors repeat on each one.
    /// </summary>
    private static string Where(ValidationErrorInfo error) =>
        error.Description + " at " + BodyChild().Replace(error.Path?.XPath ?? "", "/w:body[1]/*");

    [GeneratedRegex(@"/w:body\[1\]/w:(tbl|p)\[\d+\]", RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex BodyChild();

    /// <summary>
    /// Tag text can hold control characters (U+0001..U+001F) or half an emoji, which XML forbids. Saving used to throw an
    /// exception the app doesn't catch; they become spaces and the replacement character.
    /// </summary>
    [Fact]
    public void ControlCharactersInValuesDontBreakTheDocument()
    {
        var dcp = MakeDcp(1);
        dcp.TitoloItaliano = "A\u0001B";
        dcp.Sottotitolo = "half \uD83D emoji, whole \uD83D\uDE00";
        dcp.Lines[0].Esecutori = "x\u000Bz\ty";
        dcp.Lines[0].Titolo = "line\r\nbreak";

        var bytes = Export(dcp);

        var rows = RowsOf(Tables(bytes)[0]);
        Assert.Equal("A B", After(rows, "Titolo italiano"));
        Assert.Equal("half \uFFFD emoji, whole \uD83D\uDE00", After(rows, "Sottotitolo"));
        Assert.Equal(("line break", "x z y"), (MusicRows(Tables(bytes)[0])[0][3], MusicRows(Tables(bytes)[0])[0][5]));

        var validator = new OpenXmlValidator(FileFormatVersions.Office2019);
        using var templateDoc = WordprocessingDocument.Open(new MemoryStream(BuiltInTemplate()), false);
        var known = validator.Validate(templateDoc, TestContext.Current.CancellationToken).Select(Where).ToHashSet();
        using var doc = WordprocessingDocument.Open(new MemoryStream(bytes), false);
        var fresh = validator.Validate(doc, TestContext.Current.CancellationToken).Select(Where).Where(e => !known.Contains(e)).ToList();
        Assert.Empty(fresh);
    }

    [Fact]
    public void DurationsKeepTheirHours()
    {
        Assert.Equal("01:02:03", DocxExporter.FormatDuration(new TimeSpan(1, 2, 3)));
        Assert.Equal("26:00:00", DocxExporter.FormatDuration(TimeSpan.FromHours(26)));
        Assert.Equal("00:03:41", DocxExporter.FormatDuration(TimeSpan.FromSeconds(221)));
    }

    [Fact]
    public void ValuesThatLookLikeLabelsAreNotTakenForLabels()
    {
        var dcp = MakeDcp(1);
        dcp.TitoloItaliano = "del";
        dcp.TitoloOriginale = "Uorg";
        dcp.Sottotitolo = "Matricola";
        dcp.NumeroContratto = "Puntata n.";
        var rows = RowsOf(Tables(Export(dcp))[0]);

        string AfterLabel(string label, string rowWith)
        {
            var row = rows.Select(r => r.Select(c => c.Trim()).ToList()).First(r => r.Contains(rowWith) && r.Contains(label));
            return row[row.LastIndexOf(label) + 1];
        }

        Assert.Equal("03.12.2025", AfterLabel("del", "Contratto n."));
        Assert.Equal("9016", AfterLabel("Uorg", "Matricola"));
        Assert.Equal("996851", AfterLabel("Matricola", "Uorg"));
        Assert.Equal("7", AfterLabel("Puntata n.", "Uorg"));
    }

    [Fact]
    public void AMissingLabelIsNotedAndOnlyTheMusicRowsAreIndispensable()
    {
        var table = new Table(new TableRow(new TableCell(new Paragraph(new Run(new Text("Something else"))))));
        var form = new FormTable(table);

        Assert.False(form.SetAfter("Uorg", "1", LabelMatch.Exact));
        Assert.False(form.SetBelow("Num. Pag.", "1"));
        Assert.False(form.SetCheckbox("Opere musicali", true));
        Assert.Equal(["Uorg", "Num. Pag.", "Opere musicali"], form.Missing);
        Assert.Contains("N. progr.", Assert.Throws<ExportException>(() => form.FindRow("N. progr.", LabelMatch.StartsWith)).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ExporterMetadata()
    {
        var e = new DocxExporter();
        Assert.Same(DocumentCatalog.DcpForm, e.Document);
        Assert.Equal(".docx", e.FileExtension);
    }

    /// <summary>
    /// Cells are found by their label, not their position: a reworked template with moved rows, an extra row and other
    /// column spans is filled correctly.
    /// </summary>
    [Fact]
    public void AReworkedTemplateIsFilledByLabel()
    {
        using var template = ChangedTemplate(table =>
        {
            // Sottotitolo above Titolo originale
            var originale = RowWith(table, "Titolo originale");
            var sottotitolo = RowWith(table, "Sottotitolo");
            sottotitolo.Remove();
            table.InsertBefore(sottotitolo, originale);

            // An empty row above the music rows
            table.InsertBefore(new TableRow(new TableCell(new Paragraph())), RowWith(table, "N. progr."));

            // The value row under the first labels split differently: Fornitore's 13 columns as 6 + 7. Direzione's value
            // is then the third cell of that row, not the second.
            var values = table.Elements<TableRow>().ElementAt(1);
            var first = values.Elements<TableCell>().First();
            first.TableCellProperties!.GridSpan = new GridSpan { Val = 6 };
            values.InsertAfter(new TableCell(new TableCellProperties(new GridSpan { Val = 7 }), new Paragraph()), first);
        });
        var dcp = MakeDcp(3);
        using var output = new MemoryStream();

        Assert.Empty(new DocxExporter().Export(dcp, output, template).MissingLabels);

        var rows = RowsOf(Tables(output.ToArray())[0]);
        Assert.Equal(["Müller Produktionen GmbH", ""], rows[1][..2]);
        Assert.Contains("PROG. L. TED.", rows[1][2], StringComparison.Ordinal);
        Assert.Equal("05.01.2026", rows[1][3]);
        Assert.Equal("Gedanken über Stille", After(rows, "Titolo originale"));
        Assert.Equal("Süße Träume", After(rows, "Sottotitolo"));
        Assert.Equal("01:02:03", After(rows, "Durata puntata"));
        var music = MusicRows(Tables(output.ToArray())[0]);
        Assert.Equal(["1", "ML", "SF", "Täg Ölé 001"], music[0][..4]);
        Assert.Equal(["4", "", "", ""], music[3][..4]);
    }

    /// <summary>
    /// A user's template that lacks a label (here "Uorg", renamed): the rest of the form is filled, and the label is
    /// named once, however many pages repeat the form, so the app can say which value is not in the document.
    /// </summary>
    [Fact]
    public void ATemplateWithoutALabelIsFilledAndNamesTheLabel()
    {
        using var template = ChangedTemplate(table =>
        {
            var uorg = table.Descendants<TableCell>().First(c => Norm(c.InnerText) == "Uorg");
            uorg.Descendants<Text>().First().Text = "Codice";
        });
        using var output = new MemoryStream();

        var result = new DocxExporter().Export(MakeDcp(25), output, template);

        Assert.Equal(["Uorg"], result.MissingLabels);
        var tables = Tables(output.ToArray());
        Assert.Equal(4, tables.Count);
        var rows = RowsOf(tables[0]);
        Assert.Equal("996851", After(rows, "Matricola"));
        Assert.Equal("Pensieri sul silenzio", After(rows, "Titolo italiano"));
        Assert.Equal("Täg Ölé 025", MusicRows(tables[3])[0][3]);
        Assert.DoesNotContain("9016", string.Concat(rows.SelectMany(r => r)), StringComparison.Ordinal);
    }

    /// <summary>A template without the music rows is no music list (Allegato B): refused, naming what it lacks.</summary>
    [Fact]
    public void ATemplateWithoutMusicRowsIsRefused()
    {
        using var template = ChangedTemplate(table =>
        {
            foreach (var text in RowWith(table, "N. progr.").Descendants<Text>())
            {
                text.Text = "";
            }
        });

        var ex = Assert.Throws<ExportException>(() => new DocxExporter().Export(MakeDcp(1), new MemoryStream(), template));
        Assert.Contains("\"N. progr.\"", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AReplacementTemplateIsFilledAndAFileThatIsNoWordDocumentIsRefused()
    {
        var dcp = MakeDcp(3);
        using (var template = typeof(DocxExporter).Assembly.GetManifestResourceStream("DcpTool.Export.dcp-template.docx")!)
        using (var output = new MemoryStream())
        {
            new DocxExporter().Export(dcp, output, template);
            var replaced = Tables(output.ToArray());
            var builtIn = Tables(Export(dcp));
            Assert.Equal(builtIn.Count, replaced.Count);
            Assert.Equal(MusicRows(builtIn[0]), MusicRows(replaced[0]));
        }

        using var notWord = new MemoryStream("this is not a Word document"u8.ToArray());
        Assert.Throws<ExportException>(() => new DocxExporter().Export(dcp, new MemoryStream(), notWord));
    }

    /// <summary>
    /// Card "test editing document templates": a template the user changed in Word (here a row of their own above the
    /// form's header and another font for the title) is the one that is filled, not the built-in one.
    /// </summary>
    [Fact]
    public void TheUsersEditedTemplateIsTheOneThatIsFilled()
    {
        using var template = ChangedTemplate(table =>
        {
            table.InsertBefore(new TableRow(new TableCell(new Paragraph(new Run(new Text("Produktion: Müller"))))), table.Elements<TableRow>().First());
        });
        using var output = new MemoryStream();

        new DocxExporter().Export(MakeDcp(2), output, template);

        var rows = RowsOf(Tables(output.ToArray())[0]);
        Assert.Equal("Produktion: Müller", rows[0][0]);
        Assert.Equal("Müller Produktionen GmbH", rows[2][0]);
        Assert.Equal("Pensieri sul silenzio", After(rows, "Titolo italiano"));
    }
}
