using System.IO.Compression;
using System.Net;
using System.Text;
using DcpTool.Core.Library;
using DcpTool.Core.Model;
using DcpTool.Core.Persistence;
using DcpTool.Core.Rai;
using DcpTool.Core.Validation;
using DcpTool.Tests.Shared;
using Xunit;

namespace DcpTool.Rai.Tests;

public class RaiClientTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly RaiCredentials Good = new(FakePortal.User, FakePortal.Password);

    /// <summary>The masked DanaInfo token of RAI's DCP server, as this client writes it into addresses.</summary>
    private const string Token = ".addrqiyFpv21lzr7O7r0S2C";

    private static readonly int[] FirstBlockRows = [2, 3, 4, 5];
    private static readonly int[] TwoBlockRows = [2, 3, 4, 5, 6, 7, 8, 9];

    private static RaiClient NewClient(FakePortal portal, TimeSpan? timeout = null, TimeProvider? time = null) =>
        new(new RaiPortalOptions { BaseUrl = FakePortal.BaseUrl, Timeout = timeout ?? TimeSpan.FromSeconds(60) }, portal, time);

    private static async Task<RaiClient> LoggedIn(FakePortal portal, TimeSpan? timeout = null)
    {
        var client = NewClient(portal, timeout);
        await client.LoginAsync(Good, Ct);
        return client;
    }

    private static Dcp MakeDcp(int lines)
    {
        var dcp = new Dcp
        {
            TitoloItaliano = "Programma",
            Sede = "BZ/16",
            Durata = TimeSpan.FromMinutes(50),
            DataTrasmissione = new DateOnly(2026, 3, 14),
        };
        for (var i = 1; i <= lines; i++)
        {
            dcp.Lines.Add(new DcpLine
            {
                Titolo = $"Song {i}",
                Autori = [new Autore("Anna", "Rossi")],
                Durata = TimeSpan.FromSeconds(100 + i),
                Marca = "Sonoton",
            });
        }

        return dcp;
    }

    /// <summary>The grid rows (the n of <c>DataGrid1:_ctl{n}:</c>) a POST carries.</summary>
    private static int[] Rows(SentRequest post) =>
        post.Form.Select(kv => kv.Key)
            .Where(k => k.StartsWith("DataGrid1:_ctl", StringComparison.Ordinal))
            .Select(k => int.Parse(k["DataGrid1:_ctl".Length..k.IndexOf(':', "DataGrid1:_ctl".Length)], System.Globalization.CultureInfo.InvariantCulture))
            .Distinct()
            .Order()
            .ToArray();

    private static string? Title(SentRequest post, int row) => post.Get($"DataGrid1:_ctl{row}:TextBox_TitoloOpera");

    // ---- addresses and the guard against the real portal ----

    [Fact]
    public void DanaInfoEncoderMatchesKnownTokens()
    {
        Assert.Equal(Token, DanaInfoEncoder.Encode("dcpnet.intranet.rai.it"));
        Assert.Equal(".awxyCqxtGkxw", DanaInfoEncoder.Encode("www.msn.com"));
    }

    [Fact]
    public void PageUrlUsesTokenAndOverride()
    {
        // The real address format on purpose: no request is made
        Assert.Equal("https://www.intranetssl.rai.it/,DanaInfo=.addrqiyFpv21lzr7O7r0S2C+DettaglioDCP.aspx",
            new RaiPortalOptions().PageUri("DettaglioDCP").ToString());
        var o = RaiPortalOptions.FromSettings(new() { DanaInfo = "abc", BaseUrl = "https://x.test" });
        Assert.Equal("https://x.test/,DanaInfo=.abc+RicercaDCP.aspx", o.PageUri("RicercaDCP").ToString());
    }

    [Fact]
    public void ARealRequestFromATestCanNotLeaveTheMachine()
    {
        // NoNetwork's module initializer: the client's own handler (no FakePortal) would go through a dead proxy
        Assert.Equal(NoNetwork.DeadProxy, HttpClient.DefaultProxy.GetProxy(new Uri("https://www.intranetssl.rai.it/")));
    }

    [Fact]
    public async Task AClientWithoutFakeFailsWithANetworkError()
    {
        using var client = new RaiClient(new RaiPortalOptions { BaseUrl = FakePortal.BaseUrl, Timeout = TimeSpan.FromSeconds(20) });
        var e = await Assert.ThrowsAsync<RaiException>(() => client.LoginAsync(Good, Ct));
        Assert.Equal(RaiErrorKind.Network, e.Kind);
    }

    // ---- upload ----

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HappyPathUploadsFiveLinesInTwoPosts(bool realisticRedirects)
    {
        var portal = new FakePortal(realisticRedirects);
        var now = new DateTimeOffset(2026, 3, 14, 21, 5, 0, TimeSpan.FromHours(1));
        using var client = NewClient(portal, time: new FixedTime(now));
        await client.LoginAsync(Good, Ct);
        Assert.True(client.IsLoggedIn);
        Assert.Equal(FakePortal.User, client.Username);

        var reports = new Collect<UploadProgress>();
        var result = await client.UploadAsync(MakeDcp(5), reports, Ct);

        var posts = portal.FormPosts.ToList();
        Assert.Equal(2, posts.Count);
        Assert.Equal(1, portal.DcpsCreated);
        Assert.False(portal.ViewStateChainBroken);

        // POST 1: header and lines 1-4, nothing else
        Assert.Equal(FirstBlockRows, Rows(posts[0]));
        Assert.Equal("Song 1", Title(posts[0], 2));
        Assert.Equal("EV0", posts[0].Get("__EVENTVALIDATION"));

        // POST 2 goes to the saved DCP's address, with the state of the page RAI showed after POST 1
        Assert.EndsWith(portal.DraftQuery, posts[1].Uri.Query);
        Assert.Equal("EV1", posts[1].Get("__EVENTVALIDATION"));
        Assert.Equal(FakePortal.ViewState(1), posts[1].Get("__VIEWSTATE"));
        Assert.Equal(TwoBlockRows, Rows(posts[1]));
        Assert.Equal("Song 5", Title(posts[1], 6));
        Assert.Equal("Song 4", Title(posts[1], 5));

        // Lines 1-4 and every header field are sent again unchanged
        static bool Repeated(KeyValuePair<string, string> kv) => !kv.Key.StartsWith("__", StringComparison.Ordinal)
            && !kv.Key.StartsWith("DataGrid1:_ctl6:", StringComparison.Ordinal) && !kv.Key.StartsWith("DataGrid1:_ctl7:", StringComparison.Ordinal)
            && !kv.Key.StartsWith("DataGrid1:_ctl8:", StringComparison.Ordinal) && !kv.Key.StartsWith("DataGrid1:_ctl9:", StringComparison.Ordinal);
        Assert.Equal(posts[0].Form.Where(Repeated), posts[1].Form.Where(Repeated));
        Assert.Equal("17", posts[1].Get("CommandBarControl1:ImageButton_Salva.x"));
        Assert.Equal("30", posts[1].Get("CommandBarControl1:ImageButton_Salva.y"));

        // Padding rows: empty, Ruolo PP (as v1)
        foreach (var row in new[] { 7, 8, 9 })
        {
            Assert.Equal("", Title(posts[1], row));
            Assert.Equal("PP", posts[1].Get($"DataGrid1:_ctl{row}:CheckControl_Ruolo:TextBox1"));
        }

        Assert.True(result.Verified);
        Assert.Empty(result.Warnings);
        Assert.Equal(5, result.Record.LinesSaved);
        Assert.True(result.Record.Complete);
        Assert.Equal(portal.Codice, result.Record.Codice);
        Assert.Equal("Bozza", result.Record.Stato);
        Assert.Contains(portal.DraftQuery, result.Record.Url);
        Assert.Equal(now, result.Record.UploadedAt);
        Assert.NotEmpty(client.GetSessionCookies());
        Assert.Equal(
            new[] { new UploadProgress(0, 5, "Opening RAI's form"), new UploadProgress(4, 5, "Saved 4 of 5 lines"), new UploadProgress(5, 5, "Saved 5 of 5 lines") },
            reports.Items);
    }

    [Fact]
    public async Task ExpiredSessionBeforeUploadLogsInAgain()
    {
        var portal = new FakePortal();
        using var client = await LoggedIn(portal);
        portal.ExpireSession();

        var result = await client.UploadAsync(MakeDcp(2), null, Ct);

        Assert.Equal(2, portal.Logins);
        Assert.True(result.Record.Complete);
        Assert.Single(portal.FormPosts);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FormErrorOnSecondPostReportsPartialUpload(bool realisticRedirects)
    {
        var portal = new FakePortal(realisticRedirects) { RejectPost = 2 };
        using var client = await LoggedIn(portal);

        var e = await Assert.ThrowsAsync<RaiException>(() => client.UploadAsync(MakeDcp(5), null, Ct));

        Assert.Equal(RaiErrorKind.FormRejected, e.Kind);
        Assert.Equal("Titolo non valido", e.PortalMessage);
        Assert.NotNull(e.PartialUpload);
        Assert.Equal(4, e.PartialUpload!.LinesSaved);
        Assert.False(e.PartialUpload.Complete);
        Assert.EndsWith(portal.DraftQuery, e.PartialUpload.Url);
    }

    [Fact]
    public async Task FormErrorOnFirstPostIsNotPartial()
    {
        var portal = new FakePortal { RejectPost = 1 };
        using var client = await LoggedIn(portal);
        var e = await Assert.ThrowsAsync<RaiException>(() => client.UploadAsync(MakeDcp(2), null, Ct));
        Assert.Null(e.PartialUpload);
    }

    public enum Failure
    {
        /// <summary>500 with ASP.NET's error page.</summary>
        ServerError,

        /// <summary>200, but a page of the VPN instead of RAI's form.</summary>
        NotTheForm,
        RedirectLoop,
        SessionExpired,
        Timeout,
    }

    public static TheoryData<Failure, int> Failures()
    {
        var data = new TheoryData<Failure, int>();
        foreach (var failure in Enum.GetValues<Failure>())
        {
            data.Add(failure, 1);
            data.Add(failure, 2);
        }

        return data;
    }

    /// <summary>
    /// A save that fails in any way counts nothing: after the first POST there is no partial upload (no DCP
    /// was made), after the second (the last) the record has the 4 lines of the first and the DCP's address,
    /// and uploading again continues that DCP instead of creating another.
    /// </summary>
    [Theory]
    [MemberData(nameof(Failures))]
    public async Task AFailedSaveIsNeverCountedAsSaved(Failure failure, int post)
    {
        var portal = new FakePortal();
        switch (failure)
        {
            case Failure.ServerError:
                portal.FailPost(post, HttpStatusCode.InternalServerError);
                break;
            case Failure.NotTheForm:
                portal.NonFormPageOnPost(post);
                break;
            case Failure.RedirectLoop:
                portal.RedirectLoopOnPost(post);
                break;
            case Failure.SessionExpired:
                portal.ExpireSessionBeforePost(post);
                break;
            case Failure.Timeout:
                portal.DelayPost(post, TimeSpan.FromMinutes(1));
                break;
        }

        using var client = await LoggedIn(portal, TimeSpan.FromMilliseconds(500));
        var dcp = MakeDcp(5);

        var e = await Assert.ThrowsAsync<RaiException>(() => client.UploadAsync(dcp, null, Ct));

        Assert.Equal(failure switch
        {
            Failure.SessionExpired => RaiErrorKind.SessionExpired,
            Failure.Timeout => RaiErrorKind.Network,
            _ => RaiErrorKind.UnexpectedPage,
        }, e.Kind);
        if (post == 1)
        {
            Assert.Null(e.PartialUpload);
            Assert.Equal(0, portal.DcpsCreated);
        }
        else
        {
            Assert.NotNull(e.PartialUpload);
            Assert.Equal(4, e.PartialUpload!.LinesSaved);
            Assert.False(e.PartialUpload.Complete);
            Assert.Contains(portal.DraftQuery, e.PartialUpload.Url);
        }

        // The app keeps the record; the next upload completes the one DCP
        dcp.Upload = e.PartialUpload;
        var result = await client.UploadAsync(dcp, null, Ct);
        Assert.True(result.Record.Complete);
        Assert.Equal(1, portal.DcpsCreated);
    }

    [Fact]
    public async Task MissingViewStateIsUnexpectedPage()
    {
        var portal = new FakePortal { OmitViewState = true };
        using var client = await LoggedIn(portal);

        var e = await Assert.ThrowsAsync<RaiException>(() => client.UploadAsync(MakeDcp(5), null, Ct));

        Assert.Equal(RaiErrorKind.UnexpectedPage, e.Kind);
        Assert.Equal(4, e.PartialUpload!.LinesSaved); // the first POST had been accepted: the page showed the DCP's code
    }

    [Fact]
    public async Task CancelAfterRaiSavedABatchKeepsTheRecord()
    {
        var portal = new FakePortal();
        using var client = await LoggedIn(portal);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        portal.OnPost(2, cts.Cancel); // RAI has saved POST 2 too, but its answer never arrives
        var dcp = MakeDcp(9);

        var e = await Assert.ThrowsAsync<RaiException>(() => client.UploadAsync(dcp, null, cts.Token));

        Assert.Equal(RaiErrorKind.Cancelled, e.Kind);
        Assert.IsAssignableFrom<OperationCanceledException>(e.InnerException);
        Assert.NotNull(e.PartialUpload);
        Assert.Equal(4, e.PartialUpload!.LinesSaved); // confirmed: at least 4
        Assert.False(e.PartialUpload.Complete);
        Assert.Contains(portal.DraftQuery, e.PartialUpload.Url);
        Assert.Equal(portal.Codice, e.PartialUpload.Codice);
        Assert.Equal(2, portal.FormPosts.Count());

        // Uploading again continues the DCP and saves the uncertain block again
        dcp.Upload = e.PartialUpload;
        var before = portal.FormPosts.Count();
        var result = await client.UploadAsync(dcp, null, Ct);
        Assert.Equal(1, portal.DcpsCreated);
        Assert.True(result.Record.Complete);
        Assert.Equal("Song 5", Title(portal.FormPosts.Skip(before).First(), 6));
    }

    [Fact]
    public async Task CancelBeforeRaiConfirmedAnythingIsAPlainCancellation()
    {
        var portal = new FakePortal();
        using var client = await LoggedIn(portal);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        portal.OnPost(1, cts.Cancel);

        var e = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.UploadAsync(MakeDcp(5), null, cts.Token));

        Assert.IsNotType<RaiException>(e);
        // The known limit (doc/rai-dcp-upload.md): the cancelled first POST may still have created the DCP at RAI
        Assert.Equal(1, portal.DcpsCreated);
    }

    [Fact]
    public async Task UploadWithoutLoginIsRefused()
    {
        using var client = NewClient(new FakePortal());
        var e = await Assert.ThrowsAsync<RaiException>(() => client.UploadAsync(MakeDcp(1), null, Ct));
        Assert.Equal(RaiErrorKind.SessionExpired, e.Kind);
    }

    [Fact]
    public async Task NetworkFailureBecomesNetworkError()
    {
        using var client = new RaiClient(new RaiPortalOptions { BaseUrl = FakePortal.BaseUrl }, new ThrowingHandler());
        var e = await Assert.ThrowsAsync<RaiException>(() => client.LoginAsync(Good, Ct));
        Assert.Equal(RaiErrorKind.Network, e.Kind);
    }

    [Fact]
    public async Task ChangedFormStopsBeforeAnythingIsSent()
    {
        var portal = new FakePortal { DropField = "TextBox_TitoloIta" };
        using var client = await LoggedIn(portal);

        var e = await Assert.ThrowsAsync<RaiException>(() => client.UploadAsync(MakeDcp(5), null, Ct));

        Assert.Equal(RaiException.FormChanged, e.Code);
        Assert.Contains("TextBox_TitoloIta", e.Message);
        Assert.Empty(portal.FormPosts);
        Assert.Null(e.PartialUpload);
    }

    [Fact]
    public async Task TheFakePortalRefusesAPostWithStaleState()
    {
        // Every other test relies on this: a POST that doesn't carry the last page's ASP.NET state fails like on RAI
        var portal = new FakePortal();
        using var http = new HttpMessageInvoker(portal);
        using var login = new HttpRequestMessage(HttpMethod.Post, FakePortal.BaseUrl + "/dana-na/auth/url_56/login.cgi")
        {
            Content = new StringContent($"username={FakePortal.User}&password={WebUtility.UrlEncode(FakePortal.Password)}"),
        };
        using var loginAnswer = await http.SendAsync(login, Ct);
        var dsid = loginAnswer.Headers.GetValues("Set-Cookie").First(c => c.StartsWith("DSID=", StringComparison.Ordinal)).Split(';')[0];
        var form = new Uri(FakePortal.BaseUrl + "/," + "DanaInfo=" + Token + "+DettaglioDCP.aspx");
        using var get = new HttpRequestMessage(HttpMethod.Get, form);
        get.Headers.Add("Cookie", dsid);
        using var page = await http.SendAsync(get, Ct);
        using var post = new HttpRequestMessage(HttpMethod.Post, form) { Content = new StringContent("__VIEWSTATE=stale&__EVENTVALIDATION=EV0&__VIEWSTATEGENERATOR=GEN") };
        post.Headers.Add("Cookie", dsid);

        using var answer = await http.SendAsync(post, Ct);

        Assert.Equal(HttpStatusCode.InternalServerError, answer.StatusCode);
        Assert.True(portal.ViewStateChainBroken);
        Assert.Equal(0, portal.DcpsCreated);
    }

    // ---- resume ----

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UploadAfterPartialUploadContinuesTheSameDcp(bool realisticRedirects)
    {
        var portal = new FakePortal(realisticRedirects) { RejectPost = 2 };
        using var client = await LoggedIn(portal);
        var dcp = MakeDcp(9);
        var e = await Assert.ThrowsAsync<RaiException>(() => client.UploadAsync(dcp, null, Ct));
        dcp.Upload = e.PartialUpload;
        Assert.Equal(portal.Codice, dcp.Upload!.Codice);
        Assert.Equal("Bozza", dcp.Upload.Stato);
        var before = portal.Requests.Count;

        // The user corrects a line that was already saved, then uploads again
        dcp.Lines[1].Titolo = "Song 2 corrected";
        var result = await client.UploadAsync(dcp, null, Ct);

        var resumed = portal.Requests.Skip(before).ToList();
        Assert.Equal(HttpMethod.Get, resumed[0].Method);
        Assert.EndsWith(portal.DraftQuery, resumed[0].Uri.Query); // opens the draft, not a new form
        Assert.All(resumed, r => Assert.Contains(portal.DraftQuery, r.Uri.Query));
        var posts = resumed.Where(r => r.Method == HttpMethod.Post).ToList();
        Assert.Equal(2, posts.Count); // lines 5-8, then 9
        Assert.Equal("Song 2 corrected", Title(posts[0], 3));
        Assert.Equal("Song 8", Title(posts[0], 9));
        Assert.Equal("Song 9", Title(posts[1], 10));
        Assert.False(portal.ViewStateChainBroken);
        Assert.Equal(1, portal.DcpsCreated);
        Assert.True(result.Record.Complete);
        Assert.Equal(9, result.Record.LinesSaved);
        Assert.Equal(portal.Codice, result.Record.Codice);
        Assert.True(result.Verified);
    }

    /// <summary>
    /// The app saves the DCP right after an upload (<see cref="SavePlan.AfterUpload"/>): what is read back from the file
    /// after a restart continues the partial DCP at RAI, and after the complete upload it warns before a second one.
    /// </summary>
    [Fact]
    public async Task UploadRecordSavedAfterTheUploadPreventsASecondDcpAfterARestart()
    {
        using var folder = new TempFolder();
        var library = new DcpLibrary(folder.Path);
        var portal = new FakePortal { RejectPost = 2 };
        var dcp = MakeDcp(9);
        dcp.Puntata = 12;
        using (var client = await LoggedIn(portal))
        {
            dcp.Upload = (await Assert.ThrowsAsync<RaiException>(() => client.UploadAsync(dcp, null, Ct))).PartialUpload;
        }

        // A DCP that was never saved goes into the library, as Speichern would put it
        var plan = SavePlan.AfterUpload(null, library, dcp)!;
        Assert.Equal(SaveKind.NewInLibrary, plan.Kind);
        DcpFile.Save(plan.Path!, dcp);

        // After a restart: the record comes from the file, and the upload continues the draft instead of a new DCP
        var reopened = DcpFile.Load(plan.Path!).Dcp;
        Assert.Equal(4, reopened.Upload!.LinesSaved);
        var before = portal.Requests.Count;
        portal.RejectPost = 0;
        using (var client = await LoggedIn(portal))
        {
            reopened.Upload = (await client.UploadAsync(reopened, null, Ct)).Record;
        }

        var formRequests = portal.Requests.Skip(before).Where(r => r.Uri.AbsolutePath.Contains("DettaglioDCP")).ToList();
        Assert.All(formRequests, r => Assert.Contains(portal.DraftQuery, r.Uri.Query));
        Assert.Equal(1, portal.DcpsCreated);

        // Saved again, now to its file: the next upload is recognised as a second one
        var again = SavePlan.AfterUpload(plan.Path, library, reopened)!;
        Assert.Equal(new SavePlan(SaveKind.ExistingFile, plan.Path), again);
        DcpFile.Save(again.Path!, reopened);
        var final = DcpFile.Load(plan.Path!).Dcp;
        Assert.True(final.Upload!.Complete);
        Assert.Contains(DcpValidator.Validate(final, ValidationPurpose.Upload), i => i.Code == "already-uploaded");
    }

    [Fact]
    public async Task ResumeFailsClearlyWhenTheDraftIsGone()
    {
        var portal = new FakePortal { RejectPost = 2 };
        using var client = await LoggedIn(portal);
        var dcp = MakeDcp(5);
        dcp.Upload = (await Assert.ThrowsAsync<RaiException>(() => client.UploadAsync(dcp, null, Ct))).PartialUpload;
        portal.DraftDeleted = true;
        var posts = portal.FormPosts.Count();

        var e = await Assert.ThrowsAsync<RaiException>(() => client.UploadAsync(dcp, null, Ct));

        Assert.Equal(RaiErrorKind.UnexpectedPage, e.Kind);
        Assert.Contains("not found", e.Message);
        Assert.Equal(RaiException.DraftNotFound, e.Code);
        Assert.Equal(posts, portal.FormPosts.Count()); // nothing was sent, so no second DCP
    }

    [Fact]
    public async Task AServerErrorOnOpeningTheDraftIsNotADeletedDraft()
    {
        // "Draft not found" advises to forget the earlier upload, which leads to a second DCP: a 500 must not say that
        var portal = new FakePortal { RejectPost = 2 };
        using var client = await LoggedIn(portal);
        var dcp = MakeDcp(5);
        dcp.Upload = (await Assert.ThrowsAsync<RaiException>(() => client.UploadAsync(dcp, null, Ct))).PartialUpload;
        portal.FailFormGet = HttpStatusCode.ServiceUnavailable;
        var posts = portal.FormPosts.Count();

        var e = await Assert.ThrowsAsync<RaiException>(() => client.UploadAsync(dcp, null, Ct));

        Assert.Equal(RaiErrorKind.UnexpectedPage, e.Kind);
        Assert.NotEqual(RaiException.DraftNotFound, e.Code);
        Assert.Contains("503", e.Message);
        Assert.Null(e.PartialUpload); // the app keeps the record it has
        Assert.Equal(posts, portal.FormPosts.Count());
    }

    /// <summary>
    /// The record says how many lines RAI has; the upload restarts at the block that holds the first line
    /// not counted. Every POST carries all lines, so lines sent again are saved again.
    /// </summary>
    [Theory]
    [InlineData(3, 3, 2)] // less than a block: from line 1, but on the draft
    [InlineData(4, 2, 6)]
    [InlineData(6, 2, 6)] // not a multiple of the block: the block with line 5 is sent again
    public async Task ResumeStartsAtTheBlockOfTheFirstLineNotSaved(int linesSaved, int expectedPosts, int firstNewRow)
    {
        var portal = new FakePortal { RejectPost = 2 };
        using var client = await LoggedIn(portal);
        var dcp = MakeDcp(9);
        dcp.Upload = (await Assert.ThrowsAsync<RaiException>(() => client.UploadAsync(dcp, null, Ct))).PartialUpload;
        dcp.Upload!.LinesSaved = linesSaved;
        var before = portal.FormPosts.Count();

        var result = await client.UploadAsync(dcp, null, Ct);

        var posts = portal.FormPosts.Skip(before).ToList();
        Assert.Equal(expectedPosts, posts.Count);
        Assert.All(posts, p => Assert.Contains(portal.DraftQuery, p.Uri.Query));
        Assert.Equal($"Song {firstNewRow - 1}", Title(posts[0], firstNewRow));
        Assert.Equal(firstNewRow + 3, Rows(posts[0]).Max());
        Assert.Equal(1, portal.DcpsCreated);
        Assert.Equal(9, result.Record.LinesSaved);
    }

    /// <summary>
    /// The user deleted lines after a partial upload, so RAI has more rows than the DCP. The last block is sent
    /// padded with empty rows, and nothing beyond it. Whether RAI then deletes the rows it saved beyond the
    /// DCP is not known (doc/rai-dcp-upload.md, open questions); this pins what is sent.
    /// </summary>
    [Fact]
    public async Task ResumeAfterLinesWereDeletedSendsTheLastBlockPadded()
    {
        var portal = new FakePortal { RejectPost = 3 };
        using var client = await LoggedIn(portal);
        var dcp = MakeDcp(9);
        dcp.Upload = (await Assert.ThrowsAsync<RaiException>(() => client.UploadAsync(dcp, null, Ct))).PartialUpload;
        Assert.Equal(8, dcp.Upload!.LinesSaved);
        dcp.Lines.RemoveRange(5, 4); // 5 lines left
        var before = portal.FormPosts.Count();

        var result = await client.UploadAsync(dcp, null, Ct);

        var post = Assert.Single(portal.FormPosts.Skip(before));
        Assert.Equal(TwoBlockRows, Rows(post));
        Assert.Equal("Song 5", Title(post, 6));
        foreach (var row in new[] { 7, 8, 9 })
        {
            Assert.Equal("", Title(post, row));
            Assert.Equal("PP", post.Get($"DataGrid1:_ctl{row}:CheckControl_Ruolo:TextBox1"));
            Assert.Equal("", post.Get($"DataGrid1:_ctl{row}:CheckControl_GenereSIAE:TextBox1"));
            Assert.Equal("1#%#", post.Get($"DataGrid1:_ctl{row}:AuthorsControl_AutoriOpera:HiddenText"));
            Assert.Equal("00", post.Get($"DataGrid1:_ctl{row}:TimeControl_Durata:ss"));
        }

        Assert.True(result.Record.Complete);
        Assert.Equal(5, result.Record.LinesSaved);
        Assert.Equal(1, portal.DcpsCreated);
    }

    [Fact]
    public async Task ARecordWithNothingSavedStartsANewDcp()
    {
        var portal = new FakePortal();
        using var client = await LoggedIn(portal);
        var dcp = MakeDcp(2);
        dcp.Upload = new UploadRecord { Url = $"{FakePortal.BaseUrl}/,DanaInfo={Token}+DettaglioDCP.aspx?codice_dcp=7", LinesSaved = 0, Complete = false };
        var before = portal.Requests.Count;

        var result = await client.UploadAsync(dcp, null, Ct);

        Assert.DoesNotContain("codice_dcp", portal.Requests[before].Uri.Query);
        Assert.Equal(1, portal.DcpsCreated);
        Assert.True(result.Record.Complete);
    }

    /// <summary>
    /// A partial record must lead back to its DCP, or nowhere: an address that isn't a DCP of RAI's form on this
    /// portal is refused before anything is sent. Neither a second DCP is created (item 65: the record has no
    /// DCP number), nor is the form posted anywhere else (the address comes from a .dcp file).
    /// </summary>
    [Theory]
    [InlineData("https://portal.invalid/,DanaInfo=" + Token + "+DettaglioDCP.aspx")] // no DCP number
    [InlineData("https://portal.invalid/,DanaInfo=" + Token + "+DettaglioDCP.aspx?codice_dcp=")]
    [InlineData("https://evil.example/,DanaInfo=" + Token + "+DettaglioDCP.aspx?codice_dcp=7")]
    [InlineData("http://portal.invalid/,DanaInfo=" + Token + "+DettaglioDCP.aspx?codice_dcp=7")]
    [InlineData("https://portal.invalid:8443/,DanaInfo=" + Token + "+DettaglioDCP.aspx?codice_dcp=7")]
    [InlineData("https://evil.example@portal.invalid/,DanaInfo=" + Token + "+DettaglioDCP.aspx?codice_dcp=7")]
    [InlineData("https://portal.invalid/,DanaInfo=" + Token + "+DettaglioDCP.aspx?codice_dcp=7%40evil.example")]
    [InlineData("https://portal.invalid/,DanaInfo=evil.intranet.example+DettaglioDCP.aspx?codice_dcp=7")] // another host behind the VPN
    [InlineData("https://portal.invalid/,DanaInfo=" + Token + "+EliminaDCP.aspx?codice_dcp=7")]
    [InlineData("/,DanaInfo=" + Token + "+DettaglioDCP.aspx?codice_dcp=7")]
    [InlineData("")]
    public async Task APartialRecordThatDoesNotLeadToItsDcpIsRefused(string url)
    {
        var portal = new FakePortal();
        using var client = await LoggedIn(portal);
        var dcp = MakeDcp(2);
        dcp.Upload = new UploadRecord { Url = url, LinesSaved = 4, Complete = false };
        var before = portal.Requests.Count;

        var e = await Assert.ThrowsAsync<RaiException>(() => client.UploadAsync(dcp, null, Ct));

        Assert.Equal(RaiException.DraftNotFound, e.Code);
        Assert.Null(e.PartialUpload);
        Assert.Equal(before, portal.Requests.Count);
        Assert.All(portal.Requests, r => Assert.Equal("portal.invalid", r.Uri.Host));
    }

    [Theory]
    [InlineData("https://portal.invalid/,DanaInfo=" + Token + "+DettaglioDCP.aspx?codice_dcp=7")]
    [InlineData("https://portal.invalid/,DanaInfo=dcpnet.intranet.rai.it+DettaglioDCP.aspx?codice_dcp=178811100")] // as RAI redirects
    [InlineData("https://PORTAL.invalid/,DanaInfo=dcpnet.intranet.rai.it,SSL+DettaglioDCP.aspx?x=1&codice_dcp=178811100")]
    public void AddressesOfADcpInRaisFormAreResumed(string url)
    {
        using var client = NewClient(new FakePortal());
        Assert.True(client.IsDraftAddress(new Uri(url)));
    }

    // ---- login ----

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WrongPasswordIsReported(bool realisticRedirects)
    {
        using var client = NewClient(new FakePortal(realisticRedirects));
        var e = await Assert.ThrowsAsync<RaiException>(() => client.LoginAsync(new(FakePortal.User, "nope"), Ct));
        Assert.Equal(RaiErrorKind.InvalidCredentials, e.Kind);
        Assert.False(client.IsLoggedIn);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MaxSessionsPageIsConfirmed(bool realisticRedirects)
    {
        var portal = new FakePortal(realisticRedirects) { Mode = FakePortal.LoginMode.MaxSessions };
        using var client = NewClient(portal);
        await client.LoginAsync(Good, Ct);
        Assert.True(client.IsLoggedIn);
        var closing = Assert.Single(portal.Requests, r => r.Get("btnContinue") is not null);
        Assert.Equal(FakePortal.SessionToClose, closing.Get("postfixSID"));
        Assert.Equal(FakePortal.FormToken, closing.Get("FormDataStr"));
    }

    [Fact]
    public async Task SessionsThatStayOpenAfterClosingAreReported()
    {
        using var client = NewClient(new FakePortal { Mode = FakePortal.LoginMode.MaxSessionsStuck });
        var e = await Assert.ThrowsAsync<RaiException>(() => client.LoginAsync(Good, Ct));
        Assert.Equal(RaiException.TooManySessions, e.Code);
        Assert.Contains("still", e.Message);
        Assert.False(client.IsLoggedIn);
    }

    [Fact]
    public async Task AChangedSessionsPageIsReportedWithoutClosingAnything()
    {
        var portal = new FakePortal { Mode = FakePortal.LoginMode.MaxSessionsPageChanged };
        using var client = NewClient(portal);
        var e = await Assert.ThrowsAsync<RaiException>(() => client.LoginAsync(Good, Ct));
        Assert.Equal(RaiErrorKind.UnexpectedPage, e.Kind);
        Assert.Equal(RaiException.TooManySessions, e.Code);
        Assert.DoesNotContain(portal.Requests, r => r.Get("btnContinue") is not null);
    }

    [Theory]
    [InlineData(FakePortal.LoginMode.TwoFactor)]
    [InlineData(FakePortal.LoginMode.HostChecker)]
    public async Task InteractiveLoginIsRecognised(FakePortal.LoginMode mode)
    {
        using var client = NewClient(new FakePortal { Mode = mode });
        var e = await Assert.ThrowsAsync<RaiException>(() => client.LoginAsync(Good, Ct));
        Assert.Equal(RaiErrorKind.InteractiveLoginRequired, e.Kind);
        Assert.False(client.IsLoggedIn);
    }

    [Fact]
    public async Task ASessionCookieWinsOverAnInteractiveLookingPage()
    {
        using var client = NewClient(new FakePortal { Mode = FakePortal.LoginMode.SessionWithInteractivePage });
        await client.LoginAsync(Good, Ct);
        Assert.True(client.IsLoggedIn);
    }

    [Fact]
    public async Task ALoginWithoutSessionOnAnOrdinaryPageIsUnexpected()
    {
        using var client = NewClient(new FakePortal { Mode = FakePortal.LoginMode.NoSession });
        var e = await Assert.ThrowsAsync<RaiException>(() => client.LoginAsync(Good, Ct));
        Assert.Equal(RaiErrorKind.UnexpectedPage, e.Kind);
        Assert.False(client.IsLoggedIn);
    }

    [Fact]
    public async Task LoggingInAgainWithTheSameCredentialsSendsNothing()
    {
        var portal = new FakePortal();
        using var client = await LoggedIn(portal);
        var before = portal.Requests.Count;

        await client.LoginAsync(new RaiCredentials(FakePortal.User, FakePortal.Password), Ct);

        Assert.Equal(before, portal.Requests.Count);
        Assert.Equal(1, portal.Logins);
    }

    [Fact]
    public async Task OtherCredentialsReplaceTheSession()
    {
        var portal = new FakePortal();
        using var client = await LoggedIn(portal);
        var firstSession = client.GetSessionCookies().Single(c => c.Name == "DSID").Value;

        await client.LoginAsync(new RaiCredentials(FakePortal.OtherUser, FakePortal.OtherPassword), Ct);

        Assert.Equal(2, portal.Logins);
        Assert.Equal(FakePortal.OtherUser, client.Username);
        Assert.NotEqual(firstSession, client.GetSessionCookies().Single(c => c.Name == "DSID").Value);

        // Refused credentials leave no session behind, not even the earlier one
        await Assert.ThrowsAsync<RaiException>(() => client.LoginAsync(new RaiCredentials(FakePortal.User, "nope"), Ct));
        Assert.False(client.IsLoggedIn);
        Assert.Null(client.Username);
        Assert.Empty(client.GetSessionCookies());
    }

    [Fact]
    public async Task LogoutEndsTheSessionEvenWhenThePortalCantBeReached()
    {
        var portal = new FakePortal { FailLogout = true };
        using var client = await LoggedIn(portal);

        await client.LogoutAsync(Ct);

        Assert.Contains(portal.Requests, r => r.Uri.AbsolutePath.EndsWith("/logout.cgi", StringComparison.Ordinal));
        Assert.False(client.IsLoggedIn);
        Assert.Null(client.Username);
        Assert.Empty(client.GetSessionCookies());
    }

    // ---- preview and diagnostics ----

    [Fact]
    public void DescribeUploadListsEveryPostWithoutNetwork()
    {
        var portal = new FakePortal();
        using var client = NewClient(portal);
        var text = client.DescribeUpload(MakeDcp(5));
        Assert.Contains("POST 1 of 2", text);
        Assert.Contains("POST 2 of 2", text);
        Assert.Contains("Textbox_Committente = BZ/16", text);
        Assert.DoesNotContain("can't be uploaded", text);
        Assert.Empty(portal.Requests);
    }

    [Fact]
    public void DescribeUploadSaysWhyADcpCantBeUploaded()
    {
        using var client = NewClient(new FakePortal());
        Assert.Contains("can't be uploaded: The DCP has no lines.", client.DescribeUpload(MakeDcp(0)));
        var unknownSede = MakeDcp(2);
        unknownSede.Sede = "XX/99";
        var text = client.DescribeUpload(unknownSede);
        Assert.Contains("can't be uploaded: Unknown Sede 'XX/99'", text);
        Assert.DoesNotContain("POST 1", text);
    }

    [Fact]
    public async Task DiagnosticsZipHasNoPasswordCookieOrName()
    {
        var portal = new FakePortal { Mode = FakePortal.LoginMode.MaxSessions };
        using var client = await LoggedIn(portal);
        await client.UploadAsync(MakeDcp(5), null, Ct);

        using var dir = new TempFolder();
        var path = await client.SaveDiagnosticsAsync(dir.Path, Ct);
        using var zip = ZipFile.OpenRead(path);
        var all = new StringBuilder();
        foreach (var entry in zip.Entries)
        {
            using var r = new StreamReader(entry.Open());
            all.AppendLine(await r.ReadToEndAsync(Ct));
        }

        var text = all.ToString();
        Assert.True(zip.Entries.Count > 4);
        Assert.DoesNotContain(FakePortal.Password, text);
        Assert.DoesNotContain(FakePortal.User, text);
        Assert.DoesNotContain("dsid-secret", text);
        Assert.DoesNotContain(FakePortal.AssertionCookie, text);
        Assert.DoesNotContain(FakePortal.FormToken, text);
        Assert.DoesNotContain(FakePortal.ViewState(0), text);
        Assert.DoesNotContain(FakePortal.ShownUserName, text); // RAI's page shows the user: Redactor.People
        Assert.Contains("[person]", text);
        Assert.Contains("Set-Cookie: DSID=[REDACTED]", text); // the name stays, the value and its attributes go
        Assert.DoesNotContain("secure", text);
        Assert.Contains("[REDACTED]", text);

        // ... but not more: plain cookie values ("url_56", "true") don't wipe the same text elsewhere
        Assert.Contains("TextBox_TitoloOpera = Song 1", text);
        Assert.Contains("/dana-na/auth/url_56/login.cgi", text);
        Assert.Contains("Hidden_Info = true#false", text);
    }

    [Fact]
    public void SessionTokensInAddressesAreRedacted()
    {
        var redactor = new Redactor();
        Assert.Equal("https://h.invalid/x?DSID=[REDACTED]&p=1", redactor.Text("https://h.invalid/x?DSID=0123456789abcdef&p=1"));
        Assert.Equal("DSID=[REDACTED]", redactor.Header("Set-Cookie", "DSID=0123456789abcdef; path=/; secure"));
    }

    private sealed class ThrowingHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new HttpRequestException("no route to host");
    }

    /// <summary>Collects reports on the calling thread, unlike <see cref="Progress{T}"/>, which posts them to the thread pool.</summary>
    private sealed class Collect<T> : IProgress<T>
    {
        public List<T> Items { get; } = [];

        public void Report(T value) => Items.Add(value);
    }

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now.ToUniversalTime();

        public override TimeZoneInfo LocalTimeZone { get; } = TimeZoneInfo.CreateCustomTimeZone("test", now.Offset, "test", "test");
    }
}
