using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using DcpTool.Tests.Shared;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace DcpTool.App.Tests;

/// <summary>
/// The UI texts of src/DcpTool.App/Localisation: every key in all three languages with the same placeholders and
/// formattable, every key the app uses defined, no key left unused, and no text left in English by mistake. Reads the
/// files of the source tree.
/// </summary>
public class ResourceTests
{
    private static readonly string AppFolder = Path.Combine(TestPaths.RepositoryRoot(), "src", "DcpTool.App");
    private static readonly string ResourceFolder = Path.Combine(AppFolder, "Localisation");
    private static readonly string[] Files = ["Strings.resx", "Strings.de.resx", "Strings.it.resx"];

    /// <summary>
    /// Texts that are the same in English and in the other language on purpose: names, key shortcuts, formats, and
    /// words the languages share ("Upload", "Password"). Anything else identical to English was probably forgotten.
    /// </summary>
    private static readonly Dictionary<string, string[]> SameAsEnglish = new(StringComparer.Ordinal)
    {
        ["Strings.de.resx"] =
        [
            "Common_Ok", "Console_LevelInfo", "Dlg_Import", "Guide_Artlist_Title", "Guide_Musicmedia_Label", "Guide_Shot",
            "Issue_Upload", "Msg_CrashDetails", "Recent_Meta", "Settings_AppearanceSystem", "Settings_Updates", "Settings_Version", "Songs_MoveDownKey",
            "Songs_MoveUpKey", "Strip_DurationPlaceholder",
        ],
        ["Strings.it.resx"] =
        [
            "Common_Ok", "Console_LevelInfo", "Console_Title", "Guide_Artlist_Title", "Guide_Musicmedia_Label", "Guide_Shot",
            "Recent_Meta", "Settings_Password", "Songs_DuplicateKey", "Songs_MoveDownKey", "Songs_MoveUpKey",
            "Strip_DurationPlaceholder",
        ],
    };

    private static Dictionary<string, string> Read(string file)
    {
        var doc = XDocument.Load(Path.Combine(ResourceFolder, file));
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var data in doc.Root!.Elements("data"))
        {
            var name = (string)data.Attribute("name")!;
            Assert.True(result.TryAdd(name, (string?)data.Element("value") ?? ""), $"{file}: key {name} is defined twice");
        }

        return result;
    }

    private static IEnumerable<int> Placeholders(string text) =>
        Regex.Matches(text, @"\{(\d+)(?:[,:][^}]*)?\}").Select(m => int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)).Distinct().Order();

    /// <summary>
    /// The documents' descriptions in Core name the keys of their labels, help texts and headings, which the app shows
    /// (<c>Loc.Get(field.LabelKey)</c>).
    /// </summary>
    private static readonly string DocumentDescriptions = Path.Combine(TestPaths.RepositoryRoot(), "src", "DcpTool.Core", "Export", "DocumentCatalog.cs");

    /// <summary>
    /// Keys with this prefix are a form's own terms (Titel, Regie, Fornitore del Programma …): the same in every language,
    /// like the RAI terms the views write literally.
    /// </summary>
    private const string FormTermPrefix = "Form_";

    private static IEnumerable<string> SourceFiles(string extension) =>
        Directory.EnumerateFiles(AppFolder, "*" + extension, SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                        && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal));

    /// <summary>
    /// The string literals of the app's C# code and of the documents' descriptions (Roslyn: a key in a comment doesn't
    /// count) and the keys of its XAML's <c>{l:Tr Key}</c> outside XML comments.
    /// </summary>
    private static HashSet<string> UsedStrings()
    {
        var used = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in SourceFiles(".cs").Append(DocumentDescriptions))
        {
            var root = CSharpSyntaxTree.ParseText(File.ReadAllText(file), new CSharpParseOptions(LanguageVersion.Preview)).GetRoot();
            foreach (var token in root.DescendantTokens())
            {
                if (token.IsKind(SyntaxKind.StringLiteralToken) || token.IsKind(SyntaxKind.InterpolatedStringTextToken))
                {
                    used.Add(token.ValueText);
                }
            }
        }

        foreach (var file in SourceFiles(".axaml"))
        {
            var xaml = Regex.Replace(File.ReadAllText(file), "<!--.*?-->", "", RegexOptions.Singleline);
            foreach (Match m in Regex.Matches(xaml, @"\{l:Tr (\w+)\}"))
            {
                used.Add(m.Groups[1].Value);
            }
        }

        return used;
    }

    [Fact]
    public void EveryKeyHasAPrefix()
    {
        // Prefixes ("Status_", "Export_") are how the other tests recognise a key in the code
        foreach (var file in Files)
        {
            Assert.All(Read(file).Keys, k => Assert.True(k.IndexOf('_', StringComparison.Ordinal) > 0, $"{file}: key \"{k}\" has no prefix_"));
        }
    }

    [Fact]
    public void EveryLanguageHasTheSameKeysAndPlaceholders()
    {
        var english = Read("Strings.resx");
        Assert.NotEmpty(english);
        foreach (var file in Files[1..])
        {
            var other = Read(file);
            Assert.Empty(english.Keys.Except(other.Keys).Select(k => $"{file} lacks {k}"));
            Assert.Empty(other.Keys.Except(english.Keys).Select(k => $"{file} has {k}, the English file has not"));
            foreach (var (key, text) in english)
            {
                Assert.True(other[key].Trim().Length > 0, $"{file}: {key} is empty");
                Assert.True(Placeholders(text).SequenceEqual(Placeholders(other[key])), $"{file}: {key} has other placeholders than English");
            }
        }
    }

    [Fact]
    public void EveryTextCanBeFormatted()
    {
        // A translator's "{0" or a literal "{Titolo}" passes the placeholder comparison and throws at runtime
        var problems = new List<string>();
        foreach (var file in Files)
        {
            foreach (var (key, text) in Read(file))
            {
                var args = new object?[Placeholders(text).DefaultIfEmpty(-1).Max() + 1];
                try
                {
                    _ = string.Format(CultureInfo.InvariantCulture, text, args);
                }
                catch (FormatException ex)
                {
                    problems.Add($"{file}: {key}: {ex.Message}");
                }
            }
        }

        Assert.Empty(problems);
    }

    [Fact]
    public void EveryKeyIsUsedAndEveryUsedKeyExists()
    {
        var keys = Read("Strings.resx").Keys.ToHashSet(StringComparer.Ordinal);
        var used = UsedStrings();

        Assert.Empty(keys.Where(k => !used.Contains(k)).Order(StringComparer.Ordinal).Select(k => "unused: " + k));

        // Any string that looks like a key ("Status_Saved": one of the key prefixes, an underscore, a name) must be one
        var prefixes = keys.Select(k => k[..k.IndexOf('_', StringComparison.Ordinal)]).ToHashSet(StringComparer.Ordinal);
        var lookalikes = used.Where(s => Regex.IsMatch(s, @"^[A-Z][A-Za-z]*_\w+$") && prefixes.Contains(s[..s.IndexOf('_', StringComparison.Ordinal)]));
        Assert.Empty(lookalikes.Where(k => !keys.Contains(k)).Order(StringComparer.Ordinal).Select(k => "not defined: " + k));
    }

    [Fact]
    public void TranslationsDifferFromEnglish()
    {
        var english = Read("Strings.resx");
        foreach (var file in Files[1..])
        {
            var other = Read(file);
            var same = english.Where(e => other.TryGetValue(e.Key, out var t) && string.Equals(t.Trim(), e.Value.Trim(), StringComparison.Ordinal))
                .Select(e => e.Key)
                .Where(k => !k.StartsWith(FormTermPrefix, StringComparison.Ordinal))
                .Except(SameAsEnglish[file])
                .Order(StringComparer.Ordinal);
            Assert.Empty(same.Select(k => $"{file}: {k} is the English text \"{english[k]}\""));
        }
    }

    [Fact]
    public void AFormsTermsReadTheSameInEveryLanguage()
    {
        var english = Read("Strings.resx");
        var terms = english.Where(e => e.Key.StartsWith(FormTermPrefix, StringComparison.Ordinal)).ToList();
        Assert.NotEmpty(terms);
        foreach (var file in Files[1..])
        {
            var other = Read(file);
            Assert.All(terms, t => Assert.Equal(t.Value, other[t.Key]));
        }
    }

    [Fact]
    public void TheAllowListHasNoStaleEntries()
    {
        var english = Read("Strings.resx");
        foreach (var (file, keys) in SameAsEnglish)
        {
            var other = Read(file);
            Assert.Empty(keys.Where(k => !english.TryGetValue(k, out var e) || !string.Equals(e.Trim(), other[k].Trim(), StringComparison.Ordinal))
                .Select(k => $"{file}: {k} is translated now (or gone); remove it from the list"));
        }
    }
}
