using System.Runtime.Serialization.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using DcpTool.Core.Model;
using DcpTool.Core.Persistence;
using DcpTool.Tests.Shared;
using Xunit;

namespace DcpTool.Core.Tests;

/// <summary>The .dcp format: version 2 as written today, and the files of DCP Tool 0.x that users still have.</summary>
public partial class DcpFileTests
{
    private static string FixturePath(params string[] parts) => Path.Combine([AppContext.BaseDirectory, "Fixtures", .. parts]);

    // ---------------------------------------------------------------- version 2

    [Fact]
    public void TheFullTestDcpSetsEveryStoredField() => TestData.EveryStoredPropertyIsSet(TestData.FullDcp());

    [Fact]
    public void EveryFieldSurvivesSaveAndLoad()
    {
        var dcp = TestData.FullDcp();
        var text = DcpFile.Serialize(dcp);
        var back = DcpFile.Parse(text);

        Assert.Equal(DcpFile.CurrentVersion, back.Version);
        Assert.False(back.IsLegacy);
        TestData.AssertSameContent(dcp, back.Dcp);
        Assert.Equal(text, DcpFile.Serialize(back.Dcp));
    }

    /// <summary>
    /// A sync tool or another program may have the file open for writing while the app reads it (the recent list, a
    /// change made outside the app), and the app's reading must not make that program's write fail either.
    /// </summary>
    [Fact]
    public void LoadsWhileAnotherProgramHasTheFileOpenForWriting()
    {
        var path = Path.Combine(Path.GetTempPath(), $"dcptool-test-{Guid.NewGuid():N}.dcp");
        try
        {
            DcpFile.Save(path, TestData.FullDcp());
            using (var other = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete))
            {
                TestData.AssertSameContent(TestData.FullDcp(), DcpFile.Load(path).Dcp);
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>
    /// Users' files are in this format. A renamed property, another date or duration format or naming policy changes
    /// writer and reader together, so round trips still pass while every saved file stops loading correctly. This file
    /// was written once from <see cref="TestData.FullDcp"/>; when it fails, the format changed: that needs a new version
    /// and a reader for the old one, not a new golden file.
    /// </summary>
    [Fact]
    public void TheGoldenFileLoadsToTheFullDcpAndIsWrittenTheSameWay()
    {
        var golden = Path.Combine(TestPaths.RepositoryRoot(), "tests", "DcpTool.Core.Tests", "Fixtures", "v2", "full.dcp");
        var written = MaskSavedWith(DcpFile.Serialize(TestData.FullDcp()));
        if (!File.Exists(golden))
        {
            // Only when the fixture is added on purpose: write it, then review and commit it
            AtomicFile.WriteAllText(golden, written + "\n");
            Assert.Fail($"{golden} was missing and has been written. Review it and run the test again.");
        }

        // The repository keeps text files LF (.gitattributes); the writer uses the system's line ends
        var text = File.ReadAllText(golden);
        TestData.AssertSameContent(TestData.FullDcp(), DcpFile.Parse(text).Dcp);
        Assert.Equal(text.ReplaceLineEndings("\n").TrimEnd('\n'), written.ReplaceLineEndings("\n"));
    }

    private static string MaskSavedWith(string json) => SavedWith().Replace(json, "\"savedWith\": \"x.y.z\"");

    [GeneratedRegex("\"savedWith\": \"[^\"]*\"", RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex SavedWith();

    [Theory]
    [InlineData("""{ "format": "dcp-tool", "version": 3, "dcp": {} }""", "newer version of DCP Tool (file format 3)")]
    [InlineData("""{ "format": "dcp-tool", "version": 2 }""", "damaged")]
    [InlineData("""{ "format": "dcp-tool", "version": 1, "dcp": {} }""", "damaged")]
    [InlineData("""{ "format": "dcp-tool", "dcp": {} }""", "damaged")]
    [InlineData("""{ "format": "dcp-tool", "version": 2, "dcp": [] }""", "damaged")]
    [InlineData("""{ "format": "dcp-tool", "version": 2, "dcp": { "puntata": "seven" } }""", "damaged")]
    [InlineData("""{ "format": "other-tool", "version": 2, "dcp": {} }""", "not a DCP file")]
    [InlineData("""{ "format": 2, "version": 2, "dcp": {} }""", "not a DCP file")]
    [InlineData("""[ { "Lines": [] } ]""", "not a DCP file")]
    [InlineData("""{ "Titolo": "a 0.x-like object without Lines or DataTrasmissione" }""", "not a DCP file")]
    [InlineData("{ not json", "not valid JSON")]
    [InlineData("", "not valid JSON")]
    public void FilesThatCantBeReadSayWhy(string json, string message)
    {
        var ex = Assert.Throws<DcpFileException>(() => DcpFile.Parse(json));
        Assert.Contains(message, ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void LoadNamesTheFile()
    {
        using var dir = new TempFolder();
        var path = dir.File("Kompass 7.dcp");
        File.WriteAllText(path, "{ not json");

        var ex = Assert.Throws<DcpFileException>(() => DcpFile.Load(path));
        Assert.StartsWith("\"Kompass 7.dcp\": ", ex.Message, StringComparison.Ordinal);
        Assert.Contains(dir.File("missing.dcp"), Assert.Throws<DcpFileException>(() => DcpFile.Load(dir.File("missing.dcp"))).Message, StringComparison.Ordinal);
    }

    /// <summary>What a hand-edited or damaged file can contain is repaired on load, so the app never meets a null.</summary>
    [Fact]
    public void NullsAndDuplicateIdsAreRepaired()
    {
        const string Id = "11111111-2222-3333-4444-555555555555";
        var json = $$"""
            { "format": "dcp-tool", "version": 2, "dcp": {
                "sendung": null, "titoloItaliano": null, "titoloOriginale": null, "sottotitolo": null, "sede": null, "rete": null,
                "numeroContratto": null, "responsabileRai": null,
                "lines": [
                  null,
                  { "id": "{{Id}}", "titolo": null, "esecutori": null, "genereSiae": null, "ruolo": null, "tipoGenerazione": null,
                    "marca": null, "edizione": null, "siglaNum": null,
                    "autori": [ null, { "nome": null, "cognome": "Rossi" }, { "nome": " ", "cognome": null }, { "nome": "Anna" } ] },
                  { "id": "{{Id}}", "autori": null },
                  { "id": "00000000-0000-0000-0000-000000000000" },
                ] } }
            """;

        var dcp = DcpFile.Parse(json).Dcp;

        Assert.All(new[] { dcp.Sendung, dcp.TitoloItaliano, dcp.TitoloOriginale, dcp.Sottotitolo, dcp.Sede, dcp.Rete, dcp.NumeroContratto, dcp.ResponsabileRai },
            Assert.NotNull);
        Assert.Equal(3, dcp.Lines.Count);
        var first = dcp.Lines[0];
        Assert.All(new[] { first.Titolo, first.Esecutori, first.GenereSiae, first.Ruolo, first.TipoGenerazione, first.Marca, first.Edizione, first.SiglaNum },
            Assert.NotNull);
        Assert.Equal([new Autore("", "Rossi"), new Autore("Anna", "")], first.Autori);
        Assert.Empty(dcp.Lines[1].Autori);

        // The first keeps its id, the duplicate and the empty one get new ones
        Assert.Equal(new Guid(Id), first.Id);
        Assert.Equal(3, dcp.Lines.Select(l => l.Id).Distinct().Count());
        Assert.DoesNotContain(Guid.Empty, dcp.Lines.Select(l => l.Id));
    }

    /// <summary>
    /// Pinned, not decided: properties this version doesn't know (written by a newer 2.x) are dropped when the file is
    /// saved again. doc/rewrite-notes.md, "Open decisions".
    /// </summary>
    [Fact]
    public void UnknownPropertiesAreDroppedOnSave()
    {
        var json = """{ "format": "dcp-tool", "version": 2, "futureField": 1, "dcp": { "titoloItaliano": "Kompass", "futureField": "x", "lines": [ { "titolo": "A", "futureField": true } ] } }""";
        var saved = DcpFile.Serialize(DcpFile.Parse(json).Dcp);
        Assert.Contains("Kompass", saved, StringComparison.Ordinal);
        Assert.DoesNotContain("futureField", saved, StringComparison.Ordinal);
    }

    /// <summary>
    /// The v2 files in the local samples folder (written by the beta versions in real use): every property in them
    /// is one the model reads, so nothing is lost when they are saved again.
    /// </summary>
    [Fact]
    [Trait("Category", TestPaths.LocalSamples)]
    public void RealV2FilesLoseNothingWhenSavedAgain()
    {
        var folder = TestPaths.LocalSamplesFolder(".");
        var files = Directory.GetFiles(folder, "*.dcp", SearchOption.AllDirectories)
            .Where(f => File.ReadAllText(f).Contains("\"format\"", StringComparison.Ordinal))
            .ToList();
        Assert.NotEmpty(files);

        foreach (var file in files)
        {
            var original = File.ReadAllText(file);
            var resaved = DcpFile.Serialize(DcpFile.Load(file).Dcp);
            var lost = PropertyPaths(original).Except(PropertyPaths(resaved), StringComparer.Ordinal).ToList();
            Assert.True(lost.Count == 0, $"{file}: {string.Join(", ", lost)}");
        }
    }

    private static HashSet<string> PropertyPaths(string json)
    {
        var paths = new HashSet<string>(StringComparer.Ordinal);
        void Walk(JsonElement element, string path)
        {
            if (element.ValueKind == JsonValueKind.Object)
            {
                foreach (var property in element.EnumerateObject())
                {
                    paths.Add(path + "." + property.Name);
                    Walk(property.Value, path + "." + property.Name);
                }
            }
            else if (element.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in element.EnumerateArray())
                {
                    Walk(item, path + "[]");
                }
            }
        }

        using var document = JsonDocument.Parse(json);
        Walk(document.RootElement, "");
        return paths;
    }

    // ---------------------------------------------------------------- files of DCP Tool 0.x

    [Fact]
    public void ReadsFileWrittenByV1()
    {
        var old = new DCP_Tool.Models.Dcp
        {
            DataTrasmissione = new DateTime(2021, 12, 26, 10, 0, 0, DateTimeKind.Local),
            DataContratto = new DateTime(2021, 12, 13, 0, 0, 0, DateTimeKind.Local),
            TitoloItaliano = "Gedanken zur Stille", Puntata = 1, Uorg = 9016, Matricola = 996851,
            Sede = DCP_Tool.Models.Sede.Bolzano_DE, ReteTrasmissione = DCP_Tool.Models.ReteTrasmissione.TV3,
            Durata = TimeSpan.FromSeconds(221), OraInizio = new TimeSpan(20, 15, 0),
        };
        old.Lines.Add(new DCP_Tool.Models.DcpLine
        {
            Titolo = "A BARREN WORLD A", Durata = TimeSpan.FromSeconds(214), Marca = "Sonoton", SiglaNum = "SCDV 579 ",
            Ruolo = DCP_Tool.Models.Ruolo.SF, TipoGenerazione = DCP_Tool.Models.TipoGenerazione.OperaSuDisco,
            Autori = [new DCP_Tool.Models.Autore("Jeff", "Montgomery"), new DCP_Tool.Models.Autore("Jean", "de la Tour")],
        });
        using var ms = new MemoryStream();
        new DataContractJsonSerializer(typeof(DCP_Tool.Models.Dcp)).WriteObject(ms, old);
        var json = System.Text.Encoding.UTF8.GetString(ms.ToArray());

        var loaded = DcpFile.Parse(json);
        Assert.True(loaded.IsLegacy);
        var dcp = loaded.Dcp;
        Assert.Equal(new DateOnly(2021, 12, 26), dcp.DataTrasmissione);
        Assert.Null(dcp.DataRegistrazione);
        Assert.Equal(new DateOnly(2021, 12, 13), dcp.DataContratto);
        Assert.Equal("BZ/16", dcp.Sede);
        Assert.Equal("TV3", dcp.Rete);
        Assert.Equal(9016, dcp.Uorg);
        Assert.Null(dcp.Serie);
        Assert.Equal(TimeSpan.FromSeconds(221), dcp.Durata);
        Assert.Equal(new TimeSpan(20, 15, 0), dcp.OraInizio);
        var line = Assert.Single(dcp.Lines);
        Assert.Equal("SF", line.Ruolo);
        Assert.Equal("9", line.TipoGenerazione);
        Assert.Equal([new Autore("Jeff", "Montgomery"), new Autore("Jean", "de la Tour")], line.Autori);
    }

    /// <summary>
    /// 0.x dates are <c>/Date(ms+hhmm)/</c>: UTC milliseconds plus the offset of the PC that saved them. The date the
    /// user saw is the instant at that offset, whatever the time zone of the PC reading the file (CI runs this at UTC+14).
    /// </summary>
    [Theory]
    [InlineData(@"\/Date(1640473200000+0100)\/", "2021-12-26")] // midnight CET, what a 0.x date picker stored
    [InlineData(@"\/Date(1625090400000+0200)\/", "2021-07-01")] // midnight CEST
    [InlineData(@"\/Date(1615352400000-0500)\/", "2021-03-10")]
    [InlineData(@"\/Date(1640473200000)\/", "2021-12-25")] // no offset: UTC
    [InlineData(@"\/Date(-62135596800000)\/", null)] // DateTime.MinValue stood for "no date"
    [InlineData(@"\/Date(-62135596800000+0100)\/", null)]
    [InlineData("2021-12-26", null)] // not the 0.x format
    [InlineData("", null)]
    public void LegacyDatesAreTheDayTheUserSaw(string value, string? expected)
    {
        var dcp = Legacy($$"""{"DataTrasmissione":"\/Date(1640473200000+0100)\/","DataContratto":"{{value}}","Lines":[]}""");
        Assert.Equal(expected is null ? null : DateOnly.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), dcp.DataContratto);
    }

    [Theory]
    [InlineData(@"\/Date(1640041200000+0100)\/", null)] // five days before the broadcast: the 0.x default, kept as "not entered"
    [InlineData(@"\/Date(1639954800000+0100)\/", "2021-12-20")]
    [InlineData(@"\/Date(1640473200000+0100)\/", "2021-12-26")]
    public void TheDefaultRecordingDateIsNotKeptAsEntered(string value, string? expected)
    {
        var dcp = Legacy($$"""{"DataTrasmissione":"\/Date(1640473200000+0100)\/","DataRegistrazione":"{{value}}","Lines":[]}""");
        Assert.Equal(expected is null ? null : DateOnly.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), dcp.DataRegistrazione);
        Assert.Equal(new DateOnly(2021, 12, 21), Legacy("""{"DataTrasmissione":"\/Date(1640473200000+0100)\/","Lines":[]}""").EffectiveDataRegistrazione);
    }

    [Fact]
    public void ALegacyFileWithoutABroadcastDateHasNone()
    {
        var dcp = DcpFile.Parse("""{"Lines":[]}""").Dcp;
        Assert.Null(dcp.DataTrasmissione);
        Assert.Null(dcp.EffectiveDataRegistrazione);
    }

    [Fact]
    public void AMissingBroadcastDateIsWrittenAsNullAndReadBack()
    {
        var json = DcpFile.Serialize(new Dcp { TitoloItaliano = "Kompass" });
        Assert.Null(DcpFile.Parse(json).Dcp.DataTrasmissione);
        Assert.Equal(new DateOnly(2026, 2, 3), DcpFile.Parse(DcpFile.Serialize(new Dcp { DataTrasmissione = new DateOnly(2026, 2, 3) })).Dcp.DataTrasmissione);
    }

    [Theory]
    [InlineData(" - ", "")] // the old getter's TitoloProgramma + " - " + TitoloSerie with both empty
    [InlineData("-", "")]
    [InlineData("Kompass - ", "Kompass - ")] // pinned: only the empty case is cleaned up
    [InlineData("WIE GOLDENES LICHT -", "WIE GOLDENES LICHT -")]
    [InlineData("TRAPORTA ", "TRAPORTA ")]
    public void TheEmptyCombinedTitleIsDropped(string title, string expected) =>
        Assert.Equal(expected, Legacy($$"""{"TitoloItaliano":"{{title}}","Lines":[]}""").TitoloItaliano);

    [Theory]
    [InlineData(0, "PP")]
    [InlineData(1, "SF")]
    [InlineData(2, "SI")]
    [InlineData(7, "PP")]
    public void LegacyRuolo(int value, string expected) =>
        Assert.Equal(expected, LegacyLine($$"""{"Ruolo":{{value}}}""").Ruolo);

    [Theory]
    [InlineData("1", "1")]
    [InlineData("9", "9")]
    [InlineData("0", "9")] // an enum value 0.x never defined: the default, opera su disco
    [InlineData("5", "5")]
    [InlineData("null", "9")]
    public void LegacyTipoGenerazione(string value, string expected) =>
        Assert.Equal(expected, LegacyLine($$"""{"TipoGenerazione":{{value}}}""").TipoGenerazione);

    [Theory]
    [InlineData(0, "TV1")]
    [InlineData(1, "TV2")]
    [InlineData(2, "TV3")]
    [InlineData(3, "TV4")]
    public void LegacyRete(int value, string expected) =>
        Assert.Equal(expected, Legacy($$"""{"ReteTrasmissione":{{value}},"Lines":[]}""").Rete);

    [Theory]
    [InlineData("14", "BZ/14")]
    [InlineData("15", "BZ/15")]
    [InlineData("16", "BZ/16")]
    [InlineData("0", "")] // the 0.x default, not a member of its enum: no Sede chosen
    [InlineData("17", "BZ/17")]
    [InlineData("null", "")]
    public void LegacySede(string value, string expected) =>
        Assert.Equal(expected, Legacy($$"""{"Sede":{{value}},"Lines":[]}""").Sede);

    /// <summary>
    /// Without the Autori array (files before it existed), AutoriString is split at commas and each part is a full name
    /// (<see cref="Autore.FromFullName"/>: the last word, or from a surname particle on, is the Cognome).
    /// </summary>
    [Theory]
    [InlineData("Jean de la Tour, Otto Sieben", "Jean|de la Tour;Otto|Sieben")]
    [InlineData("DP ", "DP|")]
    [InlineData("Smith, John", "Smith|;John|")] // 0.x never wrote "Cognome, Nome": each part is a name
    [InlineData("", "")]
    public void AutoriStringAloneIsSplitTheV1Way(string autoriString, string expected)
    {
        var line = LegacyLine($$"""{"AutoriString":"{{autoriString}}"}""");
        Assert.Equal(expected, string.Join(";", line.Autori.Select(a => $"{a.Nome}|{a.Cognome}")));
    }

    [Fact]
    public void TheAutoriArrayWinsOverAutoriString()
    {
        var line = LegacyLine("""{"Autori":[{"Cognome":"de la Tour","Nome":"Jean"},{"Cognome":" ","Nome":" "}],"AutoriString":"Something Else"}""");
        Assert.Equal([new Autore("Jean", "de la Tour")], line.Autori);

        // An empty array is the 0.x way of saying "no authors", whatever the string says
        Assert.Empty(LegacyLine("""{"Autori":[],"AutoriString":"Ghost Writer"}""").Autori);
    }

    private static Dcp Legacy(string json)
    {
        var content = DcpFile.Parse(json);
        Assert.True(content.IsLegacy);
        return content.Dcp;
    }

    private static DcpLine LegacyLine(string lineJson) =>
        Assert.Single(Legacy($$"""{"DataTrasmissione":"\/Date(1640473200000+0100)\/","Lines":[{{lineJson}}]}""").Lines);

    // ---------------------------------------------------------------- whole 0.x files (Fixtures/v0, invented data)

    [Fact]
    public void The2019FileWithStruttura()
    {
        var dcp = LoadFixture("2019 struttura.dcp");

        Assert.Equal("SPIELPLATZ TV 2019", dcp.TitoloItaliano);
        Assert.Equal(new DateOnly(2019, 11, 25), dcp.DataTrasmissione);
        Assert.Equal(new TimeSpan(18, 0, 0), dcp.OraInizio);
        Assert.Equal(new TimeSpan(0, 25, 48), dcp.Durata);
        Assert.Equal("TV4", dcp.Rete);
        Assert.Equal((34, null, 9016, 123456), (dcp.Puntata, dcp.Serie, dcp.Uorg, dcp.Matricola));
        Assert.Null(dcp.DataContratto);
        Assert.Null(dcp.DataRegistrazione);

        // Pinned, not decided: in 2019 v1 sent Struttura as the Committente and Sede as the pool, so this DCP went to
        // BZ/16 at RAI. Today Sede wins and Struttura is ignored. doc/rewrite-notes.md, "Open decisions".
        Assert.Equal("BZ/14", dcp.Sede);

        Assert.Equal(["HAPPY BASSOON BUMPER", "ARCADES - Based on the tune \"Fließet dahin\"", "LEICH ACH HOMO"], dcp.Lines.Select(l => l.Titolo));
        Assert.Equal([new Autore("Anna", "Beispiel")], dcp.Lines[0].Autori);
        Assert.Equal([new Autore("Jean", "de la Tour"), new Autore("Otto", "Muster")], dcp.Lines[1].Autori);
        Assert.Equal([new Autore("DP", "")], dcp.Lines[2].Autori);
        Assert.Equal("SCDC 3623 - SAMPLE CHANT / CHOIR", dcp.Lines[2].SiglaNum);
        Assert.All(dcp.Lines, l => Assert.Equal(("ML", "SF", "9", "Sonoton"), (l.GenereSiae, l.Ruolo, l.TipoGenerazione, l.Marca)));
    }

    [Fact]
    public void TheLadinFile()
    {
        var dcp = LoadFixture("2020 ladin.dcp");

        Assert.Equal("BZ/15", dcp.Sede);
        Assert.Equal("TRAPORTA ", dcp.TitoloItaliano);
        Assert.Equal("L FLA DL MUDAMËNT", dcp.Sottotitolo);
        Assert.Equal(new DateOnly(2020, 5, 7), dcp.DataTrasmissione);
        Assert.Equal(new DateOnly(2020, 5, 1), dcp.DataRegistrazione); // six days before: entered, kept
        Assert.Equal(new DateOnly(2020, 3, 25), dcp.DataContratto);
        Assert.Equal("1234567890/01", dcp.NumeroContratto);
        Assert.Equal(new TimeSpan(20, 50, 0), dcp.OraInizio);
        var line = Assert.Single(dcp.Lines);
        Assert.Equal(TimeSpan.FromMilliseconds(30_806), line.Durata);
        Assert.Equal(("PP", "1"), (line.Ruolo, line.TipoGenerazione));
        Assert.Equal([new Autore("Jörg", "Beispiel")], line.Autori);
        Assert.Equal("SPOTS 12 ", line.SiglaNum);
    }

    [Fact]
    public void TheSummerFileWithTheAutoriArray()
    {
        var dcp = LoadFixture("2023 summer.dcp");

        Assert.Equal(new DateOnly(2023, 7, 14), dcp.DataTrasmissione);
        Assert.Null(dcp.DataRegistrazione); // five days before: the 0.x default
        Assert.Equal(new DateOnly(2023, 1, 17), dcp.DataContratto);
        Assert.Equal(("BZ/16", "TV1", 2), (dcp.Sede, dcp.Rete, dcp.Serie));
        Assert.Equal(new TimeSpan(1, 2, 3), dcp.Durata);
        Assert.Equal(new TimeSpan(0, 32, 3), dcp.OraFine); // 23:30 + 1:02:03 wraps at midnight

        // The array holds what the user had; AutoriString ("Ross Andrew") would swap the names
        Assert.Equal([new Autore("Ross", "Andrew")], dcp.Lines[0].Autori);
        Assert.Equal([new Autore("Jean", "de la Tour"), new Autore("Anna Maria", "Muster")], dcp.Lines[1].Autori);
        Assert.Equal(("SI", "9"), (dcp.Lines[0].Ruolo, dcp.Lines[0].TipoGenerazione));
        Assert.Equal(TimeSpan.FromMilliseconds(362_252), dcp.Lines[1].Durata);

        // An empty line stays an empty line
        Assert.Equal(("", "", TimeSpan.Zero), (dcp.Lines[2].Titolo, dcp.Lines[2].Marca, dcp.Lines[2].Durata));
        Assert.Empty(dcp.Lines[2].Autori);
    }

    [Fact]
    public void TheEmptyFileWithDefaults()
    {
        var dcp = LoadFixture("2026 empty.dcp");

        Assert.Equal("", dcp.TitoloItaliano);
        Assert.Null(dcp.DataContratto);
        Assert.Equal("", dcp.Sede);
        Assert.Equal("TV2", dcp.Rete);
        Assert.Equal((null, null, null, null), (dcp.Puntata, dcp.Serie, dcp.Uorg, dcp.Matricola));
        Assert.Equal(new DateOnly(2026, 2, 3), dcp.DataTrasmissione);
        Assert.Null(dcp.DataRegistrazione);
        Assert.Empty(dcp.Lines);
    }

    /// <summary>Each 0.x fixture is still a 0.x file, and saving it gives a version 2 file with the same content.</summary>
    [Theory]
    [InlineData("2019 struttura.dcp")]
    [InlineData("2020 ladin.dcp")]
    [InlineData("2023 summer.dcp")]
    [InlineData("2026 empty.dcp")]
    public void LegacyFixturesSurviveTheMoveToVersion2(string name)
    {
        var legacy = DcpFile.Load(FixturePath("v0", name));
        Assert.Equal(1, legacy.Version);
        Assert.True(legacy.IsLegacy);

        var saved = DcpFile.Parse(DcpFile.Serialize(legacy.Dcp));
        Assert.False(saved.IsLegacy);
        TestData.AssertSameContent(legacy.Dcp, saved.Dcp);
    }

    private static Dcp LoadFixture(string name)
    {
        var content = DcpFile.Load(FixturePath("v0", name));
        Assert.True(content.IsLegacy);
        return content.Dcp;
    }
}
