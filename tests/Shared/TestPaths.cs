using System.Runtime.CompilerServices;
using Xunit;

namespace DcpTool.Tests.Shared;

/// <summary>
/// Where the repository and the local sample files are. Linked into every test project (tests/Directory.Build.props).
/// </summary>
internal static class TestPaths
{
    /// <summary>Trait for tests that need licensed or private samples outside the repository; CI filters them out.</summary>
    public const string LocalSamples = "LocalSamples";

    /// <summary>
    /// The folder with DcpTool.sln. Starts from the binaries and from this source file: with --artifacts-path the
    /// binaries live outside the repository.
    /// </summary>
    public static string RepositoryRoot([CallerFilePath] string here = "")
    {
        foreach (var start in new[] { AppContext.BaseDirectory, Path.GetDirectoryName(here) ?? "" })
        {
            for (var dir = new DirectoryInfo(start); dir is not null; dir = dir.Parent)
            {
                if (File.Exists(Path.Combine(dir.FullName, "DcpTool.sln")))
                {
                    return dir.FullName;
                }
            }
        }

        throw new InvalidOperationException("DcpTool.sln not found above " + AppContext.BaseDirectory);
    }

    /// <summary>
    /// A folder of local samples: "local/{name}" inside the repository or "TestingEquipment/{name}" next to it.
    /// Licensed music and private archives can't live in the repository. Skips the test when neither exists, so
    /// tests that call this must carry <c>[Trait("Category", TestPaths.LocalSamples)]</c>.
    /// </summary>
    public static string LocalSamplesFolder(string name, [CallerFilePath] string here = "")
    {
        var root = RepositoryRoot(here);
        var candidates = new[]
        {
            Path.Combine(root, "local", name),
            Path.Combine(Path.GetDirectoryName(root) ?? root, "TestingEquipment", name),
        };
        if (candidates.FirstOrDefault(Directory.Exists) is { } folder)
        {
            return folder;
        }

        Assert.Skip($"The sample folder \"{name}\" is not available");
        return "";
    }
}
