using System.Globalization;
using DcpTool.App.Localisation;
using DcpTool.App.ViewModels;
using DcpTool.Core.Model;
using Xunit;

namespace DcpTool.App.Tests;

/// <summary>What the user types into the table and the programme strip, read back into the model.</summary>
public class HelperTests
{
    [Theory]
    [InlineData("", 0)]
    [InlineData("  ", 0)]
    [InlineData("90", 90)]
    [InlineData("1:30", 90)]
    [InlineData("01:30", 90)]
    [InlineData("1.30", 90)]
    [InlineData(" 1 : 30 ", 90)]
    [InlineData("1:02:03", 3723)]
    [InlineData("100:00:00", 360000)]
    [InlineData("999999:00:00", 3599996400)] // six digits of hours: no int overflow
    public void TimeTextReadsDurations(string text, long seconds)
    {
        Assert.True(TimeText.TryParse(text, out var value));
        Assert.Equal(TimeSpan.FromSeconds(seconds), value);
    }

    [Theory]
    [InlineData("1:60")]
    [InlineData("1:60:00")]
    [InlineData("1:2:3:4")]
    [InlineData("abc")]
    [InlineData("-5")]
    [InlineData("1:")]
    [InlineData("1234567")]
    public void TimeTextRefusesNonsense(string text) => Assert.False(TimeText.TryParse(text, out _));

    [Theory]
    [InlineData(0, "")]
    [InlineData(-5, "")]
    [InlineData(59, "00:59")]
    [InlineData(90, "01:30")]
    [InlineData(3599, "59:59")]
    [InlineData(3600, "1:00:00")]
    [InlineData(36000 + 61, "10:01:01")]
    public void TimeTextFormatsDurations(int seconds, string expected) =>
        Assert.Equal(expected, TimeText.FormatDuration(TimeSpan.FromSeconds(seconds)));

    // The clock says 2026; a date without a year is in this year
    private static readonly ManualClock In2026 = new(new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero));

    [Theory]
    [InlineData("14.03.2026", 2026, 3, 14)]
    [InlineData("14/3/26", 2026, 3, 14)]
    [InlineData("14-03-2026", 2026, 3, 14)]
    [InlineData("2026-03-14", 2026, 3, 14)]
    [InlineData("14.03.", 2026, 3, 14)]
    [InlineData("14.3", 2026, 3, 14)]
    [InlineData("1.1.99", 2099, 1, 1)] // two digits are always this century
    [InlineData("29.02.2028", 2028, 2, 29)]
    [InlineData("1.1.1900", 1900, 1, 1)]
    [InlineData("31.12.2200", 2200, 12, 31)]
    public void DateTextReadsDates(string text, int year, int month, int day)
    {
        Assert.True(DateText.TryParse(text, In2026, out var value));
        Assert.Equal(new DateOnly(year, month, day), value);
    }

    [Theory]
    [InlineData("29.02.2026")] // not a leap year
    [InlineData("29.02.")] // nor is the clock's year
    [InlineData("31.04.2026")]
    [InlineData("0.1.2026")]
    [InlineData("1.13.2026")]
    [InlineData("31.12.1899")]
    [InlineData("1.1.2201")]
    [InlineData("14")]
    [InlineData("14.03.2026.1")]
    [InlineData("14.März.2026")]
    [InlineData("14.03.99999999999")] // too long for an int: refused, not an OverflowException
    public void DateTextRefusesNonsense(string text) => Assert.False(DateText.TryParse(text, In2026, out _));

    [Fact]
    public void DateTextLeavesEmptyTextEmpty()
    {
        Assert.True(DateText.TryParse(" ", In2026, out var value));
        Assert.Null(value);
    }

    [Theory]
    [InlineData("", "de-AT", "de")]
    [InlineData("", "it-CH", "it")]
    [InlineData("", "fr-FR", "en")]
    [InlineData("", "en-US", "en")]
    [InlineData(" DE ", "it-IT", "de")]
    [InlineData("it", "de-DE", "it")]
    [InlineData("fr", "de-DE", "en")]
    public void UiLanguageFollowsTheSettingThenTheSystem(string setting, string system, string expected) =>
        Assert.Equal(expected, UiLanguage.ResolveFor(setting, CultureInfo.GetCultureInfo(system)));

    [Theory]
    [InlineData("12", "12")]
    [InlineData(" 7 ", "7")]
    [InlineData("", "")]
    [InlineData("12a", "5")]
    [InlineData("-3", "5")]
    [InlineData("99999999999", "5")]
    public void HeaderNumbersKeepTheOldValueOnBadInput(string typed, string shown)
    {
        var changes = 0;
        var dcp = new Dcp { Puntata = 5 };
        var header = new DcpHeader(dcp, () => changes++);

        header.Puntata = typed;

        Assert.Equal(shown, header.Puntata);
        Assert.Equal(shown == "5" ? 0 : 1, changes); // a refused entry is no change
    }

    [Fact]
    public void HeaderDateWithoutYearUsesTheClock()
    {
        var dcp = new Dcp { DataTrasmissione = new DateOnly(2025, 1, 1) };
        var header = new DcpHeader(dcp, () => { }, In2026);

        header.DataTrasmissione = "14.03.";

        Assert.Equal(new DateOnly(2026, 3, 14), dcp.DataTrasmissione);
    }

    [Fact]
    public void BroadcastDateCanBeEmptied()
    {
        var dcp = new Dcp { DataTrasmissione = new DateOnly(2026, 3, 14) };
        var header = new DcpHeader(dcp, () => { }, In2026);

        header.DataTrasmissione = "";

        Assert.Null(dcp.DataTrasmissione);
        Assert.Equal("", header.DataTrasmissione);
    }

    [Theory]
    [InlineData("31.02.2026")]
    [InlineData("x")]
    public void InvalidBroadcastDateKeepsTheOldOne(string typed)
    {
        var dcp = new Dcp { DataTrasmissione = new DateOnly(2026, 3, 14) };
        var header = new DcpHeader(dcp, () => { }, In2026);

        header.DataTrasmissione = typed;

        Assert.Equal(new DateOnly(2026, 3, 14), dcp.DataTrasmissione);
        Assert.Equal("14.03.2026", header.DataTrasmissione);
    }

    [Theory]
    [InlineData("2:05", 125)]
    [InlineData("2:65", 61)] // refused: the old value stays
    [InlineData("x", 61)]
    public void LineDurationKeepsTheOldValueOnBadInput(string typed, int seconds)
    {
        var line = new DcpLine { Durata = TimeSpan.FromSeconds(61) };
        var row = new LineRow(line, () => { });

        row.DurataText = typed;

        Assert.Equal(TimeSpan.FromSeconds(seconds), line.Durata);
    }

    [Fact]
    public void ShortFileNameKeepsStartAndExtension()
    {
        Assert.Equal("Kompass_12.drt", MainViewModel.ShortFileName("Kompass_12.drt"));
        var shortName = MainViewModel.ShortFileName("A very long name of an Artlist cue sheet 2026.xlsx");
        Assert.Equal(26, shortName.Length);
        Assert.StartsWith("A very long", shortName, StringComparison.Ordinal);
        Assert.EndsWith("2026.xlsx", shortName, StringComparison.Ordinal);
        Assert.Contains('…', shortName);
    }
}
