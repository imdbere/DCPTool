using System.Globalization;
using System.Text.RegularExpressions;
using DcpTool.Core.Export;
using DcpTool.Core.Model;
using DcpTool.Tests.Shared;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using DocumentFormat.OpenXml.Wordprocessing;
using Xunit;

namespace DcpTool.Export.Tests;

/// <summary>
/// Milestone 3: the Abnahmeprotokoll, filled by label from its description (<see cref="DocumentCatalog.Abnahmeprotokoll"/>)
/// into the built-in template or the user's own.
/// </summary>
public partial class AbnahmeprotokollTests
{
    private static readonly DateTimeOffset ExportTime = new(2026, 12, 2, 10, 30, 0, TimeSpan.Zero);

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private static LabelDocumentExporter Exporter() =>
        (LabelDocumentExporter)DocumentExporters.CreateDefault(new FixedTime(ExportTime)).Single(e => e.Document == DocumentCatalog.Abnahmeprotokoll);

    private static Dcp Episode() => new()
    {
        TitoloItaliano = "Kinderwelt",
        Puntata = 7,
        DataTrasmissione = new DateOnly(2026, 11, 24),
        Durata = new TimeSpan(0, 28, 11),
        DocumentFields = new(StringComparer.Ordinal)
        {
            ["abnahme.untertitel-vor"] = "Das Magazin",
            ["abnahme.text"] = "Anna Muster",
            ["abnahme.regie"] = "Jean de la Tour",
            ["abnahme.produktion"] = "Beispiel Film",
            ["abnahme.trailer"] = DocumentField.Yes,
            ["abnahme.sprecher"] = "Anna Muster, Karl Muster",
            ["abnahme.redaktion"] = "Maria Beispiel",
        },
    };

    private static byte[] Export(Dcp dcp, Stream? template = null) => Export(dcp, out _, template);

    private static byte[] Export(Dcp dcp, out DocumentExportResult result, Stream? template = null)
    {
        using var output = new MemoryStream();
        result = Exporter().Export(dcp, output, template);
        return output.ToArray();
    }

    private static byte[] BuiltInTemplate()
    {
        using var template = typeof(DocxExporter).Assembly.GetManifestResourceStream(DocumentExporters.AbnahmeprotokollTemplate)!;
        using var bytes = new MemoryStream();
        template.CopyTo(bytes);
        return bytes.ToArray();
    }

    /// <summary>The built-in template, changed by <paramref name="change"/> on its body.</summary>
    private static MemoryStream ChangedTemplate(Action<Body> change)
    {
        var stream = new MemoryStream();
        stream.Write(BuiltInTemplate());
        using (var doc = WordprocessingDocument.Open(stream, true))
        {
            change(doc.MainDocumentPart!.Document!.Body!);
        }

        stream.Position = 0;
        return stream;
    }

    private static TableRow RowOf(Body body, string label) =>
        body.Descendants<TableRow>().First(r => r.Elements<TableCell>().First().InnerText.Trim() == label);

    /// <summary>Gives the row's label cell another text, as the user would type it over.</summary>
    private static void Relabel(Body body, string label, string text)
    {
        var texts = RowOf(body, label).Elements<TableCell>().First().Descendants<Text>().ToList();
        texts[0].Text = text;
        foreach (var rest in texts.Skip(1))
        {
            rest.Remove();
        }
    }

    /// <summary>Label → the text of the cell after it, for every row of the form table, and the date line at the bottom.</summary>
    private static Dictionary<string, string> Values(byte[] docx)
    {
        using var doc = WordprocessingDocument.Open(new MemoryStream(docx), false);
        return Values(doc.MainDocumentPart!.Document!.Body!);
    }

    private static Dictionary<string, string> Values(Body body)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var row in body.Elements<Table>().Last().Elements<TableRow>())
        {
            var cells = row.Elements<TableCell>().ToList();
            values[cells[0].InnerText.Trim()] = cells[1].InnerText.Trim();
        }

        values["Bozen, am"] = body.Elements<Paragraph>().Single(p => p.InnerText.StartsWith("Bozen, am", StringComparison.Ordinal)).InnerText;
        return values;
    }

    [Fact]
    public void EveryFieldIsFilled()
    {
        var values = Values(Export(Episode(), out var result));

        Assert.Empty(result.MissingLabels);
        Assert.Equal(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["TITEL"] = "Kinderwelt",
            ["UNTERTITEL"] = "Das Magazin pt. 07/2026",
            ["DAUER"] = "28‘11“",
            ["TEXT"] = "Anna Muster",
            ["REGIE"] = "Jean de la Tour",
            ["PRODUKTION/JAHR"] = "Beispiel Film   2026",
            ["TRAILER"] = "Ja",
            ["SPRECHER"] = "Anna Muster, Karl Muster",
            ["ORIGINALTÖNE"] = "",
            ["SENDUNGEN"] = "24.11.2026",
            ["REDAKTION"] = "Maria Beispiel",
            ["PRESSETEXT"] = "",
            ["Bozen, am"] = "Bozen, am 02.12.2026",
        }, values);
    }

    [Fact]
    public void AnEnteredTitelAndAnUntickedTrailer()
    {
        var dcp = Episode();
        dcp.DocumentFields["abnahme.titel"] = "Kinderwelt Spezial";
        dcp.DocumentFields.Remove("abnahme.trailer");

        var values = Values(Export(dcp));

        Assert.Equal(("Kinderwelt Spezial", "Nein"), (values["TITEL"], values["TRAILER"]));
    }

    /// <summary>The value takes the look of the template's cell: the Titel in bold Arial, 14 pt in the built-in template.</summary>
    [Fact]
    public void AValueKeepsTheLookOfItsCell()
    {
        using var doc = WordprocessingDocument.Open(new MemoryStream(Export(Episode())), false);
        var titel = RowOf(doc.MainDocumentPart!.Document!.Body!, "TITEL").Elements<TableCell>().ElementAt(1);

        var run = Assert.Single(titel.Descendants<Run>());
        Assert.Equal("Kinderwelt", run.InnerText);
        Assert.NotNull(run.RunProperties?.Bold);
        Assert.Equal("Arial", run.RunProperties?.RunFonts?.Ascii?.Value);
        Assert.Equal("28", run.RunProperties?.FontSize?.Val?.Value);
        Assert.Single(titel.Elements<Paragraph>());
    }

    [Fact]
    public void TheBuiltInTemplateHasEmptyValuesAndNoAuthor()
    {
        using var doc = WordprocessingDocument.Open(new MemoryStream(BuiltInTemplate()), false);
        var values = Values(doc.MainDocumentPart!.Document!.Body!);

        Assert.Equal(["TITEL", "UNTERTITEL", "DAUER", "TEXT", "REGIE", "PRODUKTION/JAHR", "TRAILER", "SPRECHER", "ORIGINALTÖNE", "SENDUNGEN", "REDAKTION", "PRESSETEXT", "Bozen, am"],
            values.Keys);
        Assert.All(values.Where(v => v.Key != "Bozen, am"), v => Assert.Equal("", v.Value));
        Assert.Equal("Bozen, am ", values["Bozen, am"]);

        // Every cell of the form table that is not a label is empty
        var form = doc.MainDocumentPart.Document.Body!.Elements<Table>().Last();
        Assert.All(form.Elements<TableRow>().SelectMany(r => r.Elements<TableCell>().Skip(1)), c => Assert.Equal("", c.InnerText));

        Assert.Equal("", doc.PackageProperties.Creator ?? "");
        Assert.Equal("", doc.PackageProperties.LastModifiedBy ?? "");
        Assert.Equal("", doc.PackageProperties.Title ?? "");
    }

    [Fact]
    public void DocumentHasNoValidationErrorsBeyondTheTemplate()
    {
        var validator = new OpenXmlValidator(FileFormatVersions.Office2019);
        using var templateDoc = WordprocessingDocument.Open(new MemoryStream(BuiltInTemplate()), false);
        var known = validator.Validate(templateDoc, TestContext.Current.CancellationToken).Select(Where).ToHashSet();

        var dcp = Episode();
        dcp.DocumentFields["abnahme.sprecher"] = "Anna\u0001 Muster, half \uD83D emoji";
        using var doc = WordprocessingDocument.Open(new MemoryStream(Export(dcp)), false);
        var fresh = validator.Validate(doc, TestContext.Current.CancellationToken).Select(Where).Where(e => !known.Contains(e)).ToList();
        Assert.Empty(fresh);
    }

    private static string Where(ValidationErrorInfo error) => error.Description + " at " + error.Path?.XPath;

    /// <summary>A value that reads like a label (a Titel "Text") is not taken for one.</summary>
    [Fact]
    public void ValuesThatLookLikeLabelsAreNotTakenForLabels()
    {
        var dcp = Episode();
        dcp.DocumentFields["abnahme.titel"] = "Text";
        dcp.DocumentFields["abnahme.regie"] = "Sprecher";

        var values = Values(Export(dcp));

        Assert.Equal(("Text", "Anna Muster", "Sprecher", "Anna Muster, Karl Muster"), (values["TITEL"], values["TEXT"], values["REGIE"], values["SPRECHER"]));
    }

    // ---------------------------------------------------------------- the user's template (card "test editing document templates")

    /// <summary>
    /// A template the user edited in Word: other label spellings ("Regie:", "Produktion / Jahr"), a row of their own and a
    /// value cell in another font. Labels are found as written there, and the value takes that cell's font.
    /// </summary>
    [Fact]
    public void TheUsersEditedTemplateIsTheOneThatIsFilled()
    {
        using var template = ChangedTemplate(body =>
        {
            Relabel(body, "REGIE", "Regie:");
            Relabel(body, "PRODUKTION/JAHR", "Produktion / Jahr");
            var redaktion = RowOf(body, "REDAKTION");
            redaktion.Parent!.InsertBefore(new TableRow(new TableCell(new Paragraph(new Run(new Text("KAMERA")))), new TableCell(new Paragraph())), redaktion);
            var titel = RowOf(body, "TITEL").Elements<TableCell>().ElementAt(1).Descendants<RunProperties>().First();
            titel.RunFonts = new RunFonts { Ascii = "Verdana", HighAnsi = "Verdana" };
        });

        var bytes = Export(Episode(), out var result, template);

        Assert.Empty(result.MissingLabels);
        var values = Values(bytes);
        Assert.Equal(("Jean de la Tour", "Beispiel Film   2026", "", "Maria Beispiel"),
            (values["Regie:"], values["Produktion / Jahr"], values["KAMERA"], values["REDAKTION"]));
        using var doc = WordprocessingDocument.Open(new MemoryStream(bytes), false);
        var titel = RowOf(doc.MainDocumentPart!.Document!.Body!, "TITEL").Elements<TableCell>().ElementAt(1);
        Assert.Equal("Verdana", titel.Descendants<Run>().Single().RunProperties?.RunFonts?.Ascii?.Value);
    }

    /// <summary>A template the user saved from a filled-in Abnahmeprotokoll: its old values are replaced, not added to.</summary>
    [Fact]
    public void AFilledInDocumentAsTemplateGetsTheNewValues()
    {
        using var filled = new MemoryStream(Export(Episode()));
        var dcp = Episode();
        dcp.Puntata = 8;
        dcp.DocumentFields["abnahme.sprecher"] = "Karl Muster";

        var values = Values(Export(dcp, filled));

        Assert.Equal(("Das Magazin pt. 08/2026", "Karl Muster", "Bozen, am 02.12.2026"), (values["UNTERTITEL"], values["SPRECHER"], values["Bozen, am"]));
    }

    [Fact]
    public void ATemplateWithoutALabelIsFilledAndNamesTheLabel()
    {
        using var template = ChangedTemplate(body =>
        {
            RowOf(body, "SPRECHER").Remove();
            body.Elements<Paragraph>().Single(p => p.InnerText.StartsWith("Bozen", StringComparison.Ordinal)).Remove();
        });

        var values = Values2(Export(Episode(), out var result, template));

        Assert.Equal(["SPRECHER", "Bozen, am"], result.MissingLabels);
        Assert.False(values.ContainsKey("SPRECHER"));
        Assert.Equal(("Jean de la Tour", "Maria Beispiel"), (values["REGIE"], values["REDAKTION"]));
    }

    // The form table only, for a template without the date line
    private static Dictionary<string, string> Values2(byte[] docx)
    {
        using var doc = WordprocessingDocument.Open(new MemoryStream(docx), false);
        return doc.MainDocumentPart!.Document!.Body!.Elements<Table>().Last().Elements<TableRow>()
            .ToDictionary(r => r.Elements<TableCell>().First().InnerText.Trim(), r => r.Elements<TableCell>().ElementAt(1).InnerText.Trim(), StringComparer.Ordinal);
    }

    /// <summary>Another document (here the music list) or a file that is no Word document is refused: none of the labels.</summary>
    [Fact]
    public void ADocumentThatIsNotAnAbnahmeprotokollIsRefused()
    {
        using var allegatoB = typeof(DocxExporter).Assembly.GetManifestResourceStream("DcpTool.Export.dcp-template.docx")!;
        var ex = Assert.Throws<ExportException>(() => Exporter().Export(Episode(), new MemoryStream(), allegatoB));
        Assert.Contains("TITEL", ex.Message, StringComparison.Ordinal);

        using var notWord = new MemoryStream("this is not a Word document"u8.ToArray());
        Assert.Throws<ExportException>(() => Exporter().Export(Episode(), new MemoryStream(), notWord));
    }

    // ---------------------------------------------------------------- the hand-made samples (local only)

    [GeneratedRegex(@"^(?<vor>.*?)\s*pt\.\s*(?<puntata>\d+)/(?<jahr>\d{4})$", RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex UntertitelPattern();

    [GeneratedRegex(@"^(?<min>\d+)‘(?<sec>\d{2})“$", RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex DauerPattern();

    /// <summary>
    /// The Abnahmeprotokolle made by hand (TestingEquipment/Documents, not in the repository: they name people), SportZeit
    /// 18 and ZIPP TV 32. A DCP with the sample's own data, exported, gives every value cell of the sample; only Pressetext
    /// and Originaltöne are left to the user. Episode, date and Durata come from the sample's Untertitel, Sendungen and
    /// Dauer, so the derived values are checked against the hand-made ones.
    /// </summary>
    [Fact]
    [Trait("Category", TestPaths.LocalSamples)]
    public void TheHandMadeSamplesComeOutTheSame()
    {
        var files = Directory.GetFiles(TestPaths.LocalSamplesFolder("Documents"), "Abnahmeprotokoll*.docx");
        if (files.Length == 0)
        {
            Assert.Skip("No Abnahmeprotokoll in the samples folder");
        }

        foreach (var file in files)
        {
            ComesOutTheSame(file);
        }
    }

    /// <summary>Reads a sample also while it is open in Word or LibreOffice, which keep it open for writing.</summary>
    private static byte[] ReadShared(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var copy = new MemoryStream();
        file.CopyTo(copy);
        return copy.ToArray();
    }

    private static void ComesOutTheSame(string path)
    {
        var sample = Values(ReadShared(path));
        var untertitel = UntertitelPattern().Match(sample["UNTERTITEL"]);
        var dauer = DauerPattern().Match(sample["DAUER"]);
        var jahr = untertitel.Groups["jahr"].Value;
        Assert.True(untertitel.Success && dauer.Success && sample["PRODUKTION/JAHR"].EndsWith(jahr, StringComparison.Ordinal), string.Join("; ", sample));

        var dcp = new Dcp
        {
            TitoloItaliano = sample["TITEL"],
            Puntata = int.Parse(untertitel.Groups["puntata"].Value, CultureInfo.InvariantCulture),
            DataTrasmissione = DateOnly.ParseExact(sample["SENDUNGEN"], "dd.MM.yyyy", CultureInfo.InvariantCulture),
            Durata = new TimeSpan(0, int.Parse(dauer.Groups["min"].Value, CultureInfo.InvariantCulture), int.Parse(dauer.Groups["sec"].Value, CultureInfo.InvariantCulture)),
        };
        void Enter(string key, string value) => DocumentCatalog.Abnahmeprotokoll.Fields.Single(f => f.Key == "abnahme." + key).Set(dcp, value);
        Enter("untertitel-vor", untertitel.Groups["vor"].Value);
        Enter("text", sample["TEXT"]);
        Enter("regie", sample["REGIE"]);
        Enter("produktion", sample["PRODUKTION/JAHR"][..^jahr.Length]);
        Enter("trailer", sample["TRAILER"] == "Ja" ? DocumentField.Yes : "");
        Enter("sprecher", sample["SPRECHER"]);
        Enter("redaktion", sample["REDAKTION"]);

        var exported = Values(Export(dcp, out var result));

        Assert.Empty(result.MissingLabels);
        var name = Path.GetFileName(path);
        foreach (var (label, value) in sample.Where(v => v.Key is not ("PRESSETEXT" or "ORIGINALTÖNE" or "Bozen, am")))
        {
            Assert.True(value == exported[label], $"{name}, {label}: the sample has \"{value}\", the export \"{exported[label]}\"");
        }

        // The samples leave the date to the pen; the export writes the day it was made
        Assert.Equal("Bozen, am", sample["Bozen, am"].Trim());
        Assert.Equal("Bozen, am 02.12.2026", exported["Bozen, am"]);
        Assert.Equal(("", ""), (exported["PRESSETEXT"], exported["ORIGINALTÖNE"]));
    }

    /// <summary>
    /// The built-in template was made from a sample with every value cell emptied: no name and no press text of the
    /// samples is in any part of it (document, properties, styles …). Checked against the samples themselves, so their
    /// names need not be written here: the names of the people and the production, and the press text's sentences.
    /// </summary>
    [Fact]
    [Trait("Category", TestPaths.LocalSamples)]
    public void NoValueOfTheSamplesIsInTheBuiltInTemplate()
    {
        var folder = TestPaths.LocalSamplesFolder("Documents");
        var words = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in Directory.GetFiles(folder, "Abnahmeprotokoll*.docx"))
        {
            using var stream = new MemoryStream(ReadShared(file));
            using var sample = WordprocessingDocument.Open(stream, false);
            var body = sample.MainDocumentPart!.Document!.Body!;
            foreach (var label in new[] { "TITEL", "TEXT", "REGIE", "PRODUKTION/JAHR", "SPRECHER", "REDAKTION" })
            {
                var value = RowOf(body, label).Elements<TableCell>().ElementAt(1).InnerText;
                words.UnionWith(Regex.Split(value, @"[^\p{L}]+", RegexOptions.None, TimeSpan.FromSeconds(1)).Where(w => w.Length >= 4));
            }

            var press = string.Concat(RowOf(body, "PRESSETEXT").Elements<TableCell>().Skip(1).Select(c => c.InnerText));
            words.UnionWith(press.Split('.', StringSplitOptions.TrimEntries).Where(s => s.Length >= 20));
            words.UnionWith((sample.PackageProperties.LastModifiedBy ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries));
        }

        Assert.True(words.Count > 10, string.Join(", ", words.Count));
        using var template = WordprocessingDocument.Open(new MemoryStream(BuiltInTemplate()), false);
        foreach (var part in template.GetAllParts().Where(p => p.ContentType.EndsWith("xml", StringComparison.Ordinal)))
        {
            using var reader = new StreamReader(part.GetStream());
            var text = reader.ReadToEnd();
            var found = words.Where(w => text.Contains(w, StringComparison.OrdinalIgnoreCase)).ToList();
            Assert.True(found.Count == 0, $"{part.Uri} contains {string.Join(", ", found)}");
        }

        Assert.DoesNotContain(words, w => (template.PackageProperties.Creator ?? "").Contains(w, StringComparison.OrdinalIgnoreCase));
    }
}
