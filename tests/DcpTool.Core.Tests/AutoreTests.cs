using DcpTool.Core.Model;
using Xunit;

namespace DcpTool.Core.Tests;

public class AutoreTests
{
    /// <summary>What users type into the Autori cell, and how v1 read comma lists. These must keep their meaning.</summary>
    [Theory]
    [InlineData("Jeff Montgomery; Matthew Noble", "Jeff|Montgomery;Matthew|Noble")]
    [InlineData("Jeff Montgomery, Matthew Noble", "Jeff|Montgomery;Matthew|Noble")]
    [InlineData("Jeff Montgomery | Matthew Noble", "Jeff|Montgomery;Matthew|Noble")]
    [InlineData("Jeff Montgomery\nMatthew Noble", "Jeff|Montgomery;Matthew|Noble")]
    [InlineData("Smith, John", "John|Smith")]
    [InlineData("Montgomery, Jeff; Noble, Matthew", "Jeff|Montgomery;Matthew|Noble")]
    [InlineData("John Michael Smith", "John Michael|Smith")]
    [InlineData("Madonna", "Madonna|")] // a single word is the Nome (decided 2026-12-01, doc/rewrite-notes.md)
    [InlineData("Jean de la Tour", "Jean|de la Tour")] // a surname particle starts the Cognome
    [InlineData("Giuseppe Di Stefano", "Giuseppe|Di Stefano")]
    [InlineData("Ludwig van Beethoven, Jeff Montgomery", "Ludwig|van Beethoven;Jeff|Montgomery")]
    [InlineData("Anna Maria Rossi", "Anna Maria|Rossi")]
    [InlineData("de la Tour, Jean;", "Jean|de la Tour")]
    [InlineData("de la Tour, Jean", "Jean|de la Tour")] // a surname with a particle before the comma: one author
    [InlineData("van der Berg, Jan", "Jan|van der Berg")]
    [InlineData("Rossi,", "Rossi|")] // a lone "X," reads the v1 way (one name); "Rossi,;" is the surname alone
    [InlineData("Rossi,;", "|Rossi")]
    // Two one-word names separated by a comma read as "Cognome, Nome", like Sonoton writes them (decided 2026-12-01)
    [InlineData("Madonna, Prince", "Prince|Madonna")]
    [InlineData("Jeff Montgomery, Prince", "Jeff|Montgomery;Prince|")]
    [InlineData(" ; ;", "")]
    [InlineData("", "")]
    [InlineData(null, "")]
    public void ParsesAuthors(string? text, string expected) =>
        Assert.Equal(expected, Describe(Autore.ParseList(text)));

    public static TheoryData<string, string> Lists => new()
    {
        // authors as "Nome|Cognome;...", the text FormatList shows for them
        { "Jeff|Montgomery;Matthew|Noble", "Jeff Montgomery; Matthew Noble" },
        { "Youval|Ziso", "Youval Ziso" },
        { "John Michael|Smith", "John Michael Smith" },
        { "Jean|de la Tour;|Rossi", "Jean de la Tour; Rossi," },
        { "Jean|de la Tour", "Jean de la Tour" },
        { "Jean de la|Tour", "Tour, Jean de la" }, // the split older versions made still reads back as it is
        { "|Rossi", "Rossi,;" },
        { "Madonna|", "Madonna" },
        { "Anna Maria|", ", Anna Maria;" },
        { "Anna Maria|;Prince|", ", Anna Maria; Prince" },
        { "Citokid|;Tai|Jason", "Citokid; Tai Jason" },
        { "Oliver|Kobák;Jean|van der Berg;|Lee;Cher|", "Oliver Kobák; Jean van der Berg; Lee,; Cher" },
        { "", "" },
    };

    /// <summary>
    /// The Autori cell shows <see cref="Autore.FormatList"/> and writes back <see cref="Autore.ParseList"/>: an edit that
    /// changes nothing must change nothing. It once turned "de la Tour" into Cognome "Tour", which RAI then got.
    /// </summary>
    [Theory]
    [MemberData(nameof(Lists))]
    public void FormattedAuthorsReadBackUnchanged(string authors, string text)
    {
        var list = Authors(authors);
        Assert.Equal(text, Autore.FormatList(list));
        Assert.Equal(list, Autore.ParseList(Autore.FormatList(list)));

        var line = new DcpLine { Autori = list };
        line.AutoriText = line.AutoriText;
        Assert.Equal(list, line.Autori);
    }

    /// <summary>The same for every combination of one to three authors built from the hard cases.</summary>
    [Fact]
    public void EveryCombinationReadsBackUnchanged()
    {
        Autore[] cases =
        [
            new("Jeff", "Montgomery"), new("John Michael", "Smith"), new("Jean", "de la Tour"), new("", "Rossi"),
            new("", "van der Berg"), new("Madonna", ""), new("Anna Maria", ""), new("Oliver", "Kobák"), new("Ann", "O'Neil-Smith"),
            new("Jean de la", "Tour"), new("Giuseppe", "Di Stefano"),
        ];
        var lists = cases.Select(a => new[] { a })
            .Concat(cases.SelectMany(a => cases.Select(b => new[] { a, b })))
            .Concat(cases.SelectMany(a => cases.SelectMany(b => cases.Select(c => new[] { a, b, c }))));

        foreach (var list in lists)
        {
            var text = Autore.FormatList(list);
            Assert.True(Autore.ParseList(text).SequenceEqual(list), $"\"{text}\" reads back as {Describe(Autore.ParseList(text))}, not {Describe(list)}");
        }
    }

    [Fact]
    public void EmptyAuthorsAreLeftOut() =>
        Assert.Equal("Jeff Montgomery", Autore.FormatList([new Autore("", " "), new Autore("Jeff", "Montgomery"), new Autore("", "")]));

    [Theory]
    [InlineData("Jeff Montgomery", "Jeff|Montgomery")]
    [InlineData("  John   Michael  Smith ", "John Michael|Smith")]
    [InlineData("Madonna", "Madonna|")]
    [InlineData("Jean de la Tour", "Jean|de la Tour")]
    [InlineData("Maria De Filippi", "Maria|De Filippi")]
    [InlineData("Eddie Van Halen", "Eddie|Van Halen")]
    [InlineData("Lo Russo", "Lo|Russo")] // a particle needs a word before and after it
    [InlineData("", "|")]
    [InlineData(null, "|")]
    public void FullNamesSplitBeforeTheSurname(string? text, string expected)
    {
        var autore = Autore.FromFullName(text!);
        Assert.Equal(expected, $"{autore.Nome}|{autore.Cognome}");
    }

    private static List<Autore> Authors(string text) =>
        text.Length == 0
            ? []
            : text.Split(';').Select(a => a.Split('|')).Select(p => new Autore(p[0], p[1])).ToList();

    private static string Describe(IEnumerable<Autore> autori) => string.Join(";", autori.Select(a => $"{a.Nome}|{a.Cognome}"));
}
