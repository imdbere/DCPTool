using DcpTool.App.ViewModels;
using DcpTool.Core.Model;
using Xunit;

namespace DcpTool.App.Tests;

/// <summary>
/// The Autori cell. The table writes a cell back on every commit, also when nothing was typed, and the authors go to
/// RAI (and SIAE) split into Cognome and Nome: a commit must never split a name differently.
/// </summary>
public class LineRowTests
{
    public static TheoryData<Autore[]> AuthorLists => new()
    {
        new[] { new Autore("Jean", "de la Tour") },
        new[] { new Autore("", "Rossi") },
        new[] { new Autore("Madonna", "") },
        new[] { new Autore("Jean", "de la Tour"), new Autore("", "Rossi"), new Autore("Anna Maria", "Bianchi") },
        new[] { new Autore("Jeff", "Montgomery"), new Autore("Oliver", "Kobák") },
    };

    [Theory]
    [MemberData(nameof(AuthorLists))]
    public void CommittingTheShownTextChangesNothing(Autore[] autori)
    {
        var line = new DcpLine { Autori = [.. autori] };
        var changes = 0;
        var row = new LineRow(line, () => changes++);

        row.AutoriText = row.AutoriText;

        Assert.Equal(autori, line.Autori);
        Assert.Equal(0, changes); // and the DCP doesn't become "changed"
    }

    /// <summary>
    /// An author added behind the shown text keeps the others as they were. This needs a text form that reads back
    /// without loss (<see cref="Autore.FormatList"/> and <see cref="Autore.ParseList"/>).
    /// </summary>
    [Theory]
    [MemberData(nameof(AuthorLists))]
    public void AddingAnAuthorKeepsTheOthers(Autore[] autori)
    {
        var line = new DcpLine { Autori = [.. autori] };
        var row = new LineRow(line, () => { });

        row.AutoriText = row.AutoriText + "; Carla Verdi";

        Assert.Equal([.. autori, new Autore("Carla", "Verdi")], line.Autori);
    }

    [Fact]
    public void ATypedChangeIsWrittenAndCounted()
    {
        var line = new DcpLine { Autori = [new Autore("Anna", "Rossi")] };
        var changes = 0;
        var row = new LineRow(line, () => changes++);
        var notified = new List<string?>();
        row.PropertyChanged += (_, e) => notified.Add(e.PropertyName);

        row.AutoriText = "Rossi, Anna; Bianchi, Carlo";

        Assert.Equal([new Autore("Anna", "Rossi"), new Autore("Carlo", "Bianchi")], line.Autori);
        Assert.Equal(1, changes);
        Assert.Contains(nameof(LineRow.AutoriText), notified);
    }

    [Fact]
    public void ClearingTheCellRemovesTheAuthors()
    {
        var line = new DcpLine { Autori = [new Autore("Anna", "Rossi")] };
        var row = new LineRow(line, () => { });

        row.AutoriText = null!; // the table writes null for an emptied cell

        Assert.Empty(line.Autori);
    }
}
