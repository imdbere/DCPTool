using System.Globalization;
using System.IO.Compression;
using System.Security;
using System.Text;
using DcpTool.Core.Import;
using DcpTool.Tests.Shared;

namespace DcpTool.Sources.Tests;

/// <summary>How a test cue sheet stores its text.</summary>
public enum CueSheetStyle
{
    /// <summary>Inline strings, no styles: the simplest valid sheet.</summary>
    InlineStrings,

    /// <summary>
    /// Like Artlist's own files: a shared-strings table (with rich text runs and phonetic hints), the sheet found through
    /// the workbook's relationships, and a styles.xml with colours like "#A0A0A0" that strict Excel libraries refuse.
    /// </summary>
    Artlist,
}

internal static class TestSupport
{
    /// <summary>The licensed Artlist samples (local only, see <see cref="TestPaths.LocalSamplesFolder"/>).</summary>
    public static string SampleDir() => TestPaths.LocalSamplesFolder("Artlist Example");

    public static string[] SampleMp3s() =>
        Directory.GetFiles(SampleDir(), "*.mp3").OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToArray();

    public static AudioFile Audio(string path, string? title = null, string[]? performers = null, string[]? composers = null,
        string? album = null, string? copyright = null, double seconds = 180) =>
        new(path, new AudioTags
        {
            Title = title,
            Performers = performers ?? [],
            Composers = composers ?? [],
            Album = album,
            Copyright = copyright,
        }, TimeSpan.FromSeconds(seconds));

    /// <summary>Writes a cue sheet in Artlist's layout: sections in column A, headers next to them, records below.</summary>
    public static string WriteCueSheet(string dir, string fileName, string title, string artist, string writer = "Jane Doe",
        string duration = "3:00", string label = "Artlist Original", string upc = "123456", string publisher = "Pub Inc",
        CueSheetStyle style = CueSheetStyle.InlineStrings, string? secondWriter = null)
    {
        List<string[]> rows =
        [
            ["Album Info", "Label", "Album Title", "Album UPC"],
            ["", label, title, upc],
            ["Song Details", "Song Title", "Primary Artist/s (Remixer)", "Featured Artist/s", "ISRC", "ISWC", "Track Duration"],
            ["", title, artist, "N/A", "ISRC1", "N/A", duration],
            ["Publisher Info", "Publisher Name", "Publisher Pro Affiliation", "Publisher IPI"],
            ["", publisher, "BMI", "00000000001"],
            ["Writers", "Full Legal Name", "Role", "PRO Affiliation", "IPI", "Split"],
            ["", writer, "C", "BMI", "00000000002", "50%"],
        ];
        if (secondWriter is not null)
        {
            rows.Add(["", secondWriter, "CA", "GEMA", "00000000003", "50%"]);
        }

        rows.Add(["Public Domain Disclaimer"]);
        rows.Add(["", "No"]);

        var path = Path.Combine(dir, fileName);
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        void Add(string name, string content)
        {
            using var w = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false));
            w.Write(content);
        }

        const string Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        if (style == CueSheetStyle.InlineStrings)
        {
            Add("xl/workbook.xml", $"""<workbook xmlns="{Main}"><sheets><sheet name="s" sheetId="1"/></sheets></workbook>""");
            Add("xl/worksheets/sheet1.xml", Sheet(rows, (text, _) => $"""t="inlineStr"><is><t>{Escape(text)}</t></is>"""));
            return path;
        }

        // Every text once in the shared-strings table, referenced by index
        var shared = new List<string>();
        var sheet = Sheet(rows, (text, _) =>
        {
            var index = shared.IndexOf(text);
            if (index < 0)
            {
                index = shared.Count;
                shared.Add(text);
            }

            return $"""t="s"><v>{index}</v>""";
        });

        const string Rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        const string PackageRel = "http://schemas.openxmlformats.org/package/2006/relationships";
        Add("[Content_Types].xml", """
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="xml" ContentType="application/xml"/><Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/><Override PartName="/xl/worksheets/cue.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/><Override PartName="/xl/styles.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml"/><Override PartName="/xl/sharedStrings.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sharedStrings+xml"/></Types>
            """);
        Add("_rels/.rels", $"""<?xml version="1.0" encoding="UTF-8"?><Relationships xmlns="{PackageRel}"><Relationship Id="rId1" Type="{Rel}/officeDocument" Target="xl/workbook.xml"/></Relationships>""");
        // The sheet is not "sheet1.xml": the reader has to follow the relationship
        Add("xl/workbook.xml", $"""<?xml version="1.0" encoding="UTF-8"?><workbook xmlns="{Main}" xmlns:r="{Rel}"><sheets><sheet name="Cue Sheet" sheetId="1" r:id="rId7"/></sheets></workbook>""");
        Add("xl/_rels/workbook.xml.rels", $"""<?xml version="1.0" encoding="UTF-8"?><Relationships xmlns="{PackageRel}"><Relationship Id="rId2" Type="{Rel}/styles" Target="styles.xml"/><Relationship Id="rId7" Type="{Rel}/worksheet" Target="worksheets/cue.xml"/><Relationship Id="rId3" Type="{Rel}/sharedStrings" Target="sharedStrings.xml"/></Relationships>""");
        // Colours without the alpha byte, as Artlist writes them: not valid aRGB
        Add("xl/styles.xml", $"""<?xml version="1.0" encoding="UTF-8"?><styleSheet xmlns="{Main}"><fonts count="1"><font><color rgb="#A0A0A0"/></font></fonts><fills count="1"><fill><patternFill patternType="solid"><fgColor rgb="#FFFF00"/></patternFill></fill></fills><cellXfs count="1"><xf fontId="0" fillId="0"/></cellXfs></styleSheet>""");
        Add("xl/worksheets/cue.xml", sheet);

        // Rich text: a text split into runs, plus a phonetic hint that is not part of the text
        var items = shared.Select(text => text.Length > 3
            ? $"<si><r><rPr><b/></rPr><t xml:space=\"preserve\">{Escape(text[..3])}</t></r><r><t xml:space=\"preserve\">{Escape(text[3..])}</t></r><rPh sb=\"0\" eb=\"1\"><t>HINT</t></rPh></si>"
            : $"<si><t>{Escape(text)}</t></si>");
        Add("xl/sharedStrings.xml", $"""<?xml version="1.0" encoding="UTF-8"?><sst xmlns="{Main}" count="{shared.Count}" uniqueCount="{shared.Count}">{string.Concat(items)}</sst>""");
        return path;
    }

    private static string Escape(string text) => SecurityElement.Escape(text);

    private static string Sheet(List<string[]> rows, Func<string, int, string> cell)
    {
        var sheet = new StringBuilder("<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><sheetData>");
        for (var r = 0; r < rows.Count; r++)
        {
            sheet.Append(CultureInfo.InvariantCulture, $"<row r=\"{r + 1}\">");
            for (var c = 0; c < rows[r].Length; c++)
            {
                if (rows[r][c].Length > 0)
                {
                    sheet.Append(CultureInfo.InvariantCulture, $"<c r=\"{(char)('A' + c)}{r + 1}\" s=\"0\" {cell(rows[r][c], c)}</c>");
                }
            }

            sheet.Append("</row>");
        }

        return sheet.Append("</sheetData></worksheet>").ToString();
    }

    /// <summary>Audio reader for tests: returns what was registered for a path, no real files needed.</summary>
    public sealed class FakeReader : IAudioFileReader
    {
        public Dictionary<string, AudioFile> Files { get; } = new(StringComparer.OrdinalIgnoreCase);
        public bool IsAudioFile(string path) => path.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase);
        public AudioFile Read(string path) =>
            Files.TryGetValue(path, out var f) ? f : throw new ImportException("not audio");
    }
}
