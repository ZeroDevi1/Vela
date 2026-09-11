using System.Text;

namespace Vela.ContentProbe;

/// <summary>TXT 解码边界，保留源 UTF-8 与 BOM UTF-16 支持，不猜测本地代码页。</summary>
public static class BookText
{
    /// <summary>严格解码有界文本，不用替换字符隐藏损坏的编码。</summary>
    /// <param name="bytes">最多 16 MiB 的完整文件字节。</param>
    /// <returns>不含 BOM 的文本；非法 UTF-8/UTF-16 或超限抛异常。</returns>
    public static string Decode(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length > BookLimits.MaxTextBytes) throw new InvalidDataException("TXT 超过 16 MiB。");
        if (bytes.StartsWith(new byte[] { 0xFF, 0xFE }))
            return new UnicodeEncoding(bigEndian: false, byteOrderMark: false, throwOnInvalidBytes: true).GetString(bytes[2..]);
        if (bytes.StartsWith(new byte[] { 0xFE, 0xFF }))
            return new UnicodeEncoding(bigEndian: true, byteOrderMark: false, throwOnInvalidBytes: true).GetString(bytes[2..]);
        if (bytes.StartsWith(new byte[] { 0xEF, 0xBB, 0xBF })) bytes = bytes[3..];
        return new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetString(bytes);
    }
}
