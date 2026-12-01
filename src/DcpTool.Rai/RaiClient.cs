using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using DcpTool.Core.Model;
using DcpTool.Core.Rai;
using HtmlAgilityPack;

namespace DcpTool.Rai;

/// <summary>
/// Talks to RAI's DCP web app by posting its ASP.NET form through the portal's SSL-VPN, like v1 did.
/// One instance = one portal session. Not thread-safe.
/// </summary>
public sealed partial class RaiClient : IRaiClient, IDisposable
{
    private const string UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0 Safari/537.36";
    private const int MaxRedirects = 10;
    private static readonly string[] AspNetFields = ["__VIEWSTATE", "__VIEWSTATEGENERATOR", "__EVENTVALIDATION"];

    private readonly RaiPortalOptions _options;
    private readonly TimeProvider _time;
    private readonly HttpClient _http;
    private readonly DiagnosticsLog _log = new();
    private readonly Redactor _redactor = new();
    private CookieContainer _cookies = new();
    private RaiCredentials? _credentials;
    private bool _loggedIn;

    private sealed record Page(Uri Uri, string Body, HttpStatusCode Status);

    public RaiClient(RaiPortalOptions? options = null, HttpMessageHandler? handler = null, TimeProvider? time = null)
    {
        _options = options ?? new RaiPortalOptions();
        _time = time ?? TimeProvider.System;

        // Cookies and redirects are handled here, not by the handler: the session cookie is set during
        // a redirect of the login, and tests can then use a plain fake handler.
        handler ??= new SocketsHttpHandler
        {
            UseCookies = false,
            AllowAutoRedirect = false,
            DefaultProxyCredentials = CredentialCache.DefaultCredentials,
        };
        _http = new HttpClient(handler) { Timeout = _options.Timeout };
    }

    public bool IsLoggedIn => _loggedIn;
    public string? Username => _loggedIn ? _credentials?.Username : null;
    public Uri PortalUri => _options.PortalUri;

    public Uri GetPageUri(RaiPage page) => _options.PageUri(page switch
    {
        RaiPage.DettaglioDcp => "DettaglioDCP",
        RaiPage.RicercaDcp => "RicercaDCP",
        _ => throw new ArgumentOutOfRangeException(nameof(page)),
    });

    public IReadOnlyList<Cookie> GetSessionCookies() => _cookies.GetCookies(PortalUri).ToList();

    public void Dispose() => _http.Dispose();

    // ---- login ----

    public async Task LoginAsync(RaiCredentials credentials, CancellationToken cancellationToken = default)
    {
        if (_loggedIn && _credentials == credentials)
        {
            return;
        }

        await DoLoginAsync(credentials, cancellationToken);
    }

    private async Task DoLoginAsync(RaiCredentials credentials, CancellationToken ct)
    {
        _loggedIn = false;
        _credentials = null;
        _cookies = new CookieContainer();
        _redactor.AddSecret(credentials.Password);
        _redactor.AddSecret(credentials.Username);

        var page = await SendAsync(HttpMethod.Post, _options.LoginUri, DcpFormMapper.LoginForm(_options, credentials), ct);
        var confirmedSessions = false;

        // At most one "close sessions" step; a second one means something is wrong.
        for (var step = 0; step < 3; step++)
        {
            var body = page.Body;
            if (body.Contains("Invalid username or password", StringComparison.OrdinalIgnoreCase))
            {
                throw new RaiException(RaiErrorKind.InvalidCredentials, "RAI did not accept the user name or password.");
            }

            if (body.Contains("maximum number of open user sessions", StringComparison.OrdinalIgnoreCase))
            {
                if (confirmedSessions)
                {
                    throw new RaiException(RaiErrorKind.UnexpectedPage, "The portal still reports too many open sessions after closing them.") { Code = RaiException.TooManySessions };
                }

                var doc = Parse(body);
                var formData = doc.GetElementbyId("DSIDFormDataStr")?.GetAttributeValue("value", null);
                var postfix = doc.GetElementbyId("postfixSID_1")?.GetAttributeValue("value", null);
                if (formData is null || postfix is null)
                {
                    throw new RaiException(RaiErrorKind.UnexpectedPage, "The portal reports too many open sessions, but its page has changed and the sessions can't be closed automatically. Log out in a browser first.") { Code = RaiException.TooManySessions };
                }

                _redactor.AddSecret(formData);
                _redactor.AddSecret(postfix);
                page = await SendAsync(HttpMethod.Post, _options.LoginUri,
                [
                    new("postfixSID", postfix),
                    new("btnContinue", "Close Selected Sessions and Log in"),
                    new("FormDataStr", formData),
                ], ct);
                confirmedSessions = true;
                continue;
            }

            // A session cookie means the login worked, whatever else the landing page mentions
            if (_cookies.GetCookies(PortalUri).Any(c => c.Name == "DSID"))
            {
                break;
            }

            if (NeedsInteractiveLogin(body))
            {
                throw new RaiException(RaiErrorKind.InteractiveLoginRequired,
                    "The portal asks for more than user name and password (a second factor, a new password or a security check). DCP Tool can't do that; sign in once in a normal browser, then try again.");
            }

            break;
        }

        if (!_cookies.GetCookies(PortalUri).Any(c => c.Name == "DSID"))
        {
            throw IsSignInPage(page)
                ? new RaiException(RaiErrorKind.InvalidCredentials, "RAI did not accept the login. Check user name and password.")
                : new RaiException(RaiErrorKind.UnexpectedPage, "The login finished without a session. The portal's login may have changed.");
        }

        _credentials = credentials;
        _loggedIn = true;
    }

    private static bool NeedsInteractiveLogin(string body)
    {
        var doc = Parse(body);
        return doc.DocumentNode.SelectSingleNode(
                   "//form[@name='frmDefender' or @id='frmDefender' or @name='frmNextToken' or @id='frmNextToken' or @name='frmTotpToken' or @id='frmTotpToken']"
                   + " | //input[@name='password#2']") is not null
               || body.Contains("Host Checker", StringComparison.OrdinalIgnoreCase);
    }

    public async Task LogoutAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            if (_loggedIn)
            {
                await SendAsync(HttpMethod.Get, _options.LogoutUri, null, cancellationToken);
            }
        }
        catch (RaiException)
        {
            // Logging out is best effort: the session ends on the portal's side anyway.
        }
        finally
        {
            _loggedIn = false;
            _credentials = null;
            _cookies = new CookieContainer();
        }
    }

    // ---- upload ----

    public string DescribeUpload(Dcp dcp)
    {
        var sb = new StringBuilder();
        try
        {
            var batches = BatchCount(dcp);
            sb.AppendLine("Nothing is sent by this preview. An upload would do this:");
            sb.AppendLine(CultureInfo.InvariantCulture, $"GET {GetPageUri(RaiPage.DettaglioDcp)}");
            var body = new FormBody();
            body.SetRange(DcpFormMapper.Header(dcp));
            for (var i = 0; i < batches; i++)
            {
                body.SetRange(DcpFormMapper.Lines(dcp, i * _options.BatchSize, _options.BatchSize));
                foreach (var f in AspNetFields)
                {
                    body.Set(f, "<copied from the previous page>");
                }

                sb.AppendLine().AppendLine(CultureInfo.InvariantCulture, $"POST {i + 1} of {batches} to {(i == 0 ? GetPageUri(RaiPage.DettaglioDcp).ToString() : "the address of the previous answer")}");
                foreach (var kv in body.Items)
                {
                    sb.AppendLine(CultureInfo.InvariantCulture, $"  {kv.Key} = {kv.Value}");
                }
            }
        }
        catch (InvalidOperationException e)
        {
            sb.AppendLine("This DCP can't be uploaded: " + e.Message);
        }

        return sb.ToString();
    }

    private int BatchCount(Dcp dcp)
    {
        if (dcp.Lines.Count == 0)
        {
            throw new InvalidOperationException("The DCP has no lines.");
        }

        DcpFormMapper.Header(dcp); // fail early on an unknown Sede
        DcpFormMapper.Lines(dcp, 0, dcp.Lines.Count); // checks every line
        return (dcp.Lines.Count + _options.BatchSize - 1) / _options.BatchSize;
    }

    public async Task<UploadResult> UploadAsync(Dcp dcp, IProgress<UploadProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        if (!_loggedIn || _credentials is null)
        {
            throw new RaiException(RaiErrorKind.SessionExpired, "Not logged in to the RAI portal.");
        }

        var total = dcp.Lines.Count;
        var batches = BatchCount(dcp);
        var batchSize = _options.BatchSize;
        var formUri = GetPageUri(RaiPage.DettaglioDcp);

        // An earlier upload that stopped part-way left a draft at RAI. Continue on that draft instead of
        // creating a second DCP. Every POST carries all lines so far, so corrected lines are saved again too.
        var draft = DraftToResume(dcp);
        if (draft is not null)
        {
            formUri = draft;
        }
        else if (dcp.Upload is { Complete: false, LinesSaved: > 0 })
        {
            // RAI has part of this DCP, but the record doesn't say where (no DCP number, or not an address of
            // RAI's form on this portal). Starting a new DCP here would silently create a second one at RAI.
            throw new RaiException(RaiErrorKind.UnexpectedPage,
                "The DCP that an earlier upload saved at RAI can't be found again: the address stored with it is not that of a DCP in RAI's form. " +
                "Nothing was sent. Check the DCP in RAI; then choose \"Forget the earlier upload\" and upload again to create a new one.")
            { Code = RaiException.DraftNotFound };
        }

        progress?.Report(new UploadProgress(0, total, draft is null ? "Opening RAI's form" : "Opening the DCP saved earlier"));
        var last = await GetPageAsync(formUri, cancellationToken);
        if ((int)last.Status >= 400)
        {
            // Before the draft check: a server error must not look like a deleted draft, whose advice
            // ("forget the earlier upload") would lead to a second DCP.
            throw new RaiException(RaiErrorKind.UnexpectedPage,
                $"RAI's DCP form could not be opened (HTTP status {(int)last.Status}). Nothing was sent; try again later.");
        }

        var form = new FormBody();
        form.SetRange(DcpFormMapper.Header(dcp));
        var url = formUri;
        var saved = 0;
        var firstBatch = 0;
        var (codice, stato) = (dcp.Upload?.Codice, dcp.Upload?.Stato);
        UploadRecord Record(bool complete) => new()
        {
            UploadedAt = _time.GetLocalNow(), Url = url.ToString(), LinesSaved = saved, Complete = complete, Codice = codice, Stato = stato,
            ContentHash = DcpTool.Core.Workflow.DcpFingerprint.Compute(dcp),
        };

        if (draft is not null)
        {
            var (foundCodice, foundStato) = ReadDcpInfo(last.Body);
            if (foundCodice is null)
            {
                throw new RaiException(RaiErrorKind.UnexpectedPage,
                    "The DCP that an earlier upload saved was not found at RAI (it may have been deleted there). " +
                    "Choose \"Forget the earlier upload\" and upload again to create a new one.")
                { Code = RaiException.DraftNotFound };
            }

            (codice, stato) = (foundCodice, foundStato);
            firstBatch = Math.Min(dcp.Upload!.LinesSaved / batchSize, batches - 1);
            saved = firstBatch * batchSize;
            for (var i = 0; i < firstBatch; i++)
            {
                form.SetRange(DcpFormMapper.Lines(dcp, i * batchSize, batchSize));
            }

            url = last.Uri;
            progress?.Report(new UploadProgress(saved, total, $"Continuing DCP {codice}"));
        }

        // Before anything is saved at RAI: the page must have every field the first POST fills in.
        // A renamed field would otherwise be ignored by RAI without an error, and the DCP saved incomplete.
        var missing = MissingFormFields(last.Body,
            DcpFormMapper.Header(dcp).Concat(DcpFormMapper.Lines(dcp, firstBatch * batchSize, batchSize)).Select(kv => kv.Key));
        if (missing.Count > 0)
        {
            throw new RaiException(RaiErrorKind.UnexpectedPage,
                $"RAI's DCP form has changed: it no longer has the field(s) {string.Join(", ", missing.Take(5))}" +
                (missing.Count > 5 ? $" and {missing.Count - 5} more" : "") +
                ". Nothing was sent. DCP Tool needs an update; please send the diagnostics to the developers.")
            {
                Code = RaiException.FormChanged,
                PartialUpload = draft is null ? null : Record(false),
            };
        }

        for (var i = firstBatch; i < batches; i++)
        {
            try
            {
                form.SetRange(DcpFormMapper.Lines(dcp, i * batchSize, batchSize));
                CopyAspNetFields(last.Body, form);

                var res = await SendAsync(HttpMethod.Post, url, form.Items, cancellationToken);
                CheckSaveAnswer(res);

                last = res;
                url = res.Uri;
                var info = ReadDcpInfo(res.Body);
                (codice, stato) = (info.Codice ?? codice, info.Stato ?? stato);
                saved = Math.Min((i + 1) * batchSize, total);
                progress?.Report(new UploadProgress(saved, total, $"Saved {saved} of {total} lines"));
            }
            catch (RaiException e) when (saved > 0 && e.PartialUpload is null)
            {
                throw new RaiException(e.Kind,
                    $"{e.Message} RAI has already saved {saved} of {total} lines of this DCP; check it in RAI before uploading again, or a second DCP is created.", e.InnerException)
                {
                    Code = e.Code,
                    PortalMessage = e.PortalMessage,
                    PortalMessages = e.PortalMessages,
                    PartialUpload = Record(false),
                };
            }
            catch (OperationCanceledException e) when (saved > 0 && cancellationToken.IsCancellationRequested)
            {
                // RAI keeps what it has saved, so the record must survive the cancellation like any other
                // failure, or the next upload creates a second DCP. The cancelled POST may have reached RAI
                // too: "saved" is a lower bound, and resuming saves that block again.
                throw new RaiException(RaiErrorKind.Cancelled,
                    $"The upload was cancelled. RAI has already saved at least {saved} of {total} lines of this DCP; uploading again continues it.", e)
                {
                    PartialUpload = Record(false),
                };
            }
        }

        var warnings = new List<string>();
        var verified = Verify(dcp, last.Body, warnings);
        return new UploadResult(Record(true), verified, warnings);
    }

    /// <summary>
    /// Throws unless the answer to a save is RAI's form showing the DCP. Anything else is a failure before
    /// the block counts as saved: an error status (a 500 has no message bar and would otherwise pass), the
    /// portal's sign-in page, RAI's message bar, or a page that isn't the form at all (a VPN notice, an
    /// error page with status 200), on which nobody can tell whether RAI saved the lines.
    /// </summary>
    private static void CheckSaveAnswer(Page res)
    {
        if (IsSignInPage(res))
        {
            throw new RaiException(RaiErrorKind.SessionExpired, "The portal session ended during the upload.");
        }

        if ((int)res.Status >= 400)
        {
            throw new RaiException(RaiErrorKind.UnexpectedPage,
                $"RAI's DCP form answered the save with HTTP status {(int)res.Status}, so these lines were probably not saved.");
        }

        var error = ReadFormError(res.Body);
        if (error is not null)
        {
            throw new RaiException(RaiErrorKind.FormRejected, "RAI rejected the DCP: " + error) { PortalMessage = error, PortalMessages = ReadFormErrors(res.Body) };
        }

        var viewState = Parse(res.Body).GetElementbyId("__VIEWSTATE")?.GetAttributeValue("value", null);
        if (string.IsNullOrEmpty(viewState) && ReadDcpInfo(res.Body).Codice is null)
        {
            throw new RaiException(RaiErrorKind.UnexpectedPage,
                "The portal answered the save with a page that is not RAI's DCP form, so it is unknown whether these lines were saved. Look at the DCP in RAI.");
        }
    }

    /// <summary>
    /// The address of the draft an earlier, incomplete upload left behind, or null to start a new DCP.
    /// </summary>
    private Uri? DraftToResume(Dcp dcp) =>
        dcp.Upload is { Complete: false, LinesSaved: > 0 } record
        && Uri.TryCreate(record.Url, UriKind.Absolute, out var uri)
        && IsDraftAddress(uri)
            ? uri
            : null;

    /// <summary>
    /// True for the address of a DCP in RAI's form on this portal: <c>/,DanaInfo=&lt;host&gt;+DettaglioDCP.aspx?codice_dcp=&lt;n&gt;</c>.
    /// The value comes from a .dcp file, and the form data must never be posted anywhere else: not to another
    /// host or port, and not to another intranet host behind the VPN, which the portal takes from the path.
    /// The host there is RAI's DCP server, plain (as RAI's redirects write it) or masked (as this client does).
    /// </summary>
    internal bool IsDraftAddress(Uri uri)
    {
        if (uri.Scheme != PortalUri.Scheme
            || !string.Equals(uri.Host, PortalUri.Host, StringComparison.OrdinalIgnoreCase)
            || uri.Port != PortalUri.Port
            || uri.UserInfo.Length > 0
            || !DraftQuery().IsMatch(uri.Query))
        {
            return false;
        }

        var path = DraftPath().Match(uri.AbsolutePath);
        if (!path.Success)
        {
            return false;
        }

        // The portal may add options after the host (",DanaInfo=host,SSL+..."): only the host counts
        var host = path.Groups[1].Value.Split(',')[0];
        var token = _options.DanaToken;
        return string.Equals(host, _options.BackendHost, StringComparison.OrdinalIgnoreCase)
               || string.Equals("." + host.TrimStart('.'), token, StringComparison.Ordinal)
               || string.Equals(DanaInfoEncoder.Encode(host), token, StringComparison.Ordinal);
    }

    [GeneratedRegex(@"^/,DanaInfo=([^+/]+)\+DettaglioDCP\.aspx$", RegexOptions.IgnoreCase, matchTimeoutMilliseconds: 1000)]
    private static partial Regex DraftPath();

    [GeneratedRegex(@"^\?(?:[^&]*&)*codice_dcp=\d+(?:&|$)", RegexOptions.IgnoreCase, matchTimeoutMilliseconds: 1000)]
    private static partial Regex DraftQuery();

    /// <summary>
    /// The field names in <paramref name="sent"/> that the page has no input, select or textarea for.
    /// Image buttons are posted as <c>name.x</c> / <c>name.y</c> and count by their name.
    /// </summary>
    internal static IReadOnlyList<string> MissingFormFields(string html, IEnumerable<string> sent)
    {
        var present = (Parse(html).DocumentNode.SelectNodes("//input[@name] | //select[@name] | //textarea[@name]") ?? Enumerable.Empty<HtmlNode>())
            .Select(n => n.GetAttributeValue("name", ""))
            .ToHashSet(StringComparer.Ordinal);

        static string Base(string name) => name.EndsWith(".x", StringComparison.Ordinal) || name.EndsWith(".y", StringComparison.Ordinal)
            ? name[..^2]
            : name;

        return sent.Select(Base)
            .Where(n => !AspNetFields.Contains(n) && !present.Contains(n))
            .Distinct(StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>RAI's code and state of the DCP a page shows ("1788111-00", "Bozza"). Nulls for the empty form.</summary>
    internal static (string? Codice, string? Stato) ReadDcpInfo(string html)
    {
        var doc = Parse(html);
        static string? Text(HtmlNode? node)
        {
            var text = node is null ? "" : HtmlEntity.DeEntitize(node.InnerText).Trim();
            return text.Length == 0 ? null : text;
        }

        return (Text(doc.GetElementbyId("Label_CodiceDCP")), Text(doc.GetElementbyId("Label_Stato")));
    }

    internal static string? ReadFormError(string html)
    {
        var messages = ReadFormErrors(html);
        return messages.Count == 0 ? null : string.Join(" ", messages);
    }

    /// <summary>The single messages of RAI's message bar.</summary>
    internal static IReadOnlyList<string> ReadFormErrors(string html)
    {
        var table = Parse(html).GetElementbyId("MessageBarControl1_Table1");
        if (table is null)
        {
            return [];
        }

        static string Clean(string s) => Regex.Replace(HtmlEntity.DeEntitize(s), @"\s+", " ", RegexOptions.None, TimeSpan.FromSeconds(1)).Trim();
        var cells = (table.SelectNodes(".//td") ?? Enumerable.Empty<HtmlNode>())
            .Where(td => td.SelectNodes(".//td") is null)
            // Several messages share a cell, separated by <br>
            .SelectMany(td => Regex.Split(td.InnerHtml, @"<br\s*/?>", RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1)))
            .Select(part => Clean(Regex.Replace(part, "<[^>]+>", " ", RegexOptions.None, TimeSpan.FromSeconds(1))))
            .Where(t => t.Length > 0)
            .ToList();
        if (cells.Count > 0)
        {
            return cells;
        }

        var all = Clean(table.InnerText);
        return all.Length == 0 ? [] : [all];
    }

    /// <summary>Copies the ASP.NET state fields of the previous page into the next POST. Without __VIEWSTATE the form wouldn't accept it.</summary>
    private static void CopyAspNetFields(string html, FormBody form)
    {
        var doc = Parse(html);
        foreach (var name in AspNetFields)
        {
            var value = doc.GetElementbyId(name)?.GetAttributeValue("value", null);
            if (string.IsNullOrEmpty(value) && name == "__VIEWSTATE")
            {
                throw new RaiException(RaiErrorKind.UnexpectedPage, "RAI's page has no __VIEWSTATE field. The DCP form has changed or the portal showed another page.");
            }

            if (value is not null)
            {
                form.Set(name, value);
            }
        }
    }

    /// <summary>
    /// Checks that the grid RAI returned contains the uploaded titles. Never fails the upload. RAI shows the titles
    /// as they were sent (diagnostics of 2026-11-16: mixed case and commas came back unchanged).
    /// </summary>
    internal static bool Verify(Dcp dcp, string html, List<string> warnings)
    {
        var shown = new HashSet<string>(StringComparer.Ordinal);
        var inputs = Parse(html).DocumentNode.SelectNodes("//input[@name]");
        foreach (var input in inputs ?? Enumerable.Empty<HtmlNode>())
        {
            if (Regex.IsMatch(input.GetAttributeValue("name", ""), @"^DataGrid1:_ctl\d+:TextBox_TitoloOpera$", RegexOptions.None, TimeSpan.FromSeconds(1)))
            {
                shown.Add(HtmlEntity.DeEntitize(input.GetAttributeValue("value", "")).Trim());
            }
        }

        if (shown.Count == 0)
        {
            warnings.Add("The page RAI returned doesn't show the lines, so they couldn't be checked. Look at the DCP in RAI.");
            return false;
        }

        var missing = dcp.Lines.Select(l => l.Titolo.Trim()).Where(t => t.Length > 0 && !shown.Contains(t)).Distinct(StringComparer.Ordinal).ToList();
        if (missing.Count == 0)
        {
            return true;
        }

        warnings.Add("Not found on the page RAI returned (it may show only part of the lines): " + string.Join("; ", missing));
        return false;
    }

    // ---- http ----

    /// <summary>GET with one automatic re-login when the portal answers with its sign-in page.</summary>
    private async Task<Page> GetPageAsync(Uri url, CancellationToken ct)
    {
        var page = await SendAsync(HttpMethod.Get, url, null, ct);
        if (!IsSignInPage(page))
        {
            return page;
        }

        if (_credentials is null)
        {
            throw new RaiException(RaiErrorKind.SessionExpired, "The portal session has expired.");
        }

        await DoLoginAsync(_credentials, ct);
        page = await SendAsync(HttpMethod.Get, url, null, ct);
        return IsSignInPage(page)
            ? throw new RaiException(RaiErrorKind.SessionExpired, "The portal session has expired and logging in again did not help.")
            : page;
    }

    private static bool IsSignInPage(Page page) =>
        page.Uri.AbsolutePath.Contains("/dana-na/auth/", StringComparison.OrdinalIgnoreCase)
        || page.Body.Contains("frmLogin", StringComparison.Ordinal);

    private async Task<Page> SendAsync(HttpMethod method, Uri uri, IReadOnlyList<KeyValuePair<string, string>>? form, CancellationToken ct)
    {
        try
        {
            for (var hop = 0; ; hop++)
            {
                using var req = new HttpRequestMessage(method, uri);
                req.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
                req.Headers.TryAddWithoutValidation("Accept", "text/html,application/xhtml+xml,*/*;q=0.8");
                var cookieHeader = _cookies.GetCookieHeader(uri);
                if (cookieHeader.Length > 0)
                {
                    req.Headers.TryAddWithoutValidation("Cookie", cookieHeader);
                }

                if (form is not null)
                {
                    // FormUrlEncodedContent chokes on very long bodies, so encode by hand.
                    var encoded = string.Join("&", form.Select(kv => WebUtility.UrlEncode(kv.Key) + "=" + WebUtility.UrlEncode(kv.Value)));
                    req.Content = new StringContent(encoded, null, "application/x-www-form-urlencoded");
                }

                using var resp = await _http.SendAsync(req, ct);
                foreach (var sc in resp.Headers.TryGetValues("Set-Cookie", out var cookies) ? cookies : [])
                {
                    try
                    {
                        _cookies.SetCookies(uri, sc);
                    }
                    catch (CookieException)
                    {
                        continue;
                    }

                    var eq = sc.IndexOf('=');
                    var end = sc.IndexOf(';');
                    if (eq > 0)
                    {
                        _redactor.AddCookie(sc[..eq].Trim(), sc[(eq + 1)..(end > eq ? end : sc.Length)]);
                    }
                }

                var body = await resp.Content.ReadAsStringAsync(ct);
                Record(method, uri, req, form, resp, body);

                var status = (int)resp.StatusCode;
                if (status is 301 or 302 or 303 or 307 or 308 && resp.Headers.Location is { } loc)
                {
                    if (hop >= MaxRedirects)
                    {
                        // Otherwise the last redirect would be read as a page, and an empty page after a save
                        // must not count as saved
                        throw new RaiException(RaiErrorKind.UnexpectedPage, $"The portal redirected more than {MaxRedirects} times in a row.");
                    }

                    uri = new Uri(uri, loc);
                    if (status is 301 or 302 or 303)
                    {
                        method = HttpMethod.Get;
                        form = null;
                    }

                    continue;
                }

                return new Page(uri, body, resp.StatusCode);
            }
        }
        catch (HttpRequestException e)
        {
            throw new RaiException(RaiErrorKind.Network, "Can't reach the RAI portal: " + e.Message + " (Is the VPN or network connection up?)", e);
        }
        catch (OperationCanceledException e) when (!ct.IsCancellationRequested)
        {
            throw new RaiException(RaiErrorKind.Network, $"The RAI portal didn't answer within {_options.Timeout.TotalSeconds:0} seconds.", e);
        }
    }

    private void Record(HttpMethod method, Uri uri, HttpRequestMessage req, IReadOnlyList<KeyValuePair<string, string>>? form, HttpResponseMessage resp, string body)
    {
        List<string> Headers(System.Net.Http.Headers.HttpHeaders h) =>
            h.SelectMany(x => x.Value.Select(v => $"{x.Key}: {_redactor.Header(x.Key, v)}")).ToList();

        var responseHeaders = Headers(resp.Headers);
        responseHeaders.AddRange(Headers(resp.Content.Headers));
        _log.Add(new Exchange(
            _time.GetLocalNow(),
            method.Method,
            _redactor.Text(uri.ToString()),
            Headers(req.Headers),
            form?.Select(kv => $"{kv.Key} = {_redactor.Field(kv.Key, kv.Value)}").ToList(),
            (int)resp.StatusCode,
            responseHeaders,
            _redactor.Html(DiagnosticsLog.Clip(body))));
    }

    public async Task<string> SaveDiagnosticsAsync(string directory, CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, $"dcptool-rai-diagnostics-{_time.GetLocalNow():yyyyMMdd-HHmmss}.zip");
        await File.WriteAllBytesAsync(path, _log.BuildZip(_options, _time.GetLocalNow()), cancellationToken);
        return path;
    }

    private static HtmlDocument Parse(string html)
    {
        var doc = new HtmlDocument();
        doc.LoadHtml(html);
        return doc;
    }
}
