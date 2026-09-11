using System.Xml.Linq;

namespace Vela.ContentProbe;

/// <summary>从安全归档生成 EPUB spine 或漫画自然排序索引，不改变归档所有权。</summary>
public static class BookIndex
{
    /// <summary>受支持漫画图像扩展名，实际解码仍由图像解码器独立验证。</summary>
    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".jpg", ".jpeg", ".png", ".webp", ".gif" };

    /// <summary>按自然顺序建立漫画分页目录，跳过 macOS 辅助资源。</summary>
    /// <param name="paths">已经验证的归档资源路径快照。</param>
    /// <returns>至少一页的只读分页列表；没有图片时显式失败。</returns>
    public static IReadOnlyList<BookChapter> Comic(IEnumerable<string> paths)
    {
        var chapters = paths.Where(path => !path.StartsWith("__MACOSX/", StringComparison.Ordinal)
                && ImageExtensions.Contains(System.IO.Path.GetExtension(path)))
            .OrderBy(path => path, Comparer<string>.Create(CompareNaturally))
            .Select(path => new BookChapter { Path = path, Title = ShortTitle(System.IO.Path.GetFileName(path)) }).ToArray();
        if (chapters.Length == 0) throw new InvalidDataException("漫画归档中没有可阅读的图片。");
        return chapters;
    }

    /// <summary>从 EPUB container/OPF/spine 构建章节，拒绝损坏引用、重复 ID 或外部内容。</summary>
    /// <param name="archive">已经验证的安全归档，本方法不释放它。</param>
    /// <param name="cancellationToken">目录读取与章节读取取消信号。</param>
    /// <returns>按 spine 阅读顺序的章节，linear=no 项不作为主阅读序列；空序列失败。</returns>
    public static async Task<IReadOnlyList<BookChapter>> EpubAsync(SafeBookArchive archive, CancellationToken cancellationToken = default)
    {
        var container = BookXml.Parse(await archive.ReadAsync("META-INF/container.xml", cancellationToken));
        XNamespace containerNs = "urn:oasis:names:tc:opendocument:xmlns:container";
        var rootFile = container.Descendants(containerNs + "rootfile")
            .FirstOrDefault(element => (string?)element.Attribute("media-type") == "application/oebps-package+xml")
            ?? throw new InvalidDataException("EPUB 没有合法的 package 根文件。");
        var opfPath = BookPath.Validate(RequiredAttribute(rootFile, "full-path"));
        var package = BookXml.Parse(await archive.ReadAsync(opfPath, cancellationToken));
        XNamespace opfNs = "http://www.idpf.org/2007/opf";
        if (package.Root?.Name != opfNs + "package") throw new InvalidDataException("EPUB package 命名空间或根元素无效。");
        var manifest = package.Root.Element(opfNs + "manifest") ?? throw new InvalidDataException("EPUB 缺少 manifest。");
        var spine = package.Root.Element(opfNs + "spine") ?? throw new InvalidDataException("EPUB 缺少 spine。");
        var items = new Dictionary<string, (string Path, string MediaType)>(StringComparer.Ordinal);
        foreach (var item in manifest.Elements(opfNs + "item"))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var id = RequiredAttribute(item, "id");
            var mediaType = RequiredAttribute(item, "media-type");
            var path = BookPath.Resolve(opfPath, RequiredAttribute(item, "href"));
            if (!items.TryAdd(id, (path, mediaType))) throw new InvalidDataException("EPUB manifest 存在重复 ID。");
        }

        // 标题读取也在资源预算内；不能以 OPF 字符串直接生成未验证导航链接。
        var chapters = new List<BookChapter>();
        foreach (var itemRef in spine.Elements(opfNs + "itemref"))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if ((string?)itemRef.Attribute("linear") == "no") continue;
            if (!items.TryGetValue(RequiredAttribute(itemRef, "idref"), out var item)
                || item.MediaType is not ("application/xhtml+xml" or "text/html"))
                throw new InvalidDataException("EPUB spine 引用了缺失或不支持的章节。");
            var chapter = BookXml.Parse(await archive.ReadAsync(item.Path, cancellationToken));
            var title = new[] { "h1", "h2", "title" }.Select(name => chapter.Descendants()
                    .FirstOrDefault(element => element.Name.LocalName == name)?.Value.Trim())
                .FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));
            chapters.Add(new BookChapter { Path = item.Path, Title = ShortTitle(title ?? $"章节 {chapters.Count + 1}") });
        }
        if (chapters.Count == 0) throw new InvalidDataException("EPUB 没有可阅读的章节。");
        return chapters;
    }

    /// <summary>比较包含任意长度数字段的路径，不将页码转换为可能溢出的整数。</summary>
    /// <param name="left">左路径。</param><param name="right">右路径。</param>
    /// <returns>负/零/正分别表示前/相同/后；数值相同时用完整原文保证稳定排序。</returns>
    public static int CompareNaturally(string left, string right)
    {
        var leftIndex = 0;
        var rightIndex = 0;
        while (leftIndex < left.Length && rightIndex < right.Length)
        {
            var leftNumeric = char.IsAsciiDigit(left[leftIndex]);
            var rightNumeric = char.IsAsciiDigit(right[rightIndex]);
            var leftEnd = leftIndex + 1;
            var rightEnd = rightIndex + 1;
            while (leftEnd < left.Length && char.IsAsciiDigit(left[leftEnd]) == leftNumeric) leftEnd++;
            while (rightEnd < right.Length && char.IsAsciiDigit(right[rightEnd]) == rightNumeric) rightEnd++;
            var a = left.AsSpan(leftIndex, leftEnd - leftIndex);
            var b = right.AsSpan(rightIndex, rightEnd - rightIndex);
            int comparison;
            if (leftNumeric && rightNumeric)
            {
                a = a.TrimStart('0');
                b = b.TrimStart('0');
                comparison = a.Length.CompareTo(b.Length);
                if (comparison == 0) comparison = a.SequenceCompareTo(b);
            }
            else comparison = a.CompareTo(b, StringComparison.OrdinalIgnoreCase);
            if (comparison != 0) return comparison;
            leftIndex = leftEnd;
            rightIndex = rightEnd;
        }
        var remaining = (left.Length - leftIndex).CompareTo(right.Length - rightIndex);
        return remaining != 0 ? remaining : string.Compare(left, right, StringComparison.Ordinal);
    }

    /// <summary>读取不可空 XML 属性，缺失或空值不生成假章节。</summary>
    /// <param name="element">OPF/container 元素。</param><param name="name">属性名。</param><returns>原始非空属性值。</returns>
    private static string RequiredAttribute(XElement element, string name) =>
        (string?)element.Attribute(name) is { Length: > 0 } value ? value : throw new InvalidDataException($"EPUB 缺少 {name} 属性。");

    /// <summary>限制导航标题长度，避免单个章节把界面撑出可读范围。</summary>
    /// <param name="title">提取的完整标题。</param><returns>最多 120 个 UTF-16 字符，不切断代理对。</returns>
    private static string ShortTitle(string title)
    {
        if (title.Length <= 120) return title;
        var length = char.IsHighSurrogate(title[119]) ? 119 : 120;
        return title[..length];
    }
}
