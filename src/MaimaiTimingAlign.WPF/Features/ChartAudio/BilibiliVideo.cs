using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json.Serialization;

namespace MaimaiTimingAlign.Features.ChartAudio;

internal sealed class BilibiliVideo(HttpClient client, string mediaDirectory)
{
    private const string Api = "https://api.bilibili.com/";
    private const int MaxVideoBytes = 256 * 1024 * 1024;

    public string MediaDirectory { get; } = mediaDirectory;

    private sealed record Response<T>(int? Code, string? Message, T? Data);
    private sealed record VideoDetails(Part[]? Pages);
    private sealed record Part(int Page, long Cid);
    private sealed record Playback(string? Format, Segment[]? Durl);
    private sealed record Segment(string? Url, [property: JsonPropertyName("backup_url")] string[]? BackupUrls);

    public async Task<string> DownloadAsync(VideoSource source, IProgress<int?> progress, CancellationToken token)
    {
        if (!VideoSource.IsValid(source.Bvid, source.Page)) throw new InvalidDataException("B 站视频或分 P 无效。");

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));
        try
        {
            return await DownloadCoreAsync(source, progress, timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new IOException("B 站视频下载超时，请重试。");
        }
    }

    private async Task<string> DownloadCoreAsync(VideoSource source, IProgress<int?> progress, CancellationToken token)
    {
        var video = await GetAsync<VideoDetails>($"x/web-interface/view?bvid={source.Bvid}", source.Url, token).ConfigureAwait(false);
        var part = video.Pages?.FirstOrDefault(part => part.Page == source.Page && part.Cid > 0)
            ?? throw new InvalidDataException($"B 站视频已找不到第 {source.Page} P。");

        var name = FormattableString.Invariant($"{source.Bvid}-P{source.Page}-{part.Cid}.mp4");
        var destination = Path.Combine(MediaDirectory, name);
        if (File.Exists(destination)) return destination;

        Directory.CreateDirectory(MediaDirectory);
        var temporary = $"{destination}.{Guid.NewGuid():N}.part";
        Exception? lastFailure = null;
        try
        {
            // The HTML5 MP4 stream contains both video and audio. Try 480p if 720p is unavailable.
            foreach (var quality in new[] { 64, 32 })
            {
                var route = FormattableString.Invariant($"x/player/playurl?bvid={source.Bvid}&cid={part.Cid}&fnval=1&qn={quality}&platform=html5");
                var playback = await GetAsync<Playback>(route, source.Url, token).ConfigureAwait(false);
                if (playback.Format?.StartsWith("mp4", StringComparison.Ordinal) != true || playback.Durl is not [{ } segment])
                    continue;
                var urls = new[] { segment.Url }.Concat(segment.BackupUrls ?? [])
                    .Distinct(StringComparer.Ordinal).Select(ToVideoUri).OfType<Uri>();
                foreach (var url in urls)
                {
                    progress.Report(null);
                    try { await SaveVideoAsync(url, source.Url, temporary, progress, token).ConfigureAwait(false); }
                    catch (Exception ex) when (ex is HttpRequestException or HttpIOException or InvalidDataException or EndOfStreamException)
                    {
                        lastFailure = ex;
                        continue;
                    }
                    token.ThrowIfCancellationRequested();
                    // Each draft keeps the path it opened. Concurrent downloads can share the published file.
                    try { File.Move(temporary, destination); }
                    catch (IOException) when (File.Exists(destination)) { }
                    return destination;
                }
            }
            throw lastFailure is null ? new InvalidDataException("B 站没有返回可下载的完整 MP4 视频。")
                : new IOException("无法下载 B 站视频，请稍后重试。", lastFailure);
        }
        finally { File.Delete(temporary); }
    }

    private async Task<T> GetAsync<T>(string route, Uri referer, CancellationToken token)
    {
        using var request = CreateRequest(new Uri(Api + route), referer);
        using var response = await client.SendAsync(request, token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var result = await response.Content.ReadFromJsonAsync<Response<T>>(cancellationToken: token).ConfigureAwait(false);
        if (result is not { Code: 0, Data: { } data })
            throw new InvalidDataException($"B 站没有提供该视频（{result?.Code} {result?.Message}）。");
        return data;
    }

    private async Task SaveVideoAsync(Uri url, Uri referer, string path, IProgress<int?> progress, CancellationToken token)
    {
        using var request = CreateRequest(url, referer);
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        if (response.StatusCode != HttpStatusCode.OK)
            throw new HttpRequestException($"视频服务器返回 HTTP {(int)response.StatusCode}。", null, response.StatusCode);
        var length = response.Content.Headers.ContentLength;
        if (length is < 8 or > MaxVideoBytes) throw new InvalidDataException("视频文件大小无效。");

        await using var input = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        var header = new byte[8];
        await input.ReadExactlyAsync(header, token).ConfigureAwait(false);
        if (!header.AsSpan(4).SequenceEqual("ftyp"u8)) throw new InvalidDataException("下载内容不是 MP4 视频。");

        await using var output = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);
        await output.WriteAsync(header, token).ConfigureAwait(false);
        var total = header.Length;
        var previous = -1;
        var buffer = new byte[81920];
        while (true)
        {
            var read = await input.ReadAsync(buffer, token).ConfigureAwait(false);
            if (read == 0) break;
            total += read;
            if (total > MaxVideoBytes) throw new InvalidDataException("视频文件大小超出限制。");
            await output.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
            if (length is not > 0) continue;
            var percent = (int)(total * 100L / length.Value);
            if (percent == previous) continue;
            progress.Report(percent);
            previous = percent;
        }
        if (total == header.Length || (length is not null && total != length))
            throw new InvalidDataException("视频下载不完整。");
    }

    private static HttpRequestMessage CreateRequest(Uri url, Uri referer)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Referrer = referer;
        request.Headers.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64)");
        return request;
    }

    private static Uri? ToVideoUri(string? url) => Uri.TryCreate(url, UriKind.Absolute, out var uri)
        && uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && uri.UserInfo.Length == 0
        && (uri.Host.EndsWith(".bilivideo.com", StringComparison.Ordinal) || uri.Host.EndsWith(".bilivideo.cn", StringComparison.Ordinal))
        ? uri : null;
}
