using DcpTool.Core.Export;
using DcpTool.Core.Library;
using DcpTool.Core.Model;
using DcpTool.Core.Persistence;
using DcpTool.Core.Settings;
using DcpTool.Tests.Shared;
using Xunit;

namespace DcpTool.Core.Tests;

/// <summary>
/// Milestone 3: the documents' descriptions, where their values come from, which belong to the programme and which to one
/// episode, and how presets, new episodes and the file format keep them.
/// </summary>
public sealed class DocumentCatalogTests : IDisposable
{
    private static readonly DateOnly ExportDay = new(2026, 12, 2);
    private readonly TempFolder _temp = new();

    public void Dispose() => _temp.Dispose();

    private static DocumentField Field(DocumentDescriptor document, string key) => document.Fields.Single(f => f.Key == key);

    private static DocumentField Abnahme(string key) => Field(DocumentCatalog.Abnahmeprotokoll, "abnahme." + key);

    /// <summary>Episode 18 of a programme, with what an Abnahmeprotokoll needs.</summary>
    private static Dcp Episode18() => new()
    {
        TitoloItaliano = "Kinderwelt",
        Puntata = 18,
        DataTrasmissione = new DateOnly(2026, 11, 24),
        Durata = new TimeSpan(0, 15, 8),
        DocumentFields = new(StringComparer.Ordinal)
        {
            ["abnahme.text"] = "Anna Muster",
            ["abnahme.regie"] = "Jean de la Tour",
            ["abnahme.produktion"] = "Beispiel Film",
            ["abnahme.trailer"] = DocumentField.Yes,
            ["abnahme.sprecher"] = "Anna Muster, Karl Muster",
            ["abnahme.redaktion"] = "Maria Beispiel",
        },
    };

    // ---------------------------------------------------------------- the descriptions

    [Fact]
    public void EveryDocumentIsDescribedOnceWithUniqueKeys()
    {
        Assert.Equal([DocumentCatalog.AbnahmeprotokollId, DocumentCatalog.DcpFormId], DocumentCatalog.All.Select(d => d.Id));
        Assert.Same(DocumentCatalog.DcpForm, DocumentCatalog.Find(DocumentCatalog.DcpFormId));
        Assert.Null(DocumentCatalog.Find("unknown"));

        var fields = DocumentCatalog.All.SelectMany(d => d.Fields).ToList();
        Assert.Equal(fields.Count, fields.Select(f => f.Key).Distinct(StringComparer.Ordinal).Count());
        Assert.All(fields, f => Assert.Matches("^(Form|Field)_[A-Za-z]+$", f.LabelKey));
        Assert.All(DocumentCatalog.All, d => Assert.Equal(d.TemplateFileName, Path.GetFileName(d.TemplateFileName)));

        // A derived value is never required (nobody can enter it), a typed property is read and written both ways
        Assert.DoesNotContain(fields, f => f.IsDerived && f.Required);
        Assert.All(fields.Where(f => f.Source == FieldSource.Property), f => Assert.NotNull(f.Put));
    }

    [Fact]
    public void TheAbnahmeprotokollsFieldsAndWhereTheyComeFrom()
    {
        var fields = DocumentCatalog.Abnahmeprotokoll.Fields;
        string[] Keys(Func<DocumentField, bool> which) => [.. fields.Where(which).Select(f => f.Key["abnahme.".Length..])];

        Assert.Equal(["titel", "untertitel-vor", "regie", "produktion", "redaktion"], Keys(f => f is { Source: FieldSource.Stored, Scope: FieldScope.Series }));
        Assert.Equal(["text", "trailer", "sprecher"], Keys(f => f is { Source: FieldSource.Stored, Scope: FieldScope.Episode }));
        Assert.Equal(["untertitel", "dauer", "produktion-jahr", "sendungen", "datum"], Keys(f => f.IsDerived));
        Assert.Equal(["text", "regie", "produktion", "sprecher", "redaktion"], Keys(f => f.Required));

        // Every label of the form except Originaltöne and Pressetext, which stay empty
        Assert.Equal(["TITEL", "UNTERTITEL", "DAUER", "TEXT", "REGIE", "PRODUKTION/JAHR", "TRAILER", "SPRECHER", "SENDUNGEN", "REDAKTION", "Bozen, am"],
            fields.Select(f => f.TemplateLabel).OfType<string>());
        Assert.Equal(TemplatePlacement.AfterParagraphLabel, Abnahme("datum").Placement);
    }

    [Fact]
    public void TheMusicListsFieldsAreTheTypedPropertiesOfThePaperForm()
    {
        var dcp = new Dcp();
        foreach (var (key, value, read) in new (string, string, Func<Dcp, object?>)[]
                 {
                     ("dcp.fornitore", "Beispiel Film GmbH", d => d.Fornitore),
                     ("dcp.compilatore", "Anna Muster", d => d.Compilatore),
                     ("dcp.legale-rappresentante", "Karl Muster", d => d.LegaleRappresentante),
                     ("dcp.numero-contratto", "12/00", d => d.NumeroContratto),
                     ("dcp.responsabile-rai", "Maria Beispiel", d => d.ResponsabileRai),
                 })
        {
            var field = Field(DocumentCatalog.DcpForm, key);
            field.Set(dcp, " " + value + " ");
            Assert.Equal(value, read(dcp));
            Assert.Equal(value, field.Entered(dcp));
            Assert.Equal(FieldScope.Series, field.Scope);
        }

        var date = Field(DocumentCatalog.DcpForm, "dcp.data-contratto");
        date.Set(dcp, "03.12.2025");
        Assert.Equal((new DateOnly(2025, 12, 3), "03.12.2025"), (dcp.DataContratto, date.Entered(dcp)));
        date.Set(dcp, "");
        Assert.Null(dcp.DataContratto);

        // Nothing of the music list is kept in the dictionary: the RAI mapper and the exporter read the properties
        Assert.Empty(dcp.DocumentFields);
        Assert.Equal(["dcp.fornitore", "dcp.compilatore", "dcp.legale-rappresentante"],
            DocumentCatalog.DcpForm.Fields.Where(f => f.Required).Select(f => f.Key));
    }

    // ---------------------------------------------------------------- values

    [Fact]
    public void TheDerivedValuesAreThoseOfTheSamples()
    {
        var dcp = Episode18();
        string Value(string key) => Abnahme(key).Value(dcp, ExportDay);

        Assert.Equal("Kinderwelt", Value("titel"));
        Assert.Equal("pt. 18/2026", Value("untertitel"));
        Assert.Equal("15‘08“", Value("dauer"));
        Assert.Equal("Beispiel Film   2026", Value("produktion-jahr"));
        Assert.Equal("Ja", Value("trailer"));
        Assert.Equal("24.11.2026", Value("sendungen"));
        Assert.Equal("02.12.2026", Value("datum"));

        // Episode 32 of a programme with a text before "pt."
        dcp.DocumentFields["abnahme.untertitel-vor"] = "Das Kinderfernsehen";
        dcp.Puntata = 32;
        Assert.Equal("Das Kinderfernsehen pt. 32/2026", Value("untertitel"));
    }

    [Theory]
    [InlineData(5, "2026-01-07", "", "pt. 05/2026")]
    [InlineData(120, "2026-01-07", "", "pt. 120/2026")]
    [InlineData(5, null, "", "pt. 05")]
    [InlineData(null, "2026-01-07", "Das Kinderfernsehen", "Das Kinderfernsehen")]
    [InlineData(null, null, "", "")]
    public void TheUntertitelLeavesOutWhatIsNotThere(int? puntata, string? date, string before, string expected)
    {
        var dcp = new Dcp { Puntata = puntata, DataTrasmissione = date is null ? null : DateOnly.Parse(date, System.Globalization.CultureInfo.InvariantCulture) };
        Abnahme("untertitel-vor").Set(dcp, before);
        Assert.Equal(expected, DocumentCatalog.Untertitel(dcp));
    }

    [Theory]
    [InlineData(0, "")]
    [InlineData(221, "3‘41“")]
    [InlineData(908, "15‘08“")]
    [InlineData(4500, "75‘00“")]
    public void TheDauerIsMinutesAndSeconds(int seconds, string expected) =>
        Assert.Equal(expected, DocumentCatalog.Dauer(TimeSpan.FromSeconds(seconds) + TimeSpan.FromMilliseconds(seconds == 0 ? 0 : 600)));

    [Fact]
    public void EnteredValuesFallBackAndEmptyOnesAreRemoved()
    {
        var dcp = Episode18();
        var titel = Abnahme("titel");

        // Titel is Titolo italiano until something else is entered
        Assert.Equal("", titel.Entered(dcp));
        titel.Set(dcp, " Kinderwelt Spezial ");
        Assert.Equal(("Kinderwelt Spezial", "Kinderwelt Spezial"), (titel.Entered(dcp), titel.Value(dcp, ExportDay)));
        titel.Set(dcp, "  ");
        Assert.False(dcp.DocumentFields.ContainsKey("abnahme.titel"));
        Assert.Equal("Kinderwelt", titel.Value(dcp, ExportDay));

        // An unticked Trailer is "Nein"; the Produktion alone without a broadcast date
        Abnahme("trailer").Set(dcp, "");
        dcp.DataTrasmissione = null;
        Assert.Equal(("Nein", "Beispiel Film"), (Abnahme("trailer").Value(dcp, ExportDay), Abnahme("produktion-jahr").Value(dcp, ExportDay)));

        Assert.Throws<InvalidOperationException>(() => Abnahme("dauer").Set(dcp, "15:08"));
    }

    [Fact]
    public void MissingFieldsAreTheEmptyRequiredOnes()
    {
        var dcp = Episode18();
        Assert.Empty(DocumentCatalog.Abnahmeprotokoll.MissingFields(dcp));

        dcp.DocumentFields.Remove("abnahme.sprecher");
        dcp.DocumentFields["abnahme.regie"] = " ";
        Assert.Equal(["abnahme.regie", "abnahme.sprecher"], DocumentCatalog.Abnahmeprotokoll.MissingFields(dcp).Select(f => f.Key));

        // Nothing typed for the music list yet: its three company fields
        Assert.Equal(3, DocumentCatalog.DcpForm.MissingFields(dcp).Count);
    }

    // ---------------------------------------------------------------- series and episode

    private static Dcp WithEverything()
    {
        var dcp = Episode18();
        dcp.DocumentFields["abnahme.untertitel-vor"] = "Das Kinderfernsehen";
        dcp.DocumentFields["future.field"] = "from a newer version";
        dcp.Fornitore = "Beispiel Film GmbH";
        dcp.Compilatore = "Anna Muster";
        dcp.LegaleRappresentante = "Karl Muster";
        return dcp;
    }

    private static readonly string[] SeriesKeys =
        ["abnahme.produktion", "abnahme.redaktion", "abnahme.regie", "abnahme.untertitel-vor"];

    [Fact]
    public void SeriesValuesKeepTheProgrammeOnly()
    {
        var values = DocumentCatalog.SeriesValues(WithEverything().DocumentFields);
        Assert.Equal(SeriesKeys, values.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(FieldScope.Episode, DocumentCatalog.ScopeOf("abnahme.sprecher"));
        Assert.Null(DocumentCatalog.ScopeOf("future.field"));
        Assert.Null(DocumentCatalog.ScopeOf("abnahme.dauer")); // derived: never stored
    }

    [Fact]
    public void APresetKeepsTheProgrammesValuesAndDropsTheEpisodes()
    {
        var library = new DcpLibrary(_temp.Path);
        var path = library.SavePreset(WithEverything(), "Kinderwelt");
        var preset = DcpFile.Load(path).Dcp;

        Assert.Equal(SeriesKeys, preset.DocumentFields.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(("Beispiel Film GmbH", "Anna Muster", "Karl Muster"), (preset.Fornitore, preset.Compilatore, preset.LegaleRappresentante));
    }

    [Fact]
    public void AnEpisodeFromAPresetKeepsEverythingThePresetHas()
    {
        // A preset that holds an episode default, as Milestone 2's edit mode can fill one: every new episode starts with it
        var preset = WithEverything();
        preset.DocumentFields.Remove("abnahme.text");
        var path = Path.Combine(_temp.Path, "Presets", "Kinderwelt.dcp");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        DcpFile.Save(path, preset);

        var episode = DcpLibrary.CreateFromPreset(path);

        Assert.Equal(preset.DocumentFields.Keys.Order(StringComparer.Ordinal), episode.DocumentFields.Keys.Order(StringComparer.Ordinal));
        Assert.Equal("Anna Muster, Karl Muster", episode.DocumentFields["abnahme.sprecher"]);
        Assert.Equal(DocumentField.Yes, episode.DocumentFields["abnahme.trailer"]);
        Assert.Equal(("Beispiel Film GmbH", "Karl Muster"), (episode.Fornitore, episode.LegaleRappresentante));

        // The episode's own fields still need to be typed: Text was not in the preset
        Assert.Equal(["abnahme.text"], DocumentCatalog.Abnahmeprotokoll.MissingFields(episode).Select(f => f.Key));
    }

    [Fact]
    public void TheNextEpisodeKeepsTheProgrammesValuesAndDropsTheEpisodes()
    {
        var dcp = WithEverything();
        var next = dcp.CreateNextEpisode();

        Assert.Equal(SeriesKeys, next.DocumentFields.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(("Beispiel Film GmbH", "Anna Muster", "Karl Muster"), (next.Fornitore, next.Compilatore, next.LegaleRappresentante));
        Assert.Equal(["abnahme.text", "abnahme.sprecher"], DocumentCatalog.Abnahmeprotokoll.MissingFields(next).Select(f => f.Key));

        // Its own dictionary: editing the next episode leaves the old one alone
        next.DocumentFields["abnahme.regie"] = "Other";
        Assert.Equal("Jean de la Tour", dcp.DocumentFields["abnahme.regie"]);

        // Through the file too
        var path = Path.Combine(_temp.Path, "Kinderwelt 18.dcp");
        DcpFile.Save(path, dcp);
        Assert.Equal(SeriesKeys, DcpLibrary.CreateNextEpisode(path).DocumentFields.Keys.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void ACopyAsNewDcpKeepsEveryValue()
    {
        var dcp = WithEverything();
        Assert.Equal(dcp.DocumentFields.OrderBy(v => v.Key, StringComparer.Ordinal), DcpLibrary.CreateCopy(dcp).DocumentFields.OrderBy(v => v.Key, StringComparer.Ordinal));
    }

    // ---------------------------------------------------------------- the file

    /// <summary>The golden file as it was before the documents' values: it reads as before, with none of them.</summary>
    [Fact]
    public void AFileWrittenBeforeTheDocumentsReadsWithoutValues()
    {
        var old = DcpFile.Load(Path.Combine(AppContext.BaseDirectory, "Fixtures", "v2", "before-documents.dcp")).Dcp;
        Assert.DoesNotContain("documentFields", File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "v2", "before-documents.dcp")), StringComparison.Ordinal);

        Assert.Empty(old.DocumentFields);
        Assert.Equal(("", "", ""), (old.Fornitore, old.Compilatore, old.LegaleRappresentante));

        // Everything else is the full DCP
        var expected = TestData.FullDcp();
        expected.DocumentFields.Clear();
        expected.Fornitore = expected.Compilatore = expected.LegaleRappresentante = "";
        TestData.AssertSameContent(expected, old);
    }

    [Fact]
    public void TheValuesSurviveSavingAndNullsAreRepaired()
    {
        var dcp = WithEverything();
        TestData.AssertSameContent(dcp, DcpFile.Parse(DcpFile.Serialize(dcp)).Dcp);

        var repaired = DcpFile.Parse("""
            { "format": "dcp-tool", "version": 2, "dcp": { "fornitore": null, "compilatore": null, "legaleRappresentante": null,
              "documentFields": { "abnahme.regie": "Jean", "abnahme.text": null } } }
            """).Dcp;
        Assert.Equal(["abnahme.regie"], repaired.DocumentFields.Keys);
        Assert.Equal(("", "", ""), (repaired.Fornitore, repaired.Compilatore, repaired.LegaleRappresentante));
        Assert.Empty(DcpFile.Parse("""{ "format": "dcp-tool", "version": 2, "dcp": { "documentFields": null } }""").Dcp.DocumentFields);
    }

    // ---------------------------------------------------------------- the company profile

    [Fact]
    public void TheSettingsCompanyFillsADcpThatHasNoneOnce()
    {
        var company = new CompanyProfile { Fornitore = " Beispiel Film GmbH ", Compilatore = "Anna Muster", LegaleRappresentante = "Karl Muster" };

        var old = new Dcp();
        Assert.True(company.FillCompany(old));
        Assert.Equal(("Beispiel Film GmbH", "Anna Muster", "Karl Muster"), (old.Fornitore, old.Compilatore, old.LegaleRappresentante));

        // One of its own: it keeps its own, also an empty Compilatore
        var own = new Dcp { Fornitore = "Other GmbH" };
        Assert.False(company.FillCompany(own));
        Assert.Equal(("Other GmbH", ""), (own.Fornitore, own.Compilatore));

        // Nothing in the settings: nothing to fill
        Assert.False(new CompanyProfile().FillCompany(new Dcp()));

        // A plain new DCP starts with them
        Assert.Equal("Anna Muster", company.CreateDcp().Compilatore);
    }
}
