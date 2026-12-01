using System.Text.RegularExpressions;
using DcpTool.Core.Import;
using DcpTool.Core.Model;

namespace DcpTool.Sources;

/// <summary>
/// musicmedia.it (Sonoton family and partner libraries): everything is in the ID3 tags. It is the
/// fallback source, so it recognises every file with a low score and Artlist wins where it applies.
/// </summary>
public sealed partial class MusicmediaSource : MusicSourceBase
{
    public const string SourceId = "musicmedia";

    // Catalogue prefix (the leading letters of the CD code, e.g. "SCDV 579") -> label.
    // Every Sonoton prefix says "Sonoton", as v1 did for every file.
    private static readonly Dictionary<string, string> Labels = new(StringComparer.OrdinalIgnoreCase)
    {
        ["SCD"] = "Sonoton", ["SON"] = "Sonoton", ["SCDV"] = "Sonoton", ["SCDA"] = "Sonoton",
        ["SCDC"] = "Sonoton", ["SAS"] = "Sonoton", ["STT"] = "Sonoton", ["STTV"] = "Sonoton",
        ["SOVS"] = "Sonoton", ["SONV"] = "Sonoton", ["CNS"] = "Sonoton", ["CLC"] = "Sonoton",
        ["MMIT"] = "Musica.it",
        ["CM"] = "Cielo Music",
        ["SCORE"] = "Score",
        ["ISCD"] = "Intersound",
        ["ROCK"] = "Rockshop",
        ["SURE"] = "Surefire",
    };

    private const string DefaultLabel = "Sonoton";

    public override string Id => SourceId;
    public override string DisplayName => "musicmedia.it";

    public override int Recognise(AudioFile file, IReadOnlyList<ISidecar> sidecars) => 10;

    /// <summary>
    /// Library downloads carry composers in their tags, and musicmedia names them
    /// <c>ALBUM_TKnn_TITLE_Composer_Publisher.wav</c>. Original sound and voice-overs have neither.
    /// </summary>
    public override bool IsLibraryMusic(AudioFile file, IReadOnlyList<ISidecar> sidecars) =>
        SplitValues(file.Tags.Composers).Any() || LibraryFileName().IsMatch(file.FileName);

    /// <summary>
    /// The title is the upper-case words after the track number, the catalogue code the album before it:
    /// <c>MSC67_TK014_CONSISTENCY_AND_COHERENCE_Johannes_…</c>.
    /// </summary>
    public override SourceLine? CreateLineFromFileName(string path)
    {
        var name = Core.Timeline.TimelineAnalysis.FileNameOf(path) ?? "";
        var match = LibraryFileName().Match(name);
        if (!match.Success)
        {
            return null;
        }

        var words = match.Groups["rest"].Value.Split('_', StringSplitOptions.RemoveEmptyEntries)
            .TakeWhile(w => !w.Any(char.IsLower))
            .ToList();
        var line = new DcpLine
        {
            Titolo = words.Count > 0 ? string.Join(' ', words) : Path.GetFileNameWithoutExtension(name),
            SiglaNum = match.Groups["album"].Value.Replace('_', ' '),
            Origin = new LineOrigin { SourceId = Id, FilePath = path, Incomplete = true },
        };
        return new SourceLine(line);
    }

    [GeneratedRegex(@"^(?<album>[A-Za-z]+[ _]?\d+)_TK\d+(\.\d+)?_(?<rest>.+)\.[A-Za-z0-9]{2,5}$", RegexOptions.None, 1000)]
    private static partial Regex LibraryFileName();

    public override SourceLine CreateLine(AudioFile file, IReadOnlyList<ISidecar> sidecars)
    {
        var tags = file.Tags;

        // Missing tags stay blank so they can be filled in by hand.
        var autori = SplitValues(tags.Composers)
            .SelectMany(ParseComposers)
            .Where(a => !a.IsEmpty)
            .DistinctBy(a => a.FullName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var esecutori = SplitValues(tags.Performers).ToList();
        if (esecutori.Count == 0)
        {
            esecutori = autori.Select(a => a.FullName).ToList();
        }

        var title = tags.Title ?? "";
        var siglaNum = CatalogueCode(tags.Album);

        var line = new DcpLine
        {
            Titolo = (title.Contains("---") ? title.Split("---")[0] : title).Trim(),
            Autori = autori,
            Esecutori = string.Join(", ", esecutori),
            // Durata stays empty: how much of the song the programme uses is not in the file (a timeline import fills it)
            Marca = MarcaFor(siglaNum, tags.Publisher),
            SiglaNum = siglaNum,
            Origin = new LineOrigin
            {
                SourceId = Id,
                FilePath = file.Path,
                FileDuration = file.Duration,
                Isrc = tags.Isrc,
            },
        };
        return new SourceLine(line);
    }

    /// <summary>
    /// The album tag starts with the catalogue code: "SCDV 579 - Dark Worlds" (old Sonoton),
    /// "ADZ0149 - HOOKY BEATS", or without a dash "MSC192 Organic &amp; Accentuated".
    /// </summary>
    internal static string CatalogueCode(string? album)
    {
        album = (album ?? "").Trim();

        // A first word like "MSC268" is the code, whatever follows ("MSC268 Constructions - Facts & Figures")
        var first = album.Split(' ', 2)[0];
        if (Regex.IsMatch(first, @"^[A-Za-z]{1,8}\d+$", RegexOptions.None, TimeSpan.FromSeconds(1)))
        {
            return first;
        }

        var dash = album.IndexOf('-');
        return dash > 0 ? album[..dash].Trim() : album;
    }

    /// <summary>
    /// One composer value. Sonoton writes one "Cognome, Nome" per value. The partner libraries write a
    /// comma-separated list of full names, often with the collecting society: "Citokid (GEMA), Tai Jason (GEMA)".
    /// </summary>
    internal static IEnumerable<Autore> ParseComposers(string value)
    {
        var withoutSociety = Regex.Replace(value, @"\s*\([A-Za-z]{2,10}\)", "", RegexOptions.None, TimeSpan.FromSeconds(1));
        var hadSociety = withoutSociety.Length != value.Length;
        var parts = withoutSociety.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length <= 1)
        {
            return [Autore.FromFullName(withoutSociety)];
        }

        // "Lekaba, Themba" or "van der Berg, Jan": the surname, then the first name
        if (parts.Length == 2 && !hadSociety && Autore.LooksLikeSurname(parts[0]))
        {
            return [new Autore(parts[1], parts[0])];
        }

        return parts.Select(Autore.FromFullName);
    }

    /// <summary>
    /// RAI only accepts labels from its own list, and most of musicmedia's partner labels are not in it.
    /// So: the catalogue prefix's label or one of the publishers if RAI knows it, otherwise "Sonoton",
    /// which v1 sent for every musicmedia file and which RAI accepts.
    /// </summary>
    /// <param name="siglaNum">The catalogue code, e.g. <c>SCDV 579</c>.</param>
    /// <param name="publishers">The publisher tag, <c>|</c>-separated.</param>
    /// <param name="knownToRai">Whether RAI's form knows a label; <see cref="RaiMarche.Contains"/> unless a test passes its own.</param>
    internal static string MarcaFor(string? siglaNum, string? publishers, Func<string, bool>? knownToRai = null)
    {
        var prefix = new string((siglaNum ?? "").TrimStart().TakeWhile(char.IsLetter).ToArray());
        var candidates = new List<string>();
        if (Labels.TryGetValue(prefix, out var label))
        {
            candidates.Add(label);
        }

        candidates.AddRange((publishers ?? "")
            .Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(p => CompanySuffix.Replace(p, "").Trim()));

        return candidates.FirstOrDefault(knownToRai ?? RaiMarche.Contains) ?? DefaultLabel;
    }

    private static readonly Regex CompanySuffix = new(
        @"\s+(Music\s+)?(GmbH(\s*&\s*Co\.?\s*KG)?|Ltd\.?|S\.?r\.?l\.?|Inc\.?)$",
        RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));

    internal static string LabelFor(string? siglaNum, Func<string, bool>? knownToRai = null) => MarcaFor(siglaNum, null, knownToRai);

    /// <summary>Values the file stores, each split at <c>|</c> (Sonoton packs several names into one value).</summary>
    internal static IEnumerable<string> SplitValues(IEnumerable<string> values) =>
        values.Where(v => v is not null)
            .SelectMany(v => v.Split('|'))
            .Select(v => v.Trim())
            .Where(v => v.Length > 0);
}
