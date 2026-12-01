using System.Text;
using DcpTool.Core.Timeline;
using DcpTool.Sources.Timelines;
using DcpTool.Tests.Shared;
using Xunit;

namespace DcpTool.Sources.Tests.Timelines;

/// <summary>Folders below a temporary folder stand in for this computer's drives (<c>vol</c>) and project folders.</summary>
public sealed class MediaLocatorTests : IDisposable
{
    private readonly TempFolder _temp = new();
    private readonly string _volume;

    public MediaLocatorTests()
    {
        _volume = Directory.CreateDirectory(Path.Combine(_temp.Path, "vol")).FullName;
    }

    public void Dispose() => _temp.Dispose();

    private string Touch(params string[] parts)
    {
        var path = Path.Combine([_temp.Path, .. parts]);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "x");
        return path;
    }

    private static MediaUse Use(params string[] storedPaths) =>
        new(TimelineAnalysis.FileNameOf(storedPaths[0])!, storedPaths, [new TimeRange(0, 10)], ["Master"]);

    private IReadOnlyDictionary<string, string> Locate(IReadOnlyList<MediaUse> media, string? timeline = null,
        TimeSpan? budget = null, IEnumerable<string>? volumes = null) =>
        new MediaLocator(() => volumes ?? [_volume, Path.Combine(_temp.Path, "offline")], budget)
            .Locate(media, timeline ?? Path.Combine(_temp.Path, "exports", "Master.drt"), TestContext.Current.CancellationToken);

    private static string? Found(IReadOnlyDictionary<string, string> found, string fileName) =>
        found.GetValueOrDefault(TimelineAnalysis.NameKey(fileName));

    [Fact]
    public void AStoredPathThatExistsIsTaken()
    {
        var path = Touch("vol", "KK", "a.wav");

        Assert.Equal(path, Found(Locate([Use(path)]), "a.wav"));
    }

    [Fact]
    public void AMacPathIsFoundOnTheDriveTheShareIsMappedTo()
    {
        var path = Touch("vol", "KK 11_26", "Marion", "Tipp", "Musik", "MSC67_TK014.wav");

        var found = Locate([Use("/Volumes/N/KK 11_26/Marion/Tipp/Musik/MSC67_TK014.wav")]);

        Assert.Equal(path, Found(found, "MSC67_TK014.wav"));
    }

    [Fact]
    public void AWindowsPathIsFoundWhereverItsFoldersAre()
    {
        var path = Touch("vol", "SpoZi 17_26", "Musik", "a.mp3");

        var found = Locate([Use("M:\\SpoZi 17_26\\Musik\\a.mp3"), Use("\\\\Avid\\m\\SpoZi 17_26\\Musik\\b.mp3")]);

        Assert.Equal(path, Found(found, "a.mp3"));
        Assert.Null(Found(found, "b.mp3"));
    }

    [Fact]
    public void TheFoldersAroundTheTimelineFileCount()
    {
        // The project was copied to a local disk, the timeline exported into it
        var path = Touch("Projekte", "KK 11_26", "Musik", "a.wav");

        var found = Locate([Use("/Volumes/N/KK 11_26/Musik/a.wav")], timeline: Path.Combine(_temp.Path, "Projekte", "KK 11_26", "Export", "Master.drt"), volumes: []);

        Assert.Equal(path, Found(found, "a.wav"));
    }

    [Fact]
    public void AMovedFileIsFoundByNameBelowTheTimelineFile()
    {
        var path = Touch("exports", "old", "Musik", "a.wav");

        Assert.Equal(path, Found(Locate([Use("/Volumes/X/gone/a.wav")]), "a.wav"));
    }

    [Fact]
    public void AMovedFileIsFoundByNameInTheProjectOfTheOtherFiles()
    {
        Touch("vol", "Projekt", "A", "Musik", "found.wav");
        var moved = Touch("vol", "Projekt", "B", "anders", "moved.wav");

        var found = Locate([Use("/Volumes/N/Projekt/A/Musik/found.wav"), Use("/Volumes/N/Projekt/A/Musik/moved.wav")]);

        Assert.Equal(moved, Found(found, "moved.wav"));
    }

    [Fact]
    public void OfTwoFilesWithTheNameTheOneInTheStoredFoldersWins()
    {
        Touch("exports", "x", "Other", "a.wav");
        var musik = Touch("exports", "y", "Musik", "a.wav");

        Assert.Equal(musik, Found(Locate([Use("/Volumes/Z/q/Musik/a.wav")]), "a.wav"));
    }

    [Fact]
    public void ADecomposedAccentFindsTheComposedFile()
    {
        var path = Touch("vol", "Erna", "OT übersetzungen.wav".Normalize(NormalizationForm.FormC));

        var found = Locate([Use("/Volumes/N/Erna/OT übersetzungen.wav".Normalize(NormalizationForm.FormD))]);

        // Windows finds the composed spelling; macOS treats both spellings as the same name and keeps the one asked for
        Assert.Equal(path.Normalize(NormalizationForm.FormC), Found(found, "OT übersetzungen.wav")?.Normalize(NormalizationForm.FormC));
    }

    [Fact]
    public void ResolvesCachesAndHiddenFoldersAreNotSearched()
    {
        Touch("exports", "CacheClip", "a.wav");
        Touch("exports", ".gallery", "b.wav");

        var found = Locate([Use("/x/a.wav"), Use("/x/b.wav")]);

        Assert.Empty(found);
    }

    [Fact]
    public void WithoutTimeTheSearchByNameStops()
    {
        Touch("exports", "deep", "a.wav");

        Assert.Empty(Locate([Use("/Volumes/X/gone/a.wav")], budget: TimeSpan.Zero));
    }

    [Fact]
    public void AVolumeThatDoesNotExistIsLeftOut()
    {
        var path = Touch("vol", "KK", "a.wav");

        var found = Locate([Use("/Volumes/N/KK/a.wav")], volumes: [Path.Combine(_temp.Path, "no such drive"), _volume]);

        Assert.Equal(path, Found(found, "a.wav"));
    }
}
