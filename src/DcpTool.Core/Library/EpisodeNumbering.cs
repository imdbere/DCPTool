using DcpTool.Core.Model;

namespace DcpTool.Core.Library;

/// <summary>
/// Which programme a DCP belongs to: RAI's Uorg and Matricola when it has them (several programmes may share a
/// title), its Titolo italiano otherwise.
/// </summary>
public readonly record struct Programme(string Title, int? Uorg, int? Matricola)
{
    public static Programme Of(Dcp dcp) => new(dcp.TitoloItaliano.Trim(), dcp.Uorg, dcp.Matricola);

    public static Programme Of(LibraryEntry entry) => new(entry.Title.Trim(), entry.Uorg, entry.Matricola);

    /// <summary>
    /// The same programme: equal Matricola and Uorg when both have a Matricola, otherwise the same title in any case.
    /// A programme without a title and without a Matricola includes nothing.
    /// </summary>
    public bool Includes(Programme other) => Matricola is not null && other.Matricola is not null
        ? Matricola == other.Matricola && Uorg == other.Uorg
        : Title.Length > 0 && string.Equals(Title, other.Title, StringComparison.OrdinalIgnoreCase);
}

/// <summary>The Puntata a new episode of a programme gets (the drawer's "+" and a preset).</summary>
public static class EpisodeNumbering
{
    /// <summary>
    /// The episode after the last one of <paramref name="programme"/>: the highest Puntata of its DCPs in the library
    /// (presets don't count), of the open DCP and of <paramref name="atLeastAfter"/>, plus one. Null when the
    /// programme has no numbered episode yet.
    /// </summary>
    /// <param name="library">What the last scan of the library found.</param>
    /// <param name="programme">The programme of the new episode.</param>
    /// <param name="atLeastAfter">A Puntata the new one must follow anyway, e.g. the one of the DCP it is made from.</param>
    /// <param name="open">The DCP open in the window, which may not be saved yet.</param>
    public static int? NextPuntata(IEnumerable<LibraryEntry> library, Programme programme, int? atLeastAfter = null, Dcp? open = null)
    {
        var known = library
            .Where(e => !e.IsPreset && e.Puntata is not null && programme.Includes(Programme.Of(e)))
            .Select(e => e.Puntata!.Value)
            .ToList();
        if (atLeastAfter is { } after)
        {
            known.Add(after);
        }

        if (open?.Puntata is { } puntata && programme.Includes(Programme.Of(open)))
        {
            known.Add(puntata);
        }

        return known.Count == 0 ? null : known.Max() + 1;
    }
}
