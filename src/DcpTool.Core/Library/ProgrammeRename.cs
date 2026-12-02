using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using DcpTool.Core.Persistence;

namespace DcpTool.Core.Library;

/// <summary>Why the programme's folder stayed where it was when its preset was renamed.</summary>
public enum ProgrammeRenameProblem
{
    None,

    /// <summary>A folder of the new name exists already. Folders are never merged.</summary>
    TargetExists,

    /// <summary>The folder could not be moved (open in Explorer, no permission). <see cref="ProgrammeRenameResult.Message"/> says why.</summary>
    MoveFailed,
}

/// <summary>What <see cref="DcpLibrary.RenameProgramme"/> did.</summary>
/// <param name="OldFolder">The programme's folder before.</param>
/// <param name="NewFolder">The folder of the new name.</param>
/// <param name="Moved">True when the folder was moved to <paramref name="NewFolder"/>.</param>
/// <param name="Problem">Why it was not moved, when it existed.</param>
/// <param name="Message">The system's message for <see cref="ProgrammeRenameProblem.MoveFailed"/>, in English.</param>
/// <param name="ChangedFiles">The files whose Sendung was changed, with their paths after the move.</param>
public sealed record ProgrammeRenameResult(
    string OldFolder,
    string NewFolder,
    bool Moved,
    ProgrammeRenameProblem Problem,
    string? Message,
    IReadOnlyList<string> ChangedFiles)
{
    /// <summary>Where a file of the old folder is now: its path below the new folder after a move, else unchanged.</summary>
    public string MapPath(string path)
    {
        if (!Moved)
        {
            return path;
        }

        var full = Path.GetFullPath(path);
        var relative = Path.GetRelativePath(OldFolder, full);
        var outside = relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            || relative.StartsWith(".." + Path.AltDirectorySeparatorChar, StringComparison.Ordinal) || Path.IsPathRooted(relative);
        return outside ? path : relative == "." ? NewFolder : Path.Combine(NewFolder, relative);
    }
}

public sealed partial class DcpLibrary
{
    private static readonly JsonSerializerOptions PatchOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>
    /// A preset was renamed from <paramref name="oldName"/> to <paramref name="newName"/>: the programme's folder
    /// (<see cref="ProgrammeFolder"/>) moves with it, and the DCP files below it whose Sendung named the old preset get
    /// the new name, so the next episode of an old DCP doesn't create the old folder again. Only the Sendung property of
    /// a file's JSON is changed, nothing else (fields of newer versions, upload records); files of DCP Tool 0.x have no
    /// Sendung and stay as they are. File names stay as they are. When a folder of the new name exists already or the
    /// folder can't be moved, nothing moves and nothing is changed (see <see cref="ProgrammeRenameResult.Problem"/>).
    /// Never throws for file problems: a file that can't be changed is left as it is.
    /// </summary>
    public ProgrammeRenameResult RenameProgramme(string oldName, string newName)
    {
        var oldFolder = ProgrammeFolder(oldName);
        var newFolder = ProgrammeFolder(newName);
        if (!Directory.Exists(oldFolder) || string.Equals(oldFolder, newFolder, StringComparison.Ordinal))
        {
            return new ProgrammeRenameResult(oldFolder, newFolder, false, ProgrammeRenameProblem.None, null, []);
        }

        // A change of upper/lower case only is the same folder on Windows and macOS: moved through a temporary name
        var caseOnly = string.Equals(oldFolder, newFolder, StringComparison.OrdinalIgnoreCase);
        if (!caseOnly && (Directory.Exists(newFolder) || File.Exists(newFolder)))
        {
            return new ProgrammeRenameResult(oldFolder, newFolder, false, ProgrammeRenameProblem.TargetExists, null, []);
        }

        try
        {
            if (caseOnly)
            {
                var temp = Path.Combine(Folder, $".rename-{Guid.NewGuid():N}");
                MoveFolder(oldFolder, temp);
                MoveFolder(temp, newFolder);
            }
            else
            {
                MoveFolder(oldFolder, newFolder);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new ProgrammeRenameResult(oldFolder, newFolder, false, ProgrammeRenameProblem.MoveFailed, ex.Message, []);
        }

        var changed = new List<string>();
        foreach (var file in Directory.EnumerateFiles(newFolder, "*" + DcpFile.Extension, Enumeration))
        {
            if (SetSendung(file, oldName, newName))
            {
                changed.Add(file);
            }
        }

        return new ProgrammeRenameResult(oldFolder, newFolder, true, ProgrammeRenameProblem.None, null, changed);
    }

    /// <summary>
    /// Moves a folder. On Windows a file that is open for a moment (a scan of the library reading it, a virus scanner,
    /// the search indexer) makes the move fail, so it is tried a few times before the error counts.
    /// </summary>
    private static void MoveFolder(string from, string to)
    {
        const int Attempts = 5;
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                Directory.Move(from, to);
                return;
            }
            catch (Exception ex) when (attempt < Attempts && Directory.Exists(from) && !Directory.Exists(to)
                && ex is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(100 * attempt);
            }
        }
    }

    /// <summary>Sets the Sendung of a current-format file from <paramref name="oldName"/> to <paramref name="newName"/>, touching nothing else.</summary>
    private static bool SetSendung(string file, string oldName, string newName)
    {
        try
        {
            if (JsonNode.Parse(AtomicFile.ReadAllText(file), documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true })
                    is not JsonObject root
                || root["format"]?.GetValueKind() != JsonValueKind.String
                || root["format"]!.GetValue<string>() != DcpFile.FormatName
                || root["dcp"] is not JsonObject dcp
                || dcp["sendung"] is not JsonValue sendung
                || sendung.GetValueKind() != JsonValueKind.String
                || !string.Equals(sendung.GetValue<string>().Trim(), oldName.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            dcp["sendung"] = newName;
            AtomicFile.WriteAllText(file, root.ToJsonString(PatchOptions));
            return true;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or InvalidOperationException or FormatException)
        {
            return false; // not a DCP file, or not writable: left as it is
        }
    }
}
