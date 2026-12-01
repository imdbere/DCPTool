namespace DcpTool.Core.Timeline;

public enum TrackKind
{
    Video,
    Audio,

    /// <summary>Subtitles and anything else that carries no sound.</summary>
    Other,
}

/// <summary>What a clip shows when it is not a media file.</summary>
public enum NestedKind
{
    /// <summary>A media file, or nothing the import needs (generators, titles).</summary>
    None,

    /// <summary>A nested timeline or compound clip: everything in it plays, within the part the clip shows.</summary>
    Timeline,

    /// <summary>A multicam clip: only the chosen angle plays, and the export doesn't say which.</summary>
    Multicam,
}

/// <summary>
/// One clip on a track. Times are in frames of the sequence the clip sits in, as the editing application stores them
/// (Resolve counts from its timeline start, usually 01:00:00:00, and may store fractions of a frame).
/// </summary>
public sealed record TimelineClip
{
    /// <summary>The clip's name in the timeline. For media clips usually the file name, but the editor can rename it.</summary>
    public string Name { get; init; } = "";

    public double Start { get; init; }

    public double Duration { get; init; }

    /// <summary>
    /// Where in its source the clip starts. For a nested sequence: the offset from the nested sequence's start, in frames
    /// of the sequence the clip sits in (also when the nested sequence has another frame rate).
    /// </summary>
    public double In { get; init; }

    /// <summary>The media pool item the clip shows; clips with the same id show the same file.</summary>
    public string? MediaId { get; init; }

    /// <summary>The source file's full path on the machine the timeline was exported on. Null when the export has none.</summary>
    public string? FilePath { get; init; }

    /// <summary>Id of the nested sequence the clip shows (<see cref="TimelineSequence.Id"/>), when it shows one.</summary>
    public string? NestedSequenceId { get; init; }

    public NestedKind Nested { get; init; }

    /// <summary>False for a clip that is switched off in the timeline: it is silent.</summary>
    public bool Enabled { get; init; } = true;

    public double End => Start + Duration;
}

/// <param name="Number">1-based among the tracks of the same kind, as the editor shows it (A1, A2 ...).</param>
/// <param name="Name">The name the editor gave the track, if any.</param>
public sealed record TimelineTrack(TrackKind Kind, int Number, string? Name, IReadOnlyList<TimelineClip> Clips);

/// <summary>A timeline, or the inside of a nested timeline, compound or multicam clip.</summary>
/// <param name="Id">The id clips use to refer to it (<see cref="TimelineClip.NestedSequenceId"/>).</param>
/// <param name="Name">Its name in the media pool; empty for the inside of a multicam clip.</param>
/// <param name="FrameRate">Frames per second of its clip times.</param>
/// <param name="StartSeconds">Its start, e.g. 3600 for a timeline that starts at 01:00:00:00.</param>
/// <param name="DurationSeconds">Its running time.</param>
public sealed record TimelineSequence(
    string Id,
    string Name,
    double FrameRate,
    double StartSeconds,
    double DurationSeconds,
    IReadOnlyList<TimelineTrack> Tracks)
{
    public double ToSeconds(double frames) => frames / FrameRate;
}

/// <summary>An exported timeline: the timeline itself and every sequence nested in it.</summary>
/// <param name="FilePath">The exported file.</param>
/// <param name="Producer">What wrote the file, for messages, e.g. <c>DaVinci Resolve 21.2.0.0006</c>.</param>
/// <param name="Root">The exported timeline.</param>
/// <param name="Sequences">All sequences in the file by <see cref="TimelineSequence.Id"/>, the root included.</param>
public sealed record TimelineDocument(
    string FilePath,
    string Producer,
    TimelineSequence Root,
    IReadOnlyDictionary<string, TimelineSequence> Sequences);

/// <summary>Reads one export format of an editing application. Implementations live in DcpTool.Sources.</summary>
public interface ITimelineReader
{
    /// <summary>File name patterns for the "add files" dialog, e.g. <c>*.drt</c>.</summary>
    IReadOnlyList<string> FilePatterns { get; }

    /// <summary>True when the file looks like this format. Cheap: by name, the file is not opened.</summary>
    bool CanRead(string path);

    /// <summary>
    /// Reads the file. Throws <see cref="Import.ImportException"/> with a code when it can't: <c>timeline-unreadable</c>
    /// (not this format, or damaged) or <c>timeline-unsupported</c> (this format, but laid out in a way the reader
    /// doesn't know, e.g. from a newer version of the application).
    /// </summary>
    TimelineDocument Read(string path, CancellationToken cancellationToken = default);
}
