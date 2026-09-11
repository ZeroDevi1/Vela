namespace Vela.ContentProbe;

/// <summary>归档内资源标识和 HTTP 虚拟资源之间的唯一转换规则；不访问操作系统路径。</summary>
public static class BookPath
{
    /// <summary>验证原始 ZIP 条目名；保留大小写与 Unicode，禁止绝对路径和点段。</summary>
    /// <param name="path">ZIP 内原始路径，使用正斜杠；允许目录以单个斜杠结束。</param>
    /// <returns>验证后的原始名称；歧义路径、控制字符、点段或空名称抛 InvalidDataException。</returns>
    public static string Validate(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.StartsWith('/') || path.Contains('\\') || path.Contains(':')
            || path.Any(char.IsControl))
            throw new InvalidDataException("书籍资源路径不安全。");
        var parts = path.TrimEnd('/').Split('/');
        if (parts.Any(part => part.Length == 0 || part is "." or "..") || path.EndsWith("//", StringComparison.Ordinal))
            throw new InvalidDataException("书籍资源路径存在空段或点段。");
        return path;
    }

    /// <summary>将 OPF/XHTML 内相对引用解析为同一本书中的资源路径，不允许外部来源。</summary>
    /// <param name="basePath">当前文档的归档路径，必须已存在于受验证目录中。</param>
    /// <param name="href">文档资源引用，可以含片段；绝对 URI/外部 authority 被拒绝。</param>
    /// <returns>归档内相对资源名称；不返回查询字符串或片段，不产生磁盘路径。</returns>
    public static string Resolve(string basePath, string href)
    {
        Validate(basePath);
        if (string.IsNullOrWhiteSpace(href) || !Uri.TryCreate(href, UriKind.RelativeOrAbsolute, out var reference)
            || reference.IsAbsoluteUri || href.StartsWith("//", StringComparison.Ordinal) || href.Contains('\\'))
            throw new InvalidDataException("书籍引用了非法或外部资源。");
        var origin = new Uri("https://vela-book.invalid/");
        var resolved = new Uri(ToUri(origin, basePath), reference);
        return FromUri(origin, resolved);
    }

    /// <summary>创建资源请求 URI，逐段编码以保留名称中的空格、百分号和非 ASCII 字符。</summary>
    /// <param name="origin">当前阅读会话专用 HTTPS origin，路径必须为根且无查询/片段。</param>
    /// <param name="path">通过安全验证的归档名称。</param>
    /// <returns>属于该 origin 的完整 URI；不执行请求。</returns>
    public static Uri ToUri(Uri origin, string path)
    {
        ValidateOrigin(origin);
        Validate(path);
        return new Uri(origin, string.Join('/', path.Split('/').Select(Uri.EscapeDataString)));
    }

    /// <summary>验证请求 origin 并解码归档路径；编码分隔符不能改变资源边界。</summary>
    /// <param name="origin">由宿主生成的当前会话 HTTPS origin。</param>
    /// <param name="resource">WebView2 发出的绝对资源 URI。</param>
    /// <returns>精确的 ZIP 资源名称；跨源、凭据 URI、歧义编码和点段抛异常。</returns>
    public static string FromUri(Uri origin, Uri resource)
    {
        ValidateOrigin(origin);
        if (!resource.IsAbsoluteUri || resource.Scheme != origin.Scheme || resource.IdnHost != origin.IdnHost
            || resource.Port != origin.Port || resource.UserInfo.Length != 0)
            throw new InvalidDataException("书籍资源请求跨越了阅读会话。");
        var parts = resource.AbsolutePath.TrimStart('/').Split('/').Select(Uri.UnescapeDataString).ToArray();
        if (parts.Any(part => part.Contains('/') || part.Contains('\\')))
            throw new InvalidDataException("书籍资源路径包含编码分隔符。");
        return Validate(string.Join('/', parts));
    }

    /// <summary>确保会话 origin 没有路径/查询/凭据，避免相对引用改变安全范围。</summary>
    /// <param name="origin">宿主提供的 HTTPS 根 URI。</param>
    private static void ValidateOrigin(Uri origin)
    {
        if (!origin.IsAbsoluteUri || origin.Scheme != Uri.UriSchemeHttps || origin.AbsolutePath != "/"
            || origin.UserInfo.Length != 0 || origin.Query.Length != 0 || origin.Fragment.Length != 0)
            throw new ArgumentException("书籍 origin 必须是无凭据的 HTTPS 根地址。", nameof(origin));
    }
}
