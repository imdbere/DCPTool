using DcpTool.Core.Import;
using DcpTool.Core.Model;
using DcpTool.Core.Timeline;
using DcpTool.Sources.Timelines;

namespace DcpTool.Sources;

/// <summary>
/// Porting of v1 <c>DcpLineImporter.Import</c> onto <see cref="IMusicSource"/>s, plus editing timelines
/// (<c>ImportService.Timelines.cs</c>).
/// </summary>
public sealed partial class ImportService : IImportService
{
    private readonly IAudioFileReader _reader;
    private readonly IReadOnlyList<IMusicSource> _sources;
    private readonly IReadOnlyList<ITimelineReader> _timelineReaders;
    private readonly MediaLocator _locator;

    public ImportService(IAudioFileReader reader, IEnumerable<IMusicSource> sources,
        IEnumerable<ITimelineReader>? timelineReaders = null, MediaLocator? locator = null)
    {
        _reader = reader;
        _sources = sources.ToList();
        _timelineReaders = timelineReaders?.ToList() ?? [];
        _locator = locator ?? new MediaLocator();
        FilePatterns = [.. AtlAudioFileReader.SupportedExtensions.Select(e => "*" + e), "*.xlsx", .. _timelineReaders.SelectMany(r => r.FilePatterns)];
    }

    public IReadOnlyList<IMusicSource> Sources => _sources;

    /// <summary>Lists the files of a dropped folder. Tests replace it to fail the way an unreadable folder does.</summary>
    internal Func<string, string[]> ListDirectory { get; init; } = Directory.GetFiles;

    public IReadOnlyList<string> FilePatterns { get; }

    public bool CanImport(string path) =>
        Directory.Exists(path) || _reader.IsAudioFile(path) || _sources.Any(s => s.IsSidecarFile(path))
        || _timelineReaders.Any(r => r.CanRead(path));

    public ImportResult Import(ImportRequest request, IProgress<ImportProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        var result = new ImportResult();

        // Classify what was dropped. A folder stands for the audio files directly inside it.
        var audioPaths = new List<string>();
        var droppedSidecarPaths = new List<string>();
        var timelinePaths = new List<(string Path, ITimelineReader Reader)>();
        foreach (var path in request.Paths.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (Directory.Exists(path))
            {
                audioPaths.AddRange(ListFiles(path, result).Where(_reader.IsAudioFile)
                    .OrderBy(f => f, StringComparer.OrdinalIgnoreCase));
            }
            else if (!File.Exists(path))
            {
                Add(result, ImportSeverity.Error, path, "File not found.", "file-not-found");
            }
            else if (_reader.IsAudioFile(path))
            {
                audioPaths.Add(path);
            }
            else if (_timelineReaders.FirstOrDefault(r => r.CanRead(path)) is { } timelineReader)
            {
                timelinePaths.Add((path, timelineReader));
            }
            else if (_sources.Any(s => s.IsSidecarFile(path)))
            {
                droppedSidecarPaths.Add(path);
            }
            else
            {
                Add(result, ImportSeverity.Warning, path, "Unsupported file type.", "unsupported-file-type");
            }
        }
        audioPaths = audioPaths.Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        // Timelines: what they play, and where those files are on this computer
        var timelines = new List<TimelinePlan>();
        foreach (var (path, timelineReader) in timelinePaths)
        {
            progress?.Report(new ImportProgress(0, 0, Path.GetFileName(path)));
            if (ReadTimeline(path, timelineReader, result, cancellationToken) is { } plan)
            {
                timelines.Add(plan);
            }
        }

        // Sidecars: the dropped ones, then those next to the audio files (a timeline's included).
        var sidecars = new List<(IMusicSource Source, ISidecar Sidecar, bool Dropped)>();
        foreach (var path in droppedSidecarPaths)
        {
            var read = ReadSidecar(path, ImportSeverity.Error, result);
            if (read is { } r)
            {
                sidecars.Add((r.Source, r.Sidecar, true));
            }
        }

        var known = new HashSet<string>(droppedSidecarPaths, StringComparer.OrdinalIgnoreCase);
        var directories = audioPaths.Concat(timelines.SelectMany(t => t.Found.Values)).Select(Path.GetDirectoryName)
            .Where(d => !string.IsNullOrEmpty(d))
            .Distinct(StringComparer.OrdinalIgnoreCase);
        foreach (var dir in directories)
        {
            foreach (var source in _sources)
            {
                foreach (var path in FindSidecarFiles(source, dir!, result))
                {
                    if (!known.Add(path))
                    {
                        continue;
                    }
                    var read = ReadSidecar(path, ImportSeverity.Warning, result, source);
                    if (read is { } r)
                    {
                        sidecars.Add((r.Source, r.Sidecar, false));
                    }
                }
            }
        }

        // Audio files
        var used = new HashSet<ISidecar>(ReferenceEqualityComparer.Instance);
        var total = audioPaths.Count + timelines.Sum(t => t.Analysis.Media.Count);
        for (var i = 0; i < audioPaths.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var file = audioPaths[i];
            var name = Path.GetFileName(file);
            progress?.Report(new ImportProgress(i, total, name));

            try
            {
                var audio = _reader.Read(file);
                var (source, own) = ChooseSource(audio, sidecars);
                if (source is null)
                {
                    Add(result, ImportSeverity.Error, file, "No music source recognised this file.", "no-source");
                    continue;
                }

                var sourceLine = source.CreateLine(audio, own);
                request.Defaults.ApplyTo(sourceLine.Line);
                result.NewLines.Add(sourceLine.Line);
                if (sourceLine.UsedSidecar is not null)
                {
                    used.Add(sourceLine.UsedSidecar);
                }
                if (sourceLine.Warning is not null)
                {
                    Add(result, ImportSeverity.Warning, file, sourceLine.Warning, sourceLine.WarningCode);
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                AddFailure(result, ImportSeverity.Error, file, ex);
            }
        }
        var done = audioPaths.Count;
        foreach (var plan in timelines)
        {
            ImportTimeline(plan, request, sidecars, used, result, () => progress?.Report(new ImportProgress(done++, total, null)), cancellationToken);
        }
        progress?.Report(new ImportProgress(total, total, null));
        if (timelines.Count == 1)
        {
            result.Timeline = new ImportedTimeline(timelines[0].Analysis.Name, ProgrammeLength(timelines[0].Analysis.LengthSeconds));
        }

        CompleteExistingLines(request, sidecars.Where(s => s.Dropped && !used.Contains(s.Sidecar)).ToList(), result);
        return result;
    }

    // The source with the highest score wins, the first registered on a tie.
    private (IMusicSource? Source, IReadOnlyList<ISidecar> Sidecars) ChooseSource(
        AudioFile audio, List<(IMusicSource Source, ISidecar Sidecar, bool Dropped)> sidecars)
    {
        IMusicSource? best = null;
        IReadOnlyList<ISidecar> bestOwn = [];
        var bestScore = 0;
        foreach (var source in _sources)
        {
            IReadOnlyList<ISidecar> own = sidecars.Where(s => s.Source == source).Select(s => s.Sidecar).ToList();
            var score = source.Recognise(audio, own);
            if (score > bestScore)
            {
                (best, bestOwn, bestScore) = (source, own, score);
            }
        }
        return (best, bestOwn);
    }

    // Dropped sidecars that no new audio file used are tried on copies of the existing lines.
    private static void CompleteExistingLines(
        ImportRequest request, List<(IMusicSource Source, ISidecar Sidecar, bool Dropped)> unused, ImportResult result)
    {
        if (unused.Count == 0)
        {
            return;
        }

        // Copies keep the Id, so the caller can swap them in. Later sidecars see earlier completions.
        var copies = request.ExistingLines.Select(l =>
        {
            var copy = l.Clone();
            copy.Id = l.Id;
            return copy;
        }).ToList();

        var matched = new HashSet<ISidecar>(ReferenceEqualityComparer.Instance);
        var completed = new List<DcpLine>();
        foreach (var group in unused.GroupBy(u => u.Source))
        {
            var sheets = group.Select(g => g.Sidecar).ToList();
            foreach (var match in group.Key.CompleteLines(copies, sheets))
            {
                matched.Add(match.Sidecar);
                if (!completed.Contains(match.Line))
                {
                    completed.Add(match.Line);
                }
                Add(result, ImportSeverity.Info, match.Sidecar.Path,
                    $"Completed \"{match.Line.Titolo}\" with this file.", "line-completed", match.Line.Titolo);
            }
        }
        result.CompletedLines.AddRange(completed);

        foreach (var u in unused.Where(u => !matched.Contains(u.Sidecar)))
        {
            Add(result, ImportSeverity.Warning, u.Sidecar.Path, "Matches none of the new files or of the lines in the list.", "sidecar-unmatched");
        }
    }

    private (IMusicSource Source, ISidecar Sidecar)? ReadSidecar(
        string path, ImportSeverity severityOnError, ImportResult result, IMusicSource? only = null)
    {
        foreach (var source in only is null ? _sources.Where(s => s.IsSidecarFile(path)) : [only])
        {
            try
            {
                return (source, source.ReadSidecar(path));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                AddFailure(result, severityOnError, path, ex);
            }
        }
        return null;
    }

    private static List<string> FindSidecarFiles(IMusicSource source, string dir, ImportResult result)
    {
        try
        {
            return source.FindSidecarFiles(dir).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AddFailure(result, ImportSeverity.Warning, dir, ex);
            return [];
        }
    }

    private string[] ListFiles(string dir, ImportResult result)
    {
        try
        {
            return ListDirectory(dir);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AddFailure(result, ImportSeverity.Error, dir, ex);
            return [];
        }
    }

    private static void Add(ImportResult result, ImportSeverity severity, string path, string text, string? code, params object[] args) =>
        result.Messages.Add(new ImportMessage(severity, Path.GetFileName(path), text) { Code = code, Args = args });

    // An ImportException names the problem; anything else is reported with its own (English) message as the detail
    private static void AddFailure(ImportResult result, ImportSeverity severity, string path, Exception ex)
    {
        if (ex is ImportException { Code: { } code } importException)
        {
            Add(result, severity, path, ex.Message, code, [.. importException.Args]);
        }
        else
        {
            Add(result, severity, path, ex.Message, "read-failed", ex.Message);
        }
    }
}
