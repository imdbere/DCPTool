using System.Collections;
using System.Reflection;
using System.Text.Json.Serialization;
using DcpTool.Core.Model;
using Xunit;

namespace DcpTool.Core.Tests;

/// <summary>Shared test data: a DCP with every field set, and a field-by-field comparison that doesn't use the file format.</summary>
internal static class TestData
{
    /// <summary>
    /// The model types stored in a .dcp file. <see cref="EveryStoredPropertyIsSet"/> walks them, so a new field fails
    /// the tests until <see cref="FullDcp"/>, the golden file and the fingerprint lists know it.
    /// </summary>
    public static readonly Type[] StoredTypes = [typeof(Dcp), typeof(DcpLine), typeof(UploadRecord), typeof(LineOrigin), typeof(Autore)];

    /// <summary>A DCP in which every stored property differs from the value a new object has.</summary>
    public static Dcp FullDcp() => new()
    {
        Sendung = "Kinderwelt",
        TitoloItaliano = "KINDERWELT 2026 - IL MONDO DEI BAMBINI",
        TitoloOriginale = "KINDERWELT 2026 - DIE WELT DER KINDER",
        Sottotitolo = "Folge 12: Süße Träume",
        Puntata = 12,
        Serie = 3,
        Uorg = 9016,
        Matricola = 123456,
        DataTrasmissione = new DateOnly(2026, 11, 18),
        DataRegistrazione = new DateOnly(2026, 11, 10),
        Durata = new TimeSpan(0, 28, 38),
        OraInizio = new TimeSpan(18, 15, 0),
        Sede = "BZ/15",
        Rete = "TV4",
        NumeroContratto = "1234567890/01",
        DataContratto = new DateOnly(2026, 1, 8),
        ResponsabileRai = "Maria Beispiel",
        Fornitore = "Beispiel Film GmbH",
        Compilatore = "Anna Muster",
        LegaleRappresentante = "Karl Muster",
        DocumentFields = new(StringComparer.Ordinal)
        {
            ["abnahme.regie"] = "Jean de la Tour",
            ["abnahme.redaktion"] = "Maria Beispiel",
            ["abnahme.sprecher"] = "Anna Maria Muster",
            ["abnahme.trailer"] = "true",
        },
        Upload = new UploadRecord
        {
            UploadedAt = new DateTimeOffset(2026, 11, 16, 10, 30, 5, TimeSpan.FromHours(1)),
            Url = "https://portal.invalid/,DanaInfo=.abc+DettaglioDCP.aspx?codice_dcp=100000100",
            LinesSaved = 4,
            Complete = true,
            Codice = "1000001-00",
            Stato = "Bozza",
            ContentHash = "0123456789ABCDEF",
        },
        Lines =
        [
            new DcpLine
            {
                Id = new Guid("11111111-2222-3333-4444-555555555555"),
                Titolo = "MORGENLICHT A",
                Autori = [new Autore("Jean", "de la Tour"), new Autore("Anna Maria", "Muster")],
                Esecutori = "Jean de la Tour, Anna Maria Muster",
                // Milliseconds are kept in the file
                Durata = TimeSpan.FromMilliseconds(214_806),
                GenereSiae = "MC",
                Ruolo = "PP",
                TipoGenerazione = "1",
                Marca = "Sonoton",
                Edizione = "Beispiel Edizioni",
                SiglaNum = "SCDV 579",
                Origin = new LineOrigin
                {
                    SourceId = "musicmedia",
                    FilePath = @"C:\Musik\Morgenlicht.mp3",
                    FileDuration = TimeSpan.FromMilliseconds(301_250),
                    SidecarFile = "cue_sheet_Morgenlicht_123.xlsx",
                    Isrc = "DEX000000001",
                    Iswc = "T-000.000.001-0",
                    Incomplete = true,
                    Timeline = "Master Kinderwelt 12",
                },
            },
            new DcpLine
            {
                Id = new Guid("66666666-7777-8888-9999-000000000000"),
                Titolo = "Abendrot",
                Autori = [new Autore("", "Rossi")],
                Durata = TimeSpan.FromSeconds(72),
                Marca = "Artlist",
            },
        ],
    };

    /// <summary>The properties that a .dcp file stores: public, settable, not [JsonIgnore].</summary>
    public static IEnumerable<PropertyInfo> StoredProperties(Type type) =>
        type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.CanWrite && p.GetCustomAttribute<JsonIgnoreAttribute>() is null);

    /// <summary>Compares two model objects property by property (lists element by element), naming the first difference.</summary>
    public static void AssertSameContent(object? expected, object? actual, string path = "dcp")
    {
        if (expected is null || actual is null)
        {
            Assert.True(expected is null && actual is null, $"{path}: expected {expected ?? "null"}, got {actual ?? "null"}");
            return;
        }

        var type = expected.GetType();
        Assert.Equal(type, actual.GetType());
        if (StoredTypes.Contains(type))
        {
            foreach (var property in StoredProperties(type))
            {
                AssertSameContent(property.GetValue(expected), property.GetValue(actual), path + "." + property.Name);
            }
        }
        else if (expected is IDictionary<string, string> values && actual is IDictionary<string, string> otherValues)
        {
            Assert.True(values.OrderBy(v => v.Key, StringComparer.Ordinal).SequenceEqual(otherValues.OrderBy(v => v.Key, StringComparer.Ordinal)),
                $"{path}: expected {string.Join(", ", values)}, got {string.Join(", ", otherValues)}");
        }
        else if (expected is IList list && actual is IList other)
        {
            Assert.True(list.Count == other.Count, $"{path}: {list.Count} items expected, {other.Count} found");
            for (var i = 0; i < list.Count; i++)
            {
                AssertSameContent(list[i], other[i], $"{path}[{i}]");
            }
        }
        else
        {
            Assert.True(Equals(expected, actual), $"{path}: expected {expected}, got {actual}");
        }
    }

    /// <summary>Fails for every stored property of <paramref name="value"/> (and the objects below it) that still has a new object's value.</summary>
    public static void EveryStoredPropertyIsSet(object value, string path = "dcp")
    {
        var type = value.GetType();
        var fresh = Activator.CreateInstance(type, nonPublic: false) ?? throw new InvalidOperationException(type.Name);
        foreach (var property in StoredProperties(type))
        {
            var actual = property.GetValue(value);
            var where = path + "." + property.Name;
            Assert.True(actual is not null && !Equals(actual, property.GetValue(fresh)) && actual is not ICollection { Count: 0 } && actual is not "",
                $"{where} has the value of a new {type.Name}. Set it in TestData.FullDcp (and regenerate Fixtures/v2/full.dcp).");
            if (actual is IList items)
            {
                // The first item carries every field; the others may be sparse on purpose
                if (items[0] is { } first && StoredTypes.Contains(first.GetType()) && first is not Autore)
                {
                    EveryStoredPropertyIsSet(first, where + "[0]");
                }
            }
            else if (StoredTypes.Contains(actual!.GetType()))
            {
                EveryStoredPropertyIsSet(actual, where);
            }
        }
    }
}
