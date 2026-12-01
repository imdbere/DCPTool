using DcpTool.Core.Model;
using DcpTool.Core.Rai;
using Xunit;

namespace DcpTool.Rai.Tests;

/// <summary>Pages captured from RAI's form on 2026-11-16 (diagnostics zip, secrets removed).</summary>
public class RealPageTests
{
    private static string Page(string name) =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "real", name));

    [Theory]
    [InlineData("form-empty.html")]
    [InlineData("form-after-first-save.html")]
    public void PagesWithoutErrorGiveNoError(string name) => Assert.Null(RaiClient.ReadFormError(Page(name)));

    private static Dcp NineLines()
    {
        var dcp = new Dcp { TitoloItaliano = "x", Sede = "BZ/16", Durata = TimeSpan.FromMinutes(25) };
        for (var i = 0; i < 9; i++)
        {
            dcp.Lines.Add(new DcpLine { Titolo = "t", Autori = [new Autore("a", "b")], Durata = TimeSpan.FromSeconds(30), Marca = "Sonoton" });
        }

        return dcp;
    }

    [Fact]
    public void RealFormHasEveryFieldTheUploadFills()
    {
        var dcp = NineLines();
        var firstPost = DcpFormMapper.Header(dcp).Concat(DcpFormMapper.Lines(dcp, 0, 4)).Select(kv => kv.Key);
        Assert.Empty(RaiClient.MissingFormFields(Page("form-empty.html"), firstPost));

        // After the first save the form has rows for the next block
        var secondPost = DcpFormMapper.Lines(dcp, 4, 4).Select(kv => kv.Key);
        Assert.Empty(RaiClient.MissingFormFields(Page("form-after-first-save.html"), secondPost));

        Assert.Equal(["TextBox_Inventato"], RaiClient.MissingFormFields(Page("form-empty.html"), ["TextBox_Inventato", "__VIEWSTATE"]));
    }

    [Fact]
    public void CodeAndStateAreReadFromASavedDcp()
    {
        Assert.Equal(("1788111-00", "Bozza"), RaiClient.ReadDcpInfo(Page("form-after-first-save.html")));
        Assert.Equal((null, "Nuovo"), RaiClient.ReadDcpInfo(Page("form-empty.html"))); // a new form has a state but no code yet
    }

    [Fact]
    public void DiagnosticsRemovePeoplesNames()
    {
        var page = Page("form-after-first-save.html");
        Assert.Contains("Mario Rossi", page);
        var cleaned = Redactor.People(page);
        Assert.DoesNotContain("Mario Rossi", cleaned);
        Assert.DoesNotContain(">Persona 1<", cleaned);
    }

    [Fact]
    public void RejectedEdizioneIsReadFromTheMessageBar()
    {
        var error = RaiClient.ReadFormError(Page("form-edizione-rejected.html"));
        Assert.NotNull(error);
        Assert.Contains("L'edizione dell'opera 6 non", error);
        var single = RaiClient.ReadFormErrors(Page("form-edizione-rejected.html"));
        Assert.Equal(3, single.Count);
        Assert.StartsWith("L'edizione dell'opera 8", single[2]);
    }

    /// <summary>The titles RAI's page shows after the first save; they were sent exactly like this.</summary>
    private static readonly string[] SavedTitles = ["SCOOBY DOOBY", "Playful Adventure", "Lighthearted Stories", "HAPPY TROPICS A"];

    private static Dcp WithTitles(IEnumerable<string> titles)
    {
        var dcp = new Dcp { TitoloItaliano = "x", Sede = "BZ/16", Durata = TimeSpan.FromMinutes(25) };
        foreach (var t in titles)
        {
            dcp.Lines.Add(new DcpLine { Titolo = t, Autori = [new Autore("a", "b")], Durata = TimeSpan.FromSeconds(30), Marca = "Sonoton" });
        }

        return dcp;
    }

    [Fact]
    public void VerifyFindsTheUploadedTitlesOnRaisPage()
    {
        var warnings = new List<string>();
        Assert.True(RaiClient.Verify(WithTitles(SavedTitles), Page("form-after-first-save.html"), warnings));
        Assert.Empty(warnings);

        // Spaces around a title don't matter, they aren't sent as part of it either
        Assert.True(RaiClient.Verify(WithTitles([" SCOOBY DOOBY ", .. SavedTitles[1..]]), Page("form-after-first-save.html"), warnings));
        Assert.Empty(warnings);
    }

    [Fact]
    public void VerifyNamesATitleRaisPageDoesNotShow()
    {
        var warnings = new List<string>();
        var dcp = WithTitles(SavedTitles);
        dcp.Lines[1].Titolo = "Playful Adventures";

        Assert.False(RaiClient.Verify(dcp, Page("form-after-first-save.html"), warnings));

        var warning = Assert.Single(warnings);
        Assert.Contains("Playful Adventures", warning);
        Assert.DoesNotContain("SCOOBY", warning);
    }

    [Fact]
    public void VerifyOnTheEmptyFormMissesEveryTitle()
    {
        // The empty form has the grid, with empty rows: nothing was saved
        var warnings = new List<string>();
        Assert.False(RaiClient.Verify(WithTitles(SavedTitles), Page("form-empty.html"), warnings));
        var warning = Assert.Single(warnings);
        Assert.All(SavedTitles, t => Assert.Contains(t, warning));
    }

    /// <summary>
    /// The upload against RAI's real pages (FakePortal serves them, with its own view state chain): the empty form
    /// for the first save, the form after a save for the next one, a failed second save and the resume.
    /// The fake's own pages are built from the mapper's fields; these are not.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UploadAndResumeWorkOnRaisRealPages(bool realisticRedirects)
    {
        var ct = TestContext.Current.CancellationToken;
        var portal = new FakePortal(realisticRedirects, realPages: true) { RejectPost = 2 };
        using var client = new RaiClient(new RaiPortalOptions { BaseUrl = FakePortal.BaseUrl }, portal);
        await client.LoginAsync(new RaiCredentials(FakePortal.User, FakePortal.Password), ct);
        var dcp = WithTitles([.. SavedTitles, "Business As Usual (a)", "STEADY HEARTS, STRONGER ROADS", "UP UNTIL SUNRISE", "LOSE MY MIND"]);

        var e = await Assert.ThrowsAsync<RaiException>(() => client.UploadAsync(dcp, null, ct));
        Assert.Equal(4, e.PartialUpload!.LinesSaved);
        Assert.Equal(portal.Codice, e.PartialUpload.Codice);
        dcp.Upload = e.PartialUpload;

        var result = await client.UploadAsync(dcp, null, ct);

        Assert.False(portal.ViewStateChainBroken);
        Assert.Equal(1, portal.DcpsCreated);
        Assert.True(result.Record.Complete);
        Assert.Equal(8, result.Record.LinesSaved);
        Assert.True(result.Verified);
        Assert.Empty(result.Warnings);
    }
}
