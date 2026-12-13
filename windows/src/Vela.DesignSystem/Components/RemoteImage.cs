using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace Vela.DesignSystem;

/// <summary>间距、圆角与 Vela 品牌色彩锚点的统一取值（DIP / sRGB）。</summary>
public static class VelaTheme
{
    public const double SpacingXS = 4;
    public const double SpacingS = 8;
    public const double SpacingM = 12;
    public const double SpacingL = 16;
    public const double SpacingXL = 24;
    /// <summary>卡片画面与浮层的圆角，与系统 OverlayCornerRadius 同值。</summary>
    public const double CardRadius = 10;
    /// <summary>首页影院展台主画框圆角。</summary>
    public const double StageRadius = 16;
    /// <summary>控件与图片上小角标的圆角，与系统 ControlCornerRadius 同值。</summary>
    public const double ControlRadius = 4;
    /// <summary>主窗口高标题栏的高度（含搜索框时的 Windows 11 规范值）。页面内容默认从它下方开始；沉浸式头图延伸到它下面。</summary>
    public const double TitleBarHeight = 48;

    /// <summary>Vela 源品牌色锚点（specs/brand-and-tokens.md）：浅色主蓝 #1565C0、深色亮蓝 #64B5F6、辅助紫 #7C4DFF。</summary>
    public static readonly Windows.UI.Color BrandBlueLight = Windows.UI.Color.FromArgb(255, 0x15, 0x65, 0xC0);
    public static readonly Windows.UI.Color BrandBlueDark = Windows.UI.Color.FromArgb(255, 0x64, 0xB5, 0xF6);
    public static readonly Windows.UI.Color BrandViolet = Windows.UI.Color.FromArgb(255, 0x7C, 0x4D, 0xFF);
    public static readonly Windows.UI.Color RatingGold = Windows.UI.Color.FromArgb(255, 0xFF, 0xD5, 0x4F);
}

/// <summary>
/// 经磁盘缓存加载的远程图片：加载中或失败时显示灰底图标占位，加载完成后显示图片。
/// 已解码的位图在进程内按地址缓存（最近使用的若干张），列表滚动复用时不闪烁。只在界面线程使用。
/// </summary>
public sealed partial class RemoteImage : Grid
{
    /// <summary>把图片地址解析为本地文件路径（磁盘缓存 / 下载）；失败返回 null。由应用启动时设置，未设置时只显示占位。</summary>
    public static Func<Uri, Task<string?>>? Loader { get; set; }

    /// <summary>支持取消的磁盘缓存 / 下载加载器；优先于 <see cref="Loader"/> 使用，控件卸载或切换地址时立即取消在途请求。</summary>
    public static Func<Uri, CancellationToken, Task<string?>>? CancellableLoader { get; set; }

    /// <summary>将指定图片保存到设备的处理回调（由应用启动时设置）；触发方式覆盖 PC 右键、触屏长按与菜单键。</summary>
    public static Func<Uri, string?, Task>? SaveHandler { get; set; }

    /// <summary>内存中保留的已解码位图数量上限。经验值：约覆盖几屏卡片，海报按显示宽度解码后每张几百 KB。</summary>
    private const int MemoryLimit = 300;
    private static readonly Dictionary<Uri, LinkedListNode<(Uri Url, BitmapImage Image)>> Memory = [];
    private static readonly LinkedList<(Uri Url, BitmapImage Image)> MemoryOrder = new();

    private readonly Image _image = new() { Stretch = Stretch.UniformToFill, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly FontIcon _placeholder = new() { FontSize = 24, Opacity = 0.4 };
    private Uri? _source;
    private CancellationTokenSource? _loadCts;

    /// <param name="placeholderGlyph">占位图标（Segoe Fluent Icons 字形）；空字符串只显示灰底。</param>
    public RemoteImage(string placeholderGlyph = "")
    {
        // 占位底色用样式而不是取出的画刷，才能跟随主题切换；调用方可用本地 Background 覆盖（如透明的 Logo）。
        Style = VelaStyles.ImagePlaceholder;
        _placeholder.Glyph = placeholderGlyph;
        Children.Add(_placeholder);
        Children.Add(_image);
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        ContextRequested += OnContextRequested;
    }

    /// <summary>是否响应右键 / 长按弹出「保存图片…」菜单；嵌入自带上下文菜单的卡片时设为 false。</summary>
    public bool EnableContextSave { get; set; } = true;

    /// <summary>保存时使用的高清原图地址；未设置时使用当前显示的 <see cref="Source"/>。</summary>
    public Uri? SaveSource { get; set; }

    /// <summary>保存时的建议文件名（不含扩展名）。</summary>
    public string? SaveName { get; set; }

    /// <summary>解码宽度（像素）：按显示尺寸解码，避免把大图完整解码进内存。0 为原始尺寸。</summary>
    public int DecodePixelWidth { get; set; }

    /// <summary>主图地址 404 或下载失败时的回退图片地址（如无章节缩略图时回退剧照）。</summary>
    public Uri? FallbackSource { get; set; }

    /// <summary>占位图标字形；空字符串只显示底色。</summary>
    public string PlaceholderGlyph
    {
        get => _placeholder.Glyph;
        set => _placeholder.Glyph = value;
    }

    public Stretch Stretch
    {
        get => _image.Stretch;
        set => _image.Stretch = value;
    }

    /// <summary>图片地址；null 时显示占位。卡片被复用到别的条目时不残留旧图；未挂入可视树时延迟到 Loaded 后再发起网络请求。</summary>
    public Uri? Source
    {
        get => _source;
        set
        {
            if (_source == value) return;
            _source = value;
            CancelPending();
            _image.Source = null;
            _placeholder.Visibility = Visibility.Visible;
            if (value is null) return;
            if (TryShowFromMemory(value)) return;
            if (IsLoaded) StartLoad(value);
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_source is not { } url || _image.Source is not null) return;
        if (TryShowFromMemory(url)) return;
        StartLoad(url);
    }

    private void OnUnloaded(object sender, RoutedEventArgs e) => CancelPending();

    private bool TryShowFromMemory(Uri url)
    {
        if (!Memory.TryGetValue(url, out var node)) return false;
        MemoryOrder.Remove(node);
        MemoryOrder.AddFirst(node);
        Show(node.Value.Image);
        return true;
    }

    private void StartLoad(Uri url)
    {
        CancelPending();
        var cts = new CancellationTokenSource();
        _loadCts = cts;
        _ = LoadAsync(url, cts);
    }

    private void CancelPending()
    {
        if (_loadCts is not { } cts) return;
        _loadCts = null;
        cts.Cancel();
    }

    private void Show(BitmapImage image)
    {
        _image.Source = image;
        _placeholder.Visibility = Visibility.Collapsed;
    }

    private static Task<string?> ResolvePathAsync(Uri url, CancellationToken cancellationToken)
    {
        if (CancellableLoader is { } cancellable) return cancellable(url, cancellationToken);
        if (Loader is { } loader) return loader(url);
        return Task.FromResult<string?>(null);
    }

    private async Task LoadAsync(Uri url, CancellationTokenSource cts)
    {
        var token = cts.Token;
        try
        {
            if (url.IsFile)
            {
                if (token.IsCancellationRequested || _source != url || !IsLoaded || !File.Exists(url.LocalPath)) return;
                var local = new BitmapImage { UriSource = url };
                if (DecodePixelWidth > 0) local.DecodePixelWidth = DecodePixelWidth;
                Remember(url, local);
                Show(local);
                return;
            }
            var path = await ResolvePathAsync(url, token);
            if (token.IsCancellationRequested || _source != url || !IsLoaded) return;
            if (path is null && FallbackSource is { } fallback && fallback != url)
            {
                if (TryShowFromMemory(fallback)) return;
                path = await ResolvePathAsync(fallback, token);
                if (token.IsCancellationRequested || _source != url || !IsLoaded || path is null) return;
                var fbBitmap = new BitmapImage { UriSource = new Uri(path) };
                if (DecodePixelWidth > 0) fbBitmap.DecodePixelWidth = DecodePixelWidth;
                Remember(fallback, fbBitmap);
                Show(fbBitmap);
                return;
            }
            if (path is null) return;
            var bitmap = new BitmapImage { UriSource = new Uri(path) };
            if (DecodePixelWidth > 0) bitmap.DecodePixelWidth = DecodePixelWidth;
            Remember(url, bitmap);
            Show(bitmap);
        }
        catch (OperationCanceledException)
        {
            // 控件卸载或地址变更导致的取消无需处理。
        }
        finally
        {
            if (ReferenceEquals(_loadCts, cts)) _loadCts = null;
            cts.Dispose();
        }
    }

    private static void Remember(Uri url, BitmapImage image)
    {
        if (Memory.ContainsKey(url)) return;
        Memory[url] = MemoryOrder.AddFirst((url, image));
        while (Memory.Count > MemoryLimit)
        {
            Memory.Remove(MemoryOrder.Last!.Value.Url);
            MemoryOrder.RemoveLast();
        }
    }

    /// <summary>清空内存中的位图（清除图片缓存时调用）。</summary>
    public static void ClearMemory()
    {
        Memory.Clear();
        MemoryOrder.Clear();
    }

    /// <summary>构造统一的「保存图片…」菜单项，供卡片菜单与独立右键菜单复用。</summary>
    public static MenuFlyoutItem CreateSaveMenuItem(Uri url, string? suggestedName = null, string text = "保存图片…")
    {
        var item = new MenuFlyoutItem
        {
            Text = text,
            Icon = new FontIcon { Glyph = "\uE74E" }
        };
        item.Click += (_, _) =>
        {
            if (SaveHandler is { } handler) _ = handler(url, suggestedName);
        };
        return item;
    }

    /// <summary>构造仅含「保存图片…」的右键菜单。</summary>
    public static MenuFlyout CreateSaveFlyout(Uri url, string? suggestedName = null, string text = "保存图片…") =>
        new() { Items = { CreateSaveMenuItem(url, suggestedName, text) } };

    private void OnContextRequested(UIElement sender, ContextRequestedEventArgs args)
    {
        if (!EnableContextSave || SaveHandler is null) return;
        var target = SaveSource ?? _source;
        if (target is null) return;
        args.Handled = true;
        var flyout = CreateSaveFlyout(target, SaveName);
        if (args.TryGetPosition(this, out var point)) flyout.ShowAt(this, point);
        else flyout.ShowAt(this);
    }
}
