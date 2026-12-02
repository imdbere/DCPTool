using DcpTool.Core.Export;
using DcpTool.Core.Model;
using DcpTool.Core.Persistence;

namespace DcpTool.Core.Library;

public enum LibraryUploadState
{
    NotUploaded,

    /// <summary>An upload stopped part-way; a draft exists at RAI.</summary>
    Partial,

    Uploaded,
}

/// <summary>One .dcp file of the library, with what the drawer shows about it.</summary>
/// <param name="Path">Full path of the file.</param>
/// <param name="RelativePath">Path below the library folder, with <c>/</c> separators.</param>
/// <param name="IsPreset">True for files in the <see cref="DcpLibrary.PresetsFolderName"/> folder.</param>
/// <param name="Modified">Last write time of the file (local time).</param>
/// <param name="Error">Why the file could not be read. The other values are empty then.</param>
public sealed record LibraryEntry(
    string Path,
    string RelativePath,
    bool IsPreset,
    string Title,
    string Sottotitolo,
    int? Puntata,
    DateOnly? DataTrasmissione,
    int LineCount,
    LibraryUploadState UploadState,
    string? RaiCodice,
    DateTime Modified,
    string? Error = null)
{
    /// <summary>RAI's codes of the programme (organisational unit and programme number), when the DCP has them.</summary>
    public int? Uorg { get; init; }

    /// <inheritdoc cref="Uorg"/>
    public int? Matricola { get; init; }

    /// <summary>File name without extension.</summary>
    public string Name => System.IO.Path.GetFileNameWithoutExtension(Path);
}

/// <summary>What a scan found.</summary>
/// <param name="Entries">All .dcp files, presets included, in no particular order.</param>
public sealed record LibrarySnapshot(IReadOnlyList<LibraryEntry> Entries)
{
    public static readonly LibrarySnapshot Empty = new([]);
}

/// <summary>
/// The user's DCPs as plain <c>.dcp</c> files in one folder they choose (sub-folders allowed), like a
/// notes vault: no database, the folder can be copied, synced or edited outside the app at any time. The app has no
/// browser for it: Explorer is that, the app lists presets and the DCPs changed last.
/// Presets are ordinary .dcp files in the <c>Presets</c> sub-folder; their lines are the programme's signature tunes.
/// Every scan lists the folder afresh. What was read from a file is kept in memory under its path, last write
/// time and size, so a re-scan only reads files that are new or changed, also when they were changed outside the app.
/// </summary>
/// <param name="folder">The library folder.</param>
/// <param name="time">The clock that decides which files changed too recently to be cached; see <see cref="UncachedAge"/>.</param>
public sealed partial class DcpLibrary(string folder, TimeProvider? time = null)
{
    public const string PresetsFolderName = "Presets";

    private static readonly StringComparer PathComparer =
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private static readonly EnumerationOptions Enumeration = new()
    {
        RecurseSubdirectories = true,
        IgnoreInaccessible = true,
        // Skips the temp files of AtomicFile and other hidden files
        AttributesToSkip = FileAttributes.Hidden | FileAttributes.System,
    };

    /// <summary>
    /// Files written less than this long before a scan are read again on every scan, not kept in memory. FAT, exFAT and
    /// some network shares store the last write time in steps of 2 seconds, so two saves of the same size within one
    /// step would look unchanged. Files are rarely that new, so this costs next to nothing.
    /// </summary>
    public static readonly TimeSpan UncachedAge = TimeSpan.FromSeconds(5);

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly Dictionary<string, CachedEntry> _cache = new(PathComparer);
    private readonly Lock _cacheLock = new();

    public string Folder { get; } = Path.GetFullPath(folder);

    public string PresetsFolder => Path.Combine(Folder, PresetsFolderName);

    public bool Exists => Directory.Exists(Folder);

    /// <summary>How many files the last <see cref="ScanAll"/> had to read; the others came from memory.</summary>
    public int LastScanReads { get; private set; }

    /// <summary>True when <paramref name="path"/> lies in the library folder or below it.</summary>
    public bool Contains(string? path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return false;
        }

        var relative = Path.GetRelativePath(Folder, Path.GetFullPath(path));
        // ".." alone or as the first folder is outside; a file named "..x.dcp" is inside
        var outside = relative == ".." ||
            relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) ||
            relative.StartsWith(".." + Path.AltDirectorySeparatorChar, StringComparison.Ordinal);
        return !outside && !Path.IsPathRooted(relative);
    }

    /// <summary>
    /// True when <paramref name="path"/> is a preset: a file in <see cref="PresetsFolder"/> (or below it). The app opens
    /// such a file as a preset however it was opened (the drawer, a drop, the command line, the recovery snapshot).
    /// </summary>
    public bool IsPreset(string? path) =>
        Contains(path) && Relative(Path.GetFullPath(path!)).StartsWith(PresetsFolderName + "/", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// All .dcp files, presets included (see <see cref="LibraryEntry.IsPreset"/>). Never throws for unreadable files or
    /// folders: an unreadable file becomes an entry with <see cref="LibraryEntry.Error"/>, a missing library folder gives
    /// an empty snapshot. Only new and changed files are read, see the class summary. Safe to call from any thread.
    /// </summary>
    public LibrarySnapshot ScanAll(CancellationToken cancellationToken = default)
    {
        if (!Exists)
        {
            lock (_cacheLock)
            {
                _cache.Clear();
            }

            LastScanReads = 0;
            return LibrarySnapshot.Empty;
        }

        var entries = new List<LibraryEntry>();
        var seen = new HashSet<string>(PathComparer);
        var reads = 0;
        try
        {
            foreach (var file in new DirectoryInfo(Folder).EnumerateFiles("*", Enumeration))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (Relative(file.FullName).Split('/').Any(part => part.StartsWith('.')))
                {
                    continue; // dot files (temp files of AtomicFile) and anything in dot folders
                }

                if (file.Extension.Equals(DcpFile.Extension, StringComparison.OrdinalIgnoreCase))
                {
                    seen.Add(file.FullName);
                    entries.Add(GetEntry(file, ref reads));
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The folder went away or became unreadable during the scan: what was found so far
        }

        lock (_cacheLock)
        {
            foreach (var gone in _cache.Keys.Where(k => !seen.Contains(k)).ToList())
            {
                _cache.Remove(gone);
            }
        }

        LastScanReads = reads;
        return new LibrarySnapshot(entries);
    }

    private LibraryEntry GetEntry(FileInfo file, ref int reads)
    {
        DateTime writeUtc;
        long size;
        try
        {
            writeUtc = file.LastWriteTimeUtc;
            size = file.Length;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            reads++;
            return ReadEntry(file.FullName);
        }

        lock (_cacheLock)
        {
            if (_cache.TryGetValue(file.FullName, out var cached) && cached.WriteUtc == writeUtc && cached.Size == size)
            {
                return cached.Entry;
            }
        }

        reads++;
        // The age is taken before the read: a file written during the read counts as new. A time in the future
        // (another computer's clock on a network share) counts as new too.
        var recent = _time.GetUtcNow().UtcDateTime - writeUtc < UncachedAge;
        var entry = ReadEntry(file.FullName);
        lock (_cacheLock)
        {
            if (recent)
            {
                _cache.Remove(file.FullName);
            }
            else
            {
                _cache[file.FullName] = new CachedEntry(writeUtc, size, entry);
            }
        }

        return entry;
    }

    private static DateTime SafeTime(FileSystemInfo info)
    {
        try
        {
            return info.LastWriteTime;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return DateTime.MinValue;
        }
    }

    private string Relative(string fullPath) => Path.GetRelativePath(Folder, fullPath).Replace('\\', '/');

    /// <summary>Reads one file, always from disk. Never throws: an unreadable file gives an entry with <see cref="LibraryEntry.Error"/>.</summary>
    public LibraryEntry ReadEntry(string file)
    {
        var relative = Relative(file);
        return Read(file, relative, relative.StartsWith(PresetsFolderName + "/", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Reads a .dcp file that is not in a library (a file opened from elsewhere). Never throws, like <see cref="ReadEntry"/>.</summary>
    public static LibraryEntry ReadFile(string file) => Read(Path.GetFullPath(file), Path.GetFileName(file), isPreset: false);

    private static LibraryEntry Read(string file, string relative, bool isPreset)
    {
        DateTime modified;
        try
        {
            modified = File.GetLastWriteTime(file);
            var dcp = DcpFile.Load(file).Dcp;
            return new LibraryEntry(
                file, relative, isPreset,
                dcp.TitoloItaliano, dcp.Sottotitolo, dcp.Puntata, isPreset ? null : dcp.DataTrasmissione, dcp.Lines.Count,
                dcp.Upload switch
                {
                    null => LibraryUploadState.NotUploaded,
                    { Complete: true } => LibraryUploadState.Uploaded,
                    _ => LibraryUploadState.Partial,
                },
                dcp.Upload?.Codice, modified)
            {
                Uorg = dcp.Uorg,
                Matricola = dcp.Matricola,
            };
        }
        catch (Exception ex) when (ex is DcpFileException or IOException or UnauthorizedAccessException)
        {
            return new LibraryEntry(file, relative, isPreset, "", "", null, null, 0, LibraryUploadState.NotUploaded, null,
                SafeTime(new FileInfo(file)), ex.Message);
        }
    }

    // ---------------------------------------------------------------- files written by DCP Tool 0.x

    /// <summary>
    /// When <paramref name="path"/> is a file in the format of DCP Tool 0.x (which cannot read the new format), copies
    /// it into <paramref name="backupRoot"/> under its path below the library, before it is overwritten in the new
    /// format. Returns the copy's path, or null when the file is not in the old format or does not exist.
    /// Throws <see cref="DcpFileException"/> when the copy cannot be made: the file must not be overwritten then.
    /// </summary>
    public string? BackupIfLegacy(string path, string backupRoot)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            if (!DcpFile.Load(path).IsLegacy)
            {
                return null;
            }
        }
        catch (DcpFileException)
        {
            return null; // not a DCP file at all, so not one of DCP Tool 0.x either
        }

        var relative = Contains(path) ? Path.GetRelativePath(Folder, path) : Path.GetFileName(path);
        var target = Path.Combine(backupRoot, relative);
        try
        {
            var directory = Path.GetDirectoryName(target)!;
            Directory.CreateDirectory(directory);
            if (File.Exists(target))
            {
                if (File.ReadAllBytes(target).AsSpan().SequenceEqual(File.ReadAllBytes(path)))
                {
                    return target; // this very original is kept already
                }

                target = FreePath(directory, Path.GetFileNameWithoutExtension(target), startCounterAt: 2);
            }

            File.Copy(path, target);
            return target;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new DcpFileException($"Could not keep a copy of the original file: {ex.Message}", ex);
        }
    }

    // ---------------------------------------------------------------- creating files

    /// <summary>
    /// The name a DCP is filed under: its <see cref="Dcp.Sendung"/>, or its Titolo italiano when it was started without
    /// one, or "DCP". Safe as a file and folder name.
    /// </summary>
    public static string SendungName(Dcp dcp)
    {
        var name = !string.IsNullOrWhiteSpace(dcp.Sendung) ? dcp.Sendung
            : !string.IsNullOrWhiteSpace(dcp.TitoloItaliano) ? dcp.TitoloItaliano
            : "DCP";
        return SafeFileName(name);
    }

    /// <summary>
    /// The folder of the library a new DCP belongs in: <c>&lt;Sendung&gt;/&lt;year of the broadcast&gt;</c>, the current
    /// year (by the library's clock) for a DCP without a broadcast date. It may not exist yet. See <see cref="ProgrammeFolder"/>.
    /// </summary>
    public string SuggestFolder(Dcp dcp)
    {
        var year = dcp.DataTrasmissione?.Year ?? _time.GetLocalNow().Year;
        return Path.Combine(ProgrammeFolder(SendungName(dcp)), year.ToString("0000", System.Globalization.CultureInfo.InvariantCulture));
    }

    /// <summary>
    /// The folder of a programme's DCPs, <c>&lt;library&gt;/&lt;Sendung&gt;</c>. A Sendung called like the presets folder
    /// gets a suffix, so its DCPs are not taken for presets.
    /// </summary>
    public string ProgrammeFolder(string sendung)
    {
        var name = SafeFileName(sendung);
        if (string.Equals(name, PresetsFolderName, StringComparison.OrdinalIgnoreCase))
        {
            name += " DCP";
        }

        return Path.Combine(Folder, name);
    }

    /// <summary>
    /// The file name (without folder and extension) of a new DCP: <c>&lt;Sendung&gt; &lt;Puntata&gt; &lt;Data trasmissione&gt;</c>,
    /// e.g. <c>ZIPP TV 33 2026-11-18</c>. A missing Puntata or date is left out.
    /// </summary>
    public static string SuggestName(Dcp dcp)
    {
        var parts = new List<string> { SendungName(dcp) };
        if (dcp.Puntata is { } puntata)
        {
            parts.Add(puntata.ToString("00", System.Globalization.CultureInfo.InvariantCulture));
        }

        if (dcp.DataTrasmissione is { } date)
        {
            parts.Add(date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
        }

        return SafeFileName(string.Join(' ', parts));
    }

    /// <summary>
    /// A free path for a new DCP: <see cref="SuggestName"/> in <see cref="SuggestFolder"/>, e.g.
    /// <c>ZIPP TV/2026/ZIPP TV 33 2026-11-18.dcp</c>, with a counter if that name is taken. Creates nothing.
    /// </summary>
    public string SuggestPath(Dcp dcp) => FreePath(SuggestFolder(dcp), SuggestName(dcp));

    /// <summary>
    /// Saves the header of <paramref name="dcp"/> as a new preset: no lines, no upload, no episode, no dates, no Durata
    /// (they belong to one episode), and of the documents' values only the programme's (<see cref="FieldScope.Series"/>).
    /// Signature tunes are added to a preset in the app, in its edit mode.
    /// Returns the preset's path. An existing preset of the same name is replaced.
    /// </summary>
    public string SavePreset(Dcp dcp, string name)
    {
        var preset = DcpFile.Clone(dcp);
        preset.Lines.Clear();
        preset.Upload = null;
        preset.Puntata = null;
        preset.Sottotitolo = "";
        preset.DataRegistrazione = null;
        preset.DataTrasmissione = null;
        preset.Durata = TimeSpan.Zero;
        preset.DocumentFields = DocumentCatalog.SeriesValues(preset.DocumentFields);

        // A preset is named by its file; the DCPs started from it take that name
        preset.Sendung = "";
        var path = PresetPath(name);
        DcpFile.Save(path, preset);
        return path;
    }

    /// <summary>The path of the preset named <paramref name="name"/>, whether it exists or not.</summary>
    public string PresetPath(string name) => Path.Combine(PresetsFolder, SafeFileName(name) + DcpFile.Extension);

    /// <summary>
    /// A new episode with the preset's programme information and a copy of its songs (signature tunes), without a
    /// Puntata, a broadcast date and a Durata (presets saved before they were left out may have them). The songs are new
    /// lines with the same content, nothing ties them to an import (like pasted rows). It keeps all the documents' values
    /// the preset has: those of the programme, and episode values filled in the preset as every episode's start. Its
    /// <see cref="Dcp.Sendung"/> is the preset's name. Not saved yet.
    /// </summary>
    public static Dcp CreateFromPreset(string presetPath)
    {
        var dcp = DcpFile.Load(presetPath).Dcp;
        dcp.Lines = dcp.Lines.Select(line =>
        {
            var copy = line.Clone();
            copy.Origin = null;
            return copy;
        }).ToList();
        dcp.Upload = null;
        dcp.Puntata = null;
        dcp.DataTrasmissione = null;
        dcp.Durata = TimeSpan.Zero;
        dcp.DataRegistrazione = null;
        dcp.Sendung = Path.GetFileNameWithoutExtension(presetPath);
        return dcp;
    }

    /// <summary>The next episode of the DCP in <paramref name="path"/>: same header, episode + 1, no lines. Not saved yet.</summary>
    public static Dcp CreateNextEpisode(string path) => DcpFile.Load(path).Dcp.CreateNextEpisode();

    /// <summary>
    /// "Kopie als neuer DCP": everything of <paramref name="dcp"/>, header and songs, as a new DCP that was never
    /// uploaded. <paramref name="dcp"/> is not changed. Not saved yet.
    /// </summary>
    public static Dcp CreateCopy(Dcp dcp)
    {
        var copy = DcpFile.Clone(dcp);
        copy.Upload = null;
        foreach (var line in copy.Lines)
        {
            line.Id = Guid.NewGuid();
        }

        return copy;
    }

    /// <summary>Renames a file inside its folder. Returns the new path. Throws <see cref="DcpFileException"/> when the name is taken or invalid.</summary>
    public static string Rename(string path, string newName)
    {
        var target = Path.Combine(Path.GetDirectoryName(path)!, SafeFileName(newName) + DcpFile.Extension);
        if (string.Equals(target, path, StringComparison.Ordinal))
        {
            return path;
        }

        // A change of upper/lower case only is the same file on Windows and macOS
        if (File.Exists(target) && !string.Equals(target, path, StringComparison.OrdinalIgnoreCase))
        {
            throw new DcpFileException($"A DCP named \"{Path.GetFileNameWithoutExtension(target)}\" already exists in this folder.");
        }

        try
        {
            File.Move(path, target);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new DcpFileException($"Could not rename the file: {ex.Message}", ex);
        }

        return target;
    }

    public static string SafeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars().Concat(['/', '\\', ':', '*', '?', '"', '<', '>', '|']).ToHashSet();
        var cleaned = new string((name ?? "").Select(c => invalid.Contains(c) || char.IsControl(c) ? ' ' : c).ToArray());
        cleaned = string.Join(' ', cleaned.Split(' ', StringSplitOptions.RemoveEmptyEntries)).Trim('.', ' ');
        if (cleaned.Length > 120)
        {
            // Not between the two halves of a surrogate pair (an emoji), and Windows drops a trailing dot or space
            cleaned = cleaned[..(char.IsHighSurrogate(cleaned[119]) ? 119 : 120)].Trim('.', ' ');
        }

        if (cleaned.Length == 0)
        {
            return "DCP";
        }

        // Windows can't create a file or folder named like a device ("AUX", "con.dcp", "COM1"), whatever follows
        // after a dot. Done on every system, because libraries are synced and copied between them.
        var stem = cleaned.Split('.')[0].TrimEnd();
        return ReservedNames.Contains(stem) ? stem + "_" + cleaned[stem.Length..] : cleaned;
    }

    private static readonly HashSet<string> ReservedNames = new(
        new[] { "CON", "PRN", "AUX", "NUL" }
            .Concat(Enumerable.Range(0, 10).SelectMany(i => new[] { "COM" + i, "LPT" + i }))
            .Concat(new[] { "COM¹", "COM²", "COM³", "LPT¹", "LPT²", "LPT³" }),
        StringComparer.OrdinalIgnoreCase);

    private static string FreePath(string directory, string name, int startCounterAt = 0)
    {
        var safe = SafeFileName(name);
        var path = Path.Combine(directory, safe + DcpFile.Extension);
        if (startCounterAt == 0 && !File.Exists(path))
        {
            return path;
        }

        for (var counter = Math.Max(startCounterAt, 2); ; counter++)
        {
            path = Path.Combine(directory, $"{safe} ({counter}){DcpFile.Extension}");
            if (!File.Exists(path))
            {
                return path;
            }
        }
    }

    private sealed record CachedEntry(DateTime WriteUtc, long Size, LibraryEntry Entry);
}
