namespace DcpTool.Core.Model;

/// <summary>An author (composer or lyricist). RAI wants surname and first name separately.</summary>
public sealed record Autore(string Nome, string Cognome)
{
    private static readonly char[] ListSeparators = [';', '|', '\n', '\r'];

    // Words that start a surname of several words: "Jean de la Tour", "Giuseppe Di Stefano", "Ludwig van Beethoven"
    private static readonly HashSet<string> SurnameParticles = new(StringComparer.OrdinalIgnoreCase)
    {
        "de", "di", "da", "del", "della", "delle", "dei", "degli", "dal", "dalla", "dalle", "dello", "lo", "la", "le",
        "van", "von", "der", "den", "du", "des", "dos", "das", "ten", "ter", "zu", "zur", "af", "av",
    };

    public bool IsEmpty => string.IsNullOrWhiteSpace(Nome) && string.IsNullOrWhiteSpace(Cognome);

    /// <summary><c>Nome Cognome</c>.</summary>
    public string FullName => $"{Nome} {Cognome}".Trim();

    public override string ToString() => FullName;

    /// <summary>
    /// "First [Middle] Last": the Cognome is the last word, or starts at a surname particle after the first word
    /// (<c>Jean de la Tour</c> → Jean / de la Tour, <c>Giuseppe Di Stefano</c> → Giuseppe / Di Stefano). A single word is
    /// the Nome: one-word artist names are first names (decided 2026-12-01, as v1 did).
    /// </summary>
    public static Autore FromFullName(string fullName)
    {
        var words = (fullName ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0)
        {
            return new Autore("", "");
        }
        if (words.Length == 1)
        {
            return new Autore(words[0], "");
        }

        var surname = words.Length - 1;
        for (var i = 1; i < words.Length - 1; i++)
        {
            if (SurnameParticles.Contains(words[i]))
            {
                surname = i;
                break;
            }
        }
        return new Autore(string.Join(' ', words[..surname]), string.Join(' ', words[surname..]));
    }

    /// <summary>
    /// True when the text before a comma reads as a surname, so "X, Y" is one author written <c>Cognome, Nome</c>: one
    /// word (<c>Smith, John</c>) or a surname with a particle (<c>de la Tour, Jean</c>, <c>Di Stefano, Giuseppe</c>).
    /// </summary>
    public static bool LooksLikeSurname(string text)
    {
        var words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return words.Length == 1 || (words.Length > 1 && SurnameParticles.Contains(words[0]));
    }

    /// <summary>One author, written either as <c>Cognome, Nome</c> or as <c>Nome Cognome</c>.</summary>
    public static Autore Parse(string text)
    {
        text ??= "";
        var comma = text.IndexOf(',');
        if (comma < 0)
        {
            return FromFullName(text);
        }

        var cognome = text[..comma].Trim();
        var rest = text[(comma + 1)..];
        var nextComma = rest.IndexOf(',');
        var nome = (nextComma < 0 ? rest : rest[..nextComma]).Trim();
        return new Autore(nome, cognome);
    }

    /// <summary>
    /// Several authors in one text. Authors are separated by <c>;</c> (or <c>|</c> or a line break), and each
    /// may be <c>Nome Cognome</c> or <c>Cognome, Nome</c>.
    /// Text without any of these separators is read the v1 way, as a comma-separated list of
    /// <c>Nome Cognome</c>, except for the one case that is clearly a single <c>Cognome, Nome</c>:
    /// two parts, the first a surname (<see cref="LooksLikeSurname"/>: "Smith, John", "de la Tour, Jean").
    /// </summary>
    public static List<Autore> ParseList(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return [];
        }

        if (text.IndexOfAny(ListSeparators) >= 0)
        {
            return text.Split(ListSeparators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(Parse)
                .Where(a => !a.IsEmpty)
                .ToList();
        }

        var parts = text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 2 && LooksLikeSurname(parts[0]))
        {
            return [new Autore(parts[1], parts[0])];
        }

        return parts.Select(FromFullName).Where(a => !a.IsEmpty).ToList();
    }

    /// <summary>
    /// The authors as one text that <see cref="ParseList"/> reads back to the same Nome and Cognome, so editing the text
    /// without changing it changes nothing. Plain names are written <c>Nome Cognome; Nome Cognome</c>; a name that would
    /// read back differently is written <c>Cognome, Nome</c>: a surname of several words (<c>de la Tour, Jean</c>), a
    /// surname alone (<c>Rossi,</c>) or a first name of several words alone (<c>, Anna Maria</c>). A single author in
    /// that form ends with <c>;</c>, because a text without <c>;</c> is read the v1 way, as a comma-separated list.
    /// Names that contain <c>;</c>, <c>|</c> or a comma can't be written without loss and are written as they are.
    /// </summary>
    public static string FormatList(IEnumerable<Autore> autori)
    {
        var list = autori.Where(a => !a.IsEmpty).ToList();
        var text = string.Join("; ", list.Select(Format));
        return list.Count == 1 && !ParseList(text).SequenceEqual(list) && ParseList(text + ";").SequenceEqual(list)
            ? text + ";"
            : text;
    }

    // One author in the first form that reads back to it: "Nome Cognome", else "Cognome, Nome"
    private static string Format(Autore autore)
    {
        var fullName = autore.FullName;
        if (Parse(fullName) == autore)
        {
            return fullName;
        }

        var reversed = $"{autore.Cognome}, {autore.Nome}".Trim();
        return Parse(reversed) == autore ? reversed : fullName;
    }
}
