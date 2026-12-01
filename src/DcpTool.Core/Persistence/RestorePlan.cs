using DcpTool.Core.Model;

namespace DcpTool.Core.Persistence;

/// <summary>
/// What the app does at start with the snapshot <see cref="RecoveryStore"/> left behind. A snapshot exists only after
/// a crash or a killed process (a normal close removes it), and it may hold the only copy of unsaved work.
/// </summary>
/// <param name="OpenFile">
/// Open the snapshot's file instead of the snapshot: nothing in the snapshot is unsaved, and the file may have been
/// changed outside the app since. When the file can't be opened the snapshot is used after all, as if this were false.
/// </param>
/// <param name="Unsaved">The restored DCP has unsaved changes: it is marked as changed and the user is told it was recovered.</param>
/// <param name="CheckFile">
/// The snapshot's file exists: once the snapshot is shown, a file written after the snapshot was changed by something
/// else. The app reloads it when nothing is unsaved, and keeps its own version and says so otherwise.
/// </param>
public sealed record RestorePlan(bool OpenFile, bool Unsaved, bool CheckFile)
{
    /// <param name="session">The snapshot.</param>
    /// <param name="fileExists">Whether the snapshot's file (<see cref="RecoveredSession.FilePath"/>) exists.</param>
    public static RestorePlan For(RecoveredSession session, bool fileExists)
    {
        fileExists &= session.FilePath is not null;

        // An untouched new DCP is nothing to ask about later
        var unsaved = session.HasUnsavedChanges && (session.FilePath is not null || HasContent(session.Dcp));
        return new RestorePlan(OpenFile: !session.HasUnsavedChanges && fileExists, unsaved, CheckFile: fileExists);
    }

    /// <summary>
    /// A .dcp passed on the command line would replace the snapshot. When the snapshot holds unsaved work the user
    /// chooses first: open the file, or keep the unsaved work.
    /// </summary>
    public static bool AskBeforeOpeningArgument(RecoveredSession? session) => session is { HasUnsavedChanges: true };

    /// <summary>Anything worth keeping beyond the defaults a new DCP starts with.</summary>
    public static bool HasContent(Dcp dcp) =>
        !string.IsNullOrWhiteSpace(dcp.TitoloItaliano) || !string.IsNullOrWhiteSpace(dcp.TitoloOriginale)
        || !string.IsNullOrWhiteSpace(dcp.Sottotitolo) || dcp.Puntata is not null || dcp.Lines.Count > 0;
}
