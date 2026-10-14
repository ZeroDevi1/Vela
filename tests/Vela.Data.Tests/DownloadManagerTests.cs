using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Vela.Core;
using Vela.Network;

namespace Vela.Data.Tests;

public class DownloadManagerTests : TemporaryDirectoryTest
{
    private static readonly byte[] Movie = [.. Enumerable.Range(0, 5000).Select(value => (byte)(value % 251))];
    private static readonly MediaItem Item = new() { Id = "item1", ServerId = "srv", Name = "Movie", Kind = MediaItemKind.Movie };

    /// <summary>媒体服务器桩：原文件支持 Range；HLS 主列表 → 媒体列表（初始化段 + 3 个分片）。记录收到的请求。</summary>
    private sealed class MediaHandler : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];
        /// <summary>原文件请求返回到第几个字节后中断（模拟断线）；null 为完整返回。</summary>
        public int? CutAfter { get; set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            lock (Requests) Requests.Add($"{path}{request.RequestUri.Query}|{request.Headers.Range}");
            if (!request.RequestUri.Query.Contains("api_key=tok")) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));
            HttpResponseMessage Text(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body) };
            return Task.FromResult(path switch
            {
                "/emby/Videos/item1/stream.mkv" => File(request.Headers.Range),
                "/emby/videos/item1/master.m3u8" => Text("#EXTM3U\n#EXT-X-STREAM-INF:BANDWIDTH=1000\nmain.m3u8?x=1\n"),
                "/emby/videos/item1/main.m3u8" => Text("#EXTM3U\n#EXT-X-MAP:URI=\"init.mp4?x=1\"\n#EXTINF:6,\nseg/0.m4s?x=1\n#EXTINF:6,\nseg/1.m4s?x=1\n#EXTINF:3,\nseg/2.m4s?x=1\n#EXT-X-ENDLIST\n"),
                _ when path.StartsWith("/emby/videos/item1/", StringComparison.Ordinal) => new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(Encoding.UTF8.GetBytes(path))
                },
                _ => new HttpResponseMessage(HttpStatusCode.NotFound)
            });
        }

        private HttpResponseMessage File(RangeHeaderValue? range)
        {
            var start = (int)(range?.Ranges.First().From ?? 0);
            var end = CutAfter is { } cut ? Math.Min(cut, Movie.Length) : Movie.Length;
            var content = new ByteArrayContent(Movie[start..end]);
            // 声明的长度是完整剩余长度：中断时实际收到的少于声明，下载方应判为不完整。
            content.Headers.ContentLength = Movie.Length - start;
            return new HttpResponseMessage(start > 0 ? HttpStatusCode.PartialContent : HttpStatusCode.OK) { Content = content };
        }
    }

    private static MediaServerClient Client(HttpMessageHandler handler) => new(
        "srv", new Uri("https://media.test/emby"), MediaServerKind.Emby, "u", "tok", new ClientIdentity("PC", "dev", "1"), new HttpApiClient(handler));

    private DownloadManager Manager(MediaHandler handler) => new(Root, _ => Client(handler), handler);

    private static async Task<DownloadRecord> WaitAsync(DownloadManager manager, Func<DownloadRecord, bool> done)
    {
        for (var attempt = 0; attempt < 200; attempt++)
        {
            if (manager.Records.FirstOrDefault() is { } record && done(record)) return record;
            await Task.Delay(25, TestContext.Current.CancellationToken);
        }
        throw new TimeoutException($"下载未结束：{manager.Records.FirstOrDefault()}");
    }

    private static DownloadSource FileSource => new(new Uri("https://media.test/emby/Videos/item1/stream.mkv?Static=true&api_key=tok"), false, "mkv", null);

    [Fact]
    public async Task OriginalFileDownloadsAndRecordOmitsToken()
    {
        var handler = new MediaHandler();
        using var manager = Manager(handler);

        Assert.True(manager.Enqueue(Item, "Movie", null, FileSource, DownloadQuality.Original, null));
        var record = await WaitAsync(manager, record => record.State is DownloadState.Completed or DownloadState.Failed);

        Assert.Equal(DownloadState.Completed, record.State);
        Assert.Equal(Movie, File.ReadAllBytes(manager.LocalPath(record)!));
        Assert.Equal(Movie.Length, record.FileSize);
        Assert.Equal("/Videos/item1/stream.mkv?Static=true", record.SourcePath);
        Assert.DoesNotContain("tok", File.ReadAllText(Path.Combine(Root, "downloads.json")));
        // 同一画质已完成：不重复加入。
        Assert.False(manager.Enqueue(Item, "Movie", null, FileSource, DownloadQuality.Original, null));
    }

    [Fact]
    public async Task InterruptedFileFailsThenResumesFromPartialFile()
    {
        var handler = new MediaHandler { CutAfter = 2000 };
        using (var manager = Manager(handler))
        {
            manager.Enqueue(Item, "Movie", null, FileSource, DownloadQuality.Original, null);
            var failed = await WaitAsync(manager, record => record.State is DownloadState.Completed or DownloadState.Failed);
            Assert.Equal(DownloadState.Failed, failed.State);
        }
        Assert.Equal(2000, new FileInfo(Path.Combine(Root, "Downloads", "srv_item1_original.mkv.part")).Length);

        // 重试：失败的记录被替换，从 .part 末尾续传。
        handler.CutAfter = null;
        using var retry = Manager(handler);
        Assert.True(retry.Enqueue(Item, "Movie", null, FileSource, DownloadQuality.Original, null));
        var record = await WaitAsync(retry, record => record.State == DownloadState.Completed);
        Assert.Equal(Movie, File.ReadAllBytes(retry.LocalPath(record)!));
        Assert.Contains(handler.Requests, request => request.EndsWith("|bytes=2000-", StringComparison.Ordinal));
    }

    [Fact]
    public async Task HlsDownloadWritesLocalPlaylistWithLocalSegments()
    {
        var handler = new MediaHandler();
        using var manager = Manager(handler);
        var source = new DownloadSource(new Uri("https://media.test/emby/videos/item1/master.m3u8?PlaySessionId=ps&api_key=tok"), true, "m3u8", "ps");

        manager.Enqueue(Item, "Movie", null, source, DownloadQuality.Medium, null);
        var record = await WaitAsync(manager, record => record.State is DownloadState.Completed or DownloadState.Failed);

        Assert.Equal(DownloadState.Completed, record.State);
        var playlist = File.ReadAllText(manager.LocalPath(record)!);
        Assert.Contains("#EXT-X-MAP:URI=\"init.mp4\"", playlist);
        Assert.Contains("\n00000.m4s\n", playlist);
        Assert.Contains("\n00002.m4s\n", playlist);
        Assert.DoesNotContain("tok", playlist);
        var directory = Path.GetDirectoryName(manager.LocalPath(record))!;
        Assert.Equal("/emby/videos/item1/seg/1.m4s", File.ReadAllText(Path.Combine(directory, "00001.m4s")));
    }

    [Fact]
    public async Task InterruptedRecordsResumeAfterRestart()
    {
        var handler = new MediaHandler();
        var record = DownloadRecord.Create("srv", "item1", "Movie", null, null, DownloadQuality.Original, false) with
        {
            State = DownloadState.Downloading, SourcePath = "/Videos/item1/stream.mkv?Static=true", RelativePath = "srv_item1_original.mkv"
        };
        File.WriteAllText(Path.Combine(Root, "downloads.json"), System.Text.Json.JsonSerializer.Serialize(new[] { record }));

        using var manager = Manager(handler);
        manager.ResumeInterrupted();
        var resumed = await WaitAsync(manager, candidate => candidate.State is DownloadState.Completed or DownloadState.Failed);

        Assert.Equal(DownloadState.Completed, resumed.State);
    }

    [Fact]
    public void RelativePathDropsTokenAndServerSubPath()
    {
        Assert.Equal(
            "/videos/1/master.m3u8?PlaySessionId=ps&VideoBitrate=4000000",
            DownloadManager.RelativeWithoutToken(
                new Uri("https://h/emby/videos/1/master.m3u8?PlaySessionId=ps&api_key=secret&VideoBitrate=4000000"), new Uri("https://h/emby")));
    }
}
