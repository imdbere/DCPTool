using System.Text;
using DcpTool.Core.Timeline;

namespace DcpTool.Sources.Timelines;

/// <summary>
/// Finds the files a timeline names on this computer. The timeline stores paths of the editing machine, often a Mac
/// (<c>/Volumes/N/KK 11_26/Musik/a.wav</c>) or another PC (<c>N:\KK 11_26\Musik\a.wav</c>), so a path is tried
/// <list type="number">
/// <item>as it is;</item>
/// <item>with its leading folders replaced by the folders around the timeline file and by every drive or volume of this
/// computer, longest remaining tail first (<c>N:\KK 11_26\Musik\a.wav</c> for the Mac path above);</item>
/// <item>by its file name, searched below the timeline file's folder and the project folders the other files were found
/// in, within a time budget.</item>
/// </list>
/// Names are compared without case and without the composed/decomposed difference of accented letters.
/// </summary>
public sealed class MediaLocator
{
    // Resolve's caches and system folders: big, and never where the editor keeps music
    private static readonly HashSet<string> SkippedFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "CacheClip", "OptimizedMedia", "ProxyMedia", "Thumbnails", "$RECYCLE.BIN", "System Volume Information",
    };

    private static readonly EnumerationOptions Enumeration = new()
    {
        IgnoreInaccessible = true,
        AttributesToSkip = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint,
    };

    private readonly Func<IEnumerable<string>> _volumes;
    private readonly TimeSpan _searchBudget;
    private readonly int _maxFolders;
    private readonly TimeProvider _time;

    /// <param name="volumes">Roots of this computer's drives and volumes. Default: every drive (Windows), <c>/Volumes/*</c> and <c>/</c> (macOS).</param>
    /// <param name="searchBudget">How long the search by file name may take in all. Default 20 s.</param>
    /// <param name="maxFolders">How many folders the search by file name may look into.</param>
    public MediaLocator(Func<IEnumerable<string>>? volumes = null, TimeSpan? searchBudget = null, int maxFolders = 50_000, TimeProvider? time = null)
    {
        _volumes = volumes ?? DefaultVolumes;
        _searchBudget = searchBudget ?? TimeSpan.FromSeconds(20);
        _maxFolders = maxFolders;
        _time = time ?? TimeProvider.System;
    }

    /// <summary>The path found for each file, by <see cref="TimelineAnalysis.NameKey"/> of <see cref="MediaUse.FileName"/>. Files not found are missing.</summary>
    public IReadOnlyDictionary<string, string> Locate(IReadOnlyList<MediaUse> media, string timelinePath, CancellationToken cancellationToken = default)
    {
        var found = new Dictionary<string, string>(StringComparer.Ordinal);
        var probe = new Probe();
        var timelineFolder = Path.GetDirectoryName(Path.GetFullPath(timelinePath));
        var roots = Ancestors(timelineFolder).Concat(ReachableVolumes()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        foreach (var use in media)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (FindByPath(use, roots, probe) is { } path)
            {
                found[TimelineAnalysis.NameKey(use.FileName)] = path;
            }
        }

        var missing = media.Where(m => !found.ContainsKey(TimelineAnalysis.NameKey(m.FileName))).ToList();
        if (missing.Count > 0)
        {
            var folders = new List<string>();
            if (timelineFolder is not null)
            {
                folders.Add(timelineFolder);
            }
            folders.AddRange(found.Values.Select(ProjectFolder).OfType<string>());
            foreach (var (key, path) in SearchByName(missing, Outermost(folders), cancellationToken))
            {
                found[key] = path;
            }
        }
        return found;
    }

    private static string? FindByPath(MediaUse use, List<string> roots, Probe probe)
    {
        foreach (var stored in use.StoredPaths)
        {
            if (probe.File(stored))
            {
                return probe.Existing(stored);
            }
        }

        foreach (var stored in use.StoredPaths)
        {
            var segments = Segments(stored);

            // Longest tail first, at least one folder above the file: "KK 11_26/Musik/a.wav", then "Musik/a.wav"
            for (var k = 0; k < segments.Length - 1; k++)
            {
                foreach (var root in roots)
                {
                    if (!probe.Directory(Join(root, segments.AsSpan(k, 1))))
                    {
                        continue;
                    }
                    var candidate = Join(root, segments.AsSpan(k));
                    if (probe.File(candidate))
                    {
                        return probe.Existing(candidate);
                    }
                }
            }
        }
        return null;
    }

    private IEnumerable<(string Key, string Path)> SearchByName(List<MediaUse> missing, List<string> folders, CancellationToken cancellationToken)
    {
        var wanted = missing.ToDictionary(m => TimelineAnalysis.NameKey(m.FileName), m => m, StringComparer.Ordinal);
        var matches = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var started = _time.GetTimestamp();
        var visited = 0;
        var queue = new Queue<string>(folders);
        while (queue.Count > 0 && visited < _maxFolders && _time.GetElapsedTime(started) < _searchBudget)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var folder = queue.Dequeue();
            visited++;
            try
            {
                foreach (var entry in new DirectoryInfo(folder).EnumerateFileSystemInfos("*", Enumeration))
                {
                    if (entry is DirectoryInfo)
                    {
                        if (!entry.Name.StartsWith('.') && !SkippedFolders.Contains(entry.Name))
                        {
                            queue.Enqueue(entry.FullName);
                        }
                    }
                    else if (wanted.ContainsKey(TimelineAnalysis.NameKey(entry.Name)))
                    {
                        var key = TimelineAnalysis.NameKey(entry.Name);
                        if (!matches.TryGetValue(key, out var list))
                        {
                            matches[key] = list = [];
                        }
                        list.Add(entry.FullName);
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                // an unreachable folder is skipped like an inaccessible one
            }
        }

        // Several files with the name: the one whose folders match most of the stored path
        foreach (var (key, list) in matches)
        {
            var stored = wanted[key].StoredPaths.Select(Segments).ToList();
            yield return (key, list.OrderByDescending(p => stored.Count == 0 ? 0 : stored.Max(s => CommonTail(Segments(p), s))).First());
        }
    }

    /// <summary>The folders of a path written on any system, without a drive letter, empty, "." and ".." parts.</summary>
    private static string[] Segments(string path) =>
        path.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(s => s is not ("." or "..") && !s.EndsWith(':'))
            .ToArray();

    private static int CommonTail(string[] a, string[] b)
    {
        var n = 0;
        while (n < a.Length && n < b.Length
            && TimelineAnalysis.NameKey(a[a.Length - 1 - n]) == TimelineAnalysis.NameKey(b[b.Length - 1 - n]))
        {
            n++;
        }
        return n;
    }

    // Plain concatenation: Path.Combine would treat a part like "N:" as a new root
    private static string Join(string root, ReadOnlySpan<string> parts)
    {
        var sb = new StringBuilder(root.TrimEnd('/', '\\'));
        foreach (var part in parts)
        {
            sb.Append(Path.DirectorySeparatorChar).Append(part);
        }
        return sb.ToString();
    }

    private static IEnumerable<string> Ancestors(string? folder)
    {
        for (var dir = folder is null ? null : new DirectoryInfo(folder); dir is not null; dir = dir.Parent)
        {
            yield return dir.FullName;
        }
    }

    // A found file's project folder: three levels above its folder ("KK 11_26" for "KK 11_26/Marion/Tipp/Musik/a.wav"),
    // never a drive itself, whose search would take too long
    private static string? ProjectFolder(string file)
    {
        var dir = new DirectoryInfo(Path.GetDirectoryName(file) ?? file);
        for (var i = 0; i < 3 && dir.Parent?.Parent is not null; i++)
        {
            dir = dir.Parent;
        }
        return dir.Parent is null ? null : dir.FullName;
    }

    // Folders inside another folder of the list are searched with it
    private static List<string> Outermost(List<string> folders)
    {
        var full = folders.Select(f => Path.TrimEndingDirectorySeparator(Path.GetFullPath(f))).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return full.Where(f => !full.Any(o => o != f && f.StartsWith(o + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))).ToList();
    }

    // A disconnected network drive can take long to answer; it is left out after a few seconds
    private List<string> ReachableVolumes()
    {
        List<string> volumes;
        try
        {
            volumes = _volumes().ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
        var probes = volumes.Select(v => (Volume: v, Task: Task.Run(() => System.IO.Directory.Exists(v)))).ToList();
        Task.WaitAll([.. probes.Select(p => p.Task)], TimeSpan.FromSeconds(3));
        return probes.Where(p => p.Task.IsCompletedSuccessfully && p.Task.Result).Select(p => p.Volume).ToList();
    }

    private static IEnumerable<string> DefaultVolumes()
    {
        if (OperatingSystem.IsWindows())
        {
            return DriveInfo.GetDrives().Select(d => d.Name);
        }

        var volumes = new List<string>();
        foreach (var parent in OperatingSystem.IsMacOS() ? ["/Volumes"] : new[] { "/mnt", "/media" })
        {
            try
            {
                volumes.AddRange(System.IO.Directory.GetDirectories(parent));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // no such folder
            }
        }
        volumes.Add("/");
        return volumes;
    }

    /// <summary>File and folder checks, remembered for the import, each also tried with the other form of accented letters.</summary>
    private sealed class Probe
    {
        private readonly Dictionary<string, string?> _folders = new(StringComparer.Ordinal);
        private readonly Dictionary<string, string?> _files = new(StringComparer.Ordinal);

        public bool Directory(string path) => Check(path, _folders, System.IO.Directory.Exists) is not null;

        public bool File(string path) => Check(path, _files, System.IO.File.Exists) is not null;

        /// <summary>The spelling of a path <see cref="File"/> found.</summary>
        public string Existing(string path) => _files.GetValueOrDefault(path) ?? path;

        private static string? Check(string path, Dictionary<string, string?> cache, Func<string, bool> exists)
        {
            if (cache.TryGetValue(path, out var known))
            {
                return known;
            }

            string? hit = null;
            try
            {
                foreach (var form in new[] { path, path.Normalize(NormalizationForm.FormC), path.Normalize(NormalizationForm.FormD) }.Distinct(StringComparer.Ordinal))
                {
                    if (exists(form))
                    {
                        hit = form;
                        break;
                    }
                }
            }
            catch (ArgumentException)
            {
                // characters this system doesn't allow in a path
            }
            cache[path] = hit;
            return hit;
        }
    }
}
