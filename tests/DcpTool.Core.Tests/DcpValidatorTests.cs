using DcpTool.Core.Model;
using DcpTool.Core.Validation;
using DcpTool.Core.Workflow;
using Xunit;

namespace DcpTool.Core.Tests;

/// <summary>
/// The validator is the single gate before upload and export. Each rule is tested from a DCP that has no issue at
/// all, changed in one place: the change must give exactly the expected issues, with severity, field and line.
/// </summary>
public class DcpValidatorTests
{
    /// <summary>A DCP without any issue, for upload and for the document. Two lines, so line numbers are checked.</summary>
    private static Dcp Valid() => new()
    {
        TitoloItaliano = "Kompass",
        Sede = "BZ/16",
        Rete = "TV1",
        Uorg = 9016,
        Matricola = 123456,
        DataTrasmissione = new DateOnly(2026, 11, 18),
        Durata = TimeSpan.FromMinutes(25),
        Lines =
        [
            new DcpLine { Titolo = "Morgenlicht", Autori = [new Autore("Anna", "Rossi")], Durata = TimeSpan.FromSeconds(72), Marca = "Sonoton" },
            new DcpLine { Titolo = "Abendrot", Autori = [new Autore("Jeff", "Montgomery")], Durata = TimeSpan.FromSeconds(90), Marca = "Sonoton" },
        ],
    };

    [Theory]
    [InlineData(ValidationPurpose.Upload)]
    [InlineData(ValidationPurpose.Document)]
    public void AValidDcpHasNoIssues(ValidationPurpose purpose) =>
        Assert.Empty(DcpValidator.Validate(Valid(), purpose));

    private static readonly Dictionary<string, Action<Dcp>> Changes = new(StringComparer.Ordinal)
    {
        ["no title"] = d => d.TitoloItaliano = " ",
        ["no sede"] = d => d.Sede = "",
        ["unknown sede"] = d => d.Sede = "XX/99",
        ["no rete"] = d => d.Rete = " ",
        ["unknown rete"] = d => d.Rete = "TV9",
        ["no lines"] = d => d.Lines.Clear(),
        ["no uorg"] = d => d.Uorg = null,
        ["uorg 0"] = d => d.Uorg = 0,
        ["no matricola"] = d => d.Matricola = null,
        ["uploaded"] = d => d.Upload = new UploadRecord { Complete = true, LinesSaved = 2 },
        ["partly uploaded"] = d => d.Upload = new UploadRecord { Complete = false, LinesSaved = 1, Codice = "1000001-00" },
        ["changed after upload"] = d =>
        {
            d.Upload = new UploadRecord { Complete = true, LinesSaved = 2, ContentHash = DcpFingerprint.Compute(d) };
            d.Lines[1].Titolo = "Abendrot (neu)";
        },
        ["no durata"] = d => d.Durata = TimeSpan.Zero,
        ["durata 24h"] = d => d.Durata = TimeSpan.FromHours(24),
        ["recorded after broadcast"] = d => d.DataRegistrazione = d.DataTrasmissione!.Value.AddDays(1),
        ["recorded on broadcast day"] = d => d.DataRegistrazione = d.DataTrasmissione,
        ["no broadcast date"] = d => d.DataTrasmissione = null,
        ["broadcast in year 1"] = d => d.DataTrasmissione = new DateOnly(1, 1, 3),
        ["broadcast in 1949"] = d => d.DataTrasmissione = new DateOnly(1949, 12, 31),
        ["broadcast in 1950"] = d => d.DataTrasmissione = new DateOnly(1950, 1, 1),
        ["broadcast in 2100"] = d => d.DataTrasmissione = new DateOnly(2100, 12, 31),
        ["broadcast in 2101"] = d => d.DataTrasmissione = new DateOnly(2101, 1, 1),
        ["broadcast on the last day"] = d => d.DataTrasmissione = DateOnly.MaxValue,
        ["recorded in year 1"] = d => d.DataRegistrazione = DateOnly.MinValue,
        ["recorded in 2101"] = d =>
        {
            d.DataTrasmissione = new DateOnly(2100, 12, 31);
            d.DataRegistrazione = new DateOnly(2101, 1, 1);
        },
        ["line without titolo"] = d => d.Lines[1].Titolo = " ",
        ["line without autori"] = d => d.Lines[1].Autori = [new Autore(" ", "")],
        ["incomplete artlist line"] = d =>
        {
            d.Lines[1].Autori = [];
            d.Lines[1].Origin = new LineOrigin { SourceId = "artlist", Incomplete = true };
        },
        ["author without cognome"] = d => d.Lines[1].Autori = [new Autore("Jeff", "Montgomery"), new Autore("Madonna", "")],
        ["line without durata"] = d => d.Lines[1].Durata = TimeSpan.Zero,
        ["line durata 24h"] = d => d.Lines[1].Durata = TimeSpan.FromHours(24),
        ["line longer than programme"] = d => d.Lines[1].Durata = TimeSpan.FromMinutes(26),
        ["line longer, programme unknown"] = d =>
        {
            d.Durata = TimeSpan.Zero;
            d.Lines[1].Durata = TimeSpan.FromMinutes(26);
        },
        ["no genere"] = d => d.Lines[1].GenereSiae = "",
        ["unknown genere"] = d => d.Lines[1].GenereSiae = "XX",
        ["genere lower case"] = d => d.Lines[1].GenereSiae = " ml ",
        ["no ruolo"] = d => d.Lines[1].Ruolo = " ",
        ["unknown ruolo"] = d => d.Lines[1].Ruolo = "XX",
        ["no tipo"] = d => d.Lines[1].TipoGenerazione = "",
        ["unknown tipo"] = d => d.Lines[1].TipoGenerazione = "5",
        ["no marca"] = d => d.Lines[1].Marca = " ",
        ["marca unknown to rai"] = d => d.Lines[1].Marca = "No Such Label Anywhere",
        ["marca in other case"] = d => d.Lines[1].Marca = " sonoton ",
        ["edizione"] = d => d.Lines[1].Edizione = "Some Publisher",
        ["edizione known to rai"] = d => d.Lines[1].Edizione = " sugar music ",
    };

    private const ValidationPurpose U = ValidationPurpose.Upload;
    private const ValidationPurpose D = ValidationPurpose.Document;

    /// <summary>Change, purpose, expected issues as "code severity field line", separated by ", "; empty for none.</summary>
    private static readonly (string Change, ValidationPurpose Purpose, string Expected)[] RuleRows =
    [
        ("no title", U, "titolo-missing E TitoloItaliano"),
        ("no title", D, "titolo-missing E TitoloItaliano"),
        ("no sede", U, "sede-missing E Sede"),
        ("no sede", D, "sede-missing E Sede"),
        ("unknown sede", U, "sede-unknown E Sede"),
        ("unknown sede", D, "sede-unknown W Sede"),
        ("no rete", U, "rete-missing E Rete"),
        ("no rete", D, ""),
        ("unknown rete", U, "rete-unknown W Rete"),
        ("unknown rete", D, ""),
        ("no lines", U, "no-lines E Lines"),
        ("no lines", D, ""),
        ("no uorg", U, "uorg-missing W Uorg"),
        ("uorg 0", U, "uorg-missing W Uorg"),
        ("no uorg", D, ""),
        ("no matricola", U, "matricola-missing W Matricola"),
        ("no matricola", D, ""),
        ("uploaded", U, "already-uploaded W Upload"),
        ("partly uploaded", U, "already-uploaded W Upload"),
        ("uploaded", D, ""),
        ("changed after upload", U, "already-uploaded W Upload, changed-since-upload W Upload"),
        ("changed after upload", D, ""),
        ("no durata", U, "durata-missing E Durata"),
        ("no durata", D, "durata-missing E Durata"),
        ("durata 24h", U, "durata-too-long E Durata"),
        ("durata 24h", D, "durata-too-long E Durata"),
        ("recorded after broadcast", U, "registrazione-after-trasmissione W DataRegistrazione"),
        ("recorded after broadcast", D, "registrazione-after-trasmissione W DataRegistrazione"),
        ("recorded on broadcast day", U, ""),
        ("no broadcast date", U, "trasmissione-missing E DataTrasmissione"),
        ("no broadcast date", D, "trasmissione-missing E DataTrasmissione"),
        ("broadcast in year 1", U, "trasmissione-out-of-range E DataTrasmissione"),
        ("broadcast in year 1", D, "trasmissione-out-of-range E DataTrasmissione"),
        ("broadcast in 1949", U, "trasmissione-out-of-range E DataTrasmissione"),
        ("broadcast in 1950", U, ""),
        ("broadcast in 2100", U, ""),
        ("broadcast in 2101", U, "trasmissione-out-of-range E DataTrasmissione"),
        ("broadcast on the last day", U, "trasmissione-out-of-range E DataTrasmissione"),
        ("recorded in year 1", U, "registrazione-out-of-range E DataRegistrazione"),
        ("recorded in year 1", D, "registrazione-out-of-range E DataRegistrazione"),
        ("recorded in 2101", U, "registrazione-out-of-range E DataRegistrazione"),
        ("line without titolo", U, "line-titolo-missing E Titolo 2"),
        ("line without titolo", D, "line-titolo-missing W Titolo 2"),
        ("line without autori", U, "line-autori-missing E Autori 2"),
        ("line without autori", D, "line-autori-missing W Autori 2"),
        ("incomplete artlist line", U, "line-autori-missing E Autori 2"),
        ("author without cognome", U, "line-autore-cognome-missing W Autori 2"),
        ("author without cognome", D, "line-autore-cognome-missing W Autori 2"),
        ("line without durata", U, "line-durata-missing E Durata 2"),
        ("line without durata", D, "line-durata-missing W Durata 2"),
        ("line durata 24h", U, "line-durata-too-long E Durata 2"),
        ("line durata 24h", D, "line-durata-too-long E Durata 2"),
        ("line longer than programme", U, "line-durata-exceeds-programme W Durata 2"),
        ("line longer than programme", D, "line-durata-exceeds-programme W Durata 2"),
        ("line longer, programme unknown", U, "durata-missing E Durata"),
        ("no genere", U, "line-genere-missing E GenereSiae 2"),
        ("no genere", D, "line-genere-missing W GenereSiae 2"),
        ("unknown genere", U, "line-genere-unknown W GenereSiae 2"),
        ("unknown genere", D, "line-genere-unknown W GenereSiae 2"),
        ("genere lower case", U, ""),
        ("no ruolo", U, "line-ruolo-missing E Ruolo 2"),
        ("no ruolo", D, "line-ruolo-missing W Ruolo 2"),
        ("unknown ruolo", U, "line-ruolo-unknown W Ruolo 2"),
        ("no tipo", U, "line-tipo-generazione-missing E TipoGenerazione 2"),
        ("no tipo", D, "line-tipo-generazione-missing W TipoGenerazione 2"),
        ("unknown tipo", U, "line-tipo-generazione-unknown W TipoGenerazione 2"),
        ("no marca", U, "line-marca-missing W Marca 2"),
        ("no marca", D, "line-marca-missing W Marca 2"),
        ("marca unknown to rai", U, "line-marca-unknown W Marca 2"),
        ("marca unknown to rai", D, ""),
        ("marca in other case", U, ""),
        ("edizione", U, "line-edizione-unknown W Edizione 2"),
        ("edizione", D, ""),
        ("edizione known to rai", U, ""),
    ];

    public static TheoryData<string, ValidationPurpose, string> Rules
    {
        get
        {
            var data = new TheoryData<string, ValidationPurpose, string>();
            foreach (var (change, purpose, expected) in RuleRows)
            {
                data.Add(change, purpose, expected);
            }

            return data;
        }
    }

    [Theory]
    [MemberData(nameof(Rules))]
    public void EachRule(string change, ValidationPurpose purpose, string expected)
    {
        var dcp = Valid();
        Changes[change](dcp);

        var issues = DcpValidator.Validate(dcp, purpose);

        Assert.Equal(Expected(expected), issues.Select(Describe));
        Assert.All(issues, i => Assert.Contains(i.Code, DcpValidator.Codes));
        foreach (var issue in issues.Where(i => i.LineNumber is { } n))
        {
            // A line's issue points at that line and names it in the message
            Assert.Equal(dcp.Lines[issue.LineNumber!.Value - 1].Id, issue.LineId);
            Assert.StartsWith($"Line {issue.LineNumber}", issue.Message, StringComparison.Ordinal);
        }
    }

    /// <summary>The table covers every code the validator can report, and the list of codes is complete.</summary>
    [Fact]
    public void EveryCodeIsTested()
    {
        var tested = RuleRows
            .SelectMany(row => Expected(row.Expected))
            .Select(e => e.Split(' ')[0])
            .ToHashSet(StringComparer.Ordinal);
        Assert.Empty(DcpValidator.Codes.Except(tested, StringComparer.Ordinal));
        Assert.Equal(DcpValidator.Codes.Count, DcpValidator.Codes.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void ArgumentsCarryTheValuesOfTheMessage()
    {
        var dcp = Valid();
        dcp.Sede = "XX/99";
        dcp.Lines[1].Marca = " No Such Label ";
        dcp.Lines[1].Ruolo = "XX";
        dcp.Upload = new UploadRecord { Complete = false, LinesSaved = 1, Codice = "1000001-00", UploadedAt = new DateTimeOffset(2026, 11, 16, 10, 0, 0, TimeSpan.Zero) };
        var issues = DcpValidator.Validate(dcp, ValidationPurpose.Upload).ToDictionary(i => i.Code, StringComparer.Ordinal);

        Assert.Equal(["XX/99"], issues["sede-unknown"].Args);
        Assert.Equal(["No Such Label"], issues["line-marca-unknown"].Args);
        Assert.Equal(["XX"], issues["line-ruolo-unknown"].Args);
        Assert.Equal([dcp.Upload.UploadedAt.LocalDateTime, false, 1, 2, "1000001-00"], issues["already-uploaded"].Args);
        Assert.Contains("1000001-00", issues["already-uploaded"].Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ValidationBlocksUploadWithoutAutoriButNotTheDocument()
    {
        var dcp = Valid();
        dcp.Lines[0].Autori = [];
        Assert.True(DcpValidator.HasErrors(DcpValidator.Validate(dcp, ValidationPurpose.Upload)));
        Assert.False(DcpValidator.HasErrors(DcpValidator.Validate(dcp, ValidationPurpose.Document)));
    }

    private static string[] Expected(string expected) =>
        expected.Split(", ", StringSplitOptions.RemoveEmptyEntries);

    private static string Describe(ValidationIssue issue) =>
        $"{issue.Code} {(issue.IsError ? "E" : "W")} {issue.Field}{(issue.LineNumber is { } n ? " " + n : "")}";
}
