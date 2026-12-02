using DcpTool.Core.Model;

namespace DcpTool.Core.Settings;

/// <summary>
/// The production company that uses the tool: the defaults new DCPs start with. Fornitore, Compilatore and Legale
/// rappresentante belong to the programme now and are kept in each DCP and preset (<see cref="Dcp.Fornitore"/> …); their
/// values here are no longer shown in the settings and only fill DCPs that have none (<see cref="FillCompany"/>).
/// </summary>
public sealed class CompanyProfile
{
    /// <summary>"Fornitore del Programma" on the paper form. See <see cref="FillCompany"/>.</summary>
    public string Fornitore { get; set; } = "";

    /// <summary>"Nominativo Fornitore incaricato della compilazione". See <see cref="FillCompany"/>.</summary>
    public string Compilatore { get; set; } = "";

    /// <summary>The supplier's legal representative. See <see cref="FillCompany"/>.</summary>
    public string LegaleRappresentante { get; set; } = "";

    /// <summary>Committente code new DCPs start with, e.g. <c>BZ/16</c>. Empty = none.</summary>
    public string DefaultSede { get; set; } = "";

    public string DefaultRete { get; set; } = "TV1";

    /// <summary>"Responsabile Rai del Programma" new DCPs start with.</summary>
    public string DefaultResponsabileRai { get; set; } = "";

    /// <summary>A new DCP with this profile's defaults. Without a broadcast date and a Durata: they belong to one episode.</summary>
    public Dcp CreateDcp()
    {
        var dcp = new Dcp
        {
            Sede = DefaultSede,
            Rete = string.IsNullOrWhiteSpace(DefaultRete) ? "TV1" : DefaultRete,
            ResponsabileRai = DefaultResponsabileRai,
        };
        FillCompany(dcp);
        return dcp;
    }

    /// <summary>
    /// The move of the company profile from the settings to the programme: a DCP or preset that has none of Fornitore,
    /// Compilatore and Legale rappresentante (written before they were kept in it, or new) takes the values entered in the
    /// settings, so nothing entered there is lost. Once it has one of them it keeps its own. True when something was filled in.
    /// </summary>
    public bool FillCompany(Dcp dcp)
    {
        ArgumentNullException.ThrowIfNull(dcp);
        if (!string.IsNullOrWhiteSpace(dcp.Fornitore) || !string.IsNullOrWhiteSpace(dcp.Compilatore) || !string.IsNullOrWhiteSpace(dcp.LegaleRappresentante)
            || (string.IsNullOrWhiteSpace(Fornitore) && string.IsNullOrWhiteSpace(Compilatore) && string.IsNullOrWhiteSpace(LegaleRappresentante)))
        {
            return false;
        }

        dcp.Fornitore = Fornitore.Trim();
        dcp.Compilatore = Compilatore.Trim();
        dcp.LegaleRappresentante = LegaleRappresentante.Trim();
        return true;
    }
}

/// <summary>
/// Overrides for the built-in addresses of the RAI portal. Null = use the built-in value. They exist so
/// that a change on RAI's side can be worked around from the settings file before a fixed version is out.
/// </summary>
public sealed class RaiPortalSettings
{
    /// <summary>E.g. <c>https://www.intranetssl.rai.it</c>.</summary>
    public string? BaseUrl { get; set; }

    /// <summary>Path of the sign-in policy's login script, e.g. <c>/dana-na/auth/url_56/login.cgi</c>.</summary>
    public string? LoginPath { get; set; }

    public string? Realm { get; set; }

    /// <summary>The token in the portal's rewritten addresses: <c>/,DanaInfo=.&lt;token&gt;+Page.aspx</c>.</summary>
    public string? DanaInfo { get; set; }
}

public sealed class AppSettings
{
    public CompanyProfile Company { get; set; } = new();
    public LineDefaults LineDefaults { get; set; } = new();

    /// <summary>RAI portal user name. The password is not stored here, see <see cref="ICredentialStore"/>.</summary>
    public string RaiUsername { get; set; } = "";

    public RaiPortalSettings RaiPortal { get; set; } = new();

    /// <summary>
    /// The folder that holds the user's DCPs as .dcp files (the library). Null until the user has chosen one;
    /// the app then works with single files only, as before.
    /// </summary>
    public string? LibraryFolder { get; set; }

    /// <summary>
    /// Language of the user interface: "" follows the system (German and Italian systems get theirs, all others
    /// English), "de", "it" or "en". Read at start, so a change takes effect after a restart.
    /// </summary>
    public string Language { get; set; } = "";

    /// <summary>
    /// Light or dark look (Einstellungen › Erscheinungsbild): "" follows the system, also while the app runs (the default),
    /// "light" or "dark". Applies at once.
    /// </summary>
    public string Theme { get; set; } = "";

    public bool CheckForUpdates { get; set; } = true;

    /// <summary>
    /// The guide with its welcome was shown on the first start. False only for settings that <see cref="SettingsStore"/>
    /// created because there was no settings file yet; settings written before this existed count as shown.
    /// </summary>
    public bool WelcomeShown { get; set; } = true;

    /// <summary>Also offer pre-release versions.</summary>
    public bool IncludePrereleases { get; set; }

    /// <summary>Folder the "add files" dialog opened last.</summary>
    public string? LastImportFolder { get; set; }

    /// <summary>Folder a DCP or document was last saved to or opened from.</summary>
    public string? LastDocumentFolder { get; set; }

    /// <summary>Most recent first.</summary>
    public List<string> RecentFiles { get; set; } = [];

    public const int MaxRecentFiles = 10;

    public void AddRecentFile(string path)
    {
        var full = Path.GetFullPath(path);
        RecentFiles.RemoveAll(f => string.Equals(f, full, StringComparison.OrdinalIgnoreCase));
        RecentFiles.Insert(0, full);
        if (RecentFiles.Count > MaxRecentFiles)
        {
            RecentFiles.RemoveRange(MaxRecentFiles, RecentFiles.Count - MaxRecentFiles);
        }
    }
}

/// <summary>
/// Keeps the RAI password in the operating system's protected storage (Windows: DPAPI, macOS: Keychain)
/// instead of a settings file.
/// </summary>
public interface ICredentialStore
{
    /// <summary>False when no protected storage is available, so the password only lives as long as the app runs.</summary>
    bool IsPersistent { get; }

    string? LoadPassword(string username);
    void SavePassword(string username, string password);
    void DeletePassword(string username);
}
