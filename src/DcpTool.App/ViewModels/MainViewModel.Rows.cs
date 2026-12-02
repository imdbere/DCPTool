using System.Text;
using CommunityToolkit.Mvvm.Input;
using DcpTool.Core.Model;

namespace DcpTool.App.ViewModels;

/// <summary>
/// Copying and pasting songs (Ctrl/Cmd+C and V in the table, the row menu, "Zeilen einfügen" below the last row). The
/// copied rows stay in the app while it runs, so they can be pasted into another DCP or a preset's new episode. They
/// also go to the system clipboard as tab-separated text, for Excel or a mail. Rows are pasted only while the clipboard
/// still holds that text: after something else was copied, Ctrl+V does not bring old rows back. Where the clipboard
/// can't be read, the app's copy counts.
/// </summary>
public sealed partial class MainViewModel
{
    // The rows copied last, and the text that was put on the clipboard with them
    private List<DcpLine> _copiedLines = [];
    private string? _copiedText;

    /// <summary>Copied rows are there to paste: the strip below the last row shows "Zeilen einfügen".</summary>
    public bool CanPasteRows => _copiedLines.Count > 0;

    /// <summary>Copies <paramref name="rows"/> in the table's order.</summary>
    public async Task CopyRowsAsync(IEnumerable<LineRow> rows)
    {
        CommitPendingEdits?.Invoke();
        var ordered = rows.Distinct().Where(Lines.Contains).OrderBy(Lines.IndexOf).ToList();
        if (ordered.Count == 0)
        {
            return;
        }

        _copiedLines = ordered.Select(r => r.Line.Clone()).ToList();
        _copiedText = RowsAsText(_copiedLines);
        OnPropertyChanged(nameof(CanPasteRows));
        await _dialogs.CopyText(_copiedText);
        SetStatus(ordered.Count == 1 ? "Status_RowCopied" : "Status_RowsCopied", ordered.Count);
    }

    /// <summary>Ctrl/Cmd+V and "Darunter einfügen": below the selected row, at the end when none is selected.</summary>
    [RelayCommand]
    private Task PasteRowsBelow() => PasteRowsAsync(SelectedLine is { } s ? Lines.IndexOf(s) + 1 : Lines.Count);

    /// <summary>"Zeilen einfügen" below the last row.</summary>
    [RelayCommand]
    private Task PasteRowsAtEnd() => PasteRowsAsync(Lines.Count);

    private async Task PasteRowsAsync(int index)
    {
        if (IsBusy || _copiedLines.Count == 0 || !CanEditDocument)
        {
            return;
        }

        CommitPendingEdits?.Invoke();
        if (await _dialogs.ReadText() is { } clipboard && !SameText(clipboard, _copiedText))
        {
            // Something else was copied since: the old rows are gone
            _copiedLines = [];
            _copiedText = null;
            OnPropertyChanged(nameof(CanPasteRows));
            return;
        }

        index = Math.Clamp(index, 0, Lines.Count);
        LineRow? last = null;
        _loading = true;
        try
        {
            foreach (var line in _copiedLines)
            {
                // A new line with the same content: nothing ties it to an import, an upload or a verification
                var copy = line.Clone();
                copy.Origin = null;
                last = new LineRow(copy, OnChanged);
                Lines.Insert(index++, last);
            }

            Renumber();
        }
        finally
        {
            _loading = false;
        }

        OnChanged();
        SelectedLine = last;
        SetStatus(_copiedLines.Count == 1 ? "Status_RowPasted" : "Status_RowsPasted", _copiedLines.Count);
    }

    /// <summary>One row per line, the columns of the table separated by tabs, for Excel or a mail.</summary>
    internal static string RowsAsText(IEnumerable<DcpLine> lines)
    {
        static string Cell(string value) => value.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ').Trim();

        var text = new StringBuilder();
        foreach (var line in lines)
        {
            text.AppendJoin('\t',
                Cell(line.Titolo), Cell(line.AutoriText), Cell(line.Esecutori), TimeText.FormatDuration(line.Durata),
                Cell(line.Marca), Cell(line.SiglaNum), Cell(line.Edizione), Cell(line.GenereSiae), Cell(line.Ruolo),
                Cell(line.TipoGenerazione));
            text.Append('\n');
        }

        return text.ToString();
    }

    // The clipboard may change the line ends (Windows writes \r\n)
    private static bool SameText(string a, string? b) =>
        b is not null && string.Equals(Normalize(a), Normalize(b), StringComparison.Ordinal);

    private static string Normalize(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd('\n', '\r');
}
