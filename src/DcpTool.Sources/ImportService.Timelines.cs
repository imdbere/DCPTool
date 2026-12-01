using System.Globalization;
using System.Text.RegularExpressions;
using DcpTool.Core.Import;
using DcpTool.Core.Model;
using DcpTool.Core.Timeline;

namespace DcpTool.Sources;

public sealed partial class ImportService
{
    /// <summary>A library music file of the timeline and the line made from it.</summary>
    private sealed record HeardMusic(MediaUse Use, DcpLine Line);

    /// <param name="Found">The path on this computer per <see cref="TimelineAnalysis.NameKey"/>, for the files that were found.</param>
    private sealed record TimelinePlan(string Path, TimelineAnalysis Analysis, IReadOnlyDictionary<string, string> Found);

    private TimelinePlan? ReadTimeline(string path, ITimelineReader reader, ImportResult result, CancellationToken cancellationToken)
    {
        try
        {
            var analysis = TimelineAnalysis.Analyse(reader.Read(path, cancellationToken));
            return new TimelinePlan(path, analysis, _locator.Locate(analysis.Media, path, cancellationToken));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            AddFailure(result, ImportSeverity.Error, path, ex);
            return null;
        }
    }

    /// <summary>
    /// A line per piece of library music the timeline plays, with Durata = the time it is heard; versions of one piece
    /// (main mix, cut-downs) share a line. Lines of an earlier import of the timeline (or of the same file) are updated
    /// instead of added again.
    /// </summary>
    private void ImportTimeline(TimelinePlan plan, ImportRequest request,
        List<(IMusicSource Source, ISidecar Sidecar, bool Dropped)> sidecars, HashSet<ISidecar> used, ImportResult result,
        Action stepDone, CancellationToken cancellationToken)
    {
        var analysis = plan.Analysis;
        var notMusic = new List<string>();
        var music = new List<HeardMusic>();
        foreach (var use in analysis.Media)
        {
            cancellationToken.ThrowIfCancellationRequested();
            stepDone();
            var stored = use.StoredPaths.Count > 0 ? use.StoredPaths[0] : use.FileName;
            SourceLine? sourceLine;
            if (plan.Found.TryGetValue(TimelineAnalysis.NameKey(use.FileName), out var path))
            {
                try
                {
                    var audio = _reader.Read(path);
                    var (source, own) = ChooseSource(audio, sidecars);
                    if (source is null || !source.IsLibraryMusic(audio, own))
                    {
                        notMusic.Add(use.FileName);
                        continue;
                    }
                    sourceLine = source.CreateLine(audio, own);
                    if (sourceLine.UsedSidecar is not null)
                    {
                        used.Add(sourceLine.UsedSidecar);
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    AddFailure(result, ImportSeverity.Error, path, ex);
                    continue;
                }
            }
            else if (_sources.Select(s => s.CreateLineFromFileName(stored)).FirstOrDefault(l => l is not null) is { } fromName)
            {
                sourceLine = fromName;
                Add(result, ImportSeverity.Warning, use.FileName,
                    $"Not found on this computer (the timeline says {stored}), so the line only has the title from the file name.",
                    "timeline-file-missing", stored);
            }
            else
            {
                Add(result, ImportSeverity.Warning, use.FileName,
                    $"Not found on this computer (the timeline says {stored}), so DCP Tool can't tell whether it is music.",
                    "timeline-audio-missing", stored);
                continue;
            }

            var line = sourceLine.Line;
            request.Defaults.ApplyTo(line);
            line.Origin = (line.Origin ?? new LineOrigin()) with { Timeline = analysis.Name };
            if (sourceLine.Warning is not null)
            {
                Add(result, ImportSeverity.Warning, use.FileName, sourceLine.Warning, sourceLine.WarningCode);
            }
            music.Add(new HeardMusic(use, line));
        }

        var handled = new HashSet<Guid>();
        foreach (var piece in Pieces(music))
        {
            var line = piece[0].Line;
            var use = piece[0].Use;
            var files = piece.Select(p => p.Use.FileName).ToList();
            line.Durata = ToDurata(TimelineAnalysis.Union(piece.SelectMany(p => p.Use.Heard)).Sum(r => r.Length));
            if (piece.Count > 1)
            {
                line.Titolo = BaseTitle(line.Titolo);
                line.Autori = [.. piece.SelectMany(p => p.Line.Autori).DistinctBy(a => a.FullName, StringComparer.OrdinalIgnoreCase)];
                Add(result, ImportSeverity.Info, use.FileName,
                    $"One line for \"{line.Titolo}\": versions of the same music ({string.Join(", ", files)}).",
                    "timeline-versions-merged", line.Titolo, string.Join(", ", files));
            }

            var existing = request.ExistingLines.FirstOrDefault(l => !handled.Contains(l.Id) && files.Any(f => SameFile(l, f, analysis.Name)));
            if (existing is null)
            {
                result.NewLines.Add(line);
                continue;
            }

            handled.Add(existing.Id);
            if (existing.Origin?.Incomplete == true && line.Origin?.Incomplete != true)
            {
                line.Id = existing.Id;
                result.CompletedLines.Add(line);
                Add(result, ImportSeverity.Info, use.FileName, $"Completed \"{line.Titolo}\" with this file.", "line-completed", line.Titolo);
            }
            else if (existing.Durata != line.Durata)
            {
                var updated = existing.Clone();
                updated.Id = existing.Id;
                updated.Durata = line.Durata;
                updated.Origin = (updated.Origin ?? new LineOrigin()) with { Timeline = analysis.Name };
                result.CompletedLines.Add(updated);
                Add(result, ImportSeverity.Info, use.FileName,
                    $"Durata {Clock(existing.Durata)} → {Clock(line.Durata)}: the time it is heard in the timeline.",
                    "timeline-durata-changed", Clock(existing.Durata), Clock(line.Durata));
            }
        }

        // Lines an earlier import of this timeline made, whose music the timeline no longer plays
        var heard = analysis.Media.Select(m => TimelineAnalysis.NameKey(m.FileName)).ToHashSet(StringComparer.Ordinal);
        foreach (var gone in request.ExistingLines.Where(l => l.Origin is { Timeline: { } t, FilePath: { } p }
            && t == analysis.Name && !heard.Contains(TimelineAnalysis.NameKey(TimelineAnalysis.FileNameOf(p) ?? ""))))
        {
            Add(result, ImportSeverity.Warning, TimelineAnalysis.FileNameOf(gone.Origin!.FilePath!) ?? gone.Titolo,
                $"No longer in the timeline \"{analysis.Name}\". Delete the line if the music was cut.", "timeline-line-gone", analysis.Name);
        }

        ReportTimeline(plan, notMusic, music.Count, result);
    }

    /// <summary>
    /// The music grouped into pieces: versions of one piece come from the same source and album (catalogue code) and
    /// have the same title once version marks are left out, e.g. "HEY YEAH A" and the 18-second cut-down "HEY YEAH" of
    /// SCD0869. Music without a catalogue code is a piece of its own. In the order each piece is first heard.
    /// </summary>
    private static List<List<HeardMusic>> Pieces(List<HeardMusic> music)
    {
        var pieces = new List<List<HeardMusic>>();
        var byKey = new Dictionary<string, List<HeardMusic>>(StringComparer.Ordinal);
        foreach (var m in music)
        {
            var code = m.Line.SiglaNum.Trim();
            if (code.Length == 0)
            {
                pieces.Add([m]);
                continue;
            }

            var key = string.Join('\u0001', m.Line.Origin?.SourceId ?? "", code.ToUpperInvariant(), TimelineAnalysis.NameKey(BaseTitle(m.Line.Titolo)));
            if (!byKey.TryGetValue(key, out var piece))
            {
                byKey[key] = piece = [];
                pieces.Add(piece);
            }
            piece.Add(m);
        }
        return pieces;
    }

    /// <summary>
    /// A library title without its version marks: a mix letter ("HEY YEAH A", "Champions Of The World (a)") and a
    /// cut-down length ("HEY YEAH 18sec", "(30 sec)").
    /// </summary>
    internal static string BaseTitle(string title)
    {
        var current = title.Trim();
        while (VersionMark().Match(current) is { Success: true } mark && mark.Index > 0)
        {
            current = current[..mark.Index].TrimEnd();
        }
        return current;
    }

    [GeneratedRegex(@"\s+(\(\s*[A-Za-z]\s*\)|[A-Z]|\(?\d+\s*(s|sec|secs|seconds)\)?)$|(?<=\D)\d+\s*(s|sec|secs|seconds)$", RegexOptions.IgnoreCase, 1000)]
    private static partial Regex VersionMark();

    private static void ReportTimeline(TimelinePlan plan, List<string> notMusic, int music, ImportResult result)
    {
        var a = plan.Analysis;
        Add(result, ImportSeverity.Info, plan.Path,
            $"Timeline \"{a.Name}\": {Clock(ProgrammeLength(a.LengthSeconds))} long, {a.Media.Count} audio files, {music} of them music.",
            "timeline-summary", a.Name, Clock(ProgrammeLength(a.LengthSeconds)), a.Media.Count, music);
        if (notMusic.Count > 0)
        {
            Add(result, ImportSeverity.Info, plan.Path,
                $"Not added, because not recognised as library music: {string.Join(", ", notMusic)}.", "timeline-not-music", string.Join(", ", notMusic));
        }
        if (a.DisabledOnly.Count > 0)
        {
            Add(result, ImportSeverity.Info, plan.Path,
                $"Not counted, because only in clips switched off in the timeline: {string.Join(", ", a.DisabledOnly)}.",
                "timeline-disabled-only", string.Join(", ", a.DisabledOnly));
        }
        if (a.MissingNested.Count > 0)
        {
            Add(result, ImportSeverity.Warning, plan.Path,
                $"Nested timelines missing from the file: {string.Join(", ", a.MissingNested)}. Export the timeline again.",
                "timeline-nested-missing", string.Join(", ", a.MissingNested));
        }
        if (a.MulticamAudio.Count > 0)
        {
            Add(result, ImportSeverity.Warning, plan.Path,
                $"The sound of multicam clips isn't examined: {string.Join(", ", a.MulticamAudio)}. Add music in them by hand.",
                "timeline-multicam-audio", string.Join(", ", a.MulticamAudio));
        }
        if (a.Unidentified.Count > 0)
        {
            Add(result, ImportSeverity.Warning, plan.Path,
                $"Audio clips without a file: {string.Join(", ", a.Unidentified)}. Add music in them by hand.",
                "timeline-unidentified", string.Join(", ", a.Unidentified));
        }
    }

    // The line of the same file from an earlier import of this timeline, or from adding the file itself
    private static bool SameFile(DcpLine line, string fileName, string timeline) =>
        line.Origin is { FilePath: { } path } origin
        && (origin.Timeline is null || origin.Timeline == timeline)
        && TimelineAnalysis.FileNameOf(path) is { } name
        && TimelineAnalysis.NameKey(name) == TimelineAnalysis.NameKey(fileName);

    /// <summary>Rounded up to the second, so music is never under-reported; a thousandth above a second still counts as that second.</summary>
    internal static TimeSpan ToDurata(double seconds) =>
        TimeSpan.FromSeconds(Math.Ceiling(Math.Round(seconds, 3)));

    /// <summary>
    /// The programme's length as Resolve shows the timeline's duration: whole seconds, the frames left out
    /// (00:15:08:14 → 15:08), which is what editors write down.
    /// </summary>
    internal static TimeSpan ProgrammeLength(double seconds) =>
        TimeSpan.FromSeconds(Math.Floor(Math.Round(seconds, 3)));

    private static string Clock(TimeSpan t) =>
        string.Create(CultureInfo.InvariantCulture, $"{(int)t.TotalMinutes}:{t.Seconds:00}");
}
