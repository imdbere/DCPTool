using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using DcpTool.Core.Import;
using DcpTool.Core.Model;
using DcpTool.Tests.Shared;
using Xunit;
using static DcpTool.Sources.Tests.TestSupport;

namespace DcpTool.Sources.Tests;

public sealed class ImportServiceTests : IDisposable
{
    private static readonly LineDefaults Defaults = new() { Ruolo = "PP", GenereSiae = "MC", TipoGenerazione = "1" };

    private readonly TempFolder _temp = new();
    private readonly string _dir;
    private readonly FakeReader _reader = new();
    private readonly ImportService _service;

    public ImportServiceTests()
    {
        _dir = _temp.Path;
        _service = new ImportService(_reader, [new ArtlistSource(), new MusicmediaSource()]);
    }

    public void Dispose() => _temp.Dispose();

    private ImportResult Import(IReadOnlyList<string> paths, IReadOnlyList<DcpLine>? existing = null, ImportService? service = null) =>
        (service ?? _service).Import(new ImportRequest(paths, existing ?? [], Defaults), cancellationToken: TestContext.Current.CancellationToken);

    private static string Touch(string dir, string name)
    {
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, name);
        File.WriteAllText(path, "x");
        return path;
    }

    [Fact]
    public void ImportsFolderSortedAndAppliesDefaults()
    {
        foreach (var n in new[] { "b.mp3", "a.mp3" })
        {
            var p = Touch(_dir, n);
            _reader.Files[p] = Audio(p, title: n, composers: ["Jane Doe"], album: "SCD 1 - X");
        }
        Touch(_dir, "readme.txt");

        var result = Import([_dir]);

        Assert.Equal(["a.mp3", "b.mp3"], result.NewLines.Select(l => l.Titolo));
        Assert.All(result.NewLines, l => { Assert.Equal("PP", l.Ruolo); Assert.Equal("MC", l.GenereSiae); Assert.Equal("1", l.TipoGenerazione); });
        Assert.Empty(result.Messages);
    }

    [Fact]
    public void AFileGivenAsItselfAndThroughItsFolderIsImportedOnce()
    {
        var a = Touch(_dir, "a.mp3");
        _reader.Files[a] = Audio(a, title: "A");

        var result = Import([_dir, a, a.ToUpperInvariant()]);

        Assert.Equal(["A"], result.NewLines.Select(l => l.Titolo));
    }

    [Fact]
    public void BadFileDoesNotStopOthers()
    {
        var good = Touch(_dir, "good.mp3");
        var bad = Touch(_dir, "bad.mp3");
        _reader.Files[good] = Audio(good, title: "Good");

        var result = Import([bad, good]);

        Assert.Single(result.NewLines);
        var msg = Assert.Single(result.Messages);
        Assert.Equal(ImportSeverity.Error, msg.Severity);
        Assert.Equal("bad.mp3", msg.File);
    }

    [Fact]
    public void AMissingFileIsAnError()
    {
        var result = Import([Path.Combine(_dir, "gone.mp3")]);
        var message = Assert.Single(result.Messages);
        Assert.Equal((ImportSeverity.Error, "file-not-found", "gone.mp3"), (message.Severity, message.Code, message.File));
    }

    [Fact]
    public void AnUnsupportedFileIsAWarning()
    {
        var result = Import([Touch(_dir, "notes.pdf")]);
        Assert.Equal((ImportSeverity.Warning, "unsupported-file-type"), (Assert.Single(result.Messages).Severity, result.Messages[0].Code));
    }

    [Fact]
    public void AFolderThatCantBeListedIsAnError()
    {
        var locked = Path.Combine(_dir, "locked");
        Directory.CreateDirectory(locked);
        using var _ = DenyListing(locked);

        var result = Import([locked]);

        Assert.Empty(result.NewLines);
        var message = Assert.Single(result.Messages);
        Assert.Equal((ImportSeverity.Error, "read-failed", "locked"), (message.Severity, message.Code, message.File));
    }

    /// <summary>No source recognises the file: an error, not a blank line.</summary>
    [Fact]
    public void AFileNoSourceRecognisesIsAnError()
    {
        var a = Touch(_dir, "a.mp3");
        _reader.Files[a] = Audio(a, title: "A");

        var result = Import([a], service: new ImportService(_reader, [new ArtlistSource()]));

        Assert.Empty(result.NewLines);
        Assert.Equal("no-source", Assert.Single(result.Messages).Code);
    }

    /// <summary>On a tie the source registered first wins, so the order of registration is the priority.</summary>
    [Fact]
    public void ATieGoesToTheSourceRegisteredFirst()
    {
        var a = Touch(_dir, "a.mp3");
        _reader.Files[a] = Audio(a, title: "A");

        Assert.Equal("first", Assert.Single(Import([a], service: new ImportService(_reader, [new FixedSource("first", 10), new FixedSource("second", 10)])).NewLines).Origin!.SourceId);
        Assert.Equal("second", Assert.Single(Import([a], service: new ImportService(_reader, [new FixedSource("first", 10), new FixedSource("second", 11)])).NewLines).Origin!.SourceId);
    }

    [Theory]
    [InlineData(CueSheetStyle.InlineStrings)]
    [InlineData(CueSheetStyle.Artlist)]
    public void CueSheetNextToAudioIsUsedWithoutBeingDropped(CueSheetStyle style)
    {
        var mp3 = Touch(_dir, "Damon Power - Up Until Sunrise.mp3");
        _reader.Files[mp3] = Audio(mp3, title: "Up Until Sunrise", performers: ["Damon Power"]);
        WriteCueSheet(_dir, "cue_sheet_Up_Until_Sunrise_6001971.xlsx", "Up Until Sunrise", "Damon Power", "Youval Ziso", style: style);

        var result = Import([mp3]);

        var line = Assert.Single(result.NewLines);
        Assert.Equal([new Autore("Youval", "Ziso")], line.Autori);
        Assert.Equal(("artlist", "cue_sheet_Up_Until_Sunrise_6001971.xlsx"), (line.Origin!.SourceId, line.Origin.SidecarFile));
        Assert.Equal("123456", line.SiglaNum);
        Assert.Empty(result.Messages);
    }

    [Fact]
    public void ArtlistFileWithoutCueSheetWarns()
    {
        var mp3 = Touch(_dir, "song.mp3");
        _reader.Files[mp3] = Audio(mp3, title: "Song", performers: ["Band"], copyright: "Licensed for video by Artlist.io");

        var result = Import([mp3]);

        Assert.True(result.NewLines.Single().Origin!.Incomplete);
        var msg = Assert.Single(result.Messages);
        Assert.Equal(ImportSeverity.Warning, msg.Severity);
        Assert.Equal("song.mp3", msg.File);
    }

    [Theory]
    [InlineData(CueSheetStyle.InlineStrings)]
    [InlineData(CueSheetStyle.Artlist)]
    public void CueSheetDroppedLaterCompletesTheLine(CueSheetStyle style)
    {
        var mp3 = Touch(_dir, "song.mp3");
        _reader.Files[mp3] = Audio(mp3, title: "Song", performers: ["Band"], copyright: "Artlist");
        var existing = Import([mp3]).NewLines.Single();

        var cue = WriteCueSheet(Directory.CreateDirectory(Path.Combine(_dir, "downloads")).FullName, "cue_sheet_Song_1.xlsx", "Song", "Band", "Jane Doe", style: style);
        var second = Import([cue], [existing]);

        Assert.Empty(second.NewLines);
        var completed = Assert.Single(second.CompletedLines);
        Assert.Equal(existing.Id, completed.Id);
        Assert.NotSame(existing, completed);
        Assert.Equal("Jane", completed.Autori.Single().Nome);
        Assert.False(completed.Origin!.Incomplete);
        Assert.Empty(existing.Autori);                         // the request's lines are untouched
        Assert.True(existing.Origin!.Incomplete);
        Assert.Equal("line-completed", Assert.Single(second.Messages).Code);
    }

    [Theory]
    [InlineData(CueSheetStyle.InlineStrings)]
    [InlineData(CueSheetStyle.Artlist)]
    public void UnmatchedCueSheetWarns(CueSheetStyle style)
    {
        var cue = WriteCueSheet(_dir, "cue_sheet_Other_2.xlsx", "Other", "Someone", style: style);

        var result = Import([cue], [new DcpLine { Titolo = "SONG" }]);

        Assert.Empty(result.CompletedLines);
        var message = Assert.Single(result.Messages);
        Assert.Equal((ImportSeverity.Warning, "sidecar-unmatched"), (message.Severity, message.Code));
    }

    [Fact]
    public void DroppedXlsxThatIsNoCueSheetIsAnError()
    {
        var bad = Touch(_dir, "table.xlsx");

        var result = Import([bad]);

        Assert.True(result.HasErrors);
        var message = Assert.Single(result.Messages);
        Assert.StartsWith("Not an Artlist cue sheet", message.Text, StringComparison.Ordinal);
        Assert.Equal("not-a-cue-sheet", message.Code);
    }

    /// <summary>A broken cue sheet that was only found next to the audio doesn't stop the import: a warning.</summary>
    [Fact]
    public void ABrokenCueSheetNextToTheAudioIsAWarning()
    {
        var mp3 = Touch(_dir, "song.mp3");
        _reader.Files[mp3] = Audio(mp3, title: "Song", performers: ["Band"]);
        Touch(_dir, "cue_sheet_Song_1.xlsx");

        var result = Import([mp3]);

        Assert.Single(result.NewLines);
        var message = Assert.Single(result.Messages);
        Assert.Equal((ImportSeverity.Warning, "not-a-cue-sheet", "cue_sheet_Song_1.xlsx"), (message.Severity, message.Code, message.File));
    }

    [Fact]
    public void ReportsProgressAndHonoursCancellation()
    {
        var a = Touch(_dir, "a.mp3");
        _reader.Files[a] = Audio(a, title: "A");
        var reports = new List<ImportProgress>();

        _service.Import(new ImportRequest([a], [], Defaults), new SyncProgress(reports.Add), TestContext.Current.CancellationToken);
        Assert.Equal(new ImportProgress(1, 1, null), reports[^1]);
        Assert.Equal(new ImportProgress(0, 1, "a.mp3"), reports[0]);

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() => _service.Import(new ImportRequest([a], [], Defaults), null, cts.Token));
    }

    [Fact]
    public void CanImportAndPatterns()
    {
        Assert.True(_service.CanImport(_dir));
        Assert.True(_service.CanImport("x.MP3"));
        Assert.True(_service.CanImport("cue.xlsx"));
        Assert.False(_service.CanImport("x.pdf"));
        Assert.Contains("*.xlsx", _service.FilePatterns);
        Assert.Contains("*.mp3", _service.FilePatterns);
        Assert.Equal(2, SourcesRegistration.CreateDefault().Sources.Count);
    }

    /// <summary>Takes the right to list the folder away until disposed.</summary>
    private static Restore DenyListing(string folder) =>
        OperatingSystem.IsWindows() ? DenyOnWindows(folder) : DenyOnUnix(folder);

    [UnsupportedOSPlatform("windows")]
    private static Restore DenyOnUnix(string folder)
    {
        var mode = File.GetUnixFileMode(folder);
        File.SetUnixFileMode(folder, UnixFileMode.None);
        return new Restore(() => File.SetUnixFileMode(folder, mode));
    }

    [SupportedOSPlatform("windows")]
    private static Restore DenyOnWindows(string folder)
    {
        var info = new DirectoryInfo(folder);
        var rule = new FileSystemAccessRule(WindowsIdentity.GetCurrent().User!, FileSystemRights.ListDirectory, AccessControlType.Deny);
        var security = info.GetAccessControl();
        security.AddAccessRule(rule);
        info.SetAccessControl(security);
        return new Restore(() =>
        {
            var current = info.GetAccessControl();
            current.RemoveAccessRule(rule);
            info.SetAccessControl(current);
        });
    }

    private sealed class Restore(Action undo) : IDisposable
    {
        public void Dispose() => undo();
    }

    /// <summary>A source that recognises every file with a fixed score.</summary>
    private sealed class FixedSource(string id, int score) : MusicSourceBase
    {
        public override string Id => id;
        public override string DisplayName => id;
        public override int Recognise(AudioFile file, IReadOnlyList<ISidecar> sidecars) => score;
        public override SourceLine CreateLine(AudioFile file, IReadOnlyList<ISidecar> sidecars) =>
            new(new DcpLine { Titolo = file.Tags.Title ?? "", Origin = new LineOrigin { SourceId = id } });
    }

    // Progress<T> posts to the thread pool; this one is synchronous.
    private sealed class SyncProgress(Action<ImportProgress> report) : IProgress<ImportProgress>
    {
        public void Report(ImportProgress value) => report(value);
    }
}
