using ATL;
using DcpTool.Core.Import;

namespace DcpTool.Sources;

/// <summary>Reads audio tags with ATL (z440.atl.core).</summary>
public sealed class AtlAudioFileReader : IAudioFileReader
{
    public static IReadOnlyList<string> SupportedExtensions { get; } = [".mp3", ".wav", ".aif", ".aiff", ".flac", ".m4a"];

    private static readonly HashSet<string> Extensions = new(SupportedExtensions, StringComparer.OrdinalIgnoreCase);

    // ATL joins multi-value fields with a display separator. A control character can't occur in real
    // tags, so we can split the values apart again without mangling names that contain '/' or ';'.
    private const char ValueSeparator = '\u001F';

    public bool IsAudioFile(string path) => Extensions.Contains(Path.GetExtension(path));

    public AudioFile Read(string path)
    {
        // ATL.Settings is global to the process. Set before each read rather than once in a static constructor, so
        // nothing else that uses ATL can make the composers come back joined into one value. A file without a title
        // tag keeps an empty title, as in v1, instead of ATL's default of the file name.
        Settings.DisplayValueSeparator = ValueSeparator;
        Settings.UseFileNameWhenNoTitle = false;

        // ATL doesn't throw for a missing file, it returns an empty track
        if (!File.Exists(path))
        {
            throw new ImportException("The file does not exist.") { Code = "audio-unreadable" };
        }

        Track track;
        try
        {
            track = new Track(path);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new ImportException($"Could not read the audio file: {ex.Message}", ex) { Code = "audio-unreadable" };
        }

        var extra = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in track.AdditionalFields)
        {
            if (!string.IsNullOrWhiteSpace(key) && value is not null)
            {
                extra[key] = value;
            }
        }

        var tags = new AudioTags
        {
            Title = Clean(track.Title),
            Performers = Values(track.Artist),
            Composers = Values(track.Composer),
            Album = Clean(track.Album),
            Copyright = Clean(track.Copyright),
            Publisher = Clean(track.Publisher),
            Isrc = Clean(track.ISRC),
            Comment = Clean(track.Comment),
            Genre = Clean(track.Genre),
            Extra = extra,
        };
        return new AudioFile(path, tags, TimeSpan.FromMilliseconds(track.DurationMs));
    }

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;

    private static List<string> Values(string? s) =>
        (s ?? "").Split(ValueSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
}
