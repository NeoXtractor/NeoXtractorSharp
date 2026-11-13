using System.Text;
using System.Xml.Linq;

namespace NeoXtractor.Core.XmlConverter;

/// <summary>
/// Builds an element tree from flat tag/attribute lists and emits XML
/// (xml_converter/convert_handler.py + xml_handler.py).
/// </summary>
public static class CustomBinXmlExporter
{
    /// <summary>Converts the flat tag list into roots (multiple roots supported).</summary>
    public static List<XElement> TagWrapper(
        IReadOnlyList<CustomBinElementTag> elementTags,
        IReadOnlyList<CustomBinAttributeMap> attributeMap)
    {
        var roots = new List<XElement>();
        var queue = new LinkedList<(XElement Element, int Remaining)>();

        for (var index = 0; index < elementTags.Count; index++)
        {
            var (tag, childNumber) = elementTags[index];
            var attributes = attributeMap[index];
            var elementTag = new XElement(tag);
            foreach (var (key, value) in attributes.Items)
            {
                elementTag.SetAttributeValue(key, value);
            }

            if (queue.Count == 0)
            {
                roots.Add(elementTag);
            }
            else
            {
                while (queue.Count > 0 && queue.First!.Value.Remaining == 0)
                {
                    queue.RemoveFirst();
                }
                if (queue.Count == 0)
                {
                    throw new InvalidDataException("element tag stream describes a malformed tree");
                }

                var (parent, remain) = queue.First!.Value;
                parent.Add(elementTag);
                queue.First!.Value = (parent, remain - 1);
            }

            if (childNumber > 0)
            {
                queue.AddLast((elementTag, childNumber));
            }
        }

        return roots;
    }

    /// <summary>Parses and exports a custom binary XML payload as indented XML text.</summary>
    public static string Convert(byte[] data)
    {
        var document = CustomBinParser.ParseCustomBinFormat(data);
        return ExportXml(document.ElementTags, document.AttributeMap);
    }

    /// <summary>Exports the parsed lists as XML text (ET.indent + ET.tostring per root).</summary>
    public static string ExportXml(
        IReadOnlyList<CustomBinElementTag> elementTags,
        IReadOnlyList<CustomBinAttributeMap> attributeMap)
    {
        var roots = TagWrapper(elementTags, attributeMap);
        var builder = new StringBuilder();
        foreach (var root in roots)
        {
            WriteElement(builder, root, 0);
            builder.Append('\n');
        }
        return builder.ToString();
    }

    private static void WriteElement(StringBuilder builder, XElement element, int level)
    {
        builder.Append('<').Append(element.Name.LocalName);
        foreach (var attribute in element.Attributes())
        {
            builder.Append(' ')
                .Append(attribute.Name.LocalName)
                .Append("=\"")
                .Append(EscapeAttribute(attribute.Value))
                .Append('"');
        }

        var children = element.Elements().ToList();
        if (children.Count == 0)
        {
            builder.Append(" />");
            return;
        }

        builder.Append('>');
        var indent = Indent(level + 1);
        for (var i = 0; i < children.Count; i++)
        {
            builder.Append('\n').Append(indent);
            WriteElement(builder, children[i], level + 1);
        }
        builder.Append('\n').Append(Indent(level)).Append("</").Append(element.Name.LocalName).Append('>');
    }

    private static string Indent(int level) => new(' ', level * 4);

    /// <summary>Matches xml.etree.ElementTree._escape_attrib.</summary>
    private static string EscapeAttribute(string value) =>
        value
            .Replace("&", "&amp;", StringComparison.Ordinal)
            .Replace("<", "&lt;", StringComparison.Ordinal)
            .Replace(">", "&gt;", StringComparison.Ordinal)
            .Replace("\"", "&quot;", StringComparison.Ordinal)
            .Replace("\r", "&#13;", StringComparison.Ordinal)
            .Replace("\n", "&#10;", StringComparison.Ordinal)
            .Replace("\t", "&#09;", StringComparison.Ordinal);
}
