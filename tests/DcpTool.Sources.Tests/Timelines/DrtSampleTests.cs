using DcpTool.Core.Timeline;
using DcpTool.Sources.Timelines;
using DcpTool.Tests.Shared;
using Xunit;

namespace DcpTool.Sources.Tests.Timelines;

/// <summary>
/// Real exports of DaVinci Resolve 21.2 (local only: they hold the editor's paths and project names). The expected
/// seconds are those of the Ablauf builder's prototype (TestingEquipment/AblaufBuilderSkill.md), which were checked by
/// hand against Resolve. The master was edited on a Mac and on Windows, so its paths mix /Volumes/N/… and N:\….
/// </summary>
[Trait("Category", TestPaths.LocalSamples)]
public sealed class DrtSampleTests
{
    private static TimelineAnalysis Analyse(string file)
    {
        var path = Path.Combine(TestPaths.LocalSamplesFolder("Timelines"), file);
        Assert.SkipUnless(File.Exists(path), $"{file} is not available");
        return TimelineAnalysis.Analyse(new DrtReader().Read(path, TestContext.Current.CancellationToken));
    }

    private static double Seconds(TimelineAnalysis analysis, string fileNameStart) =>
        Assert.Single(analysis.Media, m => m.FileName.StartsWith(fileNameStart, StringComparison.Ordinal)).Seconds;

    [Fact]
    public void Master()
    {
        var a = Analyse("Master KK 11_26 v1.drt");

        Assert.Equal("Master KK 11_26 v1", a.Name);
        Assert.Equal(3560.54, a.LengthSeconds, 0.01);
        Assert.Equal(26.7, Seconds(a, "SCDV1364_TK31.0_CHAMPAGNE_HORIZON_A"), 0.05);
        Assert.Equal(42.9, Seconds(a, "MSC67_TK014_CONSISTENCY_AND_COHERENCE"), 0.05);
        Assert.Equal(36.5, Seconds(a, "MSC67_TK021_SLOMO_BEAUTY"), 0.05);

        // Music of the nested timelines is found through them; the music clip without a path in the export gets the
        // path of another clip of the same media
        var mamming = Assert.Single(a.Media, m => m.FileName.StartsWith("MSC67_TK014", StringComparison.Ordinal));
        Assert.Equal(["Master Tipp Mamming"], mamming.UsedIn);
        Assert.Contains(mamming.StoredPaths, p => p.StartsWith("/Volumes/N/KK 11_26/Marion/Tipp/Musik/", StringComparison.Ordinal));

        // Show music and original sound are there too; only the import tells music from the rest, by the files' tags
        Assert.Contains(a.Media, m => m.FileName == "KK Musik lang.wav");
        Assert.Contains(a.Media, m => m.FileName == "Aufnahme_Tipp_Palais_Mamming.m4a");
        Assert.Empty(a.MissingNested);
        Assert.Empty(a.Unidentified);
    }

    [Theory]
    [InlineData("Master Tipp Mamming.drt", "Master Tipp Mamming", 113.56)]
    [InlineData("Master Science Slam.drt", "Master Science Slam", 343.4)]
    [InlineData("Master Marina Mahler.drt", "Master Marina Mahler", 410.12)]
    [InlineData("Spozi 17_26.drt", "Spozi 17_26", 921.38)]
    public void Length(string file, string name, double seconds)
    {
        var a = Analyse(file);

        Assert.Equal(name, a.Name);
        Assert.Equal(seconds, a.LengthSeconds, 0.01);
    }

    [Fact]
    public void Segments()
    {
        var mamming = Analyse("Master Tipp Mamming.drt");
        Assert.Equal(42.9, Seconds(mamming, "MSC67_TK014"), 0.05);
        Assert.Equal(36.7, Seconds(mamming, "MSC67_TK021"), 0.05);

        Assert.Equal(27.3, Seconds(Analyse("Master Science Slam.drt"), "SCDV1364_TK31.0"), 0.05);
    }

    /// <summary>
    /// Sportzeit 18, compared with the DCP the editor made by hand and uploaded: the same six pieces, the cut-down and
    /// the main mix of HEY YEAH on one line, the programme 15:08 long. The hand-made durations were estimates; these are
    /// the timeline's (checked against an independent count of the clips).
    /// </summary>
    [Fact]
    public void SportzeitEighteenGivesTheHandMadeLines()
    {
        var drt = Path.Combine(TestPaths.LocalSamplesFolder("Timelines"), "SpoZi 18_26 copy.drt");
        Assert.SkipUnless(File.Exists(drt), "SpoZi 18_26 copy.drt is not available");
        var service = new ImportService(new AtlAudioFileReader(), [new ArtlistSource(), new MusicmediaSource()], [new DrtReader()],
            new MediaLocator(() => [], TimeSpan.FromSeconds(2)));

        var result = service.Import(new Core.Import.ImportRequest([drt], [], Core.Model.LineDefaults.Standard),
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(TimeSpan.FromSeconds(908), result.Timeline!.Length); // 908.28 s: 15:08, as written by hand
        Assert.Equal(
            ["HEY YEAH 3:24", "SWEDISH PROGRESSION A 1:34", "FIGHT THE COMPETITION 1:44", "ACTION INTERLUDE A 3:06",
             "GAME DAY WARRIOR (A) 2:53", "CHAMPIONS OF THE WORLD (A) 2:00"],
            result.NewLines.Select(l => $"{l.Titolo.ToUpperInvariant()} {(int)l.Durata.TotalMinutes}:{l.Durata.Seconds:00}"));
    }

    [Fact]
    public void WindowsEditedTimeline()
    {
        var a = Analyse("Spozi 17_26.drt");

        Assert.Equal(18.0, Seconds(a, "SCD0869_TK19.2_HEY_YEAH_18sec"), 0.05);
        Assert.Equal(177.4, Seconds(a, "SCD0869_TK17.0_HEY_YEAH_A_3min"), 0.05);
        Assert.Equal(131.0, Seconds(a, "SONV0249_TK40.0_POSIDRIVE_3"), 0.05);
        Assert.Equal(74.9, Seconds(a, "SONV0246_TK33.0_FORCEFIELDS_2"), 0.05);
        Assert.Equal(63.7, Seconds(a, "SONV0246_TK40.0_INITIATIVES_3"), 0.05);
        Assert.Equal(29.4, Seconds(a, "SCDV0256_TK1.0_HEROES_CALLING_A"), 0.05);
        Assert.Equal(189.7, Seconds(a, "SCD0622_TK5.0_SPECIAL_DELIVERY_A"), 0.05);
        Assert.Equal(93.6, Seconds(a, "SFT_300_TK040_INDUSTRIAL_MECHANICS"), 0.05);
        Assert.Equal(99.1, Seconds(a, "SCDV0244_TK5.0_SWEDISH_PROGRESSION_A"), 0.05);
        Assert.All(a.Media, m => Assert.All(m.StoredPaths, p => Assert.StartsWith("M:\\", p, StringComparison.Ordinal)));
    }
}
