using System.Globalization;
using System.Text.RegularExpressions;

namespace DcpTool.Core.Rai;

/// <summary>
/// Which line of the DCP one of RAI's messages is about. RAI numbers the lines ("opera 6") from 1, in the order they
/// were sent, which is the order of <c>Dcp.Lines</c> and of the table.
/// </summary>
public static partial class PortalLineNumber
{
    [GeneratedRegex(@"\bopera\s+(\d{1,6})\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex OperaNumber();

    /// <summary>
    /// The 1-based number of the line <paramref name="message"/> names, e.g. 6 for "L'edizione dell'opera 6 non è
    /// valida". Null when it names none, or a number the DCP doesn't have (<paramref name="lineCount"/> lines).
    /// </summary>
    public static int? Find(string message, int lineCount)
    {
        var match = OperaNumber().Match(message ?? "");
        return match.Success
               && int.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var n)
               && n >= 1 && n <= lineCount
            ? n
            : null;
    }
}
