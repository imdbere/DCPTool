namespace DcpTool.Tests.Shared;

/// <summary>
/// A new empty folder under %TEMP%\dcptool-tests, deleted again on Dispose: <c>using var dir = new TempFolder();</c>.
/// Linked into every test project (tests/Directory.Build.props).
/// </summary>
internal sealed class TempFolder : IDisposable
{
    public TempFolder()
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "dcptool-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    /// <summary>A path inside the folder.</summary>
    public string File(params string[] parts) => System.IO.Path.Combine([Path, .. parts]);

    public override string ToString() => Path;

    public void Dispose()
    {
        try
        {
            Directory.Delete(Path, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A file still open (a virus scanner, a test that failed half-way): leave it to the OS
        }
    }
}
