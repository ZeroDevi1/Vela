using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Vela.Domain;
using Vela.Infrastructure;

namespace Vela.App;

public sealed partial class SeerrWindow
{
    public sealed record RequestRow(SeerrRequestRecord Record, string Name, bool TitleFailed)
    {
        public string Details => string.Join(" · ", new[] { Record.SeasonLabel,
            Record.CreatedAt is { } date ? date.ToLocalTime().ToString("yyyy-MM-dd HH:mm zzz") : "请求时间未知",
            Record.MediaStatus switch { 2 => "媒体待处理", 3 => "媒体处理中", 4 => "媒体部分可用", 5 => "媒体可用", 6 => "媒体已屏蔽", 7 => "媒体已删除", _ => "媒体状态未知" },
            TitleFailed ? "作品信息未能读取，可重试" : "" }.Where(x => x.Length > 0));
    }
    private SeerrRequestPage? _requests;
    private CatalogMediaType? _requestType;
    private string? _quotaText;
    private async void RequestsClicked(object sender, RoutedEventArgs e) => await RunAsync(token => ReadRequestsAsync(0,
        RequestType.SelectedIndex switch { 1 => CatalogMediaType.Movie, 2 => CatalogMediaType.Tv, _ => null }, token));
    private async Task ReadRequestsAsync(int start, CatalogMediaType? type, CancellationToken token)
    {
        if (!_verified || _connection is null) throw new InvalidOperationException();
        using var client = new SeerrClient(_connection);
        try
        {
            var page = await client.GetRequestsAsync(start, type, token);
            // 同页多季/多版本请求共用一次目录读取；单个目录失败不丢弃真实请求记录。
            using var gate = new SemaphoreSlim(4);
            var titles = page.Items.Where(x => x.TmdbId.HasValue && x.MediaType.HasValue).Select(x => (Type: x.MediaType!.Value, Id: x.TmdbId!.Value)).Distinct()
                .ToDictionary(key => key, key => ReadNameAsync(key.Type, key.Id));
            async Task<string?> ReadNameAsync(CatalogMediaType mediaType, int id)
            {
                await gate.WaitAsync(token);
                try { return (await client.GetTitleAsync(mediaType, id, token)).Title.Name; }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
                catch (HttpRequestException error) when (error.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden) { throw; }
                catch (Exception error) when (error is HttpRequestException or OperationCanceledException or InvalidDataException or System.Text.Json.JsonException) { return null; }
                finally { gate.Release(); }
            }
            await Task.WhenAll(titles.Values);
            token.ThrowIfCancellationRequested(); if (_closed) return;
            var rows = page.Items.Select(record =>
            {
                var hasIdentity = record.MediaType is { } mediaType && record.TmdbId is { } id;
                var name = hasIdentity ? titles[(record.MediaType!.Value, record.TmdbId!.Value)].Result : null;
                return new RequestRow(record, name ?? (record.TmdbId is { } tmdb ? $"TMDB {tmdb} · 作品信息未读取" : "缺少目录身份的请求"), hasIdentity && name is null);
            }).ToArray();
            _requests = page; _requestType = type; RequestList.ItemsSource = rows;
            RequestLabel.Text = $"{(type == CatalogMediaType.Movie ? "电影" : type == CatalogMediaType.Tv ? "剧集" : "全部")} · 第 {start / 20 + 1} 页 · {page.Items.Count} 条 · 总数{(page.Total?.ToString() ?? "未知")} · {DateTimeOffset.Now:HH:mm:ss} 更新";
        }
        catch
        {
            if (!_closed) RequestLabel.Text = _requests is null ? "请求列表未读取成功。" : $"第 {_requests.Start / 20 + 1} 页为旧结果；本次读取失败或取消。";
            throw;
        }
    }
    private async void QuotasClicked(object sender, RoutedEventArgs e) => await RunAsync(async token =>
    {
        using var client = new SeerrClient(_connection ?? throw new InvalidOperationException());
        try
        {
            var quotas = await client.GetQuotasAsync(token); token.ThrowIfCancellationRequested(); if (_closed) return;
            _quotaText = $"电影：{quotas.Movie.Describe("部")}\n剧集：{quotas.Tv.Describe("季")}\n{DateTimeOffset.Now:HH:mm:ss} 更新；额度不代表已获请求权限。";
            QuotaLabel.Text = _quotaText;
        }
        catch { if (!_closed) QuotaLabel.Text = _quotaText is null ? "额度读取失败，当前额度未知。" : _quotaText + "\n刷新失败，以上为旧额度。"; throw; }
    });
    private async void RequestPreviousClicked(object sender, RoutedEventArgs e)
    {
        if (_requests is { Start: > 0 } page) await RunAsync(token => ReadRequestsAsync(page.Start - 20, _requestType, token));
    }
    private async void RequestNextClicked(object sender, RoutedEventArgs e)
    {
        if (_requests is { HasNext: true } page) await RunAsync(token => ReadRequestsAsync(page.Start + 20, _requestType, token));
    }
    private async void RequestClicked(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not RequestRow { Record: { MediaType: { } type, TmdbId: { } id } }) return;
        await RunAsync(token => ShowTitleAsync(type, id, token));
    }
    private void ClearRequests()
    {
        _requests = null; _requestType = null; _quotaText = null; RequestList.ItemsSource = null;
        RequestLabel.Text = "只显示当前 Seerr 用户的请求。"; QuotaLabel.Text = "额度尚未读取。";
    }
}
