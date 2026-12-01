using System.Text;
using DcpTool.Core.Model;
using DcpTool.Core.Validation;
using Xunit;

namespace DcpTool.Rai.Tests;

/// <summary>
/// <see cref="DcpValidator"/> is the single gate before an upload: a DCP it lets through (no errors for
/// <see cref="ValidationPurpose.Upload"/>) must never make <see cref="DcpFormMapper"/> throw half-way through.
/// Checked on generated DCPs that mix valid values with the edge cases users produce.
/// </summary>
public class ValidatorGateTests
{
    // Fixed, so a failure can be reproduced; the message shows the DCP
    private const int Seed = 20261125;
    private const int Count = 500;

    [Fact]
    public void WhatTheValidatorLetsThroughTheMapperCanSend()
    {
        var random = new Random(Seed);
        var (passed, refused) = (0, 0);
        for (var n = 0; n < Count; n++)
        {
            var dcp = RandomDcp(random);
            if (DcpValidator.HasErrors(DcpValidator.Validate(dcp, ValidationPurpose.Upload)))
            {
                refused++;
                continue;
            }

            passed++;
            var e = Record.Exception(() =>
            {
                DcpFormMapper.Header(dcp);
                for (var offset = 0; offset < dcp.Lines.Count; offset += 4)
                {
                    DcpFormMapper.Lines(dcp, offset, 4);
                }
            });
            Assert.True(e is null, $"DCP #{n} passed validation, but the mapper threw: {e?.Message}\n{Describe(dcp)}");
        }

        // Both sides of the gate were exercised, so the check above means something
        Assert.True(passed >= 100, $"only {passed} of {Count} generated DCPs passed validation");
        Assert.True(refused >= 100, $"only {refused} of {Count} generated DCPs were refused");
    }

    private static T Pick<T>(Random r, T usual, params T[] unusual) =>
        r.NextDouble() < 0.93 || unusual.Length == 0 ? usual : unusual[r.Next(unusual.Length)];

    private static T Any<T>(Random r, params T[] values) => values[r.Next(values.Length)];

    private static Dcp RandomDcp(Random r)
    {
        var dcp = new Dcp
        {
            TitoloItaliano = Pick(r, "Programma", "", " ", "Südtirol & Co.", new string('x', 300)),
            TitoloOriginale = Any(r, "", "Original", "a+b#c%d"),
            Sottotitolo = Any(r, "", "Sub & title"),
            Puntata = Any<int?>(r, null, 0, 12, -1, int.MaxValue),
            Serie = Any<int?>(r, null, 0, 7, 1234, -5),
            Uorg = Any<int?>(r, null, 0, 5128),
            Matricola = Any<int?>(r, null, 0, 77),
            // Dates at the ends of DateOnly once passed the validator and made the mapper throw (5 days before
            // 0001-01-01); the validator now refuses dates outside 1950-2100. Mostly plausible dates, so enough pass.
            DataTrasmissione = Pick(r, new DateOnly(2026, 3, 14), new DateOnly(2024, 2, 29), DateOnly.MinValue, new DateOnly(1, 1, 3), DateOnly.MaxValue),
            DataRegistrazione = Pick<DateOnly?>(r, null, new DateOnly(2026, 3, 1), new DateOnly(2027, 1, 1), DateOnly.MinValue),
            Durata = Pick(r, TimeSpan.FromMinutes(50), TimeSpan.Zero, TimeSpan.FromSeconds(-1), new TimeSpan(23, 59, 59), TimeSpan.FromHours(24), TimeSpan.FromHours(30), TimeSpan.FromMilliseconds(1)),
            OraInizio = Any(r, TimeSpan.Zero, new TimeSpan(20, 15, 0), new TimeSpan(23, 59, 59), TimeSpan.FromHours(25), TimeSpan.FromSeconds(-30)),
            Sede = Pick(r, "BZ/16", "BZ/14", "BZ/15", " BZ/16 ", "bz/16", "", " ", "XX/99", "16", "BZ/16x"),
            Rete = Pick(r, "TV1", "TV4", "", " ", "TV9", "tv2"),
        };

        var lines = Pick(r, r.Next(1, 13), 0);
        for (var i = 0; i < lines; i++)
        {
            dcp.Lines.Add(new DcpLine
            {
                Titolo = Pick(r, $"Track {i}", "", " ", "Größe & Co", "a+b#c%d"),
                Autori = Pick<List<Autore>>(r,
                    [new Autore("Anna", "Rossi")],
                    [],
                    [new Autore("", "")],
                    [new Autore(" ", "\t")],
                    [new Autore("Anna", "")],
                    [new Autore("", "Rossi")],
                    [new Autore("", ""), new Autore("Jean", "de la Tour")],
                    [new Autore("Jean+Paul", "O'Neil #2"), new Autore("100%", "Rossi")]),
                Durata = Pick(r, TimeSpan.FromSeconds(30 + i), TimeSpan.Zero, TimeSpan.FromSeconds(-3), TimeSpan.FromMilliseconds(400), new TimeSpan(1, 2, 3), TimeSpan.FromHours(24), TimeSpan.FromDays(3)),
                GenereSiae = Pick(r, "ML", "MC", "", " ", "ZZ"),
                Ruolo = Pick(r, "SF", "PP", "SI", "", "XX"),
                TipoGenerazione = Pick(r, "9", "1", "", "0"),
                Marca = Pick(r, "Sonoton", "", " ", " sonoton ", "Unknown Label"),
                Edizione = Pick(r, "", "Ed. Süd", " "),
                SiglaNum = Any(r, "", "ABC-12"),
                Esecutori = Any(r, "", "Björk|Ünal"),
            });
        }

        if (r.NextDouble() < 0.2)
        {
            dcp.Upload = new UploadRecord { Url = "https://portal.invalid/x", LinesSaved = r.Next(0, 9), Complete = r.Next(2) == 0 };
        }

        return dcp;
    }

    private static string Describe(Dcp dcp)
    {
        var sb = new StringBuilder();
        sb.AppendLine(System.Globalization.CultureInfo.InvariantCulture,
            $"Sede '{dcp.Sede}', Rete '{dcp.Rete}', Data trasmissione {dcp.DataTrasmissione:O}, registrazione {dcp.DataRegistrazione:O}, Durata {dcp.Durata}, OraInizio {dcp.OraInizio}, Serie {dcp.Serie}, {dcp.Lines.Count} lines");
        foreach (var l in dcp.Lines)
        {
            sb.AppendLine(System.Globalization.CultureInfo.InvariantCulture,
                $"  '{l.Titolo}' [{string.Join("; ", l.Autori.Select(a => $"'{a.Nome}'/'{a.Cognome}'"))}] {l.Durata} '{l.GenereSiae}' '{l.Ruolo}' '{l.TipoGenerazione}' '{l.Marca}'");
        }

        return sb.ToString();
    }
}
