using DcpTool.Core.Model;
using Xunit;

namespace DcpTool.Core.Tests;

public class DcpModelTests
{
    [Theory]
    [InlineData("20:15:00", "00:25:00", "20:40:00")]
    [InlineData("23:30:00", "01:00:00", "00:30:00")] // wraps at midnight
    [InlineData("23:30:00", "2.04:30:00", "04:00:00")] // 52 hours 30
    [InlineData("00:00:00", "00:00:00", "00:00:00")]
    public void OraFineIsTheTimeOfDayTheProgrammeEnds(string start, string durata, string end)
    {
        var dcp = new Dcp { OraInizio = TimeSpan.Parse(start, System.Globalization.CultureInfo.InvariantCulture), Durata = TimeSpan.Parse(durata, System.Globalization.CultureInfo.InvariantCulture) };
        Assert.Equal(TimeSpan.Parse(end, System.Globalization.CultureInfo.InvariantCulture), dcp.OraFine);
    }

    [Fact]
    public void TheDefaultRecordingDateIsFiveDaysBeforeTheBroadcast()
    {
        Assert.Equal(new DateOnly(2026, 11, 13), new Dcp { DataTrasmissione = new DateOnly(2026, 11, 18) }.EffectiveDataRegistrazione);
        Assert.Equal(new DateOnly(2026, 1, 2), new Dcp { DataTrasmissione = new DateOnly(2026, 11, 18), DataRegistrazione = new DateOnly(2026, 1, 2) }.EffectiveDataRegistrazione);

        // A damaged file's date in the first days of year 1 must not throw (the validator refuses it)
        var damaged = new Dcp { DataTrasmissione = new DateOnly(1, 1, 3) };
        Assert.Equal(DateOnly.MinValue, damaged.EffectiveDataRegistrazione);
        Assert.Equal(DateOnly.MinValue, new Dcp { DataTrasmissione = DateOnly.MinValue }.EffectiveDataRegistrazione);
        Assert.Equal(new DateOnly(1, 1, 1), new Dcp { DataTrasmissione = new DateOnly(1, 1, 6) }.EffectiveDataRegistrazione);
        Assert.Equal(16, DcpTool.Core.Workflow.DcpFingerprint.Compute(damaged).Length);
    }

    [Fact]
    public void TheNextEpisodeKeepsTheHeaderOnly()
    {
        var dcp = TestData.FullDcp();
        var next = dcp.CreateNextEpisode();

        Assert.Equal(13, next.Puntata);
        Assert.Equal((dcp.Sendung, dcp.TitoloItaliano, dcp.TitoloOriginale, dcp.Serie, dcp.Uorg, dcp.Matricola, dcp.Sede, dcp.Rete),
            (next.Sendung, next.TitoloItaliano, next.TitoloOriginale, next.Serie, next.Uorg, next.Matricola, next.Sede, next.Rete));
        Assert.Equal((dcp.OraInizio, dcp.NumeroContratto, dcp.DataContratto, dcp.ResponsabileRai),
            (next.OraInizio, next.NumeroContratto, next.DataContratto, next.ResponsabileRai));

        // Durata and the broadcast date belong to one episode
        Assert.Equal(TimeSpan.Zero, next.Durata);
        Assert.Null(next.DataTrasmissione);
        Assert.Equal(("", null, null), (next.Sottotitolo, next.DataRegistrazione, next.Upload));
        Assert.Empty(next.Lines);
    }

    [Fact]
    public void RaisLabelListIsEmbedded()
    {
        Assert.True(RaiMarche.Count > 30_000, $"{RaiMarche.Count} labels");
        Assert.True(RaiMarche.Contains(" sonoton "));
        Assert.False(RaiMarche.Contains(""));
        Assert.False(RaiMarche.Contains(null));
        Assert.False(RaiMarche.Contains("No Such Label Anywhere"));
    }

    [Fact]
    public void RaisPublisherListIsEmbedded()
    {
        Assert.True(RaiEdizioni.Count > 1_500, $"{RaiEdizioni.Count} publishers");
        Assert.True(RaiEdizioni.Contains(" sugar music "));
        Assert.False(RaiEdizioni.Contains(""));
        Assert.False(RaiEdizioni.Contains("Sonoton Music GmbH & Co. KG")); // library publishers are not in RAI's list
    }

    [Fact]
    public void LabelSuggestionsStartWithTheTextInOrder()
    {
        var suggestions = RaiMarche.StartingWith(" sonot", max: 5).ToList();
        Assert.InRange(suggestions.Count, 1, 5);
        Assert.Contains("Sonoton", suggestions, StringComparer.OrdinalIgnoreCase);
        Assert.All(suggestions, s => Assert.StartsWith("sonot", s, StringComparison.OrdinalIgnoreCase));
        Assert.Equal(suggestions.Order(StringComparer.OrdinalIgnoreCase), suggestions);

        Assert.Equal(20, RaiMarche.StartingWith("a").Count());
        Assert.Empty(RaiMarche.StartingWith("  "));
        Assert.Empty(RaiMarche.StartingWith("zzzzzzzzzz"));
    }
}
