using System.Globalization;
using System.Text;
using DcpTool.Core.Library;
using DcpTool.Core.Model;
using DcpTool.Core.Persistence;
using DcpTool.Tests.Shared;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace DcpTool.Core.Tests;

/// <summary>Sub-folders, natural order, the scan cache and the safety copy of files written by DCP Tool 0.x.</summary>
public sealed class LibraryFolderTests : IDisposable
{
    // A file as DCP Tool 0.x wrote it (DataContractJsonSerializer, no envelope), with invented data
    private static readonly string LegacyJson = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "v0", "2019 struttura.dcp"));

    private readonly TempFolder _temp = new();
    private readonly string _dir;

    // A clock a day ahead: every file written by a test counts as old enough to be kept in memory (DcpLibrary.UncachedAge)
    private readonly FakeTimeProvider _time = new(DateTimeOffset.UtcNow.AddDays(1));
    private readonly DcpLibrary _library;

    public LibraryFolderTests()
    {
        _dir = _temp.Path;
        _library = new DcpLibrary(_dir, _time);
    }

    public void Dispose() => _temp.Dispose();

    private string Write(string relative, string title, int? puntata, DateOnly date, DateTime? modified = null)
    {
        var path = Path.Combine(_dir, relative.Replace('/', Path.DirectorySeparatorChar));
        DcpFile.Save(path, new Dcp { TitoloItaliano = title, Puntata = puntata, DataTrasmissione = date });
        if (modified is { } time)
        {
            File.SetLastWriteTime(path, time);
        }

        return path;
    }

    [Fact]
    public void NaturalOrderReadsNumbersAsNumbers()
    {
        string[] names = ["zipp 10_20", "zipp 2_20", "Zipp 1_20", "zipp 2_19", "SpoZi 01_26", "SpoZi 1_26", "a", "zipp", "Ändern 3"];
        var sorted = names.Order(NaturalComparer.Instance).ToList();

        Assert.True(sorted.IndexOf("zipp 2_20") < sorted.IndexOf("zipp 10_20"));
        Assert.True(sorted.IndexOf("Zipp 1_20") < sorted.IndexOf("zipp 2_19"));
        Assert.True(sorted.IndexOf("zipp 2_19") < sorted.IndexOf("zipp 2_20"));
        Assert.True(sorted.IndexOf("SpoZi 1_26") < sorted.IndexOf("SpoZi 01_26"));
        Assert.True(sorted.IndexOf("zipp") < sorted.IndexOf("Zipp 1_20"));
        Assert.Equal("a", sorted[0]);
        Assert.Equal(0, NaturalComparer.Instance.Compare("x 12345678901234567890", "x 12345678901234567890"));
        Assert.True(NaturalComparer.Instance.Compare("x 99999999999999999999", "x 100000000000000000000") < 0);
    }

    [Fact]
    public void ScanFindsEveryDcpBelowTheFolderAndNothingElse()
    {
        Write("DCP 2024/zipp 1_24.dcp", "Zipp", 1, new DateOnly(2024, 1, 1));
        Write("DCP 2024/Deboriada 2024/Deboriada 1_24.dcp", "Deboriada", 1, new DateOnly(2024, 2, 1));
        Write("top.dcp", "Top", 1, new DateOnly(2026, 2, 1));
        Write("Presets/Preset.dcp", "Preset", null, new DateOnly(2026, 2, 1));
        Write(".hidden/secret.dcp", "Hidden", 1, new DateOnly(2026, 2, 1));
        Directory.CreateDirectory(Path.Combine(_dir, "DCP 9", "Empty"));
        File.WriteAllText(Path.Combine(_dir, "DCP 2024", "form.pdf"), "not a dcp");

        var entries = _library.ScanAll(TestContext.Current.CancellationToken).Entries;

        Assert.Equal(["DCP 2024/Deboriada 2024/Deboriada 1_24.dcp", "DCP 2024/zipp 1_24.dcp", "Presets/Preset.dcp", "top.dcp"],
            entries.Select(e => e.RelativePath).Order(StringComparer.Ordinal));
        Assert.Equal(["Preset"], entries.Where(e => e.IsPreset).Select(e => e.Name));
    }

    [Fact]
    public void RescanReadsOnlyNewAndChangedFiles()
    {
        var a = Write("a.dcp", "A", 1, new DateOnly(2026, 1, 1));
        var b = Write("sub/b.dcp", "B", 1, new DateOnly(2026, 1, 1));

        Assert.Equal(2, _library.ScanAll(TestContext.Current.CancellationToken).Entries.Count);
        Assert.Equal(2, _library.LastScanReads);

        var again = _library.ScanAll(TestContext.Current.CancellationToken);
        Assert.Equal(0, _library.LastScanReads);
        Assert.Equal("A", again.Entries.Single(e => e.Path == a).Title);

        // Changed outside the app, even with the old modified time: the size gives it away
        var time = File.GetLastWriteTimeUtc(a);
        DcpFile.Save(a, new Dcp { TitoloItaliano = "A changed outside", Puntata = 1, DataTrasmissione = new DateOnly(2026, 1, 1) });
        File.SetLastWriteTimeUtc(a, time);
        var changed = _library.ScanAll(TestContext.Current.CancellationToken);
        Assert.Equal(1, _library.LastScanReads);
        Assert.Equal("A changed outside", changed.Entries.Single(e => e.Path == a).Title);

        // Same size, new time
        DcpFile.Save(a, new Dcp { TitoloItaliano = "B changed outside", Puntata = 1, DataTrasmissione = new DateOnly(2026, 1, 1) });
        File.SetLastWriteTimeUtc(a, time.AddSeconds(5));
        Assert.Equal("B changed outside", _library.ScanAll(TestContext.Current.CancellationToken).Entries.Single(e => e.Path == a).Title);
        Assert.Equal(1, _library.LastScanReads);

        // Deleted and moved files are gone, a moved one is read at its new place
        File.Delete(b);
        var moved = Path.Combine(_dir, "sub", "a.dcp");
        File.Move(a, moved);
        var after = _library.ScanAll(TestContext.Current.CancellationToken);
        Assert.Equal([moved], after.Entries.Select(e => e.Path));
        Assert.Equal(1, _library.LastScanReads);

        // A file that becomes broken shows its error instead of the old content
        File.WriteAllText(moved, "{ broken");
        Assert.NotNull(_library.ScanAll(TestContext.Current.CancellationToken).Entries.Single().Error);
    }

    /// <summary>
    /// FAT, exFAT and some network shares keep the write time in 2-second steps: two saves of the same size within one
    /// step look unchanged. So a file written moments before a scan is read again on the next scan.
    /// </summary>
    [Fact]
    public void AFileWrittenMomentsBeforeTheScanIsReadAgain()
    {
        var written = new DateTime(2026, 11, 18, 10, 0, 0, DateTimeKind.Utc);
        var time = new FakeTimeProvider(new DateTimeOffset(written).AddSeconds(1));
        var library = new DcpLibrary(_dir, time);
        var a = Write("a.dcp", "A", 1, new DateOnly(2026, 1, 1));
        File.SetLastWriteTimeUtc(a, written);

        Assert.Equal("A", library.ScanAll(TestContext.Current.CancellationToken).Entries.Single().Title);
        Assert.Equal(1, library.LastScanReads);

        // Saved again within the same 2 seconds, same size, same write time
        DcpFile.Save(a, new Dcp { TitoloItaliano = "B", Puntata = 1, DataTrasmissione = new DateOnly(2026, 1, 1) });
        File.SetLastWriteTimeUtc(a, written);
        Assert.Equal("B", library.ScanAll(TestContext.Current.CancellationToken).Entries.Single().Title);
        Assert.Equal(1, library.LastScanReads);

        // Old enough: from memory from now on
        time.Advance(DcpLibrary.UncachedAge);
        library.ScanAll(TestContext.Current.CancellationToken);
        Assert.Equal(1, library.LastScanReads);
        library.ScanAll(TestContext.Current.CancellationToken);
        Assert.Equal(0, library.LastScanReads);

        // A write time in the future (another computer's clock on a share) counts as new
        File.SetLastWriteTimeUtc(a, written.AddHours(1));
        library.ScanAll(TestContext.Current.CancellationToken);
        library.ScanAll(TestContext.Current.CancellationToken);
        Assert.Equal(1, library.LastScanReads);
    }

    [Fact]
    public void ALegacyFileIsListedWithItsContent()
    {
        var legacy = Path.Combine(_dir, "DCP Tool 2019", "spielplatz 34_19.dcp");
        Directory.CreateDirectory(Path.GetDirectoryName(legacy)!);
        File.WriteAllText(legacy, LegacyJson);

        var entry = _library.ScanAll(TestContext.Current.CancellationToken).Entries.Single();

        Assert.Null(entry.Error);
        Assert.Equal(("SPIELPLATZ TV 2019", 34, new DateOnly(2019, 11, 25), 3, 9016, 123456),
            (entry.Title, entry.Puntata, entry.DataTrasmissione, entry.LineCount, entry.Uorg, entry.Matricola));
        Assert.Equal(LibraryUploadState.NotUploaded, entry.UploadState);
    }

    [Fact]
    public void LegacyFilesAreCopiedOnceBeforeTheyAreOverwritten()
    {
        var backups = Path.Combine(_dir, ".backups");
        var legacy = Path.Combine(_dir, "DCP Tool 2019", "spielplatz 34_19.dcp");
        Directory.CreateDirectory(Path.GetDirectoryName(legacy)!);
        File.WriteAllText(legacy, LegacyJson);
        var current = Write("new.dcp", "New", 1, new DateOnly(2026, 1, 1));

        Assert.True(DcpFile.Load(legacy).IsLegacy);
        Assert.Null(_library.BackupIfLegacy(current, backups));
        Assert.Null(_library.BackupIfLegacy(Path.Combine(_dir, "missing.dcp"), backups));

        var copy = _library.BackupIfLegacy(legacy, backups);
        Assert.Equal(Path.Combine(backups, "DCP Tool 2019", "spielplatz 34_19.dcp"), copy);
        Assert.Equal(LegacyJson, File.ReadAllText(copy!));

        // Asked again before the file was saved: the same copy, no second one
        Assert.Equal(copy, _library.BackupIfLegacy(legacy, backups));
        Assert.Single(Directory.GetFiles(Path.GetDirectoryName(copy)!));

        // Saved in the new format: nothing more to keep
        DcpFile.Save(legacy, DcpFile.Load(legacy).Dcp);
        Assert.Null(_library.BackupIfLegacy(legacy, backups));
        Assert.Equal(LegacyJson, File.ReadAllText(copy!));

        // Written by DCP Tool 0.x again with other content: a second copy next to the first
        File.WriteAllText(legacy, LegacyJson.Replace("ARCADES", "OTHER", StringComparison.Ordinal));
        var second = _library.BackupIfLegacy(legacy, backups);
        Assert.EndsWith("spielplatz 34_19 (2).dcp", second, StringComparison.Ordinal);
        Assert.Equal(LegacyJson, File.ReadAllText(copy!));
    }

    [Fact]
    public void OpeningALegacyFileDoesNotChangeIt()
    {
        var legacy = Path.Combine(_dir, "old.dcp");
        File.WriteAllText(legacy, LegacyJson);
        var before = File.GetLastWriteTimeUtc(legacy);

        _library.ScanAll(TestContext.Current.CancellationToken);
        DcpFile.Load(legacy);
        DcpLibrary.CreateNextEpisode(legacy);
        DcpLibrary.CreateFromPreset(legacy);

        Assert.Equal(LegacyJson, File.ReadAllText(legacy));
        Assert.Equal(before, File.GetLastWriteTimeUtc(legacy));
    }
}

/// <summary>
/// The real archive of a user: about 400 files written by DCP Tool 0.x in year and programme folders, with PDF and Word
/// files next to them. Private, so not in the repository: "TestingEquipment/DCP Library Folder" next to it. Its expected
/// content is kept next to it as "DCP Library Folder.expected.csv", written by the first run.
/// The test works on a copy, the archive itself is never touched.
/// </summary>
[Trait("Category", TestPaths.LocalSamples)]
public sealed class RealArchiveTests : IDisposable
{
    private const string ArchiveName = "DCP Library Folder";
    private readonly TempFolder _copy = new();

    public void Dispose() => _copy.Dispose();

    private static void CopyFolder(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var dir in Directory.EnumerateDirectories(from, "*", SearchOption.AllDirectories))
        {
            Directory.CreateDirectory(Path.Combine(to, Path.GetRelativePath(from, dir)));
        }

        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(to, Path.GetRelativePath(from, file));
            File.Copy(file, target);
            File.SetLastWriteTimeUtc(target, File.GetLastWriteTimeUtc(file));
        }
    }

    [Fact]
    public void EveryFileLoadsWithTheExpectedContent()
    {
        var archive = TestPaths.LocalSamplesFolder(ArchiveName);
        CopyFolder(archive, _copy.Path);

        // The day the summary was written: 0.x files without a broadcast date read as "today"
        var library = new DcpLibrary(_copy.Path, new FakeTimeProvider(new DateTimeOffset(2026, 11, 25, 12, 0, 0, TimeSpan.Zero)));

        var watch = System.Diagnostics.Stopwatch.StartNew();
        var snapshot = library.ScanAll(TestContext.Current.CancellationToken);
        var firstScan = watch.Elapsed;

        var files = Directory.GetFiles(_copy.Path, "*.dcp", SearchOption.AllDirectories);
        Assert.Equal(files.Length, snapshot.Entries.Count);
        Assert.True(files.Length >= 399, $"{files.Length} files");
        Assert.Empty(snapshot.Entries.Where(e => e.Error is not null).Select(e => $"{e.RelativePath}: {e.Error}"));
        Assert.Contains(snapshot.Entries, e => e is { RelativePath: "Presets/ZIPP TV.dcp", IsPreset: true });

        // What was read, compared with what the archive held when the summary was written
        var summary = Summary(snapshot, _copy.Path);
        var expected = Path.Combine(Path.GetDirectoryName(archive)!, ArchiveName + ".expected.csv");
        if (!File.Exists(expected))
        {
            File.WriteAllText(expected, summary, Encoding.UTF8);
            TestContext.Current.SendDiagnosticMessage($"Wrote {expected}: check it once, later runs compare against it");
        }
        else if (File.ReadAllText(expected) != summary)
        {
            var received = Path.ChangeExtension(expected, ".received.csv");
            File.WriteAllText(received, summary, Encoding.UTF8);
            Assert.Fail($"The archive reads differently than {expected}. What was read is in {received}: compare the two.");
        }

        // A second scan comes from memory. The times are machine-dependent (antivirus, disk): diagnostics only.
        watch.Restart();
        library.ScanAll(TestContext.Current.CancellationToken);
        var secondScan = watch.Elapsed;
        Assert.Equal(0, library.LastScanReads);
        TestContext.Current.SendDiagnosticMessage($"Archive: {files.Length} files, first scan {firstScan.TotalMilliseconds:0} ms, re-scan {secondScan.TotalMilliseconds:0} ms");
    }

    /// <summary>One line per file: path, title, Puntata, date, Sede, Rete, line count, Autori of the first line.</summary>
    private static string Summary(LibrarySnapshot snapshot, string folder)
    {
        static string Field(object? value)
        {
            var text = Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";
            return text.Contains(';', StringComparison.Ordinal) || text.Contains('"', StringComparison.Ordinal)
                ? "\"" + text.Replace("\"", "\"\"", StringComparison.Ordinal) + "\""
                : text;
        }

        var text = new StringBuilder("path;titolo;puntata;dataTrasmissione;sede;rete;lines;autori\n");
        foreach (var entry in snapshot.Entries.OrderBy(e => e.RelativePath, StringComparer.Ordinal))
        {
            var dcp = DcpFile.Load(Path.Combine(folder, entry.RelativePath)).Dcp;
            text.AppendJoin(';', new object?[]
            {
                entry.RelativePath, dcp.TitoloItaliano, dcp.Puntata, entry.DataTrasmissione?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                dcp.Sede, dcp.Rete, dcp.Lines.Count, dcp.Lines.Count > 0 ? string.Join(", ", dcp.Lines[0].Autori.Select(a => a.Nome + "|" + a.Cognome)) : "",
            }.Select(Field)).Append('\n');
        }

        return text.ToString();
    }
}
