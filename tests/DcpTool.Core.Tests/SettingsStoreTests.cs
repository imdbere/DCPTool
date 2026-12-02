using DcpTool.Core.Settings;
using DcpTool.Tests.Shared;
using Xunit;

namespace DcpTool.Core.Tests;

public sealed class SettingsStoreTests : IDisposable
{
    private readonly TempFolder _dir = new();
    private readonly AppPaths _paths;
    private readonly SettingsStore _store;

    public SettingsStoreTests()
    {
        _paths = new AppPaths(_dir.Path);
        _store = new SettingsStore(_paths);
    }

    public void Dispose() => _dir.Dispose();

    /// <summary>The guide opens with its welcome on the very first start only: no settings file yet.</summary>
    [Fact]
    public void WelcomeIsShownOnlyOnTheFirstStart()
    {
        // No settings file: the first start
        var first = _store.Load();
        Assert.False(first.WelcomeShown);

        // Shown once, then remembered
        first.WelcomeShown = true;
        _store.Save(first);
        Assert.True(_store.Load().WelcomeShown);

        // Settings of a version before the welcome: that user has started the app before
        File.WriteAllText(_paths.SettingsFile, """{ "libraryFolder": "C:\\DCP", "checkForUpdates": false }""");
        var old = _store.Load();
        Assert.True(old.WelcomeShown);
        Assert.Equal(@"C:\DCP", old.LibraryFolder);
        Assert.False(old.CheckForUpdates);
    }

    /// <summary>A settings file that can't be read gives the defaults, is kept as .broken, and doesn't show the welcome again.</summary>
    [Theory]
    [InlineData("{ not json")]
    [InlineData("""{ "recentFiles": "not a list" }""")]
    [InlineData("[]")]
    public void ABrokenFileGivesDefaultsAndIsKept(string content)
    {
        Directory.CreateDirectory(_paths.Root);
        File.WriteAllText(_paths.SettingsFile, content);

        var settings = _store.Load();

        Assert.True(settings.WelcomeShown);
        Assert.Equal(new AppSettings().CheckForUpdates, settings.CheckForUpdates);
        Assert.Empty(settings.RecentFiles);
        Assert.Equal(content, File.ReadAllText(_paths.SettingsFile + ".broken"));
    }

    [Fact]
    public void NullsInTheFileBecomeDefaults()
    {
        Directory.CreateDirectory(_paths.Root);
        File.WriteAllText(_paths.SettingsFile,
            """{ "company": null, "lineDefaults": null, "raiPortal": null, "recentFiles": null, "raiUsername": null }""");

        var settings = _store.Load();

        Assert.NotNull(settings.Company);
        Assert.Equal("TV1", settings.Company.DefaultRete);
        Assert.Equal("SF", settings.LineDefaults.Ruolo);
        Assert.NotNull(settings.RaiPortal);
        Assert.Empty(settings.RecentFiles);
        Assert.Equal("", settings.RaiUsername);
        Assert.False(File.Exists(_paths.SettingsFile + ".broken"));
    }

    [Fact]
    public void SavedSettingsComeBack()
    {
        var settings = new AppSettings
        {
            Company = new CompanyProfile { Fornitore = "Müller Film", DefaultSede = "BZ/15", DefaultRete = "TV4" },
            LineDefaults = new() { Ruolo = "PP" },
            RaiUsername = "user",
            LibraryFolder = _dir.File("DCP"),
            Language = "it",
        };
        settings.AddRecentFile(_dir.File("a.dcp"));
        _store.Save(settings);

        var back = _store.Load();
        Assert.Equal(("Müller Film", "BZ/15", "TV4", "PP", "user", "it"),
            (back.Company.Fornitore, back.Company.DefaultSede, back.Company.DefaultRete, back.LineDefaults.Ruolo, back.RaiUsername, back.Language));
        Assert.Equal([_dir.File("a.dcp")], back.RecentFiles);
        Assert.Contains("Müller", File.ReadAllText(_paths.SettingsFile), StringComparison.Ordinal);
    }

    [Fact]
    public void RecentFilesAreFullPathsMostRecentFirstWithoutDuplicates()
    {
        var settings = new AppSettings();
        for (var i = 1; i <= 12; i++)
        {
            settings.AddRecentFile(_dir.File($"{i}.dcp"));
        }

        Assert.Equal(AppSettings.MaxRecentFiles, settings.RecentFiles.Count);
        Assert.Equal(_dir.File("12.dcp"), settings.RecentFiles[0]);
        Assert.Equal(_dir.File("3.dcp"), settings.RecentFiles[^1]);

        // Opened again (in other case): moves to the top, once
        settings.AddRecentFile(_dir.File("5.DCP"));
        Assert.Equal(_dir.File("5.DCP"), settings.RecentFiles[0]);
        Assert.Single(settings.RecentFiles, f => f.Equals(_dir.File("5.dcp"), StringComparison.OrdinalIgnoreCase));
        Assert.Equal(AppSettings.MaxRecentFiles, settings.RecentFiles.Count);

        // A relative path is stored in full
        settings.AddRecentFile("relative.dcp");
        Assert.Equal(Path.GetFullPath("relative.dcp"), settings.RecentFiles[0]);
    }

    /// <summary>A new DCP takes Sede and Rete from the settings; the Responsabile RAI belongs to the programme (the preset).</summary>
    [Fact]
    public void ANewDcpHasTheProfileDefaultsAndNoBroadcastDateOrDurata()
    {
        var dcp = new CompanyProfile { DefaultSede = "BZ/14", DefaultRete = " " }.CreateDcp();
        Assert.Equal(("BZ/14", "TV1", "", null, TimeSpan.Zero), (dcp.Sede, dcp.Rete, dcp.ResponsabileRai, dcp.DataTrasmissione, dcp.Durata));
    }

    /// <summary>
    /// The settings no longer have a default Responsabile RAI. A settings file written before still has one: it loads
    /// without an error, the rest of the company profile comes back, and the next save leaves it out.
    /// </summary>
    [Fact]
    public void AnOldDefaultResponsabileRaiIsIgnored()
    {
        Directory.CreateDirectory(_paths.Root);
        File.WriteAllText(_paths.SettingsFile,
            """{ "company": { "defaultSede": "BZ/14", "defaultRete": "TV4", "defaultResponsabileRai": "Maria" }, "raiUsername": "user" }""");

        var settings = _store.Load();

        Assert.Equal(("BZ/14", "TV4", "user"), (settings.Company.DefaultSede, settings.Company.DefaultRete, settings.RaiUsername));
        Assert.False(File.Exists(_paths.SettingsFile + ".broken"));
        Assert.Equal("", settings.Company.CreateDcp().ResponsabileRai);

        _store.Save(settings);
        Assert.DoesNotContain("Maria", File.ReadAllText(_paths.SettingsFile), StringComparison.Ordinal);
    }

    // ---------------------------------------------------------------- the login of DCP Tool 0.x

    [Fact]
    public void TheNewestV1LoginWins()
    {
        var older = WriteUserConfig("DCP-Tool_Url_abc", "0.9.0", "old-user", "old-pass", new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        WriteUserConfig("DCP-Tool_Url_abc", "0.20.1", " new-user ", "new-pass", new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));

        Assert.Equal(("new-user", "new-pass"), LegacySettings.TryReadLogin(_dir.Path));
        Assert.True(File.Exists(older));
    }

    [Fact]
    public void AConfigWithoutAUsernameOrThatIsBrokenIsSkipped()
    {
        WriteUserConfig("DCP-Tool_Url_abc", "0.7.0", "user", "pass", new DateTime(2023, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        WriteUserConfig("DCP-Tool_Url_abc", "0.9.0", " ", "ignored", new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var broken = WriteUserConfig("DCP-Tool_Url_def", "0.20.1", "x", "y", new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        File.WriteAllText(broken, "<configuration><broken");
        File.SetLastWriteTimeUtc(broken, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));

        Assert.Equal(("user", "pass"), LegacySettings.TryReadLogin(_dir.Path));
    }

    [Fact]
    public void WithoutV1ThereIsNoLogin()
    {
        Assert.Null(LegacySettings.TryReadLogin(_dir.Path));
        WriteUserConfig("DCP-Tool_Url_abc", "0.9.0", "", "", DateTime.UtcNow);
        Assert.Null(LegacySettings.TryReadLogin(_dir.Path));
    }

    private string WriteUserConfig(string install, string version, string username, string password, DateTime writtenUtc)
    {
        var path = _dir.File("DCP-Tool", install, version, "user.config");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, $"""
            <?xml version="1.0" encoding="utf-8"?>
            <configuration>
              <userSettings>
                <DCP_Tool.Properties.Settings>
                  <setting name="Username" serializeAs="String"><value>{username}</value></setting>
                  <setting name="Password" serializeAs="String"><value>{password}</value></setting>
                </DCP_Tool.Properties.Settings>
              </userSettings>
            </configuration>
            """);
        File.SetLastWriteTimeUtc(path, writtenUtc);
        return path;
    }
}
