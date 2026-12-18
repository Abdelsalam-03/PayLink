using System.Xml;
using System.Xml.Linq;

namespace PayLink.Mock.AquaCo;

internal static class SoapWire
{
    private static readonly XNamespace Soap = "http://schemas.xmlsoap.org/soap/envelope/";
    private static readonly XNamespace Aqua = "urn:paylink:aquaco:v1";

    internal static async Task<XElement?> ReadOperationAsync(Stream body, CancellationToken cancellationToken)
    {
        using var reader = XmlReader.Create(body, new XmlReaderSettings
        {
            Async = true,
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = 65_536
        });
        var document = await XDocument.LoadAsync(reader, LoadOptions.None, cancellationToken);
        var soapBody = document.Root?.Name == Soap + "Envelope"
            ? document.Root.Element(Soap + "Body")
            : null;
        return soapBody?.Elements().Count() == 1 ? soapBody.Elements().Single() : null;
    }

    internal static bool Is(XElement? element, string operation) => element?.Name == Aqua + operation;

    internal static string? Read(XElement element, string field) => element.Element(Aqua + field)?.Value;

    internal static string Response(string operation, params XElement[] fields) =>
        Envelope(new XElement(Aqua + $"{operation}Response", fields));

    internal static string Fault(string detail) => Envelope(new XElement(Soap + "Fault",
        new XElement("faultcode", "s:Client"), new XElement("faultstring", detail)));

    internal static XElement Field(string field, string? value) => new(Aqua + field, value);

    private static string Envelope(XElement body) =>
        new XDocument(new XElement(Soap + "Envelope",
            new XAttribute(XNamespace.Xmlns + "s", Soap),
            new XAttribute(XNamespace.Xmlns + "a", Aqua),
            new XElement(Soap + "Body", body))).ToString(SaveOptions.DisableFormatting);
}
