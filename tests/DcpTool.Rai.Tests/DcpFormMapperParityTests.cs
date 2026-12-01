using System.Globalization;
using DCP_Tool.Helpers;
using DcpTool.Core.Model;
using DcpTool.Core.Rai;
using Xunit;
using Old = DCP_Tool.Models;

namespace DcpTool.Rai.Tests;

/// <summary>
/// The v2 mapper must send exactly what v1 sent: same keys, values and order. v1 is compared directly while it
/// is in the repository; Fixtures/parity holds what it sent for every shape, so the spec stays when v1 is gone.
/// </summary>
public class DcpFormMapperParityTests
{
    private static readonly string[] AspNet = ["__VIEWSTATE", "__VIEWSTATEGENERATOR", "__EVENTVALIDATION"];

    /// <summary>A DCP shape: a v1 DCP and the same DCP in v2, plus a change made to both.</summary>
    private sealed record Shape(int Lines, bool Umlauts = false, bool EmptyOptionals = false, bool ExplicitRegistration = false, Action<Old.Dcp, Dcp>? Change = null);

    private static readonly Dictionary<string, Shape> ShapesByName = new(StringComparer.Ordinal)
    {
        ["1-line"] = new(1),
        ["4-lines-registration"] = new(4, ExplicitRegistration: true),
        ["5-lines-umlauts"] = new(5, Umlauts: true),
        ["9-lines-umlauts-registration"] = new(9, Umlauts: true, ExplicitRegistration: true),
        ["5-lines-umlauts-empty"] = new(5, Umlauts: true, EmptyOptionals: true),
        ["1-line-umlauts-empty-registration"] = new(1, Umlauts: true, EmptyOptionals: true, ExplicitRegistration: true),
        ["8-lines-empty"] = new(8, EmptyOptionals: true),

        // Ora fine crosses midnight: v1 didn't wrap (1.00:22:30), v2 does (00:22:30); both send hour "00"
        ["midnight"] = new(3, Change: (o, n) => (o.OraInizio, o.Durata, n.OraInizio, n.Durata) = (new(23, 30, 0), new(0, 52, 30), new(23, 30, 0), new(0, 52, 30))),
        ["programme-over-an-hour"] = new(2, Change: (o, n) => (o.Durata, n.Durata) = (new(1, 35, 20), new(1, 35, 20))),
        ["serie-over-999"] = new(2, Change: (o, n) => (o.Serie, n.Serie) = (1234, 1234)),

        // '+', '#' and '%' are not escaped in "count#Cognome%Nome#": what RAI makes of them is unknown, v1 sent them as is
        ["authors-with-separators"] = new(2, Change: (o, n) =>
        {
            o.Lines[0].Autori = [new Old.Autore("Jean+Paul", "O'Neil #2"), new Old.Autore("100%", "Rossi-Bianchi")];
            n.Lines[0].Autori = [new Autore("Jean+Paul", "O'Neil #2"), new Autore("100%", "Rossi-Bianchi")];
        }),

        // Fractions of a second are dropped, not rounded
        ["durata-with-milliseconds"] = new(2, Change: (o, n) => (o.Lines[1].Durata, n.Lines[1].Durata) = (new(0, 0, 3, 5, 750), new(0, 0, 3, 5, 750))),
    };

    public static TheoryData<string> Shapes => [.. ShapesByName.Keys];

    [Theory]
    [MemberData(nameof(Shapes))]
    public void PostsMatchV1(string shape)
    {
        var (old, dcp) = Build(ShapesByName[shape]);
        Assert.Equal(V1Posts(old), V2Posts(dcp));
    }

    [Theory]
    [MemberData(nameof(Shapes))]
    public void PostsMatchTheRecordedSpec(string shape)
    {
        var (_, dcp) = Build(ShapesByName[shape]);
        var path = SpecPath(shape);
        Assert.True(File.Exists(path), $"No recorded spec for shape {shape}: {path}");
        Assert.Equal(File.ReadAllText(path).ReplaceLineEndings("\n"), Text(V2Posts(dcp)));
    }

    [Fact]
    public void EveryRecordedSpecHasItsShape()
    {
        var files = Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "Fixtures", "parity"), "*.txt")
            .Select(Path.GetFileNameWithoutExtension)
            .Order(StringComparer.Ordinal);
        Assert.Equal(ShapesByName.Keys.Order(StringComparer.Ordinal), files);
    }

    private static string SpecPath(string shape) => Path.Combine(AppContext.BaseDirectory, "Fixtures", "parity", shape + ".txt");

    /// <summary>"# POST n" and one "key=value" line per field, for each POST.</summary>
    private static string Text(List<List<string>> posts) =>
        string.Concat(posts.Select((p, i) => $"# POST {i + 1}\n" + string.Concat(p.Select(line => line + "\n"))));

    /// <summary>v1 UploadDcp, with the page values replaced by predictable ones.</summary>
    private static List<List<string>> V1Posts(Old.Dcp old)
    {
        var content = old.GetBasicFormData();
        var posts = new List<List<string>>();
        var n = (int)Math.Ceiling(old.Lines.Count / 4f);
        for (var i = 0; i < n; i++)
        {
            content = content.Concat(old.GetLineFormData(i * 4, 4)).ToDictionary(e => e.Key, e => e.Value);
            foreach (var name in AspNet)
            {
                content[name] = $"{name}-{i}";
            }

            posts.Add(content.Select(kv => $"{kv.Key}={kv.Value}").ToList());
        }

        return posts;
    }

    private static List<List<string>> V2Posts(Dcp dcp)
    {
        var posts = new List<List<string>>();
        var body = new FormBody();
        body.SetRange(DcpFormMapper.Header(dcp));
        for (var i = 0; i < (dcp.Lines.Count + 3) / 4; i++)
        {
            body.SetRange(DcpFormMapper.Lines(dcp, i * 4, 4));
            foreach (var name in AspNet)
            {
                body.Set(name, $"{name}-{i}");
            }

            posts.Add(body.Items.Select(kv => $"{kv.Key}={kv.Value}").ToList());
        }

        return posts;
    }

    [Fact]
    public void LoginFormMatchesV1()
    {
        var expected = DcpInterfaceExtensions.GetLoginForm("mario", "p&ss w+rd");
        var actual = DcpFormMapper.LoginForm(new RaiPortalOptions(), new RaiCredentials("mario", "p&ss w+rd"));
        Assert.Equal(expected.Select(kv => $"{kv.Key}={kv.Value}"), actual.Select(kv => $"{kv.Key}={kv.Value}"));
    }

    [Fact]
    public void UnknownSedeIsRefused()
    {
        var (_, dcp) = Build(ShapesByName["1-line"]);
        dcp.Sede = "XX/99";
        Assert.Throws<InvalidOperationException>(() => DcpFormMapper.Header(dcp));
    }

    private static (Old.Dcp Old, Dcp New) Build(Shape shape)
    {
        var (count, umlauts, emptyOptionals, explicitRegistration) = (shape.Lines, shape.Umlauts, shape.EmptyOptionals, shape.ExplicitRegistration);
        var tx = new DateTime(2026, 3, 14);
        var (sedeOld, sedeCode) = (count % 3) switch
        {
            0 => (Old.Sede.Bolzano_IT, "BZ/14"),
            1 => (Old.Sede.Bolzano_DE, "BZ/16"),
            _ => (Old.Sede.Bolzano_LAD, "BZ/15"),
        };
        var title = umlauts ? "Südtirol Größe – Närrisch" : "Plain Title";

        var old = new Old.Dcp
        {
            DataTrasmissione = tx,
            Puntata = emptyOptionals ? 0 : 12,
            Durata = new TimeSpan(0, 52, 30),
            Sede = sedeOld,
            TitoloItaliano = title,
            TitoloOriginale = umlauts ? "Original Ünal" : "Original",
            Sottotitolo = emptyOptionals ? "" : "Sub & title",
            ReteTrasmissione = Old.ReteTrasmissione.TV3,
            Uorg = emptyOptionals ? 0 : 5128,
            Matricola = emptyOptionals ? 0 : 77,
            Serie = emptyOptionals ? 0 : 7,
            OraInizio = new TimeSpan(20, 15, 0),
        };
        var dcp = new Dcp
        {
            DataTrasmissione = DateOnly.FromDateTime(tx),
            Puntata = emptyOptionals ? null : 12,
            Durata = old.Durata,
            Sede = sedeCode,
            TitoloItaliano = title,
            TitoloOriginale = old.TitoloOriginale,
            Sottotitolo = old.Sottotitolo,
            Rete = "TV3",
            Uorg = emptyOptionals ? null : 5128,
            Matricola = emptyOptionals ? null : 77,
            Serie = emptyOptionals ? null : 7,
            OraInizio = old.OraInizio,
        };
        if (explicitRegistration)
        {
            old.DataRegistrazione = new DateTime(2026, 3, 1);
            dcp.DataRegistrazione = new DateOnly(2026, 3, 1);
        }

        for (var i = 0; i < count; i++)
        {
            var oldAuthors = new List<Old.Autore> { new("Anne Marie", umlauts ? "De Müller" : "De Luca") };
            var newAuthors = new List<Autore> { new("Anne Marie", umlauts ? "De Müller" : "De Luca") };
            if (i % 2 == 1)
            {
                oldAuthors.Add(new("Jörg", "Ärztin"));
                newAuthors.Add(new("Jörg", "Ärztin"));
            }

            var durata = i == 2 ? new TimeSpan(1, 2, 3) : new TimeSpan(0, 3, 5 + i);
            var ruolo = (i % 3) switch { 0 => Old.Ruolo.PP, 1 => Old.Ruolo.SF, _ => Old.Ruolo.SI };
            var tipo = i % 2 == 0 ? Old.TipoGenerazione.OperaSuDisco : Old.TipoGenerazione.DalVivo;

            old.Lines.Add(new Old.DcpLine
            {
                Titolo = $"Track {i} " + (umlauts ? "Größe & Co" : "plain"),
                Autori = oldAuthors.ToArray(),
                Durata = durata,
                Gensiae = Old.GenereSiae.ML,
                Ruolo = ruolo,
                TipoGenerazione = tipo,
                Marca = emptyOptionals ? "" : " sonoton ",
                Edizione = emptyOptionals ? "" : " Ed. Süd ",
                SiglaNum = emptyOptionals ? "" : "ABC-12",
                Esecutori = emptyOptionals ? "" : "Björk|Ünal",
            });
            dcp.Lines.Add(new DcpLine
            {
                Titolo = old.Lines[i].Titolo,
                Autori = newAuthors,
                Durata = durata,
                GenereSiae = "ML",
                Ruolo = ruolo.ToString(),
                TipoGenerazione = ((int)tipo).ToString(CultureInfo.InvariantCulture),
                Marca = old.Lines[i].Marca,
                Edizione = old.Lines[i].Edizione,
                SiglaNum = old.Lines[i].SiglaNum,
                Esecutori = old.Lines[i].Esecutori,
            });
        }

        shape.Change?.Invoke(old, dcp);
        return (old, dcp);
    }
}
