using System.Xml;
using System.Xml.Linq;

namespace Vela.ContentProbe;

/// <summary>EPUB 的 XML 解析边界；允许常见外部 XHTML DOCTYPE 声明，但从不加载外部 DTD。</summary>
public static class BookXml
{
    /// <summary>读取有界 XML，禁用外部解析并拒绝内部 DTD/实体声明。</summary>
    /// <param name="bytes">完整且通过归档长度/CRC 检查的资源，最多 32 MiB。</param>
    /// <returns>命名空间感知的 XML 文档；畸形 XML、实体声明或超限抛异常。</returns>
    public static XDocument Parse(byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        if (bytes.Length > BookLimits.MaxResourceBytes) throw new InvalidDataException("XML 资源超过 32 MiB。");
        // XmlResolver=null 阻止网络及本地外部 DTD；实体扩展预算进一步限制解析时资源消耗。
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Parse,
            XmlResolver = null,
            MaxCharactersInDocument = BookLimits.MaxResourceBytes,
            MaxCharactersFromEntities = 1,
            IgnoreComments = false,
            CloseInput = true
        };
        using var stream = new MemoryStream(bytes, writable: false);
        using var reader = XmlReader.Create(stream, settings);
        var document = XDocument.Load(reader, LoadOptions.PreserveWhitespace);
        if (!string.IsNullOrWhiteSpace(document.DocumentType?.InternalSubset))
            throw new InvalidDataException("书籍不接受内部 DTD 或实体声明。");
        document.DocumentType?.Remove();
        return document;
    }
}
