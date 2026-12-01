using System.Text.Json;
using DcpTool.Core.Model;
using DcpTool.Core.Settings;

namespace DcpTool.Core.Persistence;

/// <param name="Dcp">The DCP as it was when the app last wrote it.</param>
/// <param name="FilePath">The .dcp file it belongs to, or null if it was never saved to a file.</param>
/// <param name="HasUnsavedChanges">True when it differs from <paramref name="FilePath"/> (always true without a file).</param>
/// <param name="SavedAt">When the snapshot was written.</param>
public sealed record RecoveredSession(Dcp Dcp, string? FilePath, bool HasUnsavedChanges, DateTimeOffset SavedAt);

/// <summary>
/// Keeps a snapshot of the open DCP in the app's data folder, so work survives a crash or a killed process: the next
/// start restores it. The app writes the snapshot shortly after every change and clears it when the window closes
/// normally or the user discards the changes ("Nicht speichern"), so only an abnormal end leaves one behind. The
/// user's own .dcp file is only written by Speichern.
/// </summary>
public sealed class RecoveryStore(AppPaths paths, TimeProvider? time = null)
{
    private static readonly JsonSerializerOptions SnapshotOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    /// <summary>The DCP and what belongs to it in one file, so a crash while writing can never pair one DCP with another's file path.</summary>
    private string SnapshotPath => Path.Combine(paths.RecoveryFolder, "snapshot.json");

    // Versions up to 2.0.0-beta.6 wrote the DCP and its meta data as two files. Still read once, then replaced.
    private string OldDcpFilePath => Path.Combine(paths.RecoveryFolder, "session" + DcpFile.Extension);
    private string OldMetaFilePath => Path.Combine(paths.RecoveryFolder, "session.json");

    /// <summary>Throws <see cref="IOException"/> or <see cref="UnauthorizedAccessException"/> when the snapshot can't be written.</summary>
    public void Write(Dcp dcp, string? filePath, bool hasUnsavedChanges)
    {
        using var dcpJson = JsonDocument.Parse(DcpFile.Serialize(dcp));
        var snapshot = new Snapshot
        {
            FilePath = filePath,
            HasUnsavedChanges = hasUnsavedChanges || filePath is null,
            SavedAt = (time ?? TimeProvider.System).GetLocalNow(),
            Dcp = dcpJson.RootElement,
        };
        AtomicFile.WriteAllText(SnapshotPath, JsonSerializer.Serialize(snapshot, SnapshotOptions));
        DeleteOldFiles();
    }

    /// <summary>
    /// The last snapshot, or null when there is none or it can't be read. Never throws: a damaged
    /// snapshot must not keep the app from starting.
    /// </summary>
    public RecoveredSession? TryRead()
    {
        try
        {
            if (File.Exists(SnapshotPath))
            {
                var snapshot = JsonSerializer.Deserialize<Snapshot>(File.ReadAllText(SnapshotPath), SnapshotOptions);
                if (snapshot is null || snapshot.Dcp.ValueKind != JsonValueKind.Object)
                {
                    return null;
                }

                var dcp = DcpFile.Parse(snapshot.Dcp.GetRawText()).Dcp;
                return new RecoveredSession(dcp, snapshot.FilePath, snapshot.HasUnsavedChanges || snapshot.FilePath is null, snapshot.SavedAt);
            }

            if (!File.Exists(OldDcpFilePath) || !File.Exists(OldMetaFilePath))
            {
                return null;
            }

            var meta = JsonSerializer.Deserialize<Snapshot>(File.ReadAllText(OldMetaFilePath), SnapshotOptions);
            if (meta is null)
            {
                return null;
            }

            var oldDcp = DcpFile.Load(OldDcpFilePath).Dcp;
            return new RecoveredSession(oldDcp, meta.FilePath, meta.HasUnsavedChanges || meta.FilePath is null, meta.SavedAt);
        }
        catch (Exception ex) when (ex is DcpFileException or JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Removes the snapshot. Never throws.</summary>
    public void Clear()
    {
        Delete(SnapshotPath);
        DeleteOldFiles();
    }

    private void DeleteOldFiles()
    {
        Delete(OldMetaFilePath);
        Delete(OldDcpFilePath);
    }

    private static void Delete(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A leftover snapshot is only restored once more
        }
    }

    private sealed class Snapshot
    {
        public string? FilePath { get; set; }
        public bool HasUnsavedChanges { get; set; }
        public DateTimeOffset SavedAt { get; set; }

        /// <summary>The DCP as a .dcp file's content. Absent in the meta file of the old two-file snapshot.</summary>
        public JsonElement Dcp { get; set; }
    }
}
