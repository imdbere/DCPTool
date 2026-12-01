using System.Runtime.InteropServices;
using System.Text;

namespace DcpTool.Core.Timeline;

/// <summary>A stretch of the exported timeline, in seconds from its start: from <see cref="From"/> up to <see cref="To"/>.</summary>
[StructLayout(LayoutKind.Auto)]
public readonly record struct TimeRange(double From, double To)
{
    public double Length => To - From;
}

/// <summary>One media file the timeline plays, with the time it is heard.</summary>
/// <param name="FileName">The file's name, as the timeline stores it.</param>
/// <param name="StoredPaths">The paths the timeline stores for it, as written on the editing machine. Empty when it only has a name.</param>
/// <param name="Heard">When it is heard, every use, overlaps (e.g. left and right on two tracks) joined: sorted, none overlapping.</param>
/// <param name="UsedIn">The parts it plays in: the nested timelines directly in the exported one, or the exported one itself.</param>
public sealed record MediaUse(string FileName, IReadOnlyList<string> StoredPaths, IReadOnlyList<TimeRange> Heard, IReadOnlyList<string> UsedIn)
{
    /// <summary>How long it is heard in the exported timeline.</summary>
    public double Seconds => Heard.Sum(h => h.Length);
}

/// <summary>What a timeline plays, worked out from its audio clips.</summary>
/// <param name="Name">Name of the exported timeline.</param>
/// <param name="LengthSeconds">Its running time.</param>
/// <param name="Media">Every media file heard, in the order it is first heard.</param>
/// <param name="DisabledOnly">Files that are only in clips switched off in the timeline, so never heard.</param>
/// <param name="MissingNested">Clips showing a nested timeline that the export doesn't contain.</param>
/// <param name="MulticamAudio">Multicam clips whose sound is used: the export doesn't say which angle plays, so their files aren't counted.</param>
/// <param name="Unidentified">Audio clips with neither a file path nor a file name.</param>
public sealed record TimelineAnalysis(
    string Name,
    double LengthSeconds,
    IReadOnlyList<MediaUse> Media,
    IReadOnlyList<string> DisabledOnly,
    IReadOnlyList<string> MissingNested,
    IReadOnlyList<string> MulticamAudio,
    IReadOnlyList<string> Unidentified)
{
    /// <summary>Deeper nesting than this is treated as a loop.</summary>
    private const int MaxDepth = 32;

    /// <summary>
    /// Follows the audio clips of the exported timeline into its nested timelines, counting only the part of a nested
    /// timeline that the timeline above it shows. Every heard interval is placed on the exported timeline's clock, so a
    /// file heard twice at the same moment (two tracks, two nested copies) counts once.
    /// </summary>
    public static TimelineAnalysis Analyse(TimelineDocument document)
    {
        var walk = new Walk(document);
        var root = document.Root;
        walk.Visit(root, [new TimeRange(root.StartSeconds, root.StartSeconds + root.DurationSeconds)], -root.StartSeconds, null, 0);

        var media = walk.Heard.Values
            .Select(h => (h.FirstHeard, Use: new MediaUse(h.FileName, h.Paths, Union(h.Intervals), h.UsedIn)))
            .Where(m => m.Use.Seconds > 0)
            .OrderBy(m => m.FirstHeard)
            .Select(m => m.Use)
            .ToList();
        var disabledOnly = walk.Disabled.Where(d => !walk.Heard.ContainsKey(d.Key)).Select(d => d.Value).ToList();
        return new TimelineAnalysis(root.Name, root.DurationSeconds, media, disabledOnly,
            [.. walk.MissingNested], [.. walk.Multicam], [.. walk.Unidentified]);
    }

    /// <summary>
    /// The file name in a path written on Windows (<c>N:\KK\a.wav</c>) or on a Mac (<c>/Volumes/N/KK/a.wav</c>), whatever
    /// system reads it. Null when the path ends in a separator.
    /// </summary>
    public static string? FileNameOf(string path)
    {
        var name = path[(path.LastIndexOfAny(['/', '\\']) + 1)..].Trim();
        return name.Length == 0 ? null : name;
    }

    /// <summary>
    /// Compares file names the way the file systems involved do: without case, and without the difference between the
    /// composed and decomposed forms of accented letters (macOS often writes "ü" decomposed, Windows composed).
    /// </summary>
    public static string NameKey(string fileName) =>
        fileName.Normalize(NormalizationForm.FormC).ToUpperInvariant();

    /// <summary>"a.wav" yes, "Interview Dr. Rossi" no: a clip name counts as a file name only with a short extension.</summary>
    private static bool HasFileExtension(string name)
    {
        var extension = Path.GetExtension(name.Trim());
        return extension.Length is >= 2 and <= 6 && extension.Skip(1).All(char.IsAsciiLetterOrDigit);
    }

    /// <summary>The ranges joined where they overlap or touch, sorted: what is heard at least once.</summary>
    public static IReadOnlyList<TimeRange> Union(IEnumerable<TimeRange> ranges)
    {
        var joined = new List<TimeRange>();
        foreach (var r in ranges.Where(r => r.To > r.From).OrderBy(r => r.From))
        {
            if (joined.Count > 0 && r.From <= joined[^1].To)
            {
                joined[^1] = joined[^1] with { To = Math.Max(joined[^1].To, r.To) };
            }
            else
            {
                joined.Add(r);
            }
        }
        return joined;
    }

    private sealed class Heard(string fileName)
    {
        public string FileName { get; } = fileName;
        public List<string> Paths { get; } = [];
        public List<TimeRange> Intervals { get; } = [];
        public List<string> UsedIn { get; } = [];
        public double FirstHeard { get; set; } = double.MaxValue;
    }

    private sealed class Walk(TimelineDocument document)
    {
        private readonly HashSet<string> _stack = new(StringComparer.Ordinal);

        public Dictionary<string, Heard> Heard { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, string> Disabled { get; } = new(StringComparer.Ordinal);
        public SortedSet<string> MissingNested { get; } = new(StringComparer.Ordinal);
        public SortedSet<string> Multicam { get; } = new(StringComparer.Ordinal);
        public SortedSet<string> Unidentified { get; } = new(StringComparer.Ordinal);

        /// <param name="sequence">The sequence whose audio clips are followed.</param>
        /// <param name="windows">The parts of it that are heard, in its own seconds.</param>
        /// <param name="toRoot">Added to its seconds gives the seconds of the exported timeline, counted from its start.</param>
        /// <param name="part">The nested timeline directly in the exported one this is inside, null for the exported one.</param>
        public void Visit(TimelineSequence sequence, List<TimeRange> windows, double toRoot, string? part, int depth)
        {
            _stack.Add(sequence.Id);
            foreach (var clip in sequence.Tracks.Where(t => t.Kind == TrackKind.Audio).SelectMany(t => t.Clips))
            {
                if (clip.Duration <= 0)
                {
                    continue;
                }

                var from = sequence.ToSeconds(clip.Start);
                var to = sequence.ToSeconds(clip.End);
                var heard = windows
                    .Select(w => new TimeRange(Math.Max(w.From, from), Math.Min(w.To, to)))
                    .Where(i => i.To > i.From)
                    .ToList();
                if (heard.Count == 0)
                {
                    continue;
                }

                if (clip.NestedSequenceId is { } nestedId)
                {
                    VisitNested(sequence, clip, nestedId, heard, from, toRoot, part, depth);
                    continue;
                }

                var fileName = (clip.FilePath is { } p ? FileNameOf(p) : null)
                    ?? (HasFileExtension(clip.Name) ? clip.Name.Trim() : null);
                if (fileName is null)
                {
                    Unidentified.Add(clip.Name);
                    continue;
                }

                var key = NameKey(fileName);
                if (!clip.Enabled)
                {
                    Disabled.TryAdd(key, fileName);
                    continue;
                }

                if (!Heard.TryGetValue(key, out var h))
                {
                    Heard[key] = h = new Heard(fileName);
                }
                if (clip.FilePath is { } path && !h.Paths.Contains(path, StringComparer.Ordinal))
                {
                    h.Paths.Add(path);
                }
                var usedIn = part ?? sequence.Name;
                if (!h.UsedIn.Contains(usedIn, StringComparer.Ordinal))
                {
                    h.UsedIn.Add(usedIn);
                }
                foreach (var i in heard)
                {
                    h.Intervals.Add(new TimeRange(i.From + toRoot, i.To + toRoot));
                    h.FirstHeard = Math.Min(h.FirstHeard, i.From + toRoot);
                }
            }
            _stack.Remove(sequence.Id);
        }

        private void VisitNested(TimelineSequence sequence, TimelineClip clip, string nestedId, List<TimeRange> heard,
            double clipFrom, double toRoot, string? part, int depth)
        {
            if (!clip.Enabled)
            {
                return;
            }
            if (clip.Nested == NestedKind.Multicam)
            {
                Multicam.Add(clip.Name);
                return;
            }
            if (!document.Sequences.TryGetValue(nestedId, out var nested))
            {
                MissingNested.Add(clip.Name);
                return;
            }
            if (depth >= MaxDepth || _stack.Contains(nestedId))
            {
                return;
            }

            // The nested sequence's second that plays at this sequence's second t: its start, plus In, plus how far
            // the clip has run. In is in this sequence's frames.
            var shift = nested.StartSeconds + sequence.ToSeconds(clip.In) - clipFrom;
            var windows = heard.Select(i => new TimeRange(i.From + shift, i.To + shift)).ToList();
            Visit(nested, windows, toRoot - shift, part ?? nested.Name, depth + 1);
        }
    }
}
