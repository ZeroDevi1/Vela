using System.Collections.Concurrent;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Vela.Core;
using Vela.Data;
using Vela.DesignSystem;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.UI;

namespace Vela.App;

/// <summary>
/// Vela 品牌色（#1565C0 / #64B5F6）与 Windows 系统强调色的动态切换。
/// 默认合并品牌色覆盖字典，让按钮、导航选中条、进度条与滑块一眼呈现 Vela 视觉签名；
/// 用户开启「跟随 Windows 系统强调色」后移除覆盖字典，完整退回系统个性化颜色。HighContrast 始终交给系统。
/// </summary>
internal static class VelaBrandAccent
{
    private static ResourceDictionary? _brandOverrides;

    public static void Apply(ResourceDictionary appResources, bool followSystemAccent)
    {
        if (followSystemAccent)
        {
            if (_brandOverrides is not null) appResources.MergedDictionaries.Remove(_brandOverrides);
            return;
        }
        _brandOverrides ??= CreateBrandOverrides();
        if (!appResources.MergedDictionaries.Contains(_brandOverrides))
        {
            appResources.MergedDictionaries.Add(_brandOverrides);
        }
    }

    private static ResourceDictionary CreateBrandOverrides()
    {
        var dark = new ResourceDictionary();
        // 深色主题：控件强调使用亮蓝 #64B5F6，但主按钮填充采用饱满品牌蓝 #1E78D6 配纯白文字，告别发白发灰观感。
        var darkPrimary = VelaTheme.BrandBlueDark;
        var darkHover = Color.FromArgb(255, 0x7E, 0xC4, 0xF9);
        var darkPressed = Color.FromArgb(255, 0x4A, 0x9F, 0xE6);
        var darkButtonBg = Color.FromArgb(255, 0x1B, 0x76, 0xD2);
        var darkButtonHover = Color.FromArgb(255, 0x26, 0x86, 0xE6);
        var darkButtonPressed = Color.FromArgb(255, 0x14, 0x5E, 0xAC);
        SetAccentBrushes(dark, darkPrimary, darkHover, darkPressed, darkButtonBg, darkButtonHover, darkButtonPressed, Colors.White, darkPrimary);
        dark["VelaProgressFillBrush"] = BrandProgressGradient();
        dark["VelaHeroPrimaryGradientBrush"] = BrandHeroGradient(Color.FromArgb(255, 0x21, 0x96, 0xF3));
        dark["VelaImageStrokeBrush"] = new SolidColorBrush(Color.FromArgb(0x88, 0x64, 0xB5, 0xF6));

        var light = new ResourceDictionary();
        // 浅色主题：以品牌深蓝 #1565C0 为主强调，白字对比度 > 5.8:1。
        var lightPrimary = VelaTheme.BrandBlueLight;
        var lightHover = Color.FromArgb(255, 0x19, 0x76, 0xD2);
        var lightPressed = Color.FromArgb(255, 0x0D, 0x47, 0xA1);
        SetAccentBrushes(light, lightPrimary, lightHover, lightPressed, lightPrimary, lightHover, lightPressed, Colors.White, lightPrimary);
        light["VelaProgressFillBrush"] = BrandProgressGradient();
        light["VelaHeroPrimaryGradientBrush"] = BrandHeroGradient(Color.FromArgb(255, 0x1E, 0x88, 0xE5));
        light["VelaImageStrokeBrush"] = new SolidColorBrush(Color.FromArgb(0x8C, 0x15, 0x65, 0xC0));

        var dictionary = new ResourceDictionary();
        dictionary.ThemeDictionaries["Default"] = dark;
        dictionary.ThemeDictionaries["Light"] = light;
        // HighContrast 刻意不覆盖，让系统高对比主题接管所有高亮色。
        return dictionary;
    }

    private static void SetAccentBrushes(
        ResourceDictionary target, Color primary, Color hover, Color pressed,
        Color buttonBg, Color buttonHover, Color buttonPressed, Color onPrimary, Color text)
    {
        target["AccentFillColorDefaultBrush"] = new SolidColorBrush(primary);
        target["AccentFillColorSecondaryBrush"] = new SolidColorBrush(hover);
        target["AccentFillColorTertiaryBrush"] = new SolidColorBrush(pressed);
        target["AccentTextFillColorPrimaryBrush"] = new SolidColorBrush(text);
        target["AccentTextFillColorSecondaryBrush"] = new SolidColorBrush(hover);
        target["AccentTextFillColorTertiaryBrush"] = new SolidColorBrush(pressed);
        target["TextOnAccentFillColorPrimaryBrush"] = new SolidColorBrush(onPrimary);
        target["TextOnAccentFillColorSecondaryBrush"] = new SolidColorBrush(Color.FromArgb(225, onPrimary.R, onPrimary.G, onPrimary.B));
        target["AccentButtonBackground"] = new SolidColorBrush(buttonBg);
        target["AccentButtonBackgroundPointerOver"] = new SolidColorBrush(buttonHover);
        target["AccentButtonBackgroundPressed"] = new SolidColorBrush(buttonPressed);
        target["AccentButtonForeground"] = new SolidColorBrush(onPrimary);
        target["AccentButtonForegroundPointerOver"] = new SolidColorBrush(onPrimary);
        target["AccentButtonForegroundPressed"] = new SolidColorBrush(onPrimary);
        target["NavigationViewSelectionIndicatorForeground"] = new SolidColorBrush(primary);
        target["SelectorBarItemSelectedIndicatorColor"] = new SolidColorBrush(primary);
    }

    /// <summary>解析播放器深色影院层使用的强调色对（深端 / 亮端）：开启「跟随系统强调色」时取 Windows 个性化色，否则取 Vela 品牌蓝。</summary>
    public static (Color Deep, Color Light) ResolvePlayerAccent(bool followSystemAccent)
    {
        if (followSystemAccent && Application.Current?.Resources is { } resources)
        {
            var deep = resources.TryGetValue("SystemAccentColorDark1", out var d) && d is Color dc ? dc : VelaTheme.BrandBlueLight;
            var light = resources.TryGetValue("SystemAccentColorLight2", out var l) && l is Color lc ? lc : VelaTheme.BrandBlueDark;
            return (deep, light);
        }
        return (VelaTheme.BrandBlueLight, VelaTheme.BrandBlueDark);
    }

    /// <summary>品牌蓝胶囊进度条渐变（#1565C0 → #64B5F6），对齐 specs/brand-and-tokens.md §2。</summary>
    private static LinearGradientBrush BrandProgressGradient() => new()
    {
        StartPoint = new Windows.Foundation.Point(0, 0.5),
        EndPoint = new Windows.Foundation.Point(1, 0.5),
        GradientStops =
        {
            new GradientStop { Color = VelaTheme.BrandBlueLight, Offset = 0 },
            new GradientStop { Color = VelaTheme.BrandBlueDark, Offset = 1 }
        }
    };

    private static LinearGradientBrush BrandHeroGradient(Color endColor) => new()
    {
        StartPoint = new Windows.Foundation.Point(0, 0),
        EndPoint = new Windows.Foundation.Point(1, 1),
        GradientStops =
        {
            new GradientStop { Color = VelaTheme.BrandBlueLight, Offset = 0 },
            new GradientStop { Color = endColor, Offset = 1 }
        }
    };
}

/// <summary>
/// 从已缓存的剧照/海报提取低饱和氛围主色（经 <see cref="BackdropTone"/>），用于首页影院展台与详情页的顶部漫射光晕。
/// 解码缩至 16×16 在后台线程完成并按 URL 缓存结果，切卡零卡顿。
/// </summary>
internal static class AmbientToneHelper
{
    private static readonly ConcurrentDictionary<Uri, Color?> Cache = new();

    public static async Task<Color?> ExtractAsync(ImageCache images, Uri? url, CancellationToken cancellationToken = default)
    {
        if (url is null) return null;
        if (Cache.TryGetValue(url, out var cached)) return cached;
        var path = await images.FileAsync(url).ConfigureAwait(false);
        if (path is null || cancellationToken.IsCancellationRequested) return null;
        var color = await SampleFileAsync(path).ConfigureAwait(false);
        Cache[url] = color;
        return color;
    }

    private static async Task<Color?> SampleFileAsync(string path)
    {
        try
        {
            var file = await StorageFile.GetFileFromPathAsync(path);
            using var stream = await file.OpenReadAsync();
            var decoder = await BitmapDecoder.CreateAsync(stream);
            var transform = new BitmapTransform
            {
                ScaledWidth = 16,
                ScaledHeight = 16,
                InterpolationMode = BitmapInterpolationMode.Linear
            };
            var data = await decoder.GetPixelDataAsync(
                BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, transform,
                ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.ColorManageToSRgb);
            var bytes = data.DetachPixelData();
            if (bytes.Length < 4) return null;

            double r = 0, g = 0, b = 0;
            var pixels = bytes.Length / 4;
            for (var index = 0; index < bytes.Length; index += 4)
            {
                b += bytes[index];
                g += bytes[index + 1];
                r += bytes[index + 2];
            }
            var scale = 255.0 * pixels;
            if (BackdropTone.DarkTone(r / scale, g / scale, b / scale) is not { } hsb) return null;
            // 与 Apple HomeView 保持一致的柔和提亮参数，使顶部漫射光晕在深浅主题下都自然不发灰。
            return FromHsb(hsb.Hue, Math.Min(1, hsb.Saturation * 1.25), Math.Min(0.75, hsb.Brightness * 1.5));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            return null;
        }
    }

    /// <summary>创建自顶向下的氛围漫射渐变画刷（深色与浅色主题分别控制不透明度）。</summary>
    public static Brush CreateGlowBrush(Color tone, bool isLightTheme)
    {
        var topAlpha = (byte)(isLightTheme ? 0x24 : 0x3D);
        var midAlpha = (byte)(isLightTheme ? 0x10 : 0x1C);
        return new LinearGradientBrush
        {
            StartPoint = new Windows.Foundation.Point(0.5, 0),
            EndPoint = new Windows.Foundation.Point(0.5, 1),
            GradientStops =
            {
                new GradientStop { Color = Color.FromArgb(topAlpha, tone.R, tone.G, tone.B), Offset = 0 },
                new GradientStop { Color = Color.FromArgb(midAlpha, tone.R, tone.G, tone.B), Offset = 0.48 },
                new GradientStop { Color = Color.FromArgb(0, tone.R, tone.G, tone.B), Offset = 1 }
            }
        };
    }

    private static Color FromHsb(double hue, double saturation, double brightness)
    {
        var sector = hue * 6;
        var i = (int)Math.Floor(sector) % 6;
        var f = sector - Math.Floor(sector);
        var p = brightness * (1 - saturation);
        var q = brightness * (1 - f * saturation);
        var t = brightness * (1 - (1 - f) * saturation);
        var (r, g, b) = i switch
        {
            0 => (brightness, t, p),
            1 => (q, brightness, p),
            2 => (p, brightness, t),
            3 => (p, q, brightness),
            4 => (t, p, brightness),
            _ => (brightness, p, q)
        };
        return Color.FromArgb(255, (byte)Math.Round(r * 255), (byte)Math.Round(g * 255), (byte)Math.Round(b * 255));
    }
}
