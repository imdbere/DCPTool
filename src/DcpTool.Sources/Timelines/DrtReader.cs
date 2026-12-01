using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Text.RegularExpressions;
using System.Xml;
using DcpTool.Core.Import;
using DcpTool.Core.Timeline;

namespace DcpTool.Sources.Timelines;

/// <summary>
/// DaVinci Resolve's timeline export (File → Export → Timeline…, "DaVinci Resolve Timeline Files (*.drt)").
/// <para>
/// The format is Resolve's own and undocumented: a zip of XML files that serialise Resolve's project database. The
/// reader relies only on what every export so far has had, and looks for it by name wherever it sits:
/// </para>
/// <list type="bullet">
/// <item>Files whose root element ends in <c>SequenceContainer</c> (<c>SeqContainer/*.xml</c>): one timeline each, with
/// <c>…TrackVec</c> lists of tracks (<c>Sm2TiTrack</c>, whose <c>Sequence</c> names the timeline) and on them
/// <c>Sm2TiAudioClip</c> / <c>Sm2TiVideoClip</c> with <c>Start</c>, <c>Duration</c>, <c>In</c> (frames, sometimes with a
/// <c>|</c> and a hex fraction), <c>MediaRef</c>, <c>MediaFilePath</c>, <c>Name</c> and <c>Flags</c> (bit 2: clip disabled).</item>
/// <item>Media pool items (<c>Sm2Mp…Clip</c>, <c>MediaPool/**/MpFolder.xml</c>) that contain an <c>Sm2Sequence</c>: nested
/// timelines, compound and multicam clips, with the sequence's name, <c>FrameRate</c> and <c>MediaExtents</c> (start and
/// length in seconds), both little-endian doubles in hex.</item>
/// </list>
/// Anything else may change without harm. When something essential is missing the reader stops with
/// <c>timeline-unsupported</c> instead of guessing, so a changed format can't silently give wrong durations.
/// </summary>
public sealed partial class DrtReader : ITimelineReader
{
    private const int MaxEntries = 20_000;
    private const long MaxEntryBytes = 1L << 29; // 512 MB of XML: far above any real timeline

    private static readonly double[] StandardRates = [23.976, 24, 25, 29.97, 30, 47.952, 48, 50, 59.94, 60, 100, 119.88, 120];

    public IReadOnlyList<string> FilePatterns { get; } = ["*.drt"];

    public bool CanRead(string path) => string.Equals(Path.GetExtension(path), ".drt", StringComparison.OrdinalIgnoreCase);

    public TimelineDocument Read(string path, CancellationToken cancellationToken = default)
    {
        ZipArchive zip;
        try
        {
            zip = ZipFile.OpenRead(path);
        }
        catch (InvalidDataException ex)
        {
            throw Unreadable("it is not a zip archive", ex);
        }

        using (zip)
        {
            return Read(path, zip, cancellationToken);
        }
    }

    private static TimelineDocument Read(string path, ZipArchive zip, CancellationToken cancellationToken)
    {
        if (zip.Entries.Count > MaxEntries)
        {
            throw Unreadable($"it has {zip.Entries.Count} entries");
        }

        var producer = "DaVinci Resolve";
        var pool = new Dictionary<string, PoolItem>(StringComparer.Ordinal);
        var containers = new List<DrtElement>();
        // project.xml holds the project's settings, nothing the import needs
        foreach (var entry in zip.Entries.Where(e => e.FullName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)
            && !e.FullName.Equals("project.xml", StringComparison.OrdinalIgnoreCase)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (root, comments) = Load(entry);
            if (root is null)
            {
                continue;
            }
            if (comments.Select(c => AppVersion().Match(c)).FirstOrDefault(m => m.Success) is { } version)
            {
                producer = "DaVinci Resolve " + version.Groups[1].Value;
            }

            if (root.Name.EndsWith("SequenceContainer", StringComparison.Ordinal))
            {
                containers.Add(root);
            }
            else
            {
                ReadPoolItems(root, pool);
            }
        }

        if (containers.Count == 0)
        {
            throw zip.Entries.Any(e => e.FullName.Equals("project.xml", StringComparison.OrdinalIgnoreCase))
                ? Unsupported(producer, "it contains no timeline (SequenceContainer)")
                : Unreadable("it contains no DaVinci Resolve timeline");
        }

        var poolBySequence = pool.Values.Where(p => p.SequenceId is not null)
            .GroupBy(p => p.SequenceId!, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var sequences = new Dictionary<string, TimelineSequence>(StringComparer.Ordinal);
        foreach (var container in containers)
        {
            if (ReadSequence(container, pool, poolBySequence, producer) is { } sequence)
            {
                sequences.TryAdd(sequence.Id, sequence);
            }
        }
        if (sequences.Count == 0)
        {
            throw Unsupported(producer, "none of its timelines has tracks that name their timeline");
        }

        sequences = FillMissingPaths(sequences);
        return new TimelineDocument(path, producer, FindRoot(sequences), sequences);
    }

    private static (DrtElement? Root, IReadOnlyList<string> Comments) Load(ZipArchiveEntry entry)
    {
        if (entry.Length > MaxEntryBytes)
        {
            throw Unreadable($"{entry.FullName} is {entry.Length} bytes");
        }
        try
        {
            using var stream = entry.Open();
            return DrtElement.Load(stream);
        }
        catch (Exception ex) when (ex is XmlException or InvalidDataException)
        {
            throw Unreadable($"{entry.FullName}: {ex.Message}", ex);
        }
    }

    private sealed record PoolItem(string Id, string Kind, string Name, string? SequenceId, double? FrameRate, double? Start, double? Length);

    // Media pool items: Sm2MpVideoClip, Sm2MpAudioClip, Sm2MpTimelineClip, Sm2MpMulticamClip ... Those that are
    // sequences (timelines, compound and multicam clips) carry an Sm2Sequence with the frame rate and extents.
    private static void ReadPoolItems(DrtElement root, Dictionary<string, PoolItem> pool)
    {
        foreach (var item in root.DescendantsAndSelf().Where(e => PoolItemName().IsMatch(e.Name)))
        {
            if (item.Attribute("DbId") is not { Length: > 0 } id)
            {
                continue;
            }

            var sequence = item.Descendants().FirstOrDefault(d =>
                SequenceName().IsMatch(d.Name) && d.Attribute("DbId") is not null);
            var rate = Doubles(sequence?.Child("FrameRate"));
            var extents = Doubles(sequence?.Child("MediaExtents"));
            pool.TryAdd(id, new PoolItem(id, item.Name, item.Child("Name") ?? "",
                sequence?.Attribute("DbId"),
                rate is [var fps, ..] ? fps : null,
                extents is [var start, _, ..] ? start : null,
                extents is [_, var length, ..] ? length : null));
        }
    }

    private static TimelineSequence? ReadSequence(
        DrtElement container, Dictionary<string, PoolItem> pool, Dictionary<string, PoolItem> poolBySequence, string producer)
    {
        string? sequenceId = null;
        var tracks = new List<(TrackKind Kind, string? Name, List<TimelineClip> Clips)>();
        foreach (var (kind, track) in Tracks(container))
        {
            sequenceId ??= track.Child("Sequence") is { Length: > 0 } s ? s : null;
            var clips = new List<TimelineClip>();
            foreach (var item in track.Descendants().Where(d => ClipName().IsMatch(d.Name)))
            {
                var audio = item.Name.EndsWith("AudioClip", StringComparison.Ordinal);
                var start = Frames(item.Child("Start"));
                var duration = Frames(item.Child("Duration"));
                if (start is null || duration is null)
                {
                    if (audio)
                    {
                        throw Unsupported(producer, $"the audio clip \"{item.Child("Name")}\" has no position");
                    }
                    continue;
                }

                var mediaRef = item.Child("MediaRef") is { Length: > 0 } r ? r : null;
                var nested = mediaRef is not null && pool.TryGetValue(mediaRef, out var p) && p.SequenceId is not null ? p : null;
                var flags = int.TryParse(item.Child("Flags"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var f) ? f : 0;
                clips.Add(new TimelineClip
                {
                    Name = item.Child("Name") ?? "",
                    Start = start.Value,
                    Duration = duration.Value,
                    In = Frames(item.Child("In")) ?? 0,
                    MediaId = mediaRef,
                    FilePath = item.Child("MediaFilePath") is { Length: > 0 } fp ? fp : null,
                    NestedSequenceId = nested?.SequenceId,
                    Nested = nested is null ? NestedKind.None
                        : nested.Kind.Contains("Multicam", StringComparison.OrdinalIgnoreCase) ? NestedKind.Multicam
                        : NestedKind.Timeline,
                    Enabled = (flags & 2) == 0,
                });
            }
            tracks.Add((kind, track.Child("UserDefinedName") is { Length: > 0 } n ? n : null, clips));
        }

        if (sequenceId is null)
        {
            return null;
        }

        poolBySequence.TryGetValue(sequenceId, out var info);
        var all = tracks.SelectMany(t => t.Clips).ToList();
        var fps = info?.FrameRate ?? GuessFrameRate(all);
        if (fps is not (> 1 and < 1000))
        {
            throw Unsupported(producer, $"the frame rate of \"{info?.Name ?? sequenceId}\" is unknown");
        }

        var firstFrame = all.Count > 0 ? all.Min(c => c.Start) : 0;
        var lastFrame = all.Count > 0 ? all.Max(c => c.End) : 0;
        var startSeconds = info?.Start ?? firstFrame / fps.Value;
        var length = info?.Length ?? (lastFrame - firstFrame) / fps.Value;

        var numbers = new Dictionary<TrackKind, int>();
        var result = tracks.Select(t =>
        {
            numbers[t.Kind] = numbers.GetValueOrDefault(t.Kind) + 1;
            return new TimelineTrack(t.Kind, numbers[t.Kind], t.Name, t.Clips);
        }).ToList();
        return new TimelineSequence(sequenceId, info?.Name ?? "", fps.Value, startSeconds, length, result);
    }

    // Tracks sit in VideoTrackVec, AudioTrackVec, SubtitleTrackVec ...; the list's name gives the kind. The track's own
    // Type (0 video, 1 audio, 2 subtitles) decides for any other list, so a renamed list can't hide audio.
    private static IEnumerable<(TrackKind Kind, DrtElement Track)> Tracks(DrtElement container)
    {
        foreach (var track in container.Descendants().Where(d => TrackName().IsMatch(d.Name)))
        {
            var list = track.Ancestors().FirstOrDefault(a => a.Name.EndsWith("TrackVec", StringComparison.Ordinal))?.Name;
            var kind = list switch
            {
                not null when list.StartsWith("Video", StringComparison.Ordinal) => TrackKind.Video,
                not null when list.StartsWith("Audio", StringComparison.Ordinal) => TrackKind.Audio,
                _ => track.Child("Type") switch
                {
                    "0" => TrackKind.Video,
                    "1" => TrackKind.Audio,
                    _ => TrackKind.Other,
                },
            };
            yield return (kind, track);
        }
    }

    // Older prototype rule: timelines start at 01:00:00:00, so the first clip at the start gives the rate.
    private static double? GuessFrameRate(List<TimelineClip> clips)
    {
        if (clips.Count == 0)
        {
            return 25;
        }
        var rate = clips.Min(c => c.Start) / 3600;
        return StandardRates.Where(r => Math.Abs(r - rate) < 0.01).Select(r => (double?)r).FirstOrDefault();
    }

    // A clip may lack the path that another clip of the same media pool item has (seen for a music clip inside a
    // nested timeline of a master export).
    private static Dictionary<string, TimelineSequence> FillMissingPaths(Dictionary<string, TimelineSequence> sequences)
    {
        var paths = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var clip in sequences.Values.SelectMany(s => s.Tracks).SelectMany(t => t.Clips))
        {
            if (clip is { MediaId: { } id, FilePath: { } path })
            {
                paths.TryAdd(id, path);
            }
        }

        return sequences.ToDictionary(s => s.Key, s => s.Value with
        {
            Tracks = s.Value.Tracks.Select(t => t with
            {
                Clips = t.Clips.Select(c => c is { FilePath: null, MediaId: { } id } && paths.TryGetValue(id, out var path)
                    ? c with { FilePath = path }
                    : c).ToList(),
            }).ToList(),
        }, StringComparer.Ordinal);
    }

    // The exported timeline is the one no clip nests; the export also holds every timeline nested in it.
    private static TimelineSequence FindRoot(Dictionary<string, TimelineSequence> sequences)
    {
        var nested = sequences.Values.SelectMany(s => s.Tracks).SelectMany(t => t.Clips)
            .Select(c => c.NestedSequenceId).OfType<string>().ToHashSet(StringComparer.Ordinal);
        var candidates = sequences.Values.Where(s => !nested.Contains(s.Id)).ToList();
        if (candidates.Count == 0)
        {
            candidates = [.. sequences.Values];
        }
        return candidates.OrderByDescending(s => s.Name.Length > 0).ThenByDescending(s => s.DurationSeconds).First();
    }

    /// <summary>"181221", or "53|0080ffffffffef3f": frames plus a fraction of a frame as a little-endian double in hex.</summary>
    internal static double? Frames(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return null;
        }

        var bar = value.IndexOf('|', StringComparison.Ordinal);
        if (!long.TryParse(bar < 0 ? value : value[..bar], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var frames))
        {
            return null;
        }

        var fraction = bar < 0 ? null : Doubles(value[(bar + 1)..]);
        return fraction is [var f] && Math.Abs(f) < 1 ? frames + f : frames;
    }

    /// <summary>Hex of little-endian doubles, e.g. <c>00000000000049400000000000000000</c> = 50, 0.</summary>
    internal static double[]? Doubles(string? hex)
    {
        if (hex is null || hex.Length == 0 || hex.Length % 16 != 0)
        {
            return null;
        }
        try
        {
            var bytes = Convert.FromHexString(hex);
            var values = new double[bytes.Length / 8];
            for (var i = 0; i < values.Length; i++)
            {
                values[i] = BinaryPrimitives.ReadDoubleLittleEndian(bytes.AsSpan(i * 8, 8));
            }
            return values.All(double.IsFinite) ? values : null;
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private static ImportException Unreadable(string detail, Exception? inner = null) =>
        new($"Not a DaVinci Resolve timeline (.drt), or the file is damaged: {detail}.", inner) { Code = "timeline-unreadable" };

    private static ImportException Unsupported(string producer, string detail) =>
        new($"This timeline from {producer} is laid out in a way DCP Tool doesn't know: {detail}.")
        {
            Code = "timeline-unsupported",
            Args = [producer],
        };

    [GeneratedRegex(@"DbAppVer=""([^""]+)""", RegexOptions.None, 1000)]
    private static partial Regex AppVersion();

    [GeneratedRegex(@"^Sm\d*Mp\w*Clip$", RegexOptions.None, 1000)]
    private static partial Regex PoolItemName();

    [GeneratedRegex(@"^Sm\d*Sequence$", RegexOptions.None, 1000)]
    private static partial Regex SequenceName();

    [GeneratedRegex(@"^Sm\d*TiTrack$", RegexOptions.None, 1000)]
    private static partial Regex TrackName();

    [GeneratedRegex(@"^Sm\d*Ti(Audio|Video)Clip$", RegexOptions.None, 1000)]
    private static partial Regex ClipName();
}
