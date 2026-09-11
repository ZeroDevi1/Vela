namespace Vela.ContentProbe;

/// <summary>书内可导航单元，资源身份与用于展示的标题分别维护。</summary>
public sealed record BookChapter
{
    /// <summary>精确归档资源名，不包含宿主路径或媒体服务器身份。</summary>
    public required string Path { get; init; }
    /// <summary>最多 120 字符的章节标题或图像文件名，允许界面本地化回退。</summary>
    public required string Title { get; init; }
}
