using System.Xml;
using System.Xml.Linq;

namespace Toolbox.Dokumente;

/// <summary>XML aus fremden Dokumenten: ohne DTD, und nichts wird nachgeladen.</summary>
internal static class MetadataXml
{
    private static readonly XmlReaderSettings Settings = new() { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };

    /// <summary>
    /// Welches Kürzel im Dokument für einen Namensraum steht, ist beliebig. Die bekannten heißen hier immer gleich, damit
    /// die Seite sie erkennt.
    /// </summary>
    private static readonly Dictionary<string, string> Prefixes = new()
    {
        ["http://purl.org/dc/elements/1.1/"] = "dc",
        ["http://purl.org/dc/terms/"] = "dcterms",
        ["http://schemas.openxmlformats.org/package/2006/metadata/core-properties"] = "cp",
        ["http://ns.adobe.com/xap/1.0/"] = "xmp",
        ["http://ns.adobe.com/xap/1.0/mm/"] = "xmpMM",
        ["http://ns.adobe.com/xap/1.0/rights/"] = "xmpRights",
        ["http://ns.adobe.com/pdf/1.3/"] = "pdf",
        ["http://ns.adobe.com/photoshop/1.0/"] = "photoshop",
        ["http://www.aiim.org/pdfa/ns/id/"] = "pdfaid",
        ["http://schemas.microsoft.com/office/2020/mipLabelMetadata"] = "clbl",
    };

    public static XmlReader Reader(Stream content) => XmlReader.Create(content, Settings);

    /// <exception cref="XmlException">Es ist kein XML oder hat eine DTD.</exception>
    public static XDocument Load(Stream content)
    {
        using var reader = Reader(content);
        return XDocument.Load(reader, LoadOptions.PreserveWhitespace);
    }

    public static string Name(XElement element) => Name(element.Name, element.GetPrefixOfNamespace(element.Name.Namespace));

    public static string Name(XName name, string? prefix)
    {
        prefix = Prefixes.GetValueOrDefault(name.NamespaceName, prefix ?? "");
        return prefix.Length == 0 ? name.LocalName : $"{prefix}:{name.LocalName}";
    }

    /// <summary>Alle Texte darin, etwa die Namen mehrerer Autoren.</summary>
    /// <param name="attributes">Auch Attribute; XMP darf Werte so schreiben.</param>
    public static string Text(XElement element, bool attributes = false)
        => string.Join(", ", element.DescendantNodesAndSelf().SelectMany(node => node switch
        {
            XText text => [text.Value.Trim()],
            XElement inner when attributes => inner.Attributes()
                .Where(a => !a.IsNamespaceDeclaration && a.Name.Namespace != XNamespace.Xml && a.Name.NamespaceName != XmpMetadata.Rdf)
                .Select(a => a.Value.Trim()),
            _ => Array.Empty<string>(),
        }).Where(text => text.Length > 0));
}
