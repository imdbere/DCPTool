using DcpTool.Core.Import;
using DcpTool.Core.Model;
using DcpTool.Core.Timeline;
using DcpTool.Sources.Timelines;
using DcpTool.Tests.Shared;
using Xunit;
using static DcpTool.Sources.Tests.TestSupport;

namespace DcpTool.Sources.Tests.Timelines;

/// <summary>Timelines through the import service: a fake timeline reader, real files for the locator, faked tags.</summary>
public sealed class TimelineImportTests : IDisposable
{
    private const string Name = "Master KK 11_26 v1";
    private static readonly LineDefaults Defaults = new() { Ruolo = "PP", GenereSiae = "MC", TipoGenerazione = "1" };

    private readonly TempFolder _temp = new();
    private readonly FakeReader _audio = new();
    private readonly FakeTimelines _timelines = new();
    private readonly ImportService _service;
    private readonly string _drt;

    public TimelineImportTests()
    {
        _service = new ImportService(_audio, [new ArtlistSource(), new MusicmediaSource()], [_timelines],
            new MediaLocator(() => [], TimeSpan.FromSeconds(5)));
        _drt = Path.Combine(_temp.Path, "Master.drt");
        File.WriteAllText(_drt, "zip");
    }

    public void Dispose() => _temp.Dispose();

    private sealed class FakeTimelines : ITimelineReader
    {
        public List<TimelineClip> Clips { get; } = [];
        public double Length { get; set; } = 3560.54;
        public ImportException? Error { get; set; }

        public IReadOnlyList<string> FilePatterns => ["*.drt"];
        public bool CanRead(string path) => path.EndsWith(".drt", StringComparison.OrdinalIgnoreCase);

        public TimelineDocument Read(string path, CancellationToken cancellationToken = default)
        {
            if (Error is not null)
            {
                throw Error;
            }
            var root = new TimelineSequence("root", Name, 50, 3600, Length, [new TimelineTrack(TrackKind.Audio, 1, null, Clips)]);
            return new TimelineDocument(path, "DaVinci Resolve 21.2", root, new Dictionary<string, TimelineSequence> { ["root"] = root });
        }
    }

    /// <summary>A file heard for <paramref name="seconds"/> from second <paramref name="at"/>. The file exists when it has tags.</summary>
    private string Heard(string name, double at, double seconds, string[]? composers = null, string? copyright = null, bool exists = true,
        string? title = null, string album = "MSC067 Urban")
    {
        var path = Path.Combine(_temp.Path, "Musik", name);
        if (exists)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "x");
            _audio.Files[path] = Audio(path, title: title ?? Path.GetFileNameWithoutExtension(name), composers: composers, album: album,
                copyright: copyright, seconds: 240);
        }
        _timelines.Clips.Add(new TimelineClip { Name = name, FilePath = path, Start = (3600 + at) * 50, Duration = seconds * 50 });
        return path;
    }

    private ImportResult Import(IReadOnlyList<DcpLine>? existing = null, params string[] extra) =>
        _service.Import(new ImportRequest([_drt, .. extra], existing ?? [], Defaults), cancellationToken: TestContext.Current.CancellationToken);

    private static ImportMessage Message(ImportResult result, string code) => Assert.Single(result.Messages, m => m.Code == code);

    [Fact]
    public void LibraryMusicBecomesLinesWithTheTimeItIsHeard()
    {
        Heard("a.wav", 10, 42.3, composers: ["Jane Doe (GEMA)"]);
        Heard("OT Mahler.m4a", 0, 300);
        Heard("a.wav", 100, 0.1, composers: ["Jane Doe (GEMA)"]);

        var result = Import();

        var line = Assert.Single(result.NewLines);
        Assert.Equal("a", line.Titolo);
        Assert.Equal(TimeSpan.FromSeconds(43), line.Durata); // 42.4 s, rounded up
        Assert.Equal(TimeSpan.FromSeconds(240), line.Origin!.FileDuration);
        Assert.Equal(Name, line.Origin.Timeline);
        Assert.Equal(("PP", "MC", "1"), (line.Ruolo, line.GenereSiae, line.TipoGenerazione));
        Assert.Equal(new ImportedTimeline(Name, TimeSpan.FromSeconds(3560)), result.Timeline); // 3560.54 s: 59:20 as Resolve shows it

        Assert.Equal(["OT Mahler.m4a"], Message(result, "timeline-not-music").Args);
        Assert.Equal([Name, "59:20", 2, 1], Message(result, "timeline-summary").Args);
        Assert.False(result.HasErrors);
    }

    [Fact]
    public void MusicmediaFileNamesCountAsMusicWithoutComposerTags()
    {
        Heard("SCD0869_TK17.0_HEY_YEAH_A_3min.mp3", 0, 10);

        Assert.Single(Import().NewLines);
    }

    [Fact]
    public void AnArtlistSongTakesTheCueSheetNextToIt()
    {
        var song = Heard("Song.mp3", 0, 30, copyright: "Licensed for video by Artlist.io");
        _audio.Files[song] = Audio(song, title: "Song", performers: ["Band"], copyright: "Licensed for video by Artlist.io");
        WriteCueSheet(Path.GetDirectoryName(song)!, "cue_sheet_Song_1.xlsx", "Song", "Band", writer: "Jane Writer");

        var line = Assert.Single(Import().NewLines);

        Assert.Contains("Writer", line.AutoriText, StringComparison.Ordinal);
        Assert.Equal(TimeSpan.FromSeconds(30), line.Durata);
        Assert.Equal("artlist", line.Origin!.SourceId);
    }

    [Fact]
    public void AMissingLibraryFileGivesALineFromItsName()
    {
        var stored = Heard("MSC67_TK014_CONSISTENCY_AND_COHERENCE_Johannes_Huppertz_(GEMA)_Music_Sculptor_GmbH.wav", 0, 42.9, exists: false);
        Heard("OT übersetzungen.wav", 0, 12, exists: false);

        var result = Import();

        var line = Assert.Single(result.NewLines);
        Assert.Equal("CONSISTENCY AND COHERENCE", line.Titolo);
        Assert.Equal(TimeSpan.FromSeconds(43), line.Durata);
        Assert.True(line.Origin!.Incomplete);
        Assert.Equal(stored, line.Origin.FilePath);
        Assert.Equal([stored], Message(result, "timeline-file-missing").Args);
        Assert.Equal("OT übersetzungen.wav", Message(result, "timeline-audio-missing").File);
    }

    [Fact]
    public void ImportingAgainUpdatesDurataInsteadOfAddingALine()
    {
        var path = Heard("a.wav", 0, 42.3, composers: ["Jane Doe"]);
        var existing = new DcpLine
        {
            Titolo = "A (edited)",
            Durata = TimeSpan.FromSeconds(30),
            Origin = new LineOrigin { SourceId = "musicmedia", FilePath = path, Timeline = Name },
        };

        var result = Import([existing]);

        Assert.Empty(result.NewLines);
        var updated = Assert.Single(result.CompletedLines);
        Assert.Equal((existing.Id, "A (edited)", TimeSpan.FromSeconds(43)), (updated.Id, updated.Titolo, updated.Durata));
        Assert.Equal(["0:30", "0:43"], Message(result, "timeline-durata-changed").Args);
        Assert.Equal(TimeSpan.FromSeconds(30), existing.Durata); // the request's lines stay as they were
    }

    [Fact]
    public void AnUnchangedLineIsLeftAlone()
    {
        var path = Heard("a.wav", 0, 42.3, composers: ["Jane Doe"]);
        var existing = new DcpLine { Durata = TimeSpan.FromSeconds(43), Origin = new LineOrigin { FilePath = path, Timeline = Name } };

        var result = Import([existing]);

        Assert.Empty(result.NewLines);
        Assert.Empty(result.CompletedLines);
    }

    [Fact]
    public void ImportingAgainCompletesALineThatOnlyHadTheFileName()
    {
        var path = Heard("MSC67_TK014_TITLE_X.wav", 0, 10, composers: ["Jane Doe"]);
        var placeholder = new DcpLine
        {
            Titolo = "TITLE",
            Origin = new LineOrigin { SourceId = "musicmedia", FilePath = "/Volumes/N/Musik/MSC67_TK014_TITLE_X.wav", Incomplete = true, Timeline = Name },
        };

        var result = Import([placeholder]);

        var line = Assert.Single(result.CompletedLines);
        Assert.Equal(placeholder.Id, line.Id);
        Assert.Equal("Jane Doe", Assert.Single(line.Autori).FullName);
        Assert.Equal(path, line.Origin!.FilePath);
        Assert.Empty(result.NewLines);
    }

    [Fact]
    public void AFileAddedByHandGetsItsDurataFromTheTimeline()
    {
        var path = Heard("a.wav", 0, 20, composers: ["Jane Doe"]);
        var dropped = new DcpLine { Durata = TimeSpan.FromSeconds(240), Origin = new LineOrigin { FilePath = path } };

        var updated = Assert.Single(Import([dropped]).CompletedLines);

        Assert.Equal((dropped.Id, TimeSpan.FromSeconds(20), Name), (updated.Id, updated.Durata, updated.Origin!.Timeline));
    }

    [Fact]
    public void ALineOfAnotherTimelineIsNotTouched()
    {
        var path = Heard("a.wav", 0, 20, composers: ["Jane Doe"]);
        var other = new DcpLine { Durata = TimeSpan.FromSeconds(5), Origin = new LineOrigin { FilePath = path, Timeline = "Teil 1" } };

        var result = Import([other]);

        Assert.Single(result.NewLines);
        Assert.Empty(result.CompletedLines);
    }

    [Fact]
    public void ALineWhoseMusicWasCutIsReported()
    {
        Heard("a.wav", 0, 20, composers: ["Jane Doe"]);
        var cut = new DcpLine { Titolo = "B", Origin = new LineOrigin { FilePath = "N:\\Musik\\b.wav", Timeline = Name } };

        var message = Message(Import([cut]), "timeline-line-gone");

        Assert.Equal(("b.wav", ImportSeverity.Warning), (message.File, message.Severity));
        Assert.Equal([Name], message.Args);
    }

    [Fact]
    public void AnUnreadableTimelineIsAnError()
    {
        _timelines.Error = new ImportException("broken") { Code = "timeline-unsupported", Args = ["DaVinci Resolve 22.0"] };

        var result = Import();

        var message = Message(result, "timeline-unsupported");
        Assert.Equal((ImportSeverity.Error, "Master.drt"), (message.Severity, message.File));
        Assert.Equal(["DaVinci Resolve 22.0"], message.Args);
        Assert.Null(result.Timeline);
    }

    [Fact]
    public void TwoTimelinesDoNotSetTheProgrammeLength()
    {
        Heard("a.wav", 0, 20, composers: ["Jane Doe"]);
        var second = Path.Combine(_temp.Path, "Teil 2.drt");
        File.WriteAllText(second, "zip");

        var result = Import(null, second);

        Assert.Null(result.Timeline);
    }

    [Fact]
    public void TimelinesCanBeDroppedAndPicked()
    {
        Assert.True(_service.CanImport(_drt));
        Assert.Contains("*.drt", _service.FilePatterns);
        Assert.Contains("*.drt", SourcesRegistration.CreateDefault().FilePatterns);
    }

    /// <summary>
    /// Sportzeit 18: the 18-second cut-down "HEY YEAH" and the main mix "HEY YEAH A" of album SCD0869 are one piece of
    /// music, so one line with the time either is heard; a moment both play counts once.
    /// </summary>
    [Fact]
    public void VersionsOfOnePieceShareALine()
    {
        Heard("SCD0869_TK19.2_HEY_YEAH_18sec.mp3", 0, 18.04, composers: ["Lee, Andy"], title: "HEY YEAH", album: "SCD0869 Big Beats");
        Heard("SCD0869_TK17.0_HEY_YEAH_A_3min.mp3", 10, 100, composers: ["Lee, Andy|Loopmasters"], title: "HEY YEAH A", album: "SCD0869 Big Beats");
        Heard("SCD0870_TK17.0_HEY_YEAH_A_3min.mp3", 300, 10, composers: ["Lee, Andy"], title: "HEY YEAH A", album: "SCD0870 Other Album");

        var result = Import();

        Assert.Equal(2, result.NewLines.Count);
        var line = result.NewLines[0];
        Assert.Equal(("HEY YEAH", TimeSpan.FromSeconds(110)), (line.Titolo, line.Durata)); // 0 to 110 s
        Assert.Equal(["Andy Lee", "Loopmasters"], line.Autori.Select(a => a.FullName));
        Assert.Equal("SCD0869_TK19.2_HEY_YEAH_18sec.mp3", line.Origin!.FileName);
        Assert.Equal(["HEY YEAH", "SCD0869_TK19.2_HEY_YEAH_18sec.mp3, SCD0869_TK17.0_HEY_YEAH_A_3min.mp3"], Message(result, "timeline-versions-merged").Args);
        Assert.Equal("HEY YEAH A", result.NewLines[1].Titolo); // another album: another piece
    }

    [Fact]
    public void ImportingAgainFindsTheLineOfAllVersions()
    {
        var cut = Heard("SCD0869_TK19.2_HEY_YEAH_18sec.mp3", 0, 18, composers: ["Lee, Andy"], title: "HEY YEAH", album: "SCD0869 Big Beats");
        Heard("SCD0869_TK17.0_HEY_YEAH_A_3min.mp3", 100, 100, composers: ["Lee, Andy"], title: "HEY YEAH A", album: "SCD0869 Big Beats");
        var existing = new DcpLine { Titolo = "HEY YEAH", Durata = TimeSpan.FromSeconds(18), Origin = new LineOrigin { FilePath = cut, Timeline = Name } };

        var result = Import([existing]);

        Assert.Empty(result.NewLines);
        Assert.Equal((existing.Id, TimeSpan.FromSeconds(118)), (Assert.Single(result.CompletedLines).Id, result.CompletedLines[0].Durata));
    }

    [Fact]
    public void MissingVersionsShareALineToo()
    {
        Heard("SCD0869_TK19.2_HEY_YEAH_18sec.mp3", 0, 18, exists: false);
        Heard("SCD0869_TK17.0_HEY_YEAH_A_3min.mp3", 100, 100, exists: false);

        var line = Assert.Single(Import().NewLines);

        Assert.Equal(("HEY YEAH", "SCD0869", TimeSpan.FromSeconds(118)), (line.Titolo, line.SiglaNum, line.Durata));
    }

    [Theory]
    [InlineData("HEY YEAH A", "HEY YEAH")]
    [InlineData("HEY YEAH", "HEY YEAH")]
    [InlineData("HEY YEAH 18sec", "HEY YEAH")]
    [InlineData("HEY YEAH (30 sec)", "HEY YEAH")]
    [InlineData("Champions Of The World (a)", "Champions Of The World")]
    [InlineData("FORCEFIELDS 2", "FORCEFIELDS 2")]
    [InlineData("TAKE 5", "TAKE 5")]
    [InlineData("A", "A")]
    [InlineData("Fight the Competition", "Fight the Competition")]
    public void VersionMarksAreLeftOutOfTheTitle(string title, string expected) =>
        Assert.Equal(expected, ImportService.BaseTitle(title));

    [Theory]
    [InlineData(42.0, 42)]
    [InlineData(42.0004, 42)]
    [InlineData(42.001, 43)]
    [InlineData(0.2, 1)]
    [InlineData(0, 0)]
    public void DurataIsRoundedUpToTheSecond(double seconds, int expected) =>
        Assert.Equal(TimeSpan.FromSeconds(expected), ImportService.ToDurata(seconds));
}
