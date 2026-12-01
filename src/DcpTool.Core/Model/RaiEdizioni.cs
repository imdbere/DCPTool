using System.Text.Json;

namespace DcpTool.Core.Model;

/// <summary>
/// Publishers (Edizione) RAI's DCP form knows: about 1,900 names collected from the form's own publisher search in
/// November 2026 (<c>edizioni.json</c>, embedded; refreshed with <c>TestingEquipment/merge_lookup.py</c>). Only part of
/// RAI's list, so a name missing here is a reason to warn, never to refuse.
/// </summary>
/// <remarks>
/// Edizione is the music publisher (edizione musicale) SIAE pays the publisher's share to. RAI checks it against its own
/// list and refuses an unknown one ("L'edizione dell'opera 6 non è valida"). It is not required: lines without one have
/// always been accepted, which is why the music sources leave it empty (library publishers like Sonoton or Artlist are
/// not in RAI's list).
/// </remarks>
public static class RaiEdizioni
{
    private static readonly Lazy<HashSet<string>> Names = new(Load);

    public static int Count => Names.Value.Count;

    /// <summary>Compared like the upload sends it: trimmed, ignoring case.</summary>
    public static bool Contains(string? edizione) =>
        !string.IsNullOrWhiteSpace(edizione) && Names.Value.Contains(edizione.Trim());

    private static HashSet<string> Load()
    {
        using var stream = typeof(RaiEdizioni).Assembly.GetManifestResourceStream("DcpTool.Core.edizioni.json")
            ?? throw new InvalidOperationException("edizioni.json is not embedded.");
        var names = JsonSerializer.Deserialize<string[]>(stream) ?? [];
        return new HashSet<string>(names.Select(n => n.Trim()).Where(n => n.Length > 0), StringComparer.OrdinalIgnoreCase);
    }
}
