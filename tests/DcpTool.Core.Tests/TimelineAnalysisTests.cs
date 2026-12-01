using System.Text;
using DcpTool.Core.Timeline;
using Xunit;

namespace DcpTool.Core.Tests;

public sealed class TimelineAnalysisTests
{
    // Timelines start at 01:00:00:00 like Resolve's: frame 180000 at 50 fps
    private const double Fps = 50;
    private const double Hour = 3600 * Fps;

    private static TimelineClip Music(string path, double startSeconds, double seconds, double inSeconds = 0, bool enabled = true) => new()
    {
        Name = TimelineAnalysis.FileNameOf(path)!,
        FilePath = path,
        Start = Hour + (startSeconds * Fps),
        Duration = seconds * Fps,
        In = inSeconds * Fps,
        Enabled = enabled,
    };

    /// <param name="inSeconds">Where in the nested sequence the clip starts, in the parent's frames (as Resolve stores it).</param>
    private static TimelineClip Nested(string id, double startSeconds, double seconds, double inSeconds = 0,
        double parentFps = Fps, NestedKind kind = NestedKind.Timeline, bool enabled = true) => new()
        {
            Name = id,
            NestedSequenceId = id,
            Nested = kind,
            Start = (3600 + startSeconds) * parentFps,
            Duration = seconds * parentFps,
            In = inSeconds * parentFps,
            Enabled = enabled,
        };

    private static TimelineTrack Audio(params TimelineClip[] clips) => new(TrackKind.Audio, 1, null, clips);

    private static TimelineSequence Sequence(string id, double seconds, params TimelineTrack[] tracks) =>
        new(id, id, Fps, 3600, seconds, tracks);

    private static TimelineAnalysis Analyse(TimelineSequence root, params TimelineSequence[] nested) =>
        TimelineAnalysis.Analyse(new TimelineDocument("x.drt", "test", root,
            nested.Prepend(root).ToDictionary(s => s.Id, StringComparer.Ordinal)));

    [Fact]
    public void ASecondHeardOnTwoTracksCountsOnce()
    {
        var root = Sequence("Master", 60,
            Audio(Music("/Volumes/N/a.wav", 0, 10), Music("/Volumes/N/a.wav", 20, 5)),
            Audio(Music("/Volumes/N/a.wav", 5, 10)));

        var media = Assert.Single(Analyse(root).Media);

        Assert.Equal(20, media.Seconds, 6);
        Assert.Equal(["/Volumes/N/a.wav"], media.StoredPaths);
    }

    [Fact]
    public void TheHeardRangesAreJoinedAndSorted()
    {
        var root = Sequence("Master", 60, Audio(Music("/m/a.wav", 20, 5), Music("/m/a.wav", 0, 10)), Audio(Music("/m/a.wav", 5, 10)));

        var media = Assert.Single(Analyse(root).Media);

        Assert.Equal([new TimeRange(0, 15), new TimeRange(20, 25)], media.Heard);
        Assert.Equal([new TimeRange(0, 30)], TimelineAnalysis.Union([new(10, 30), new(0, 10), new(5, 6), new(40, 40)]));
    }

    [Fact]
    public void OnlyThePartANestedTimelineShowsCounts()
    {
        // The nested timeline plays music from its 5th to its 65th second; the master shows its seconds 20 to 40
        var part = Sequence("Bericht", 120, Audio(Music("/m/a.wav", 5, 60)));
        var root = Sequence("Master", 300, Audio(Nested("Bericht", 100, 20, inSeconds: 20)));

        var a = Analyse(root, part);

        var media = Assert.Single(a.Media);
        Assert.Equal(20, media.Seconds, 6);
        Assert.Equal(["Bericht"], media.UsedIn);
    }

    [Fact]
    public void ANestedTimelineShownTwiceCountsTwice()
    {
        var part = Sequence("Tipp", 60, Audio(Music("/m/a.wav", 0, 60)));
        var root = Sequence("Master", 300, Audio(Nested("Tipp", 0, 10), Nested("Tipp", 100, 10)));

        Assert.Equal(20, Assert.Single(Analyse(root, part).Media).Seconds, 6);
    }

    [Fact]
    public void TheSameFileInTwoNestedTimelinesAtTheSameMomentCountsOnce()
    {
        var one = Sequence("One", 60, Audio(Music("/m/a.wav", 0, 30)));
        var two = Sequence("Two", 60, Audio(Music("N:\\m\\A.WAV", 0, 30)));
        var root = Sequence("Master", 60, Audio(Nested("One", 0, 30)), Audio(Nested("Two", 10, 30)));

        var media = Assert.Single(Analyse(root, one, two).Media);

        Assert.Equal(40, media.Seconds, 6);
        Assert.Equal(["One", "Two"], media.UsedIn);
        Assert.Equal(["/m/a.wav", "N:\\m\\A.WAV"], media.StoredPaths);
    }

    [Fact]
    public void ANestedTimelineWithAnotherFrameRateIsMappedBySeconds()
    {
        // 25 fps inside a 50 fps master: In is in the master's frames
        var part = new TimelineSequence("Multicam", "Clip", 25, 3600, 700, [new(TrackKind.Audio, 1, null,
        [
            new TimelineClip { Name = "a.wav", FilePath = "/m/a.wav", Start = 3610 * 25, Duration = 20 * 25 },
        ])]);
        var root = Sequence("Master", 60, Audio(Nested("Multicam", 0, 15, inSeconds: 15)));

        // The master shows the nested seconds 15 to 30; the music plays from 10 to 30
        Assert.Equal(15, Assert.Single(Analyse(root, part).Media).Seconds, 6);
    }

    [Fact]
    public void NothingBeyondTheTimelineEndCounts()
    {
        var root = Sequence("Master", 30, Audio(Music("/m/a.wav", 20, 20)));

        Assert.Equal(10, Assert.Single(Analyse(root).Media).Seconds, 6);
    }

    [Fact]
    public void VideoTracksAreNotHeard()
    {
        var root = Sequence("Master", 60, new TimelineTrack(TrackKind.Video, 1, null, [Music("/m/clip.mov", 0, 10)]));

        Assert.Empty(Analyse(root).Media);
    }

    [Fact]
    public void DisabledClipsAreSilent()
    {
        var part = Sequence("Part", 60, Audio(Music("/m/b.wav", 0, 30)));
        var root = Sequence("Master", 60, Audio(
            Music("/m/a.wav", 0, 10), Music("/m/a.wav", 20, 10, enabled: false),
            Music("/m/off.wav", 0, 10, enabled: false),
            Nested("Part", 30, 10, enabled: false)));

        var a = Analyse(root, part);

        Assert.Equal(10, Assert.Single(a.Media).Seconds, 6);
        Assert.Equal(["off.wav"], a.DisabledOnly);
    }

    [Fact]
    public void MulticamSoundAndMissingNestedTimelinesAreReported()
    {
        var multicam = Sequence("mc", 60, Audio(Music("/m/a.wav", 0, 30)));
        var root = Sequence("Master", 60, Audio(
            Nested("mc", 0, 10, kind: NestedKind.Multicam) with { Name = "905A0152 Multicam" },
            Nested("gone", 10, 10) with { Name = "Master Tipp" }));

        var a = Analyse(root, multicam);

        Assert.Empty(a.Media);
        Assert.Equal(["905A0152 Multicam"], a.MulticamAudio);
        Assert.Equal(["Master Tipp"], a.MissingNested);
    }

    [Fact]
    public void ANestedTimelineContainingItselfStops()
    {
        var loop = Sequence("Loop", 60, Audio(Music("/m/a.wav", 0, 10), Nested("Loop", 0, 60)));
        var root = Sequence("Master", 60, Audio(Nested("Loop", 0, 60)));

        Assert.Equal(10, Assert.Single(Analyse(root, loop).Media).Seconds, 6);
    }

    [Fact]
    public void FilesComeInTheOrderTheyAreFirstHeard()
    {
        var part = Sequence("Part", 60, Audio(Music("/m/second.wav", 5, 10)));
        var root = Sequence("Master", 120,
            Audio(Music("/m/third.wav", 50, 10)),
            Audio(Nested("Part", 10, 30), Music("/m/first.wav", 1, 2)));

        Assert.Equal(["first.wav", "second.wav", "third.wav"], Analyse(root, part).Media.Select(m => m.FileName));
    }

    [Fact]
    public void AClipWithoutPathIsKnownByAFileName()
    {
        var root = Sequence("Master", 60, Audio(
            new TimelineClip { Name = "KK Musik lang.wav", Start = Hour, Duration = 5 * Fps },
            new TimelineClip { Name = "Interview Dr. Rossi", Start = Hour, Duration = 5 * Fps }));

        var a = Analyse(root);

        var media = Assert.Single(a.Media);
        Assert.Equal("KK Musik lang.wav", media.FileName);
        Assert.Empty(media.StoredPaths);
        Assert.Equal(["Interview Dr. Rossi"], a.Unidentified);
    }

    [Fact]
    public void AccentedNamesWrittenDecomposedAreTheSameFile()
    {
        var nfd = "/Volumes/N/OT übersetzungen.wav".Normalize(NormalizationForm.FormD);
        var root = Sequence("Master", 60, Audio(Music(nfd, 0, 10)), Audio(Music("N:\\OT ÜBERSETZUNGEN.wav", 30, 10)));

        Assert.Equal(20, Assert.Single(Analyse(root).Media).Seconds, 6);
    }

    [Theory]
    [InlineData("/Volumes/N/KK 11_26/Musik/a.wav", "a.wav")]
    [InlineData("N:\\KK 11_26\\Musik\\a.wav", "a.wav")]
    [InlineData("\\\\server\\share\\a b.mp3", "a b.mp3")]
    [InlineData("a.wav", "a.wav")]
    [InlineData("/Volumes/N/", null)]
    public void FileNameOfAPathFromAnySystem(string path, string? expected) =>
        Assert.Equal(expected, TimelineAnalysis.FileNameOf(path));
}
