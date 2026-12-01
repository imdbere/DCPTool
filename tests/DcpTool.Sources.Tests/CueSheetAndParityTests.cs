using DcpTool.Core.Import;
using DcpTool.Core.Model;
using DcpTool.Tests.Shared;
using Xunit;
using V1 = DCP_Tool.Helpers;

namespace DcpTool.Sources.Tests;

public sealed class CueSheetReaderTests : IDisposable
{
    private readonly TempFolder _dir = new();

    public void Dispose() => _dir.Dispose();

    [Theory]
    [InlineData(CueSheetStyle.InlineStrings)]
    [InlineData(CueSheetStyle.Artlist)]
    public void ReadsEveryField(CueSheetStyle style)
    {
        var path = TestSupport.WriteCueSheet(_dir.Path, "cue_sheet_Up_Until_Sunrise_6001971.xlsx", "Up Until Sunrise", "Damon Power",
            writer: "Oliver Kobák", duration: "3:41", label: "Artlist Original", upc: "194492126796", publisher: "Artlist Records",
            style: style, secondWriter: "Anna & Bea <Duo>");

        var cue = ArtlistCueSheetReader.Read(path);

        Assert.Equal(("Up Until Sunrise", "Damon Power", null, "ISRC1", null), (cue.SongTitle, cue.PrimaryArtists, cue.FeaturedArtists, cue.Isrc, cue.Iswc));
        Assert.Equal(("Artlist Original", "Up Until Sunrise", "194492126796"), (cue.Label, cue.AlbumTitle, cue.AlbumUpc));
        Assert.Equal(new TimeSpan(0, 3, 41), cue.Duration);
        Assert.Equal(("Artlist Records", "BMI", "00000000001"), (cue.PublisherName, cue.PublisherPro, cue.PublisherIpi));
        Assert.Equal(["Oliver Kobák", "Anna & Bea <Duo>"], cue.Writers.Select(w => w.FullName));
        Assert.Equal(("C", "A", "BMI", "00000000002", "50%"), (cue.Writers[0].RoleCode, cue.Writers[0].DcpRole, cue.Writers[0].Pro, cue.Writers[0].Ipi, cue.Writers[0].Split));
        Assert.Equal("A", cue.Writers[1].DcpRole);
        Assert.False(cue.PublicDomain);
        Assert.Equal("6001971", cue.SongId);
        Assert.Equal("Damon Power", cue.Performers);
    }

    /// <summary>v1's reader is the reference for every field both have, on both kinds of sheet. Runs in CI.</summary>
    [Theory]
    [InlineData(CueSheetStyle.InlineStrings)]
    [InlineData(CueSheetStyle.Artlist)]
    public void ReadsSynthesizedCueSheetsLikeV1(CueSheetStyle style)
    {
        var path = TestSupport.WriteCueSheet(_dir.Path, "cue_sheet_Song_1.xlsx", "Song", "Band", writer: "Jean de la Tour",
            style: style, secondWriter: "Otto Muster");
        AssertSameAsV1(path);
    }

    [Fact]
    [Trait("Category", TestPaths.LocalSamples)]
    public void ReadsRealCueSheetsLikeV1()
    {
        var paths = Directory.GetFiles(TestSupport.SampleDir(), "cue_sheet_*.xlsx");
        Assert.Equal(3, paths.Length);
        foreach (var path in paths)
        {
            AssertSameAsV1(path);
        }
    }

    [Fact]
    [Trait("Category", TestPaths.LocalSamples)]
    public void SpecificValues()
    {
        var path = Directory.GetFiles(TestSupport.SampleDir(), "cue_sheet_Up_Until*.xlsx").Single();
        var cue = ArtlistCueSheetReader.Read(path);
        Assert.Equal("Up Until Sunrise", cue.SongTitle);
        Assert.Equal("Damon Power", cue.PrimaryArtists);
        Assert.Equal("Youval Ziso", cue.Writers.Single().FullName);
        Assert.Equal("6001971", cue.SongId);
    }

    [Theory]
    [InlineData("not a zip")]
    [InlineData("")]
    public void AFileThatIsNoWorkbookIsNoCueSheet(string content)
    {
        var path = _dir.File("x.xlsx");
        File.WriteAllText(path, content);
        Assert.Equal("not-a-cue-sheet", Assert.Throws<ImportException>(() => ArtlistCueSheetReader.Read(path)).Code);
    }

    [Fact]
    public void AWorkbookWithoutASongTitleIsNoCueSheet()
    {
        var path = TestSupport.WriteCueSheet(_dir.Path, "cue_sheet_x_1.xlsx", "", "Band", style: CueSheetStyle.Artlist);
        var ex = Assert.Throws<ImportException>(() => ArtlistCueSheetReader.Read(path));
        Assert.Equal("not-a-cue-sheet", ex.Code);
        Assert.Contains("Song Title", ex.Message, StringComparison.Ordinal);
    }

    private static void AssertSameAsV1(string path)
    {
        var cue = ArtlistCueSheetReader.Read(path);
        var old = V1.ArtlistCueSheetReader.Read(path);

        Assert.Equal(old.SongTitle, cue.SongTitle);
        Assert.Equal(old.Label, cue.Label);
        Assert.Equal(old.AlbumUpc, cue.AlbumUpc);
        Assert.Equal(old.PrimaryArtists, cue.PrimaryArtists);
        Assert.Equal(old.FeaturedArtists, cue.FeaturedArtists);
        Assert.Equal(old.Duration, cue.Duration);
        Assert.Equal(old.PublisherName, cue.PublisherName);
        Assert.Equal(old.SongId, cue.SongId);
        Assert.Equal(old.Performers, cue.Performers);
        Assert.Equal(old.Writers.Select(w => w.FullName), cue.Writers.Select(w => w.FullName));
        Assert.NotEmpty(cue.Writers);
    }
}

/// <summary>The v2 import against v1's importer, on files written at test time (CI) and on the licensed samples (local).</summary>
[Collection(AtlSerial.Name)]
public sealed class LegacyParityTests : IDisposable
{
    // TagLib reports CBR mp3s ~0.5 s longer than their audio data (file size / bitrate) is; ATL
    // matches the data. So v1 parity is only checked to within a second here.
    private const double DurationToleranceMs = 600;

    private readonly TempFolder _dir = new();

    public void Dispose() => _dir.Dispose();

    /// <summary>Artlist files with their cue sheets in both forms, an Artlist file without one, and a musicmedia file.</summary>
    private string[] WriteSynthesizedDownloads()
    {
        TestSupport.WriteCueSheet(_dir.Path, "cue_sheet_Up_Until_Sunrise_6001971.xlsx", "Up Until Sunrise", "Damon Power", writer: "Youval Ziso",
            upc: "194492126796", style: CueSheetStyle.Artlist);
        TestSupport.WriteCueSheet(_dir.Path, "cue_sheet_Morning_Light_42.xlsx", "Morning Light", "The Band", writer: "Jean de la Tour",
            secondWriter: "Otto Muster", label: "Artlist Records", upc: "111");
        const string Artlist = "Licensed for video by Artlist.io";
        return
        [
            AudioFixtures.WriteMp3(_dir.File("Damon Power - Up Until Sunrise.mp3"), new TestTags { Title = "Up Until Sunrise", Performers = ["Damon Power"], Copyright = Artlist }),
            AudioFixtures.WriteMp3(_dir.File("The Band - Morning Light.mp3"), new TestTags { Title = "Morning Light", Performers = ["The Band"], Copyright = Artlist }, seconds: 2),
            AudioFixtures.WriteMp3(_dir.File("Nobody - No Sheet.mp3"), new TestTags { Title = "No Sheet", Performers = ["Nobody"], Copyright = Artlist }),
            AudioFixtures.WriteMp3(_dir.File("sonoton.mp3"), new TestTags
            {
                Title = "A BARREN WORLD A --- dark piano",
                Performers = ["Jeff Montgomery|Oliver Kobák"],
                Composers = ["Montgomery, Jeff|Oliver Kobák"],
                Album = "SCDV 579 - Dark Worlds",
            }),
        ];
    }

    [Fact]
    public void NewLinesEqualV1ForSynthesizedFiles()
    {
        var files = WriteSynthesizedDownloads();
        var oldResult = V1.DcpLineImporter.Import(files);
        Assert.Empty(oldResult.Errors);

        var result = SourcesRegistration.CreateDefault()
            .Import(new ImportRequest(files, [], LineDefaults.Standard), cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(oldResult.Lines.Count, result.NewLines.Count);
        Assert.Equal(oldResult.MissingCueSheets.Count, result.Messages.Count(m => m.Code == "artlist-cue-sheet-missing"));
        Assert.Single(oldResult.MissingCueSheets);
        foreach (var old in oldResult.Lines)
        {
            var line = Assert.Single(result.NewLines, l => l.Titolo == old.Titolo.Trim()); // v2 trims, v1 kept the space
            Assert.Equal((old.Autori ?? []).Select(a => a.ToString().Trim()), line.Autori.Select(a => a.ToString()));
            Assert.Equal(old.Esecutori, line.Esecutori);
            Assert.Equal(old.SiglaNum.Trim(), line.SiglaNum.Trim());
            // v1 put the file's length into Durata; v2 keeps it as FileDuration and leaves Durata to the user
            Assert.Equal(old.Durata.TotalMilliseconds, line.Origin!.FileDuration!.Value.TotalMilliseconds, tolerance: DurationToleranceMs);
            Assert.Equal(TimeSpan.Zero, line.Durata);
            if (line.Origin!.SourceId == "artlist")
            {
                Assert.Equal("Artlist", line.Marca); // RAI wants ARTLIST, v1 sent the cue sheet label
                Assert.Equal("", line.Edizione); // v1 sent the publisher, which RAI rejects
            }
            else
            {
                Assert.Equal(old.Marca, line.Marca);
            }
        }
    }

    [Fact]
    [Trait("Category", TestPaths.LocalSamples)]
    public void AtlReadsSameTagsAndDurationAsTagLib()
    {
        var reader = new AtlAudioFileReader();
        foreach (var mp3 in TestSupport.SampleMp3s())
        {
            var audio = reader.Read(mp3);
            using var fs = File.OpenRead(mp3);
            var tf = TagLib.File.Create(new TagLib.StreamFileAbstraction(mp3, fs, fs));
            var tag = tf.GetTag(TagLib.TagTypes.Id3v2) ?? tf.Tag;

            Assert.Equal(tag.Title, audio.Tags.Title);
            Assert.Equal(tag.Performers.Where(p => p != null), audio.Tags.Performers);
            Assert.Equal(tf.Properties.Duration.TotalMilliseconds, audio.Duration.TotalMilliseconds, tolerance: DurationToleranceMs);
        }
    }

    [Fact]
    [Trait("Category", TestPaths.LocalSamples)]
    public void NewLinesEqualV1ForRealSamples()
    {
        var mp3s = TestSupport.SampleMp3s();
        Assert.Equal(3, mp3s.Length);

        var oldResult = V1.DcpLineImporter.Import(mp3s.Concat(Directory.GetFiles(TestSupport.SampleDir(), "*.xlsx")));
        Assert.Empty(oldResult.Errors);

        var result = SourcesRegistration.CreateDefault()
            .Import(new ImportRequest(mp3s, [], LineDefaults.Standard), cancellationToken: TestContext.Current.CancellationToken);

        Assert.Empty(result.Messages);
        Assert.Equal(oldResult.Lines.Count, result.NewLines.Count);
        foreach (var old in oldResult.Lines)
        {
            var line = Assert.Single(result.NewLines, l => l.Titolo == old.Titolo.Trim()); // v2 trims, v1 kept the space
            Assert.Equal(old.Autori.Select(a => a.ToString()), line.Autori.Select(a => a.ToString()));
            Assert.Equal(old.Esecutori, line.Esecutori);
            Assert.Equal("Artlist", line.Marca); // RAI wants ARTLIST, v1 sent the cue sheet label
            Assert.Equal(old.SiglaNum, line.SiglaNum);
            Assert.Equal("", line.Edizione); // v1 sent the publisher, which RAI rejects
            // v1 put the file's length into Durata; v2 keeps it as FileDuration and leaves Durata to the user
            Assert.Equal(old.Durata.TotalMilliseconds, line.Origin!.FileDuration!.Value.TotalMilliseconds, tolerance: DurationToleranceMs);
            Assert.Equal(TimeSpan.Zero, line.Durata);
            Assert.Equal("artlist", line.Origin!.SourceId);
        }
    }

    [Fact]
    [Trait("Category", TestPaths.LocalSamples)]
    public void WithoutCueSheetsV1AndV2AgreeOnIncompleteLines()
    {
        var mp3s = TestSupport.SampleMp3s().Select(f =>
        {
            var copy = _dir.File(Path.GetFileName(f));
            File.Copy(f, copy);
            return copy;
        }).ToArray();

        var oldResult = V1.DcpLineImporter.Import(mp3s);
        var result = SourcesRegistration.CreateDefault()
            .Import(new ImportRequest(mp3s, [], LineDefaults.Standard), cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(oldResult.MissingCueSheets.Count, result.Messages.Count(m => m.Severity == ImportSeverity.Warning));
        for (var i = 0; i < mp3s.Length; i++)
        {
            Assert.Equal(oldResult.Lines[i].Titolo, result.NewLines[i].Titolo);
            Assert.Equal(oldResult.Lines[i].Esecutori, result.NewLines[i].Esecutori);
            Assert.Equal("Artlist", result.NewLines[i].Marca);
            Assert.Empty(result.NewLines[i].Autori);
            Assert.True(result.NewLines[i].Origin!.Incomplete);
        }
    }
}
