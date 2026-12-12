using Windows.Storage.Pickers;

namespace Vela.App;

/// <summary>
/// 将远程或本地图片无损保存到设备：优先命中 <see cref="Vela.Data.ImageCache"/> 磁盘缓存原文件，
/// 通过魔数自动识别图片格式并弹出系统原生 <see cref="FileSavePicker"/>（默认定位「图片」库）。
/// </summary>
internal static class ImageSaver
{
    private readonly record struct ImageFormat(string Label, string Extension);

    public static async Task SaveAsync(AppModel app, Uri url, string? suggestedName = null)
    {
        try
        {
            string? sourcePath = url.IsFile ? url.LocalPath : await app.Images.FileAsync(url);
            if (string.IsNullOrEmpty(sourcePath) || !File.Exists(sourcePath))
            {
                app.ShowNotice("图片保存失败：无法获取图片数据", isError: true);
                return;
            }

            var format = DetectFormat(sourcePath);
            var picker = new FileSavePicker
            {
                SuggestedStartLocation = PickerLocationId.PicturesLibrary,
                SuggestedFileName = SanitizeBaseName(suggestedName)
            };
            picker.FileTypeChoices.Add(format.Label, [format.Extension]);
            if (app.WindowHandle != 0)
            {
                WinRT.Interop.InitializeWithWindow.Initialize(picker, app.WindowHandle);
            }

            var destination = await picker.PickSaveFileAsync();
            if (destination is null) return;

            File.Copy(sourcePath, destination.Path, overwrite: true);
            app.ShowNotice($"图片已保存到 {destination.Name}");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            app.ShowNotice($"图片保存失败：{error.Message}", isError: true);
        }
    }

    private static ImageFormat DetectFormat(string filePath)
    {
        Span<byte> header = stackalloc byte[16];
        int read;
        using (var stream = File.OpenRead(filePath))
        {
            read = stream.Read(header);
        }

        if (read >= 8 && header[0] == 0x89 && header[1] == 0x50 && header[2] == 0x4E && header[3] == 0x47)
        {
            return new ImageFormat("PNG 图像", ".png");
        }
        if (read >= 3 && header[0] == 0xFF && header[1] == 0xD8 && header[2] == 0xFF)
        {
            return new ImageFormat("JPEG 图像", ".jpg");
        }
        if (read >= 12 &&
            header[0] == (byte)'R' && header[1] == (byte)'I' && header[2] == (byte)'F' && header[3] == (byte)'F' &&
            header[8] == (byte)'W' && header[9] == (byte)'E' && header[10] == (byte)'B' && header[11] == (byte)'P')
        {
            return new ImageFormat("WebP 图像", ".webp");
        }
        if (read >= 6 && header[0] == (byte)'G' && header[1] == (byte)'I' && header[2] == (byte)'F')
        {
            return new ImageFormat("GIF 图像", ".gif");
        }
        if (read >= 2 && header[0] == (byte)'B' && header[1] == (byte)'M')
        {
            return new ImageFormat("BMP 图像", ".bmp");
        }
        if (read >= 12 &&
            header[4] == (byte)'f' && header[5] == (byte)'t' && header[6] == (byte)'y' && header[7] == (byte)'p')
        {
            var brand = System.Text.Encoding.ASCII.GetString(header.Slice(8, 4));
            if (brand.StartsWith("avif", StringComparison.OrdinalIgnoreCase))
            {
                return new ImageFormat("AVIF 图像", ".avif");
            }
            if (brand.StartsWith("heic", StringComparison.OrdinalIgnoreCase) ||
                brand.StartsWith("heix", StringComparison.OrdinalIgnoreCase) ||
                brand.StartsWith("mif1", StringComparison.OrdinalIgnoreCase))
            {
                return new ImageFormat("HEIC 图像", ".heic");
            }
        }
        return new ImageFormat("JPEG 图像", ".jpg");
    }

    private static string SanitizeBaseName(string? suggestedName)
    {
        if (!string.IsNullOrWhiteSpace(suggestedName))
        {
            var invalid = Path.GetInvalidFileNameChars();
            var cleaned = string.Concat(suggestedName.Trim().Select(ch => invalid.Contains(ch) ? '_' : ch))
                .Trim('.', ' ');
            if (cleaned.Length > 0)
            {
                return cleaned.Length > 80 ? cleaned[..80] : cleaned;
            }
        }
        return $"Vela_{DateTime.Now:yyyyMMdd-HHmmss}";
    }
}
