using System.Xml;

namespace DcpTool.Sources.Timelines;

/// <summary>
/// An element of a .drt file. Resolve names some elements like C++ types (<c>ListMgt::LmVersionTable</c>): valid XML
/// 1.0 names, but not valid with XML namespaces, so neither <c>XDocument</c> nor most other parsers accept the files.
/// They are read with namespaces off into this small tree, which keeps names exactly as written.
/// </summary>
internal sealed class DrtElement
{
    private readonly List<DrtElement> _children = [];
    private readonly Dictionary<string, string> _attributes = new(StringComparer.Ordinal);

    private DrtElement(string name, DrtElement? parent)
    {
        Name = name;
        Parent = parent;
    }

    public string Name { get; }

    public DrtElement? Parent { get; }

    /// <summary>The element's own text, trimmed. Empty for elements that only contain elements.</summary>
    public string Text { get; private set; } = "";

    public IReadOnlyList<DrtElement> Elements() => _children;

    public string? Attribute(string name) => _attributes.GetValueOrDefault(name);

    /// <summary>The text of the first child with this name, or null when there is none.</summary>
    public string? Child(string name) => _children.FirstOrDefault(c => c.Name == name)?.Text;

    public IEnumerable<DrtElement> Descendants()
    {
        var stack = new Stack<DrtElement>(_children.AsEnumerable().Reverse());
        while (stack.Count > 0)
        {
            var e = stack.Pop();
            yield return e;
            for (var i = e._children.Count - 1; i >= 0; i--)
            {
                stack.Push(e._children[i]);
            }
        }
    }

    public IEnumerable<DrtElement> DescendantsAndSelf() => Descendants().Prepend(this);

    public IEnumerable<DrtElement> Ancestors()
    {
        for (var e = Parent; e is not null; e = e.Parent)
        {
            yield return e;
        }
    }

    /// <summary>The root element and the text of the comments before it (Resolve writes its version there).</summary>
    public static (DrtElement? Root, IReadOnlyList<string> Comments) Load(Stream stream)
    {
        using var reader = new XmlTextReader(stream)
        {
            Namespaces = false,
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            WhitespaceHandling = WhitespaceHandling.None,
        };

        var comments = new List<string>();
        DrtElement? root = null;
        DrtElement? current = null;
        while (reader.Read())
        {
            switch (reader.NodeType)
            {
                case XmlNodeType.Comment when root is null:
                    comments.Add(reader.Value);
                    break;
                case XmlNodeType.Element:
                    var element = new DrtElement(reader.Name, current);
                    if (reader.HasAttributes)
                    {
                        while (reader.MoveToNextAttribute())
                        {
                            element._attributes[reader.Name] = reader.Value;
                        }
                        reader.MoveToElement();
                    }
                    if (current is null)
                    {
                        root ??= element;
                    }
                    else
                    {
                        current._children.Add(element);
                    }
                    if (!reader.IsEmptyElement)
                    {
                        current = element;
                    }
                    break;
                case XmlNodeType.Text or XmlNodeType.CDATA when current is not null:
                    current.Text = (current.Text + reader.Value).Trim();
                    break;
                case XmlNodeType.EndElement:
                    current = current?.Parent;
                    break;
            }
        }
        return (root, comments);
    }
}
