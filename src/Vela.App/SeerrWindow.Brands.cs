using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Vela.Domain;
using Vela.Infrastructure;

namespace Vela.App;

public sealed partial class SeerrWindow
{
    public sealed class BrandCard(SeerrBrand brand)
    {
        public SeerrBrand Brand { get; } = brand;
        public ImageSource Logo { get; } = brand.Logo.Scheme == "ms-appx" ? new SvgImageSource(brand.Logo) : new BitmapImage(brand.Logo);
    }
    private readonly SeerrDisplayPreferencesStore _displayStore = new(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Vela", "client", "seerr-display.json"));
    private SeerrDisplayPreferences _displayPreferences = new();
    private bool _displayLoaded, _syncDisplay;
    private async Task LoadDisplayPreferencesAsync(CancellationToken token)
    {
        try
        {
            var preferences = await _displayStore.LoadAsync(token); token.ThrowIfCancellationRequested();
            _displayPreferences = preferences; _displayLoaded = true;
            if (!_closed) DisplayPreferenceStatus.Text = "显示偏好已读取。";
        }
        catch (Exception error) when (!token.IsCancellationRequested && error is IOException or System.Text.Json.JsonException or InvalidOperationException or KeyNotFoundException or UnauthorizedAccessException)
        {
            _displayLoaded = false;
            if (!_closed) DisplayPreferenceStatus.Text = "显示偏好读取失败，原文件未被覆盖；分类入口暂不显示，请修复后重新读取。";
        }
        if (!_closed) ApplyBrandDisplay();
    }
    private void ApplyBrandDisplay()
    {
        _syncDisplay = true;
        try { StudiosToggle.IsOn = _displayPreferences.Studios; NetworksToggle.IsOn = _displayPreferences.Networks; }
        finally { _syncDisplay = false; }
        var showStudios = _verified && _displayLoaded && _displayPreferences.Studios;
        var showNetworks = _verified && _displayLoaded && _displayPreferences.Networks;
        StudioSection.Visibility = showStudios ? Visibility.Visible : Visibility.Collapsed;
        NetworkSection.Visibility = showNetworks ? Visibility.Visible : Visibility.Collapsed;
        if (showStudios) StudioList.ItemsSource ??= SeerrBrand.All.Where(x => x.Kind == SeerrBrandKind.Studio).Select(x => new BrandCard(x)).ToArray();
        else StudioList.ItemsSource = null;
        if (showNetworks) NetworkList.ItemsSource ??= SeerrBrand.All.Where(x => x.Kind == SeerrBrandKind.Network).Select(x => new BrandCard(x)).ToArray();
        else NetworkList.ItemsSource = null;
    }
    private async void BrandPreferenceChanged(object sender, RoutedEventArgs e)
    {
        if (_syncDisplay || !_displayLoaded || _closed || _operation is not null) return;
        var next = new SeerrDisplayPreferences(StudiosToggle.IsOn, NetworksToggle.IsOn);
        await RunAsync(async token =>
        {
            await _displayStore.SaveAsync(next, token); _displayPreferences = next;
            if (!_closed) DisplayPreferenceStatus.Text = "显示偏好已保存，重新打开后仍会保留。";
        });
        if (!_closed) ApplyBrandDisplay();
    }
    private async void ReloadDisplayPreferencesClicked(object sender, RoutedEventArgs e) => await RunAsync(LoadDisplayPreferencesAsync);
    private async void BrandClicked(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not BrandCard card || !_verified) return;
        await RunAsync(token => ReadCatalogAsync(new(Brand: card.Brand), token, true));
    }
}
