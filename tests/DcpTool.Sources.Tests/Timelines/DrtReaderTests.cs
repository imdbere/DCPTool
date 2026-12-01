using System.IO.Compression;
using DcpTool.Core.Import;
using DcpTool.Core.Timeline;
using DcpTool.Sources.Timelines;
using DcpTool.Tests.Shared;
using Xunit;
using static DcpTool.Sources.Tests.Timelines.DrtFixture;

namespace DcpTool.Sources.Tests.Timelines;

public sealed class DrtReaderTests : IDisposable
{
    private readonly TempFolder _temp = new();

    public void Dispose() => _temp.Dispose();

    private TimelineDocument Read(DrtFixture fixture) =>
        new DrtReader().Read(fixture.Write(Path.Combine(_temp.Path, "t.drt")), TestContext.Current.CancellationToken);

    /// <summary>A master like Kompass: a nested segment on V1 and A1, music on A2.</summary>
    private static DrtFixture Master()
    {
        var fixture = new DrtFixture();
        fixture.Files.Add(("m1", "a & b.wav"));
        fixture.Sequences.Add(new Sequence("seq-master", "pool-master", "Master KK 11_26 v1", 50, 3600, 100,
        [
            Video(new Clip("Master Tipp", "180000", "1000", In: "0", MediaRef: "pool-tipp")),
            Audio(new Clip("Master Tipp", "180000", "1000", In: "53|0080ffffffffef3f", MediaRef: "pool-tipp")),
            Audio(new Clip("a & b.wav", "181000", "250", In: "9042|000000000000a03d", MediaRef: "m1",
                Path: "/Volumes/N/KK 11_26/Musik/a & b.wav")) with { Name = "Musik2" },
        ]));
        fixture.Sequences.Add(new Sequence("seq-tipp", "pool-tipp", "Master Tipp", 50, 3600, 60,
        [
            Audio(new Clip("a & b.wav", "180000", "500", MediaRef: "m1")),
        ]));
        return fixture;
    }

    [Fact]
    public void ReadsTheTimelineItsNestedTimelinesAndTheirClips()
    {
        var doc = Read(Master());

        Assert.Equal("DaVinci Resolve 21.2.0.0006", doc.Producer);
        Assert.Equal("seq-master", doc.Root.Id);
        Assert.Equal("Master KK 11_26 v1", doc.Root.Name);
        Assert.Equal((50.0, 3600.0, 100.0), (doc.Root.FrameRate, doc.Root.StartSeconds, doc.Root.DurationSeconds));
        Assert.Equal(2, doc.Sequences.Count);

        var tracks = doc.Root.Tracks;
        Assert.Equal([(TrackKind.Video, 1), (TrackKind.Audio, 1), (TrackKind.Audio, 2)], tracks.Select(t => (t.Kind, t.Number)));
        Assert.Equal("Musik2", tracks[2].Name);

        var nested = Assert.Single(tracks[1].Clips);
        Assert.Equal(("seq-tipp", NestedKind.Timeline), (nested.NestedSequenceId, nested.Nested));
        Assert.Equal(54, nested.In, 6); // 53 frames plus a fraction just under one frame

        var music = Assert.Single(tracks[2].Clips);
        Assert.Equal("/Volumes/N/KK 11_26/Musik/a & b.wav", music.FilePath);
        Assert.Equal((181000.0, 250.0, true), (music.Start, music.Duration, music.Enabled));
        Assert.Equal(9042, music.In, 6);
        Assert.Null(music.NestedSequenceId);
    }

    [Fact]
    public void AClipWithoutPathGetsThePathOfAnotherClipOfTheSameMedia()
    {
        var clip = Assert.Single(Read(Master()).Sequences["seq-tipp"].Tracks.Single().Clips);

        Assert.Equal("/Volumes/N/KK 11_26/Musik/a & b.wav", clip.FilePath);
        Assert.Equal(0, clip.In);
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(2, false)]
    [InlineData(3, false)]
    [InlineData(256, true)]
    public void FlagTwoSwitchesAClipOff(int flags, bool enabled)
    {
        var fixture = new DrtFixture();
        fixture.Sequences.Add(new Sequence("s", "p", "T", 25, 3600, 10, [Audio(new Clip("a.wav", "90000", "25", Flags: flags))]));

        Assert.Equal(enabled, Read(fixture).Root.Tracks.Single().Clips.Single().Enabled);
    }

    [Fact]
    public void AMulticamClipIsNotATimeline()
    {
        var fixture = new DrtFixture();
        fixture.Sequences.Add(new Sequence("s", "p", "Master", 50, 3600, 100,
            [Audio(new Clip("905A0152 Multicam", "180000", "100", MediaRef: "mc"))]));
        fixture.Sequences.Add(new Sequence("angles", "mc", "905A0152 Multicam", 25, 3600, 700,
            [Audio(new Clip("905A0152.MP4", "90000", "100"))], PoolKind: "Sm2MpMulticamClip"));

        var doc = Read(fixture);

        Assert.Equal("s", doc.Root.Id);
        var clip = doc.Root.Tracks.Single().Clips.Single();
        Assert.Equal(("angles", NestedKind.Multicam), (clip.NestedSequenceId, clip.Nested));
        Assert.Equal(25, doc.Sequences["angles"].FrameRate);
    }

    [Fact]
    public void WithoutMediaPoolEntryTheFrameRateComesFromTheStartAtOneHour()
    {
        var fixture = new DrtFixture();
        fixture.Sequences.Add(new Sequence("s", null, "", 25, 0, 0,
            [Audio(new Clip("a.wav", "90000", "250"), new Clip("b.wav", "90500", "100"))]));

        var root = Read(fixture).Root;

        Assert.Equal((25.0, 3600.0, 24.0), (root.FrameRate, root.StartSeconds, root.DurationSeconds));
    }

    [Fact]
    public void AnUnknownFrameRateIsRefused()
    {
        var fixture = new DrtFixture();
        fixture.Sequences.Add(new Sequence("s", null, "", 25, 0, 0, [Audio(new Clip("a.wav", "12345", "250"))]));

        var ex = Assert.Throws<ImportException>(() => Read(fixture));

        Assert.Equal("timeline-unsupported", ex.Code);
        Assert.Equal(["DaVinci Resolve 21.2.0.0006"], ex.Args);
    }

    [Fact]
    public void AnAudioClipWithoutPositionIsRefusedRatherThanSkipped()
    {
        var fixture = new DrtFixture();
        fixture.Sequences.Add(new Sequence("s", "p", "T", 25, 3600, 10, [Audio(new Clip("a.wav", "", "25"))]));

        Assert.Equal("timeline-unsupported", Assert.Throws<ImportException>(() => Read(fixture)).Code);
    }

    [Fact]
    public void TrackKindFallsBackToTheTrackType()
    {
        var fixture = new DrtFixture();
        fixture.Sequences.Add(new Sequence("s", "p", "T", 25, 3600, 10,
        [
            new Track("FutureTrackVec", [new Clip("a.wav", "90000", "25")]),
            new Track("SubtitleTrackVec", [new Clip("Subtitle", "90000", "25")], Type: "2"),
            new Track("AudioTrackVec", [new Clip("b.wav", "90000", "25")], Type: "7"),
        ]));

        // A list named Video… or Audio… decides; for any other list the track's type does
        Assert.Equal([TrackKind.Audio, TrackKind.Other, TrackKind.Audio], Read(fixture).Root.Tracks.Select(t => t.Kind));
    }

    [Fact]
    public void NotAZipIsUnreadable()
    {
        var path = Path.Combine(_temp.Path, "x.drt");
        File.WriteAllText(path, "<xml/>");

        var ex = Assert.Throws<ImportException>(() => new DrtReader().Read(path, TestContext.Current.CancellationToken));

        Assert.Equal("timeline-unreadable", ex.Code);
    }

    [Fact]
    public void AZipWithoutTimelinesIsUnreadable()
    {
        var path = Path.Combine(_temp.Path, "x.drt");
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            using var s = zip.CreateEntry("readme.xml").Open();
            s.Write("<a/>"u8);
        }

        Assert.Equal("timeline-unreadable", Assert.Throws<ImportException>(() => new DrtReader().Read(path, TestContext.Current.CancellationToken)).Code);
    }

    [Fact]
    public void ABrokenTimelineFileIsUnreadable()
    {
        var path = Path.Combine(_temp.Path, "x.drt");
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            using var s = zip.CreateEntry("SeqContainer/a.xml").Open();
            s.Write("<Sm2SequenceContainer><Sm2TiTrack>"u8);
        }

        Assert.Equal("timeline-unreadable", Assert.Throws<ImportException>(() => new DrtReader().Read(path, TestContext.Current.CancellationToken)).Code);
    }

    [Theory]
    [InlineData("181221", 181221.0)]
    [InlineData("-74", -74.0)]
    [InlineData("9042|000000000000a03d", 9042.0)]
    [InlineData("12|zz", 12.0)]
    [InlineData("12|000000000000f07f", 12.0)] // infinity is ignored
    [InlineData("abc", null)]
    [InlineData("", null)]
    public void Frames(string value, double? expected)
    {
        var frames = DrtReader.Frames(value);

        Assert.Equal(expected.HasValue, frames.HasValue);
        if (expected is { } e)
        {
            Assert.Equal(e, frames!.Value, 6);
        }
    }

    [Fact]
    public void DoublesAreLittleEndianHex()
    {
        Assert.Equal([50.0, 0.0], DrtReader.Doubles("00000000000049400000000000000000")!);
        Assert.Equal([3600.0, 113.56], DrtReader.Doubles(Hex(3600, 113.56))!);
        Assert.Null(DrtReader.Doubles("0000"));
        Assert.Null(DrtReader.Doubles("zz00000000000000"));
    }

    [Fact]
    public void OnlyDrtFilesAreTimelines()
    {
        var reader = new DrtReader();

        Assert.True(reader.CanRead("/x/Master KK.DRT"));
        Assert.False(reader.CanRead("/x/Project.drp"));
        Assert.Equal(["*.drt"], reader.FilePatterns);
    }
}
