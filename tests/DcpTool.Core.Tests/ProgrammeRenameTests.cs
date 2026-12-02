using System.Text.Json.Nodes;
using DcpTool.Core.Library;
using DcpTool.Core.Model;
using DcpTool.Core.Persistence;
using DcpTool.Tests.Shared;
using Xunit;

namespace DcpTool.Core.Tests;

/// <summary>Renaming a preset moves the programme's folder and changes the Sendung of its DCPs (roadmap-after-user-test 1.3).</summary>
public sealed class ProgrammeRenameTests : IDisposable
{
    private readonly TempFolder _temp = new();
    private readonly DcpLibrary _library;

    public ProgrammeRenameTests() => _library = new DcpLibrary(_temp.Path);

    public void Dispose() => _temp.Dispose();

    private string Save(Dcp dcp, params string[] relative)
    {
        var path = Path.Combine([_temp.Path, .. relative]);
        DcpFile.Save(path, dcp);
        return path;
    }

    [Fact]
    public void TheFolderMovesAndOnlyTheSendungChanges()
    {
        var uploaded = new Dcp
        {
            Sendung = "Kompass",
            TitoloItaliano = "Kompass",
            Puntata = 7,
            DataTrasmissione = new DateOnly(2026, 3, 14),
            Upload = new UploadRecord { Complete = true, Codice = "1788111-00", LinesSaved = 1 },
            Lines = [new DcpLine { Titolo = "Song" }],
        };
        var episode = Save(uploaded, "Kompass", "2026", "Kompass 07 2026-03-14.dcp");

        // A field of a newer version must survive: the file is not loaded and saved through the model
        var json = JsonNode.Parse(File.ReadAllText(episode))!.AsObject();
        json["dcp"]!["fieldOfANewerVersion"] = "kept";
        File.WriteAllText(episode, json.ToJsonString());

        var other = Save(new Dcp { Sendung = "Something else", TitoloItaliano = "Kompass" }, "Kompass", "2026", "other.dcp");
        var otherBefore = File.ReadAllText(other);

        var result = _library.RenameProgramme("Kompass", "Kompass TV");

        Assert.True(result.Moved);
        Assert.Equal(ProgrammeRenameProblem.None, result.Problem);
        Assert.False(Directory.Exists(Path.Combine(_temp.Path, "Kompass")));
        var moved = Path.Combine(_temp.Path, "Kompass TV", "2026", "Kompass 07 2026-03-14.dcp");
        Assert.Equal(moved, result.MapPath(episode));
        Assert.Equal([moved], result.ChangedFiles);

        // File names stay; Sendung changed; everything else as it was
        var loaded = DcpFile.Load(moved).Dcp;
        Assert.Equal("Kompass TV", loaded.Sendung);
        Assert.Equal(("1788111-00", 7, 1), (loaded.Upload!.Codice, loaded.Puntata, loaded.Lines.Count));
        Assert.Equal("kept", JsonNode.Parse(File.ReadAllText(moved))!["dcp"]!["fieldOfANewerVersion"]!.GetValue<string>());
        Assert.Equal(otherBefore, File.ReadAllText(result.MapPath(other)));
    }

    [Fact]
    public void FilesOfDcpTool0xAreLeftAlone()
    {
        var legacy = Path.Combine(_temp.Path, "Kompass", "old.dcp");
        Directory.CreateDirectory(Path.GetDirectoryName(legacy)!);
        const string Content = """{"TitoloItaliano":"Kompass","DataTrasmissione":"\/Date(1640473200000+0100)\/","Lines":[]}""";
        File.WriteAllText(legacy, Content);

        var result = _library.RenameProgramme("Kompass", "Kompass TV");

        Assert.True(result.Moved);
        Assert.Empty(result.ChangedFiles);
        Assert.Equal(Content, File.ReadAllText(Path.Combine(_temp.Path, "Kompass TV", "old.dcp")));
    }

    [Fact]
    public void AnExistingFolderOfTheNewNameIsNotMergedInto()
    {
        var episode = Save(new Dcp { Sendung = "Kompass" }, "Kompass", "2026", "a.dcp");
        Directory.CreateDirectory(Path.Combine(_temp.Path, "Kompass TV"));

        var result = _library.RenameProgramme("Kompass", "Kompass TV");

        Assert.False(result.Moved);
        Assert.Equal(ProgrammeRenameProblem.TargetExists, result.Problem);
        Assert.Equal(episode, result.MapPath(episode));
        Assert.Equal("Kompass", DcpFile.Load(episode).Dcp.Sendung);
    }

    [Fact]
    public void WithoutAFolderNothingHappens()
    {
        var result = _library.RenameProgramme("Kompass", "Kompass TV");
        Assert.Equal((false, ProgrammeRenameProblem.None), (result.Moved, result.Problem));
        Assert.False(Directory.Exists(Path.Combine(_temp.Path, "Kompass TV")));
    }

    [Fact]
    public void AChangeOfCaseOnlyRenamesTheFolder()
    {
        Save(new Dcp { Sendung = "kompass" }, "kompass", "a.dcp");

        var result = _library.RenameProgramme("kompass", "Kompass");

        Assert.True(result.Moved);
        Assert.Contains("Kompass", Directory.GetDirectories(_temp.Path).Select(Path.GetFileName));
        Assert.Equal("Kompass", DcpFile.Load(Path.Combine(_temp.Path, "Kompass", "a.dcp")).Dcp.Sendung);
    }
}
