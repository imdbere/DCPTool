using DcpTool.Core.Model;
using DcpTool.Core.Persistence;
using DcpTool.Core.Settings;
using DcpTool.Tests.Shared;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace DcpTool.Core.Tests;

/// <summary>
/// The snapshot is the crash safety net: what was written last comes back with its file and its unsaved state; after
/// a normal close or "Nicht speichern" (both clear it) nothing comes back. It must never keep the app from starting.
/// </summary>
public sealed class RecoveryStoreTests : IDisposable
{
    private readonly TempFolder _dir = new();
    private readonly AppPaths _paths;

    public RecoveryStoreTests() => _paths = new AppPaths(_dir.Path);

    public void Dispose() => _dir.Dispose();

    private string Recovery(string name) => Path.Combine(_paths.RecoveryFolder, name);

    [Fact]
    public void TheLastSnapshotComesBackUntilItIsCleared()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 11, 18, 9, 30, 0, TimeSpan.Zero));
        var file = _dir.File("ZIPP TV 33 2026-11-18.dcp");
        var store = new RecoveryStore(_paths, time);
        Assert.Null(store.TryRead());

        store.Write(new Dcp { Sendung = "ZIPP TV", TitoloItaliano = "edited" }, file, hasUnsavedChanges: true);

        // The process was killed: the next start finds the edit, its file and that it was not saved
        var session = new RecoveryStore(_paths).TryRead();
        Assert.NotNull(session);
        Assert.Equal(("edited", "ZIPP TV", file, true), (session.Dcp.TitoloItaliano, session.Dcp.Sendung, session.FilePath, session.HasUnsavedChanges));
        Assert.Equal(time.GetUtcNow(), session.SavedAt);

        // Saved since: restored as saved
        store.Write(new Dcp { TitoloItaliano = "edited" }, file, hasUnsavedChanges: false);
        Assert.False(new RecoveryStore(_paths).TryRead()!.HasUnsavedChanges);

        // Closed normally, or "Nicht speichern": the next start is a fresh one
        store.Clear();
        Assert.Null(new RecoveryStore(_paths).TryRead());
        Assert.Empty(Directory.EnumerateFileSystemEntries(_paths.RecoveryFolder));
    }

    [Fact]
    public void ADcpWithoutAFileAlwaysHasUnsavedChanges()
    {
        var store = new RecoveryStore(_paths);
        store.Write(new Dcp { TitoloItaliano = "new" }, filePath: null, hasUnsavedChanges: false);
        var session = store.TryRead()!;
        Assert.Null(session.FilePath);
        Assert.True(session.HasUnsavedChanges);
    }

    [Fact]
    public void TheWholeDcpComesBack()
    {
        var store = new RecoveryStore(_paths);
        store.Write(TestData.FullDcp(), _dir.File("x.dcp"), hasUnsavedChanges: true);
        TestData.AssertSameContent(TestData.FullDcp(), store.TryRead()!.Dcp);
    }

    /// <summary>
    /// The DCP and the file it belongs to are one file, written atomically: a crash between two writes can't pair a new
    /// DCP with the file path and "saved" state of the one before, which would open the file and drop the unsaved work.
    /// </summary>
    [Fact]
    public void TheSnapshotIsOneFile()
    {
        var store = new RecoveryStore(_paths);
        store.Write(new Dcp { TitoloItaliano = "first" }, _dir.File("first.dcp"), hasUnsavedChanges: false);
        store.Write(new Dcp { TitoloItaliano = "second" }, null, hasUnsavedChanges: true);

        Assert.Single(Directory.GetFiles(_paths.RecoveryFolder));
        var session = store.TryRead()!;
        Assert.Equal(("second", null, true), (session.Dcp.TitoloItaliano, session.FilePath, session.HasUnsavedChanges));
    }

    public static TheoryData<string, string> DamagedSnapshots => new()
    {
        { "snapshot.json", "{ not json" },
        { "snapshot.json", "" },
        { "snapshot.json", "null" },
        { "snapshot.json", """{ "filePath": null, "hasUnsavedChanges": true }""" },
        { "snapshot.json", """{ "filePath": null, "dcp": { "format": "dcp-tool", "version": 9, "dcp": {} } }""" },
        { "snapshot.json", """{ "filePath": null, "dcp": "not an object" }""" },
        { "snapshot.json", """{ "savedAt": "yesterday", "dcp": { "format": "dcp-tool", "version": 2, "dcp": {} } }""" },
    };

    [Theory]
    [MemberData(nameof(DamagedSnapshots))]
    public void ADamagedSnapshotIsIgnored(string name, string content)
    {
        Directory.CreateDirectory(_paths.RecoveryFolder);
        File.WriteAllText(Recovery(name), content);
        Assert.Null(new RecoveryStore(_paths).TryRead());
    }

    [Fact]
    public void AnUnreadableFolderIsIgnored()
    {
        // The recovery folder's place is taken by a file
        Directory.CreateDirectory(_dir.Path);
        File.WriteAllText(_paths.RecoveryFolder, "not a folder");
        var store = new RecoveryStore(_paths);
        Assert.Null(store.TryRead());
        store.Clear();
        Assert.ThrowsAny<IOException>(() => store.Write(new Dcp(), null, true));
    }

    // ---------------------------------------------------------------- the two files of versions up to 2.0.0-beta.6

    [Fact]
    public void ASnapshotOfAnOlderVersionIsReadAndThenReplaced()
    {
        WriteOldSnapshot("""{ "filePath": "C:\\DCP\\old.dcp", "hasUnsavedChanges": false, "savedAt": "2026-11-01T10:00:00+01:00" }""");

        var store = new RecoveryStore(_paths);
        var session = store.TryRead()!;
        Assert.Equal(("old", @"C:\DCP\old.dcp", false), (session.Dcp.TitoloItaliano, session.FilePath, session.HasUnsavedChanges));

        store.Write(new Dcp { TitoloItaliano = "new" }, null, true);
        Assert.Equal(["snapshot.json"], Directory.GetFiles(_paths.RecoveryFolder).Select(Path.GetFileName));
        Assert.Equal("new", store.TryRead()!.Dcp.TitoloItaliano);
    }

    [Theory]
    [InlineData("{ not json", true)]
    [InlineData("null", true)]
    [InlineData("""{ "filePath": null }""", false)]
    public void ADamagedOrHalfSnapshotOfAnOlderVersionIsIgnored(string meta, bool withDcp)
    {
        WriteOldSnapshot(meta, withDcp);
        if (!withDcp)
        {
            Assert.Null(new RecoveryStore(_paths).TryRead());
            return;
        }

        Assert.Null(new RecoveryStore(_paths).TryRead());
        File.WriteAllText(Recovery("session.json"), """{ "filePath": null }""");
        File.WriteAllText(Recovery("session.dcp"), "{ damaged");
        Assert.Null(new RecoveryStore(_paths).TryRead());
    }

    [Fact]
    public void ClearAlsoRemovesTheOldFiles()
    {
        WriteOldSnapshot("""{ "filePath": null }""");
        new RecoveryStore(_paths).Clear();
        Assert.Empty(Directory.GetFiles(_paths.RecoveryFolder));
    }

    private void WriteOldSnapshot(string meta, bool withDcp = true)
    {
        Directory.CreateDirectory(_paths.RecoveryFolder);
        File.WriteAllText(Recovery("session.json"), meta);
        if (withDcp)
        {
            DcpFile.Save(Recovery("session.dcp"), new Dcp { TitoloItaliano = "old" });
        }
    }
}
