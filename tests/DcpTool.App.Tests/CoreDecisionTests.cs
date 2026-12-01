using DcpTool.Core.Library;
using DcpTool.Core.Model;
using DcpTool.Core.Persistence;
using DcpTool.Core.Rai;
using Xunit;

namespace DcpTool.App.Tests;

/// <summary>
/// The decisions the window takes, moved out of the view model into Core so they can be tested as tables: the next
/// Puntata, what the start does with a recovery snapshot, and which line one of RAI's messages names.
/// </summary>
public class CoreDecisionTests
{
    private static LibraryEntry Entry(string title, int? puntata, int? uorg = null, int? matricola = null, bool preset = false) =>
        new($"/lib/{title} {puntata}.dcp", $"{title} {puntata}.dcp", preset, title, "", puntata, null, 3, LibraryUploadState.NotUploaded, null, DateTime.UnixEpoch)
        {
            Uorg = uorg,
            Matricola = matricola,
        };

    public static TheoryData<string, LibraryEntry[], Programme, int?, Dcp?, int?> NextPuntataCases => new()
    {
        { "nothing known", [], new("Kompass", null, null), null, null, null },
        { "highest plus one, in any order", [Entry("Kompass", 12), Entry("Kompass", 3), Entry("Kompass", 11)], new("Kompass", null, null), null, null, 13 },
        { "title in any case, trimmed", [Entry(" KOMPASS ", 7)], new("kompass", null, null), null, null, 8 },
        { "another title doesn't count", [Entry("Kompass Magazin", 40)], new("Kompass", null, null), null, null, null },
        { "presets don't count", [Entry("Kompass", 99, preset: true), Entry("Kompass", 4)], new("Kompass", null, null), null, null, 5 },
        { "without Puntata doesn't count", [Entry("Kompass", null)], new("Kompass", null, null), null, null, null },
        { "same title, other Matricola", [Entry("Kompass", 12, 9016, 1), Entry("Kompass", 40, 9016, 2)], new("Kompass", 9016, 1), null, null, 13 },
        { "same Matricola, other Uorg", [Entry("Kompass", 40, 9017, 1), Entry("Kompass", 12, 9016, 1)], new("Kompass", 9016, 1), null, null, 13 },
        { "same Matricola, other title", [Entry("Kompass (alt)", 20, 9016, 1)], new("Kompass", 9016, 1), null, null, 21 },
        { "one side without Matricola: by title", [Entry("Kompass", 12)], new("Kompass", 9016, 1), null, null, 13 },
        { "no title and no Matricola matches nothing", [Entry("", 12)], new("", null, null), null, null, null },
        { "at least after", [Entry("Kompass", 3)], new("Kompass", null, null), 20, null, 21 },
        { "the open DCP counts", [Entry("Kompass", 3)], new("Kompass", null, null), null, new Dcp { TitoloItaliano = "Kompass", Puntata = 9 }, 10 },
        { "the open DCP of another programme doesn't", [Entry("Kompass", 3)], new("Kompass", null, null), null, new Dcp { TitoloItaliano = "Other", Puntata = 9 }, 4 },
    };

    [Theory]
    [MemberData(nameof(NextPuntataCases))]
    public void NextPuntata(string why, LibraryEntry[] library, Programme programme, int? atLeastAfter, Dcp? open, int? expected) =>
        Assert.True(expected == EpisodeNumbering.NextPuntata(library, programme, atLeastAfter, open), why);

    private static RecoveredSession Session(bool unsaved, string? file, bool content = true) =>
        new(content ? new Dcp { TitoloItaliano = "Kompass" } : new Dcp(), file, unsaved, DateTimeOffset.UnixEpoch);

    [Theory]
    //      unsaved, file,      exists, content -> open file, unsaved, check file
    [InlineData(false, "a.dcp", true, true, true, false, true)] // the file is the truth
    [InlineData(false, "a.dcp", false, true, false, false, false)] // file gone: the snapshot, clean
    [InlineData(true, "a.dcp", true, true, false, true, true)] // unsaved work wins, the file is checked for changes
    [InlineData(true, "a.dcp", false, true, false, true, false)]
    [InlineData(true, "a.dcp", true, false, false, true, true)] // an emptied DCP of a file is still a change
    [InlineData(true, null, false, true, false, true, false)] // a new DCP with something in it
    [InlineData(true, null, false, false, false, false, false)] // an untouched new DCP: nothing to ask about later
    [InlineData(true, null, true, true, false, true, false)] // "exists" without a file can't be
    public void RestorePlanTable(bool unsaved, string? file, bool exists, bool content, bool openFile, bool markUnsaved, bool checkFile) =>
        Assert.Equal(new RestorePlan(openFile, markUnsaved, checkFile), RestorePlan.For(Session(unsaved, file, content), exists));

    [Fact]
    public void ACommandLineFileAsksOnlyBeforeReplacingUnsavedWork()
    {
        Assert.False(RestorePlan.AskBeforeOpeningArgument(null));
        Assert.False(RestorePlan.AskBeforeOpeningArgument(Session(unsaved: false, "a.dcp")));
        Assert.True(RestorePlan.AskBeforeOpeningArgument(Session(unsaved: true, "a.dcp")));
        Assert.True(RestorePlan.AskBeforeOpeningArgument(Session(unsaved: true, null)));
    }

    [Theory]
    [InlineData(nameof(Dcp.TitoloItaliano))]
    [InlineData(nameof(Dcp.TitoloOriginale))]
    [InlineData(nameof(Dcp.Sottotitolo))]
    [InlineData(nameof(Dcp.Puntata))]
    [InlineData(nameof(Dcp.Lines))]
    public void ContentIsAnyOfTheseFields(string field)
    {
        var dcp = new Dcp();
        Assert.False(RestorePlan.HasContent(dcp));
        switch (field)
        {
            case nameof(Dcp.TitoloItaliano): dcp.TitoloItaliano = "x"; break;
            case nameof(Dcp.TitoloOriginale): dcp.TitoloOriginale = "x"; break;
            case nameof(Dcp.Sottotitolo): dcp.Sottotitolo = "x"; break;
            case nameof(Dcp.Puntata): dcp.Puntata = 1; break;
            default: dcp.Lines.Add(new DcpLine()); break;
        }

        Assert.True(RestorePlan.HasContent(dcp));
    }

    [Fact]
    public void BlankTitlesAreNoContent() =>
        Assert.False(RestorePlan.HasContent(new Dcp { TitoloItaliano = "  ", Sottotitolo = "\t" }));

    [Theory]
    // The three messages of the real page Fixtures/real/form-edizione-rejected.html (DcpTool.Rai.Tests), decoded
    [InlineData("L'edizione dell'opera 6 non è valida", 8, 6)]
    [InlineData("L'edizione dell'opera 7 non è valida", 8, 7)]
    [InlineData("L'edizione dell'opera 8 non è valida", 8, 8)]
    [InlineData("L'edizione dell'Opera 2 non è valida", 8, 2)]
    [InlineData("opera  3: titolo mancante", 8, 3)]
    [InlineData("L'edizione dell'opera 9 non è valida", 8, null)] // more than the DCP has
    [InlineData("L'edizione dell'opera 0 non è valida", 8, null)]
    [InlineData("Sessione scaduta", 8, null)]
    [InlineData("Operazione non riuscita 5", 8, null)]
    [InlineData("opera 99999999999999", 8, null)]
    [InlineData("", 8, null)]
    public void PortalMessageNamesALine(string message, int lineCount, int? expected) =>
        Assert.Equal(expected, PortalLineNumber.Find(message, lineCount));
}
