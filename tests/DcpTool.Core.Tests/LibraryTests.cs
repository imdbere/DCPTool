using DcpTool.Core.Library;
using DcpTool.Core.Model;
using DcpTool.Core.Persistence;
using DcpTool.Tests.Shared;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace DcpTool.Core.Tests;

public sealed class LibraryTests : IDisposable
{
    private readonly TempFolder _temp = new();
    private readonly string _dir;
    private readonly DcpLibrary _library;

    public LibraryTests()
    {
        _dir = _temp.Path;
        _library = new DcpLibrary(_dir);
    }

    public void Dispose() => _temp.Dispose();

    private static Dcp Make(string title, int? puntata, DateOnly date, int lines = 2) => new()
    {
        TitoloItaliano = title,
        Puntata = puntata,
        DataTrasmissione = date,
        Sede = "BZ/16",
        Uorg = 9016,
        Lines = Enumerable.Range(1, lines).Select(i => new DcpLine { Titolo = "Song " + i }).ToList(),
    };

    [Fact]
    public void ScanListsFilesAndSurvivesBrokenOnes()
    {
        DcpFile.Save(_library.SuggestPath(Make("Kompass", 3, new DateOnly(2026, 10, 1))), Make("Kompass", 3, new DateOnly(2026, 10, 1)));
        var newer = Make("Kompass", 4, new DateOnly(2026, 11, 5));
        newer.Upload = new UploadRecord { Complete = true, Codice = "1788111-00", LinesSaved = 2 };
        DcpFile.Save(_library.SuggestPath(newer), newer);
        File.WriteAllText(Path.Combine(_dir, "broken.dcp"), "{ not json");
        File.WriteAllText(Path.Combine(_dir, "notes.txt"), "ignored");

        var entries = _library.ScanAll(TestContext.Current.CancellationToken).Entries;

        Assert.Equal(3, entries.Count);
        var uploaded = entries.Single(e => e.Puntata == 4);
        Assert.Equal("Kompass/2026/Kompass 04 2026-11-05.dcp", uploaded.RelativePath);
        Assert.Equal(LibraryUploadState.Uploaded, uploaded.UploadState);
        Assert.Equal("1788111-00", uploaded.RaiCodice);
        Assert.Equal(9016, uploaded.Uorg);
        Assert.Equal(2, entries.Single(e => e.Puntata == 3).LineCount);
        Assert.NotNull(entries.Single(e => e.Name == "broken").Error);
    }

    [Fact]
    public void SuggestedNamesAreSafeAndUnique()
    {
        var dcp = Make("Was? Wie: \"Wo\"/", 1, new DateOnly(2026, 1, 2));
        var first = Save(dcp);
        var second = _library.SuggestPath(dcp);
        Assert.Equal("Was Wie Wo 01 2026-01-02.dcp", Path.GetFileName(first));
        Assert.Equal("Was Wie Wo 01 2026-01-02 (2).dcp", Path.GetFileName(second));
        Assert.Equal(Path.Combine(_dir, "Was Wie Wo", "2026"), Path.GetDirectoryName(second));
    }

    [Fact]
    public void NewDcpsAreFiledBySendungAndYear()
    {
        // The Sendung names folder and file, not the longer Titolo italiano
        var dcp = Make("ZIPP TV 2026 - DAS KINDERFERNSEHEN", 33, new DateOnly(2026, 11, 18));
        dcp.Sendung = "ZIPP TV";
        Assert.Equal(Path.Combine(_dir, "ZIPP TV", "2026", "ZIPP TV 33 2026-11-18.dcp"), _library.SuggestPath(dcp));

        // The year is the broadcast's, not today's
        dcp.DataTrasmissione = new DateOnly(2027, 1, 5);
        dcp.Puntata = 1;
        Assert.Equal(Path.Combine(_dir, "ZIPP TV", "2027", "ZIPP TV 01 2027-01-05.dcp"), _library.SuggestPath(dcp));

        // Without a Sendung: the Titolo italiano; without a Puntata it is left out; without anything "DCP"
        dcp.Sendung = "";
        dcp.Puntata = null;
        Assert.Equal(Path.Combine(_dir, "ZIPP TV 2026 - DAS KINDERFERNSEHEN", "2027", "ZIPP TV 2026 - DAS KINDERFERNSEHEN 2027-01-05.dcp"),
            _library.SuggestPath(dcp));
        Assert.Equal(Path.Combine(_dir, "DCP", "2026", "DCP 2026-02-03.dcp"), _library.SuggestPath(new Dcp { DataTrasmissione = new DateOnly(2026, 2, 3) }));

        // Characters a file name cannot have are dropped from folder and file alike
        dcp.Sendung = "Sport: Zeit?";
        Assert.Equal(Path.Combine(_dir, "Sport Zeit", "2027", "Sport Zeit 2027-01-05.dcp"), _library.SuggestPath(dcp));

        // A Sendung named like the presets folder must not put DCPs among the presets
        dcp.Sendung = "presets";
        Assert.Equal(Path.Combine(_dir, "presets DCP", "2027", "presets 2027-01-05.dcp"), _library.SuggestPath(dcp));
    }

    [Theory]
    [InlineData("Kompass", "Kompass")]
    [InlineData("Was? Wie: \"Wo\"/", "Was Wie Wo")]
    [InlineData("  a  \t b  ", "a b")]
    [InlineData("Folge 3...", "Folge 3")]
    [InlineData("...", "DCP")]
    [InlineData("<>:\"/\\|?*", "DCP")]
    [InlineData("", "DCP")]
    // Names Windows reserves for devices, whatever follows after a dot
    [InlineData("AUX", "AUX_")]
    [InlineData("con", "con_")]
    [InlineData("NUL.dcp", "NUL_.dcp")]
    [InlineData("COM1", "COM1_")]
    [InlineData("LPT9", "LPT9_")]
    [InlineData("AUX 01 2026-01-05", "AUX 01 2026-01-05")]
    [InlineData("COM10", "COM10")]
    [InlineData("Auxilium", "Auxilium")]
    public void SafeFileNames(string name, string expected) => Assert.Equal(expected, DcpLibrary.SafeFileName(name));

    [Fact]
    public void LongNamesAreCutAt120Characters()
    {
        Assert.Equal(new string('a', 120), DcpLibrary.SafeFileName(new string('a', 300)));

        // Without a dot or space at the end, and not between the halves of an emoji
        Assert.Equal(new string('a', 118), DcpLibrary.SafeFileName(new string('a', 118) + ". " + new string('b', 10)));
        Assert.Equal(new string('a', 119), DcpLibrary.SafeFileName(new string('a', 119) + "\U0001F600" + "b"));

        // The counter comes after the cut name
        var dcp = new Dcp { Sendung = new string('x', 200), DataTrasmissione = new DateOnly(2026, 1, 1) };
        var first = _library.SuggestPath(dcp);
        DcpFile.Save(first, dcp);
        Assert.Equal(new string('x', 120) + " (2).dcp", Path.GetFileName(_library.SuggestPath(dcp)));
        Assert.Equal(new string('x', 120), Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(first))));
    }

    /// <summary>On Windows a folder named "AUX" can't hold files; a Sendung named so must still be saved.</summary>
    [Fact]
    public void ADcpOfASendungNamedLikeADeviceCanBeSaved()
    {
        var dcp = Make("AUX", 1, new DateOnly(2026, 1, 5));
        dcp.Sendung = "AUX";
        var path = Save(dcp);
        Assert.Equal(Path.Combine(_dir, "AUX_", "2026", "AUX_ 01 2026-01-05.dcp"), path);
        Assert.Equal("AUX", DcpFile.Load(path).Dcp.Sendung);
    }

    [Fact]
    public void SuggestingAPathCreatesNothing()
    {
        _library.SuggestPath(Make("Kompass", 1, new DateOnly(2026, 1, 1)));
        Assert.Empty(Directory.EnumerateFileSystemEntries(_dir));
    }

    [Fact]
    public void ADcpStartedFromAPresetKeepsItsSendung()
    {
        var source = Make("ZIPP TV 2026 - DAS KINDERFERNSEHEN", 30, new DateOnly(2026, 11, 4));
        source.Sendung = "Something else";
        var preset = _library.SavePreset(source, "ZIPP TV");

        // The preset is named by its file, not by what the DCP it was made from had
        Assert.Equal("", DcpFile.Load(preset).Dcp.Sendung);

        var fresh = DcpLibrary.CreateFromPreset(preset);
        Assert.Equal("ZIPP TV", fresh.Sendung);
        fresh.Puntata = 31;
        Assert.Null(fresh.DataTrasmissione);
        fresh.DataTrasmissione = new DateOnly(2026, 3, 14);
        var path = Save(fresh);
        Assert.Equal(Path.Combine("ZIPP TV", "2026", "ZIPP TV 31 2026-03-14.dcp"), Path.GetRelativePath(_dir, path));

        // Saved and read again, and passed on to the next episode
        Assert.Equal("ZIPP TV", DcpFile.Load(path).Dcp.Sendung);
        Assert.Equal("ZIPP TV", DcpLibrary.CreateNextEpisode(path).Sendung);
    }

    [Fact]
    public void FilesWithoutSendungStillOpen()
    {
        var path = Path.Combine(_dir, "old.dcp");
        File.WriteAllText(path, """{ "format": "dcp-tool", "version": 2, "dcp": { "titoloItaliano": "Kompass", "dataTrasmissione": "2026-01-01" } }""");
        var dcp = DcpFile.Load(path).Dcp;
        Assert.Equal("", dcp.Sendung);
        Assert.Equal("Kompass", DcpLibrary.SendungName(dcp));
    }

    [Fact]
    public void ACopyHasTheSameHeaderAndSongsButNoUpload()
    {
        var dcp = Make("Kompass", 7, new DateOnly(2026, 5, 5), lines: 3);
        dcp.Sendung = "Kompass";
        dcp.Sottotitolo = "Folge 7";
        dcp.Upload = new UploadRecord { Complete = true, Codice = "1788111-00" };

        var copy = DcpLibrary.CreateCopy(dcp);

        Assert.Null(copy.Upload);
        Assert.NotNull(dcp.Upload);
        Assert.Equal(("Kompass", "Kompass", 7, "Folge 7", 9016, "BZ/16"),
            (copy.Sendung, copy.TitoloItaliano, copy.Puntata, copy.Sottotitolo, copy.Uorg, copy.Sede));
        Assert.Equal(dcp.Lines.Select(l => l.Titolo), copy.Lines.Select(l => l.Titolo));

        // Its own songs: editing the copy leaves the original alone
        copy.Lines[0].Titolo = "changed";
        Assert.Equal("Song 1", dcp.Lines[0].Titolo);
        Assert.Empty(copy.Lines.Select(l => l.Id).Intersect(dcp.Lines.Select(l => l.Id)));
    }

    [Fact]
    public void SaveGoesToTheFileOrIntoTheLibraryOrAsks()
    {
        var dcp = Make("ZIPP TV 2026", 33, new DateOnly(2026, 11, 18));
        dcp.Sendung = "ZIPP TV";

        // A DCP with a file: that file, wherever it is (also outside the schema: existing files stay where they are)
        var elsewhere = Path.Combine(_dir, "old place", "zipp 33.dcp");
        Assert.Equal(new SavePlan(SaveKind.ExistingFile, elsewhere), SavePlan.For(elsewhere, _library, dcp));

        // Never saved: straight into the library, no dialog
        Assert.Equal(new SavePlan(SaveKind.NewInLibrary, Path.Combine(_dir, "ZIPP TV", "2026", "ZIPP TV 33 2026-11-18.dcp")),
            SavePlan.For(null, _library, dcp));

        // Never saved and no library: the user picks the file
        Assert.Equal(new SavePlan(SaveKind.AskForPath, null), SavePlan.For(null, null, dcp));
    }

    [Fact]
    public void AfterAnUploadTheRecordIsSavedWhereSpeichernWouldPutIt()
    {
        var dcp = Make("ZIPP TV 2026", 33, new DateOnly(2026, 11, 18));
        dcp.Sendung = "ZIPP TV";
        var elsewhere = Path.Combine(_dir, "old place", "zipp 33.dcp");

        // RAI saved nothing (the upload failed before the first line): nothing to keep, nothing is written
        Assert.Null(SavePlan.AfterUpload(elsewhere, _library, dcp));
        Assert.Null(SavePlan.AfterUpload(null, _library, dcp));
        Assert.Null(SavePlan.AfterUpload(null, null, dcp));

        // Complete or partial: the record goes to the DCP's file, a new DCP into the library, without a library the app asks
        foreach (var record in new[]
                 {
                     new UploadRecord { Complete = true, Codice = "1788111-00", LinesSaved = 2 },
                     new UploadRecord { Complete = false, LinesSaved = 4, Url = "https://portal/draft" },
                 })
        {
            dcp.Upload = record;
            Assert.Equal(new SavePlan(SaveKind.ExistingFile, elsewhere), SavePlan.AfterUpload(elsewhere, _library, dcp));
            Assert.Equal(new SavePlan(SaveKind.NewInLibrary, Path.Combine(_dir, "ZIPP TV", "2026", "ZIPP TV 33 2026-11-18.dcp")),
                SavePlan.AfterUpload(null, _library, dcp));
            Assert.Equal(new SavePlan(SaveKind.AskForPath, null), SavePlan.AfterUpload(null, null, dcp));
        }
    }

    [Fact]
    public void PresetKeepsTheProgrammeAndDropsTheEpisode()
    {
        var dcp = Make("Kompass", 7, new DateOnly(2026, 5, 5));
        dcp.Sottotitolo = "Folge 7";
        dcp.Upload = new UploadRecord { Complete = true };

        var path = _library.SavePreset(dcp, "Kompass");
        var entry = _library.ScanAll(TestContext.Current.CancellationToken).Entries.Single();
        var fresh = DcpLibrary.CreateFromPreset(path);

        Assert.True(entry.IsPreset);
        Assert.Equal("Presets/Kompass.dcp", entry.RelativePath);
        Assert.Equal("Kompass", fresh.TitoloItaliano);
        Assert.Equal(9016, fresh.Uorg);
        Assert.Equal("BZ/16", fresh.Sede);
        Assert.Null(fresh.Puntata);
        Assert.Equal("", fresh.Sottotitolo);
        Assert.Empty(fresh.Lines);
        Assert.Null(fresh.Upload);
        Assert.Null(fresh.DataTrasmissione);
        Assert.Equal(TimeSpan.Zero, fresh.Durata);
        Assert.Null(fresh.DataRegistrazione);

        // The preset file itself keeps neither
        var saved = DcpFile.Load(path).Dcp;
        Assert.Null(saved.DataTrasmissione);
        Assert.Equal(TimeSpan.Zero, saved.Durata);
    }

    /// <summary>Milestone 2: a preset's lines are signature tunes, and every new episode starts with a copy of them.</summary>
    [Fact]
    public void ANewEpisodeStartsWithACopyOfThePresetsSongs()
    {
        var preset = Make("Kompass", 7, new DateOnly(2026, 5, 5));
        preset.Lines[0].Origin = new LineOrigin { SourceId = "musicmedia", FilePath = @"C:\music\sigla.wav" };
        preset.Durata = TimeSpan.FromMinutes(25);
        var path = Path.Combine(_library.PresetsFolder, "Kompass.dcp");
        Directory.CreateDirectory(_library.PresetsFolder);
        DcpFile.Save(path, preset); // edited in the app, or an old preset that still has an episode's values

        var fresh = DcpLibrary.CreateFromPreset(path);

        Assert.Equal(["Song 1", "Song 2"], fresh.Lines.Select(l => l.Titolo));
        Assert.Empty(fresh.Lines.Select(l => l.Id).Intersect(preset.Lines.Select(l => l.Id)));
        Assert.All(fresh.Lines, l => Assert.Null(l.Origin));
        Assert.Equal((null, null, TimeSpan.Zero), (fresh.Puntata, fresh.DataTrasmissione, fresh.Durata));
        Assert.Equal("Kompass", fresh.Sendung);

        // Made from a DCP with the +, a preset still starts without songs
        Assert.Empty(DcpFile.Load(_library.SavePreset(Make("Musei", 3, new DateOnly(2026, 5, 5)), "Musei")).Dcp.Lines);
    }

    [Fact]
    public void APresetIsAFileInThePresetsFolder()
    {
        Assert.True(_library.IsPreset(Path.Combine(_dir, "Presets", "Kompass.dcp")));
        Assert.True(_library.IsPreset(Path.Combine(_dir, "presets", "old", "Kompass.dcp")));
        Assert.False(_library.IsPreset(Path.Combine(_dir, "Kompass", "2026", "Kompass 12.dcp")));
        Assert.False(_library.IsPreset(Path.Combine(_dir, "Presets DCP", "Kompass.dcp")));
        Assert.False(_library.IsPreset(Path.Combine(_temp.Path + " other", "Presets", "Kompass.dcp")));
        Assert.False(_library.IsPreset(null));
    }

    [Fact]
    public void ADcpWithoutBroadcastDateGoesIntoTheCurrentYearWithoutDateInItsName()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2027, 6, 1, 12, 0, 0, TimeSpan.Zero));
        var library = new DcpLibrary(_dir, time);
        var dcp = new Dcp { Sendung = "Kompass", Puntata = 12 };

        Assert.Equal(Path.Combine(_dir, "Kompass", "2027", "Kompass 12.dcp"), library.SuggestPath(dcp));
        dcp.Puntata = null;
        Assert.Equal("Kompass", DcpLibrary.SuggestName(dcp));
    }

    [Fact]
    public void NextEpisodeHasNoDurataAndNoBroadcastDate()
    {
        var dcp = Make("Kompass", 7, new DateOnly(2026, 5, 5));
        dcp.Durata = TimeSpan.FromMinutes(25);
        var next = dcp.CreateNextEpisode();
        Assert.Null(next.DataTrasmissione);
        Assert.Equal(TimeSpan.Zero, next.Durata);
    }

    [Fact]
    public void NextEpisode()
    {
        var dcp = Make("Kompass", 7, new DateOnly(2026, 5, 5));
        dcp.Upload = new UploadRecord { Complete = true };
        var path = Save(dcp);

        var next = DcpLibrary.CreateNextEpisode(path);
        Assert.Equal(8, next.Puntata);
        Assert.Empty(next.Lines);
        Assert.Null(next.Upload);
        Assert.Equal(("Kompass", 9016, "BZ/16"), (next.TitoloItaliano, next.Uorg, next.Sede));

        // Pinned, not decided: without a Puntata the next episode has none either (doc/rewrite-notes.md, "Open decisions")
        dcp.Puntata = null;
        Assert.Null(dcp.CreateNextEpisode().Puntata);
    }

    [Fact]
    public void RenameRefusesATakenName()
    {
        // Episodes 1 and 2 of one programme: the same folder
        var a = Save(Make("A", 1, new DateOnly(2026, 1, 1)));
        var b = Save(Make("A", 2, new DateOnly(2026, 1, 1)));
        var renamed = DcpLibrary.Rename(a, "Neu: Name");
        Assert.Equal("Neu Name.dcp", Path.GetFileName(renamed));
        Assert.True(File.Exists(renamed));
        Assert.Throws<DcpFileException>(() => DcpLibrary.Rename(b, "Neu Name"));
        Assert.Equal(b, DcpLibrary.Rename(b, Path.GetFileNameWithoutExtension(b)));
    }

    [Fact]
    public void RenameCanChangeOnlyUpperAndLowerCase()
    {
        var path = Path.Combine(_dir, "kompass.dcp");
        DcpFile.Save(path, Make("Kompass", 1, new DateOnly(2026, 1, 1)));

        var renamed = DcpLibrary.Rename(path, "Kompass");

        Assert.Equal(Path.Combine(_dir, "Kompass.dcp"), renamed);
        Assert.Equal(["Kompass.dcp"], Directory.GetFiles(_dir).Select(Path.GetFileName));
    }

    [Fact]
    public void AFileOutsideTheLibraryIsReadLikeOneInIt()
    {
        using var elsewhere = new TempFolder();
        var outside = elsewhere.File("outside.dcp");
        DcpFile.Save(outside, Make("Kompass", 9, new DateOnly(2026, 3, 3)));
        var entry = DcpLibrary.ReadFile(outside);
        Assert.Null(entry.Error);
        Assert.False(entry.IsPreset);
        Assert.Equal((9, 9016), (entry.Puntata, entry.Uorg));
        Assert.Equal("outside.dcp", entry.RelativePath);

        File.WriteAllText(outside, "{ broken");
        Assert.NotNull(DcpLibrary.ReadFile(outside).Error);
    }

    [Fact]
    public void ContainsOnlyPathsBelowTheFolder()
    {
        Assert.True(_library.Contains(Path.Combine(_dir, "sub", "x.dcp")));
        Assert.True(_library.Contains(Path.Combine(_dir, "x.dcp")));
        Assert.True(_library.Contains(Path.Combine(_dir, "..x.dcp")));
        Assert.True(_library.Contains(Path.Combine(_dir, "..sub", "x.dcp")));
        Assert.True(_library.Contains(Path.Combine(_dir, "sub", "..", "x.dcp")));
        Assert.False(_library.Contains(Path.Combine(_dir, "..", "x.dcp")));
        Assert.False(_library.Contains(_dir + "2" + Path.DirectorySeparatorChar + "x.dcp"));
        Assert.False(_library.Contains(Path.GetDirectoryName(_dir)));
        Assert.False(_library.Contains(null));
        Assert.False(_library.Contains(""));
        if (OperatingSystem.IsWindows())
        {
            Assert.True(_library.Contains(Path.Combine(_dir.ToUpperInvariant(), "x.dcp")));
            var otherDrive = Path.GetPathRoot(_dir)!.StartsWith('Z') ? @"Y:\x.dcp" : @"Z:\x.dcp";
            Assert.False(_library.Contains(otherDrive));
        }
    }

    private string Save(Dcp dcp)
    {
        var path = _library.SuggestPath(dcp);
        DcpFile.Save(path, dcp);
        return path;
    }
}
