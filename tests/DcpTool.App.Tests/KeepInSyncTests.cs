using System.Reflection;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using DcpTool.App.Services;
using DcpTool.Tests.Shared;
using Velopack;
using Xunit;

namespace DcpTool.App.Tests;

/// <summary>
/// Values the release workflow (.github/workflows/v2.yml) and the app must agree on. A mismatch builds and tests fine
/// and only shows once installed apps stop finding their updates.
/// </summary>
public class KeepInSyncTests
{
    private static readonly string Workflow =
        File.ReadAllText(Path.Combine(TestPaths.RepositoryRoot(), ".github", "workflows", "v2.yml"));

    private static string FromWorkflow(string pattern)
    {
        var match = Regex.Match(Workflow, pattern, RegexOptions.Multiline, TimeSpan.FromSeconds(1));
        Assert.True(match.Success, $"v2.yml has no match for {pattern}");
        return match.Groups[1].Value;
    }

    [Fact]
    public void AppUpdatesFromTheRepositoryTheWorkflowPublishesTo() =>
        Assert.Equal(UpdateService.RepoUrl, FromWorkflow(@"^\s*REPO_URL:\s*(\S+)\s*$"));

    [Fact]
    public void WorkflowPacksWithTheVelopackVersionTheAppIsBuiltWith()
    {
        // The version in Directory.Packages.props, and the one actually built into the app
        var props = XDocument.Load(Path.Combine(TestPaths.RepositoryRoot(), "Directory.Packages.props"));
        var package = props.Descendants("PackageVersion").Single(p => (string?)p.Attribute("Include") == "Velopack");
        var built = typeof(UpdateManager).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0];

        var vpk = FromWorkflow(@"dotnet tool install -g vpk --version (\S+)");
        Assert.Equal((string?)package.Attribute("Version"), vpk);
        Assert.Equal(built, vpk);
    }
}
