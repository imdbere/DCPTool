using DcpTool.Core.Import;
using DcpTool.Core.Model;
using DcpTool.Tests.Shared;
using Xunit;

namespace DcpTool.Sources.Tests;

/// <summary>ATL's settings are global to the process: the tests that read audio files with it don't run in parallel.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class AtlSerial
{
    public const string Name = "ATL";
}

/// <summary><see cref="AtlAudioFileReader"/> on files written at test time, so CI reads real containers too.</summary>
[Collection(AtlSerial.Name)]
public sealed class AtlAudioFileReaderTests : IDisposable
{
    private readonly TempFolder _dir = new();
    private readonly AtlAudioFileReader _reader = new();

    private static readonly TestTags Sonoton = new()
    {
        Title = "A BARREN WORLD A --- dark piano",
        Performers = ["Jeff Montgomery", "Oliver Kobák"],
        // Two values, one of them with a comma and one with a slash: the separator must split neither
        Composers = ["Montgomery, Jeff", "Oliver Kobák", "AC/DC"],
        Album = "SCDV 579 - Dark Worlds",
        Publisher = "Sonoton Music GmbH & Co. KG",
        Isrc = "DEX000000001",
    };

    public void Dispose() => _dir.Dispose();

    [Fact]
    public void ReadsTagsAndDurationOfAnMp3()
    {
        var audio = _reader.Read(AudioFixtures.WriteMp3(_dir.File("a.mp3"), Sonoton));

        Assert.Equal("A BARREN WORLD A --- dark piano", audio.Tags.Title);
        Assert.Equal(["Montgomery, Jeff", "Oliver Kobák", "AC/DC"], audio.Tags.Composers);
        Assert.Equal(["Jeff Montgomery", "Oliver Kobák"], audio.Tags.Performers);
        Assert.Equal("SCDV 579 - Dark Worlds", audio.Tags.Album);
        Assert.Equal("Sonoton Music GmbH & Co. KG", audio.Tags.Publisher);
        Assert.Equal("DEX000000001", audio.Tags.Isrc);
        Assert.Null(audio.Tags.Copyright);
        Assert.InRange(audio.Duration.TotalSeconds, 0.9, 1.2);
    }

    [Fact]
    public void ReadsTagsAndDurationOfAWav()
    {
        var audio = _reader.Read(AudioFixtures.WriteWav(_dir.File("a.wav"), Sonoton, seconds: 2));

        Assert.Equal("A BARREN WORLD A --- dark piano", audio.Tags.Title);
        Assert.Equal(["Montgomery, Jeff", "Oliver Kobák", "AC/DC"], audio.Tags.Composers);
        Assert.Equal(2000, audio.Duration.TotalMilliseconds, tolerance: 1);
    }

    [Fact]
    public void AFileWithoutTagsHasEmptyTags()
    {
        var audio = _reader.Read(AudioFixtures.WriteMp3(_dir.File("plain.mp3"), new TestTags()));
        Assert.Null(audio.Tags.Title);
        Assert.Empty(audio.Tags.Composers);
        Assert.Empty(audio.Tags.Performers);
    }

    /// <summary>
    /// ATL joins multi-value fields with its global display separator. Something else in the process may change it; the
    /// reader must still get the values apart.
    /// </summary>
    [Fact]
    public void ComposersStaySeparateWhateverElseChangedAtlsSettings()
    {
        var path = AudioFixtures.WriteMp3(_dir.File("a.mp3"), Sonoton);
        _reader.Read(path);
        var before = ATL.Settings.DisplayValueSeparator;
        try
        {
            ATL.Settings.DisplayValueSeparator = '/';
            Assert.Equal(["Montgomery, Jeff", "Oliver Kobák", "AC/DC"], new AtlAudioFileReader().Read(path).Tags.Composers);
        }
        finally
        {
            ATL.Settings.DisplayValueSeparator = before;
        }
    }

    /// <summary>Pinned: what an empty or broken file gives, so the import reports it instead of crashing.</summary>
    [Theory]
    [InlineData("empty.mp3", "")]
    [InlineData("text.mp3", "this is no audio file at all")]
    [InlineData("text.wav", "RIFF but nothing else")]
    public void AFileThatIsNoAudioIsAnImportError(string name, string content)
    {
        var path = _dir.File(name);
        File.WriteAllText(path, content);

        AudioFile? audio = null;
        var ex = Record.Exception(() => audio = _reader.Read(path));

        if (ex is not null)
        {
            Assert.Equal("audio-unreadable", Assert.IsType<ImportException>(ex).Code);
        }
        else
        {
            Assert.Equal(TimeSpan.Zero, audio!.Duration);
            Assert.Null(audio.Tags.Title);
        }
    }

    [Fact]
    public void AMissingFileIsAnImportError() =>
        Assert.Equal("audio-unreadable", Assert.Throws<ImportException>(() => _reader.Read(_dir.File("missing.mp3"))).Code);

    [Theory]
    [InlineData("a.mp3", true)]
    [InlineData("a.WAV", true)]
    [InlineData("a.flac", true)]
    [InlineData("a.xlsx", false)]
    [InlineData("a", false)]
    public void KnowsItsFileTypes(string path, bool audio) => Assert.Equal(audio, _reader.IsAudioFile(path));

    /// <summary>The whole import on a synthesized musicmedia file, from the container to the line.</summary>
    [Fact]
    public void AMusicmediaFileBecomesACompleteLine()
    {
        var path = AudioFixtures.WriteMp3(_dir.File("a.mp3"), Sonoton);

        var result = SourcesRegistration.CreateDefault().Import(new ImportRequest([path], [], LineDefaults.Standard), cancellationToken: TestContext.Current.CancellationToken);

        Assert.Empty(result.Messages);
        var line = Assert.Single(result.NewLines);
        Assert.Equal("A BARREN WORLD A", line.Titolo);
        Assert.Equal([new Autore("Jeff", "Montgomery"), new Autore("Oliver", "Kobák"), new Autore("AC/DC", "")], line.Autori);
        Assert.Equal(("SCDV 579", "Sonoton", "DEX000000001"), (line.SiglaNum, line.Marca, line.Origin!.Isrc));
    }
}
