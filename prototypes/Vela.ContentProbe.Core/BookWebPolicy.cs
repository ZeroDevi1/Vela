using System.Text;
using System.Xml.Linq;

namespace Vela.ContentProbe;

/// <summary>EPUB 专用虚拟 HTTPS 资源策略：只有本会话的静态归档资源可被浏览器读取。</summary>
public sealed class BookWebPolicy
{
    /// <summary>固定的多层隔离策略；宿主还必须禁用脚本、权限、宿主对象与外部导航。</summary>
    public const string ContentSecurityPolicy = "default-src 'none'; script-src 'none'; connect-src 'none'; "
        + "img-src 'self' data:; style-src 'self' 'unsafe-inline'; font-src 'self'; "
        + "media-src 'none'; frame-src 'none'; object-src 'none'; base-uri 'none'; form-action 'none'; sandbox allow-same-origin";
    /// <summary>当前会话只读归档，所有权由调用方负责。</summary>
    private readonly SafeBookArchive _archive;
    /// <summary>资源后缀白名单，未知内容不能由浏览器 MIME sniffing 执行。</summary>
    private static readonly IReadOnlyDictionary<string, string> Types = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        [".xhtml"] = "application/xhtml+xml; charset=utf-8", [".html"] = "application/xhtml+xml; charset=utf-8",
        [".htm"] = "application/xhtml+xml; charset=utf-8", [".css"] = "text/css; charset=utf-8",
        [".png"] = "image/png", [".jpg"] = "image/jpeg", [".jpeg"] = "image/jpeg", [".webp"] = "image/webp",
        [".gif"] = "image/gif", [".svg"] = "image/svg+xml", [".woff"] = "font/woff", [".woff2"] = "font/woff2",
        [".ttf"] = "font/ttf", [".otf"] = "font/otf"
    };

    /// <summary>为一本书创建独立 origin，避免其他书籍的资源或缓存混入。</summary>
    /// <param name="archive">当前固定版本安全归档。</param>
    public BookWebPolicy(SafeBookArchive archive)
    {
        _archive = archive;
        Origin = new Uri($"https://book-{Guid.NewGuid():N}.vela.invalid/");
    }

    /// <summary>本会话唯一虚拟 origin，从不向 DNS/网络发送其请求。</summary>
    public Uri Origin { get; }

    /// <summary>响应 GET 静态资源请求，跨源/未知类型/资源缺失分别返回真实失败状态。</summary>
    /// <param name="resource">WebView 请求的绝对 URI。</param><param name="method">原始 HTTP 方法，只允许 GET。</param>
    /// <param name="cancellationToken">阅读会话取消信号。</param>
    /// <param name="scale">宿主指定的排版缩放倍率，0.5–2。</param><param name="darkTheme">是否使用深色阅读底色。</param>
    /// <returns>200 为已验证资源；405/403/415/404 表示明确拒绝；CRC/XML 等损坏异常直接传播给宿主。</returns>
    public async Task<BookWebResponse> ReadAsync(Uri resource, string method, CancellationToken cancellationToken = default,
        double scale = 1, bool darkTheme = false)
    {
        if (!double.IsFinite(scale) || scale is < 0.5 or > 2) throw new ArgumentOutOfRangeException(nameof(scale));
        if (method != "GET") return Failure(405, "Method not allowed");
        string path;
        try { path = BookPath.FromUri(Origin, resource); }
        catch (InvalidDataException) { return Failure(403, "External resource blocked"); }
        if (!Types.TryGetValue(Path.GetExtension(path), out var contentType)) return Failure(415, "Unsupported resource type");
        byte[] content;
        try { content = await _archive.ReadAsync(path, cancellationToken).ConfigureAwait(false); }
        catch (FileNotFoundException) { return Failure(404, "Book resource not found"); }
        if (contentType.StartsWith("application/xhtml+xml", StringComparison.Ordinal) || contentType == "image/svg+xml")
        {
            // 解析 XML 禁止实体；移除主动元素/事件属性作为 CSP 与宿主禁脚本之外的独立防线。
            var document = BookXml.Parse(content);
            var expectedRoot = contentType == "image/svg+xml" ? "svg" : "html";
            if (document.Root?.Name.LocalName != expectedRoot)
                throw new InvalidDataException("书籍标记资源的根元素与内容类型不符。");
            string[] activeElements = ["script", "iframe", "object", "embed", "base", "form"];
            foreach (var element in document.Descendants().Where(element => activeElements.Contains(element.Name.LocalName, StringComparer.OrdinalIgnoreCase)).ToArray())
                element.Remove();
            foreach (var attribute in document.Descendants().Attributes().Where(attribute => attribute.Name.LocalName.StartsWith("on", StringComparison.OrdinalIgnoreCase)).ToArray())
                attribute.Remove();
            foreach (var refresh in document.Descendants().Where(element => element.Name.LocalName.Equals("meta", StringComparison.OrdinalIgnoreCase)
                         && ((string?)element.Attribute("http-equiv"))?.Equals("refresh", StringComparison.OrdinalIgnoreCase) == true).ToArray())
                refresh.Remove();
            if (expectedRoot == "html")
            {
                var ns = document.Root!.Name.Namespace;
                var head = document.Root.Element(ns + "head");
                if (head is null) { head = new XElement(ns + "head"); document.Root.AddFirst(head); }
                var background = darkTheme ? "#202020" : "#faf9f6";
                var foreground = darkTheme ? "#eeeeee" : "#202020";
                head.Add(new XElement(ns + "style", FormattableString.Invariant(
                    $"html {{zoom:{scale};}} body {{margin:24px;font-family:Segoe UI,sans-serif;font-size:18px;line-height:1.65;background:{background};color:{foreground};}} img {{max-width:100%;height:auto;}}")));
            }
            content = Encoding.UTF8.GetBytes(document.ToString(SaveOptions.DisableFormatting));
        }
        cancellationToken.ThrowIfCancellationRequested();
        return new BookWebResponse { StatusCode = 200, ContentType = contentType, Content = content };
    }

    /// <summary>构建无敏感数据的固定错误响应。</summary>
    /// <param name="status">非成功 HTTP 状态。</param><param name="message">固定英文诊断文本。</param><returns>纯文本失败响应。</returns>
    private static BookWebResponse Failure(int status, string message) => new()
        { StatusCode = status, ContentType = "text/plain; charset=utf-8", Content = Encoding.UTF8.GetBytes(message) };
}
