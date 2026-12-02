using System.Text.RegularExpressions;
using DcpTool.App.Localisation;
using DcpTool.Core.Import;
using DcpTool.Core.Model;
using DcpTool.Core.Rai;
using DcpTool.Core.Validation;
using DcpTool.Tests.Shared;
using Xunit;

namespace DcpTool.App.Tests;

/// <summary>
/// <see cref="MessageText"/> words the lower layers' codes in the UI language, with the arguments those layers give.
/// A code it doesn't know falls back to the English message, silently: in German and Italian that shows up here.
/// The issues are made by the real validator, so a change of its arguments breaks these tests, not the app.
/// </summary>
public class MessageTextTests
{
    private const string LineTitle = "Song 1";

    /// <summary>Every rule of <see cref="DcpValidator"/>: the change to a valid DCP that breaks it, and the purpose it is checked for.</summary>
    private static readonly Dictionary<string, (ValidationPurpose Purpose, Action<Dcp> Break)> Rules = new(StringComparer.Ordinal)
    {
        ["titolo-missing"] = (ValidationPurpose.Upload, d => d.TitoloItaliano = ""),
        ["sede-missing"] = (ValidationPurpose.Upload, d => d.Sede = ""),
        ["sede-unknown"] = (ValidationPurpose.Upload, d => d.Sede = "XX/99"),
        ["rete-missing"] = (ValidationPurpose.Upload, d => d.Rete = ""),
        ["rete-unknown"] = (ValidationPurpose.Upload, d => d.Rete = "TV9"),
        ["no-lines"] = (ValidationPurpose.Upload, d => d.Lines.Clear()),
        ["uorg-missing"] = (ValidationPurpose.Upload, d => d.Uorg = null),
        ["matricola-missing"] = (ValidationPurpose.Upload, d => d.Matricola = null),
        ["already-uploaded"] = (ValidationPurpose.Upload, d => d.Upload = FakeRai.Record(1, complete: true)),
        ["changed-since-upload"] = (ValidationPurpose.Upload, d => d.Upload = new UploadRecord { Complete = true, LinesSaved = 1, ContentHash = "0000000000000000" }),
        ["durata-missing"] = (ValidationPurpose.Upload, d => d.Durata = TimeSpan.Zero),
        ["durata-too-long"] = (ValidationPurpose.Upload, d => d.Durata = TimeSpan.FromHours(25)),
        ["trasmissione-missing"] = (ValidationPurpose.Upload, d => d.DataTrasmissione = null),
        ["trasmissione-out-of-range"] = (ValidationPurpose.Upload, d => d.DataTrasmissione = new DateOnly(1900, 1, 1)),
        ["registrazione-out-of-range"] = (ValidationPurpose.Upload, d => d.DataRegistrazione = new DateOnly(1900, 1, 1)),
        ["registrazione-after-trasmissione"] = (ValidationPurpose.Upload, d => d.DataRegistrazione = d.DataTrasmissione!.Value.AddDays(1)),
        ["line-titolo-missing"] = (ValidationPurpose.Upload, d => d.Lines[0].Titolo = ""),
        ["line-autori-missing"] = (ValidationPurpose.Upload, d => d.Lines[0].Autori = []),
        ["line-autore-cognome-missing"] = (ValidationPurpose.Upload, d => d.Lines[0].Autori = [new Autore("Citokid", "")]),
        ["line-durata-missing"] = (ValidationPurpose.Upload, d => d.Lines[0].Durata = TimeSpan.Zero),
        ["line-durata-too-long"] = (ValidationPurpose.Upload, d => d.Lines[0].Durata = TimeSpan.FromHours(25)),
        ["line-durata-exceeds-programme"] = (ValidationPurpose.Upload, d => d.Lines[0].Durata = d.Durata + TimeSpan.FromMinutes(1)),
        ["line-genere-missing"] = (ValidationPurpose.Upload, d => d.Lines[0].GenereSiae = ""),
        ["line-genere-unknown"] = (ValidationPurpose.Upload, d => d.Lines[0].GenereSiae = "ZZ"),
        ["line-ruolo-missing"] = (ValidationPurpose.Upload, d => d.Lines[0].Ruolo = ""),
        ["line-ruolo-unknown"] = (ValidationPurpose.Upload, d => d.Lines[0].Ruolo = "ZZ"),
        ["line-tipo-generazione-missing"] = (ValidationPurpose.Upload, d => d.Lines[0].TipoGenerazione = ""),
        ["line-tipo-generazione-unknown"] = (ValidationPurpose.Upload, d => d.Lines[0].TipoGenerazione = "ZZ"),
        ["line-marca-missing"] = (ValidationPurpose.Upload, d => d.Lines[0].Marca = ""),
        ["line-marca-unknown"] = (ValidationPurpose.Upload, d => d.Lines[0].Marca = "No Such Label 4711"),
        ["line-edizione-unknown"] = (ValidationPurpose.Upload, d => d.Lines[0].Edizione = "Artlist Publishing"),
    };

    /// <summary>Variants of a rule whose text depends on an argument.</summary>
    private static readonly (string Code, Action<Dcp> Break)[] Variants =
    [
        ("already-uploaded", d => d.Upload = FakeRai.Record(4, complete: false)),
        ("already-uploaded", d => d.Upload = new UploadRecord { LinesSaved = 4, Complete = false }),
        ("line-autori-missing", d =>
        {
            d.Lines[0].Autori = [];
            d.Lines[0].Origin = new LineOrigin { SourceId = "artlist", Incomplete = true };
        }),
    ];

    public static TheoryData<string> Languages => ["en", "de", "it"];

    private static readonly Regex LeftOverPlaceholder = new(@"\{\d", RegexOptions.None, TimeSpan.FromSeconds(1));

    private static Dcp Valid()
    {
        var dcp = Harness.UploadableDcp(lines: 1);
        dcp.Lines[0].Titolo = LineTitle;
        return dcp;
    }

    private static List<ValidationIssue> IssuesOf(string code, ValidationPurpose purpose, Action<Dcp> change)
    {
        var dcp = Valid();
        change(dcp);
        var issues = DcpValidator.Validate(dcp, purpose).Where(i => i.Code == code).ToList();
        Assert.True(issues.Count > 0, $"The change for {code} doesn't produce it any more");
        return issues;
    }

    private static void AssertWorded(ValidationIssue issue, string language)
    {
        var text = MessageText.Issue(issue, _ => LineTitle);
        Assert.False(string.IsNullOrWhiteSpace(text), issue.Code);
        Assert.DoesNotMatch(LeftOverPlaceholder, text);
        if (language != "en")
        {
            // The English message would mean: no text for this code (or its arguments), the fallback was used
            Assert.False(text.Contains(issue.Message, StringComparison.Ordinal), $"{issue.Code} is not translated: {text}");
        }

        if (issue.LineNumber is { } number)
        {
            Assert.Contains(number.ToString(System.Globalization.CultureInfo.InvariantCulture), text, StringComparison.Ordinal);
            Assert.Contains(LineTitle, text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void ValidDcpHasNoIssues() => Assert.Empty(DcpValidator.Validate(Valid(), ValidationPurpose.Upload));

    [Fact]
    public void EveryRuleOfTheValidatorIsInTheTable()
    {
        // The codes as the validator's source writes them: "code" literals, and the prefixes CheckCode completes
        var source = File.ReadAllText(Path.Combine(TestPaths.RepositoryRoot(), "src", "DcpTool.Core", "Validation", "DcpValidator.cs"));
        var literals = Regex.Matches(source, @"""([a-z]+(?:-[a-z]+)+)""").Select(m => m.Groups[1].Value).ToHashSet(StringComparer.Ordinal);
        var prefixes = Regex.Matches(source, @"CheckCode\([^;]*?""([a-z-]+)""\s*,\s*nameof").Select(m => m.Groups[1].Value).ToHashSet(StringComparer.Ordinal);
        Assert.NotEmpty(prefixes);
        var codes = literals.Except(prefixes).Concat(prefixes.SelectMany(p => new[] { p + "-missing", p + "-unknown" }));

        Assert.Empty(codes.Where(c => !Rules.ContainsKey(c)).Select(c => "not in the table: " + c));
    }

    [Theory]
    [MemberData(nameof(Languages))]
    public Task EveryValidationIssueIsWorded(string language) => Ui.Run(() =>
    {
        foreach (var (code, (purpose, change)) in Rules)
        {
            foreach (var issue in IssuesOf(code, purpose, change))
            {
                AssertWorded(issue, language);
            }
        }

        foreach (var (code, change) in Variants)
        {
            foreach (var issue in IssuesOf(code, ValidationPurpose.Upload, change))
            {
                AssertWorded(issue, language);
            }
        }
    }, language);

    [Theory]
    [MemberData(nameof(Languages))]
    public Task EveryImportMessageIsWorded(string language) => Ui.Run(() =>
    {
        // The codes and arguments ImportService and the sources give (ImportService.Add, ImportException.Code)
        (string Code, object[] Args)[] messages =
        [
            ("file-not-found", []), ("unsupported-file-type", []), ("no-source", []), ("artlist-cue-sheet-missing", []),
            ("not-a-cue-sheet", []), ("audio-unreadable", []), ("read-failed", ["Access denied"]),
            ("line-completed", ["SONG TITLE"]), ("sidecar-unmatched", []),
        ];
        foreach (var (code, args) in messages)
        {
            var english = "English text of " + code;
            var text = MessageText.Import(new ImportMessage(ImportSeverity.Warning, "song.wav", english) { Code = code, Args = args });
            Assert.StartsWith("song.wav: ", text, StringComparison.Ordinal);
            Assert.DoesNotMatch(LeftOverPlaceholder, text);
            Assert.DoesNotContain(english, text, StringComparison.Ordinal);
            Assert.All(args, a => Assert.Contains((string)a, text, StringComparison.Ordinal));
        }
    }, language);

    [Theory]
    [MemberData(nameof(Languages))]
    public Task EveryRaiErrorIsWorded(string language) => Ui.Run(() =>
    {
        const string English = "The client's English message";
        var errors = Enum.GetValues<RaiErrorKind>().Select(k => new RaiException(k, English))
            .Concat(new[] { RaiException.TooManySessions, RaiException.DraftNotFound, RaiException.FormChanged }
                .Select(code => new RaiException(RaiErrorKind.UnexpectedPage, English) { Code = code }));
        foreach (var ex in errors)
        {
            var text = MessageText.Rai(ex);
            Assert.False(string.IsNullOrWhiteSpace(text));
            Assert.DoesNotMatch(LeftOverPlaceholder, text);
            Assert.True(text != English, $"{ex.Kind}/{ex.Code} has no text of its own");
        }
    }, language);
}
