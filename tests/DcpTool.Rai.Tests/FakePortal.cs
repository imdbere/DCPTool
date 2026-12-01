using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using HtmlAgilityPack;

namespace DcpTool.Rai.Tests;

public sealed record SentRequest(HttpMethod Method, Uri Uri, List<KeyValuePair<string, string>> Form, string? Cookie)
{
    public string? Get(string key) => Form.FirstOrDefault(kv => kv.Key == key).Value;
}

/// <summary>
/// A scripted stand-in for the RAI portal (Pulse login + the DCP form). No network is involved:
/// <see cref="RaiClient"/> gets this as its HttpMessageHandler. It acts like RAI where tests depend on it:
/// a POST to the empty form creates a new DCP (<see cref="DcpsCreated"/>), a POST to a DCP's address saves
/// into that DCP, and a POST whose ASP.NET state doesn't come from the last page served fails with 500.
/// </summary>
public sealed class FakePortal : HttpMessageHandler
{
    /// <summary>The address tests give the client. ".invalid" never resolves, so nothing can reach a real host.</summary>
    public const string BaseUrl = "https://portal.invalid";

    public const string User = "mario.rossi";
    public const string Password = "pa$$w0rd!";
    public const string OtherUser = "anna.bianchi";
    public const string OtherPassword = "zweites-Pa55";
    public const string FormToken = "FDS-secret-token";
    public const string SessionToClose = "SID-1";

    /// <summary>Cookie values the diagnostics must never show.</summary>
    public const string AssertionCookie = "assert-ref-secret-77";

    /// <summary>The logged-in user's name, which RAI's form shows in its header.</summary>
    public const string ShownUserName = "Giulia Verdi";

    /// <summary>RAI's DCP server, as RAI's own redirects name it in the portal path.</summary>
    public const string BackendHost = "dcpnet.intranet.rai.it";

    /// <summary>What ASP.NET answers to an unhandled exception, e.g. a view state that doesn't fit.</summary>
    public const string AspNetErrorPage =
        "<html><head><title>Runtime Error</title></head><body><h1>Server Error in '/' Application.</h1>"
        + "<h2><i>Runtime Error</i></h2></body></html>";

    private const string Generator = "GEN";

    public enum LoginMode
    {
        Ok,
        MaxSessions,

        /// <summary>Still too many sessions after closing one.</summary>
        MaxSessionsStuck,

        /// <summary>The too-many-sessions page without the fields needed to close a session.</summary>
        MaxSessionsPageChanged,
        TwoFactor,
        HostChecker,

        /// <summary>A session cookie, but the landing page also has a second-factor form.</summary>
        SessionWithInteractivePage,

        /// <summary>The login ends on an ordinary page without a session cookie.</summary>
        NoSession,
    }

    private readonly Dictionary<string, string> _users = new(StringComparer.Ordinal) { [User] = Password, [OtherUser] = OtherPassword };
    private readonly Dictionary<string, List<string>> _drafts = new(StringComparer.Ordinal);
    private readonly Dictionary<int, HttpResponseMessage> _failPosts = [];
    private readonly HashSet<int> _nonFormPosts = [];
    private readonly HashSet<int> _expireBeforePosts = [];
    private readonly HashSet<int> _loopPosts = [];
    private readonly Dictionary<int, TimeSpan> _delays = [];
    private readonly Dictionary<int, Action> _onPost = [];

    private string? _dsid;
    private int _dsidCounter;
    private int _posts;
    private int _pagesServed;
    private bool _sessionsClosed;
    private bool _lastFormRequestWasPost;
    private (string ViewState, string EventValidation)? _expected;

    /// <param name="realisticRedirects">
    /// Answer like the real portal did in the diagnostics of 2026-11-16: login failures and the too-many-sessions
    /// page come as 302 to welcome.cgi; the first save after opening a form answers 302 to
    /// <c>/,DanaInfo=dcpnet.intranet.rai.it+DettaglioDCP.aspx?codice_dcp=178811100</c>, a save after a save
    /// answers 200 directly. Without it every save answers 302 to the same address plus <c>?codice_dcp=7</c>.
    /// </param>
    /// <param name="realPages">Serve RAI's real form pages (Fixtures/real) instead of pages built from the mapper's fields.</param>
    public FakePortal(bool realisticRedirects = false, bool realPages = false)
    {
        RealisticRedirects = realisticRedirects;
        RealPages = realPages;
    }

    public bool RealisticRedirects { get; }
    public bool RealPages { get; }

    public LoginMode Mode { get; set; }

    /// <summary>1-based number of the form POST that answers with an error message. 0 = never.</summary>
    public int RejectPost { get; set; }

    /// <summary>Answer form POSTs with a page that has no __VIEWSTATE.</summary>
    public bool OmitViewState { get; set; }

    /// <summary>The saved DCPs are gone, as after deleting them in RAI: their address shows the empty form.</summary>
    public bool DraftDeleted { get; set; }

    /// <summary>A field the form leaves out, as if RAI had renamed it.</summary>
    public string? DropField { get; set; }

    /// <summary>GETs of the DCP form answer with this status and an error page.</summary>
    public HttpStatusCode? FailFormGet { get; set; }

    /// <summary>The logout request fails as if the network were down.</summary>
    public bool FailLogout { get; set; }

    public List<SentRequest> Requests { get; } = [];
    public bool ViewStateChainBroken { get; private set; }
    public int Logins { get; private set; }

    /// <summary>DCPs that exist at "RAI": every save on the empty form creates one.</summary>
    public int DcpsCreated => _drafts.Count;

    public IEnumerable<SentRequest> FormPosts => Requests.Where(r => r.Method == HttpMethod.Post && r.Uri.AbsolutePath.Contains("DettaglioDCP"));

    /// <summary>The query of the first DCP's address, e.g. "codice_dcp=7".</summary>
    public string DraftQuery => "codice_dcp=" + CodeOf(0).Query;

    /// <summary>The first DCP's code as RAI's page shows it, e.g. "7-00".</summary>
    public string Codice => CodeOf(0).Label;

    /// <summary>POST number <paramref name="n"/> (1-based) answers with this status and body and saves nothing.</summary>
    public void FailPost(int n, HttpStatusCode status, string body = AspNetErrorPage) =>
        _failPosts[n] = new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "text/html") };

    /// <summary>POST number <paramref name="n"/> answers 200 with a page of the VPN instead of RAI's form, and saves nothing.</summary>
    public void NonFormPageOnPost(int n) => _nonFormPosts.Add(n);

    /// <summary>The session expires just before POST number <paramref name="n"/> arrives.</summary>
    public void ExpireSessionBeforePost(int n) => _expireBeforePosts.Add(n);

    /// <summary>POST number <paramref name="n"/> takes this long before RAI looks at it.</summary>
    public void DelayPost(int n, TimeSpan delay) => _delays[n] = delay;

    /// <summary>
    /// Runs <paramref name="action"/> once RAI has saved POST number <paramref name="n"/>, before the answer is sent.
    /// If the request was cancelled by then, the answer never arrives: like a cancel while the request is in flight.
    /// </summary>
    public void OnPost(int n, Action action) => _onPost[n] = action;

    /// <summary>POST number <paramref name="n"/> answers with a redirect that redirects forever.</summary>
    public void RedirectLoopOnPost(int n) => _loopPosts.Add(n);

    /// <summary>The portal forgets the session, as after a timeout.</summary>
    public void ExpireSession() => _dsid = null;

    public static string ViewState(int n) => "vs" + n.ToString(CultureInfo.InvariantCulture) + new string('x', 300);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var uri = request.RequestUri!;
        var form = new List<KeyValuePair<string, string>>();
        if (request.Content is not null)
        {
            foreach (var pair in (await request.Content.ReadAsStringAsync(cancellationToken)).Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var eq = pair.IndexOf('=');
                form.Add(new(WebUtility.UrlDecode(pair[..eq]), WebUtility.UrlDecode(pair[(eq + 1)..])));
            }
        }

        request.Headers.TryGetValues("Cookie", out var cookies);
        var cookie = cookies?.FirstOrDefault();
        Requests.Add(new SentRequest(request.Method, uri, form, cookie));
        string? Field(string k) => form.FirstOrDefault(kv => kv.Key == k).Value;

        var path = uri.AbsolutePath;
        if (path.EndsWith("/login.cgi", StringComparison.Ordinal))
        {
            return Login(Field);
        }

        if (path.EndsWith("/welcome.cgi", StringComparison.Ordinal))
        {
            return Welcome(WebUtility.UrlDecode(uri.Query));
        }

        if (path.EndsWith("/logout.cgi", StringComparison.Ordinal))
        {
            if (FailLogout)
            {
                throw new HttpRequestException("connection reset");
            }

            _dsid = null;
            return Html("<html>bye</html>");
        }

        if (path.EndsWith("starter.cgi", StringComparison.Ordinal) || path.StartsWith("/dana/user/", StringComparison.Ordinal))
        {
            return Html("<html><body><div id=\"root\"></div>home</body></html>");
        }

        if (path.EndsWith("/loop", StringComparison.Ordinal))
        {
            return Redirect("/loop");
        }

        if (!path.Contains("DettaglioDCP"))
        {
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        var isPost = request.Method == HttpMethod.Post;
        var n = 0;
        if (isPost)
        {
            n = ++_posts;
            if (_expireBeforePosts.Contains(n))
            {
                _dsid = null;
            }
        }

        if (_dsid is null || cookie is null || !cookie.Contains("DSID=" + _dsid))
        {
            return Redirect("/dana-na/auth/url_56/welcome.cgi?p=failed");
        }

        var code = DraftCodeIn(uri);
        if (!isPost)
        {
            _lastFormRequestWasPost = false;
            if (FailFormGet is { } failure)
            {
                return Html(AspNetErrorPage, failure);
            }

            return Html(code is not null && _drafts.TryGetValue(code, out var titles) && !DraftDeleted ? DcpPage(code, titles) : EmptyForm());
        }

        if (_delays.TryGetValue(n, out var delay))
        {
            await Task.Delay(delay, cancellationToken);
        }

        if (_failPosts.TryGetValue(n, out var failed))
        {
            return failed;
        }

        if (_nonFormPosts.Contains(n))
        {
            return Html("<html><head><title>Ivanti Connect Secure</title></head><body>Please wait while the page loads.</body></html>");
        }

        if (_loopPosts.Contains(n))
        {
            return Redirect("/loop");
        }

        // A real ASP.NET form refuses a post whose state doesn't come from the page it served
        if (_expected is not { } expected
            || Field("__VIEWSTATE") != expected.ViewState
            || Field("__EVENTVALIDATION") != expected.EventValidation
            || Field("__VIEWSTATEGENERATOR") != Generator)
        {
            ViewStateChainBroken = true;
            return Html(AspNetErrorPage, HttpStatusCode.InternalServerError);
        }

        if (RejectPost == n)
        {
            return Html("<html><form></form><table id=\"MessageBarControl1_Table1\"><tr><td> Titolo   non valido </td></tr></table></html>");
        }

        // Saved: a post to the empty form creates a DCP, a post to a DCP's address saves into it
        if (code is null || !_drafts.ContainsKey(code) || DraftDeleted)
        {
            code = CodeOf(_drafts.Count).Query;
        }

        _drafts[code] = form.Where(kv => kv.Key.EndsWith(":TextBox_TitoloOpera", StringComparison.Ordinal) && kv.Value.Length > 0).Select(kv => kv.Value).ToList();

        if (_onPost.TryGetValue(n, out var action))
        {
            action();
            cancellationToken.ThrowIfCancellationRequested();
        }

        var firstSaveOnThisPage = !_lastFormRequestWasPost;
        _lastFormRequestWasPost = true;
        if (!RealisticRedirects)
        {
            return Redirect(new Uri(uri, "?codice_dcp=" + code).ToString());
        }

        if (!firstSaveOnThisPage)
        {
            return Html(DcpPage(code, _drafts[code]));
        }

        var moved = Redirect($"/,DanaInfo={BackendHost}+DettaglioDCP.aspx?codice_dcp={code}");
        moved.Content = new StringContent("<html><head><title>Object moved</title></head><body><h2>Object moved to <a href=\"here\">here</a>.</h2></body></html>", Encoding.UTF8, "text/html");
        return moved;
    }

    /// <summary>The k-th DCP's number in its address and as RAI's page shows it.</summary>
    private (string Query, string Label) CodeOf(int k) => RealisticRedirects
        ? ((1788111 + k).ToString(CultureInfo.InvariantCulture) + "00", (1788111 + k).ToString(CultureInfo.InvariantCulture) + "-00")
        : ((7 + k).ToString(CultureInfo.InvariantCulture), (7 + k).ToString(CultureInfo.InvariantCulture) + "-00");

    private static string? DraftCodeIn(Uri uri)
    {
        var m = Regex.Match(uri.Query, @"codice_dcp=(\d+)", RegexOptions.None, TimeSpan.FromSeconds(1));
        return m.Success ? m.Groups[1].Value : null;
    }

    // ---- login ----

    private HttpResponseMessage Login(Func<string, string?> field)
    {
        if (field("btnContinue") is not null)
        {
            if (field("postfixSID") != SessionToClose || field("FormDataStr") != FormToken)
            {
                return Html("<html>bad continue</html>");
            }

            if (Mode == LoginMode.MaxSessionsStuck)
            {
                return TooManySessions();
            }

            _sessionsClosed = true;
            return Success();
        }

        if (field("username") is not { } user || !_users.TryGetValue(user, out var password) || field("password") != password)
        {
            return RealisticRedirects
                ? Redirect("/dana-na/auth/url_56/welcome.cgi?p=failed")
                : Html("<html><form name=\"frmLogin\"></form>Invalid username or password</html>");
        }

        switch (Mode)
        {
            case LoginMode.TwoFactor:
                return Html("<html><form name=\"frmTotpToken\"><input name=\"totpkey\"></form></html>");
            case LoginMode.HostChecker:
                return Html("<html><body>Host Checker is loading. Please wait...</body></html>");
            case LoginMode.NoSession:
                return Redirect("/dana/home/starter.cgi");
            case LoginMode.SessionWithInteractivePage:
                var page = Html("<html><form name=\"frmDefender\"><input name=\"password#2\"></form></html>");
                SetSessionCookies(page);
                return page;
            case LoginMode.MaxSessions or LoginMode.MaxSessionsStuck or LoginMode.MaxSessionsPageChanged when !_sessionsClosed:
                return TooManySessions();
            default:
                return Success();
        }
    }

    private HttpResponseMessage TooManySessions()
    {
        if (Mode == LoginMode.MaxSessionsPageChanged)
        {
            return Html("<html>You have reached the maximum number of open user sessions<form><table><tr><td>a session</td></tr></table></form></html>");
        }

        if (!RealisticRedirects)
        {
            return Html(UserConfirmPage());
        }

        var r = Redirect("/dana-na/auth/url_56/welcome.cgi?p=user%2Dconfirm");
        r.Headers.TryAddWithoutValidation("Set-Cookie", "id=state-cookie-0815; path=/; secure");
        return r;
    }

    private HttpResponseMessage Welcome(string query)
    {
        if (RealisticRedirects && query.Contains("p=failed", StringComparison.Ordinal))
        {
            return Html(Fixture("portal", "welcome-failed.html"));
        }

        if (RealisticRedirects && query.Contains("p=user-confirm", StringComparison.Ordinal))
        {
            return Html(UserConfirmPage());
        }

        return Html("<html><form name=\"frmLogin\" action=\"login.cgi\"><input name=\"username\"><input type=\"password\" name=\"password\"></form></html>");
    }

    private static string UserConfirmPage() =>
        Fixture("portal", "welcome-user-confirm.html").Replace("{{FormDataStr}}", FormToken, StringComparison.Ordinal).Replace("{{postfixSID}}", SessionToClose, StringComparison.Ordinal);

    private HttpResponseMessage Success()
    {
        var r = Redirect(RealisticRedirects ? "/dana/user/#" : "/dana/home/starter.cgi");
        SetSessionCookies(r);
        return r;
    }

    /// <summary>The cookies of a successful login, like the real portal's: a session, a secret reference, and plain ones.</summary>
    private void SetSessionCookies(HttpResponseMessage r)
    {
        Logins++;
        _dsid = "dsid-secret-" + ++_dsidCounter;
        r.Headers.TryAddWithoutValidation("Set-Cookie", $"DSID={_dsid}; path=/; secure");
        r.Headers.TryAddWithoutValidation("Set-Cookie", $"DSASSERTREF={AssertionCookie}; path=/; secure");
        r.Headers.TryAddWithoutValidation("Set-Cookie", "DSSIGNIN=url_56; path=/dana-na/; secure");
        r.Headers.TryAddWithoutValidation("Set-Cookie", "DSFirstAccess=1763306589; path=/; secure");
        r.Headers.TryAddWithoutValidation("Set-Cookie", "DSCheck=true; path=/; secure");
    }

    // ---- the DCP form ----

    /// <summary>Records the ASP.NET state of a page as the one the next POST must carry.</summary>
    private (string ViewState, string EventValidation) NextState()
    {
        var k = _pagesServed++;
        var state = (ViewState(k), "EV" + k.ToString(CultureInfo.InvariantCulture));
        _expected = state;
        return state;
    }

    private string EmptyForm()
    {
        var (vs, ev) = NextState();
        if (RealPages)
        {
            return RealPage("form-empty.html", vs, ev, null, []);
        }

        return $"<html><form><input type=\"hidden\" id=\"__VIEWSTATE\" name=\"__VIEWSTATE\" value=\"{vs}\">"
            + $"<input type=\"hidden\" id=\"__VIEWSTATEGENERATOR\" value=\"{Generator}\"><input type=\"hidden\" id=\"__EVENTVALIDATION\" value=\"{ev}\">"
            + "<span id=\"Label_CodiceDCP\"></span><span id=\"Label_Stato\">Nuovo</span>"
            + Fields() + TitleInputs([]) + "</form></html>";
    }

    /// <summary>The form showing a saved DCP, as RAI answers a save or opens a DCP's address.</summary>
    private string DcpPage(string code, List<string> titles)
    {
        var label = RealisticRedirects ? code[..^2] + "-" + code[^2..] : code + "-00";
        if (OmitViewState)
        {
            return $"<html><form><span id=\"Label_CodiceDCP\">{label}</span><span id=\"Label_Stato\">Bozza</span>{Fields()}{TitleInputs(titles)}</form></html>";
        }

        var (vs, ev) = NextState();
        if (RealPages)
        {
            return RealPage("form-after-first-save.html", vs, ev, label, titles);
        }

        var sb = new StringBuilder("<html><form>");
        sb.Append(CultureInfo.InvariantCulture, $"<input type=\"hidden\" id=\"__VIEWSTATE\" value=\"{vs}\">");
        sb.Append(CultureInfo.InvariantCulture, $"<input type=\"hidden\" id=\"__VIEWSTATEGENERATOR\" value=\"{Generator}\">");
        sb.Append(CultureInfo.InvariantCulture, $"<input type=\"hidden\" id=\"__EVENTVALIDATION\" value=\"{ev}\">");
        sb.Append(CultureInfo.InvariantCulture, $"<span id=\"HeaderControl1_Label_Utente\">{ShownUserName}</span>");
        sb.Append(CultureInfo.InvariantCulture, $"<span id=\"Label_CodiceDCP\">{label}</span><span id=\"Label_Stato\">Bozza</span>");
        sb.Append(Fields()).Append(TitleInputs(titles));
        sb.Append("</form></html>");
        return sb.ToString();
    }

    // Every field the upload fills in, for up to 40 lines, like RAI's form has them
    private string Fields()
    {
        var sample = new DcpTool.Core.Model.Dcp { Sede = "BZ/16", TitoloItaliano = "x" };
        for (var i = 0; i < 40; i++)
        {
            sample.Lines.Add(new DcpTool.Core.Model.DcpLine { Titolo = "x", Autori = [new("a", "b")], Durata = TimeSpan.FromSeconds(1) });
        }

        var names = DcpFormMapper.Header(sample).Concat(DcpFormMapper.Lines(sample, 0, 40)).Select(kv => kv.Key)
            .Select(n => n.EndsWith(".x", StringComparison.Ordinal) || n.EndsWith(".y", StringComparison.Ordinal) ? n[..^2] : n)
            .Where(n => n != DropField && !n.EndsWith(":TextBox_TitoloOpera", StringComparison.Ordinal))
            .Distinct();
        return string.Concat(names.Select(n => $"<input type=\"hidden\" name=\"{WebUtility.HtmlEncode(n)}\">"));
    }

    private static string TitleInputs(List<string> titles) =>
        string.Concat(Enumerable.Range(0, 40).Select(k =>
            $"<input name=\"DataGrid1:_ctl{k + 2}:TextBox_TitoloOpera\" value=\"{(k < titles.Count ? WebUtility.HtmlEncode(titles[k]) : "")}\">"));

    /// <summary>
    /// One of RAI's captured pages with this portal's state: its view state values (shortened in the capture) replaced
    /// by the chain, the DCP's code, and the saved titles in the grid's rows the page has.
    /// </summary>
    private static string RealPage(string name, string viewState, string eventValidation, string? label, List<string> titles)
    {
        var doc = new HtmlDocument();
        doc.LoadHtml(Fixture("real", name));
        doc.GetElementbyId("__VIEWSTATE")!.SetAttributeValue("value", viewState);
        doc.GetElementbyId("__EVENTVALIDATION")!.SetAttributeValue("value", eventValidation);
        doc.GetElementbyId("__VIEWSTATEGENERATOR")!.SetAttributeValue("value", Generator);
        if (label is not null)
        {
            doc.GetElementbyId("Label_CodiceDCP")!.InnerHtml = label;
        }

        foreach (var input in doc.DocumentNode.SelectNodes("//input[contains(@name, ':TextBox_TitoloOpera')]") ?? Enumerable.Empty<HtmlNode>())
        {
            var m = Regex.Match(input.GetAttributeValue("name", ""), @"^DataGrid1:_ctl(\d+):", RegexOptions.None, TimeSpan.FromSeconds(1));
            var row = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) - 2;
            input.SetAttributeValue("value", row < titles.Count ? titles[row] : "");
        }

        return doc.DocumentNode.OuterHtml;
    }

    private static string Fixture(string folder, string name) =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", folder, name));

    private static HttpResponseMessage Html(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "text/html") };

    private static HttpResponseMessage Redirect(string location)
    {
        var r = new HttpResponseMessage(HttpStatusCode.Found);
        r.Headers.Location = new Uri(location, UriKind.RelativeOrAbsolute);
        return r;
    }
}
