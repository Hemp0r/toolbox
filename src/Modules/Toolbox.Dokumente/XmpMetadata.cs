using System.Xml;
using System.Xml.Linq;

namespace Toolbox.Dokumente;

/// <summary>XMP: Metadaten als XML, im PDF am ganzen Dokument, an Seiten, Bildern und anderem.</summary>
internal static class XmpMetadata
{
    public const string Rdf = "http://www.w3.org/1999/02/22-rdf-syntax-ns#";

    /// <returns>Nie leer: Auch unlesbares XMP ist da und kann Namen enthalten.</returns>
    public static List<MetadataValue> Read(byte[] xmp)
    {
        var values = new List<MetadataValue>();
        try
        {
            var descriptions = MetadataXml.Load(new MemoryStream(xmp)).Descendants(XName.Get("Description", Rdf))
                // Innere gehören zum Wert der äußeren.
                .Where(d => d.Parent?.Name == XName.Get("RDF", Rdf));
            foreach (var description in descriptions)
            {
                values.AddRange(description.Attributes()
                    .Where(a => !a.IsNamespaceDeclaration && a.Name.NamespaceName != Rdf && a.Name.Namespace != XNamespace.Xml)
                    .Select(a => new MetadataValue(
                        MetadataXml.Name(a.Name, description.GetPrefixOfNamespace(a.Name.Namespace)), a.Value)));
                values.AddRange(description.Elements()
                    .Select(e => new MetadataValue(MetadataXml.Name(e), MetadataXml.Text(e, attributes: true))));
            }
            values.RemoveAll(v => string.IsNullOrWhiteSpace(v.Value));
        }
        catch (XmlException)
        {
            values.Clear();
        }
        return values.Count > 0 ? values : [new MetadataValue("XMP", "")];
    }
}
