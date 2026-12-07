using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MaimaiTimingAlign.Features.ChartAudio;

internal sealed record VideoSource(string Bvid, int Page)
{
    public Uri Url => new($"https://www.bilibili.com/video/{Bvid}?p={Page}");

    public static bool IsValid(string? bvid, int page) => page > 0 && bvid is not null
        && Regex.IsMatch(bvid, @"\ABV[A-Za-z0-9]{10}\z", RegexOptions.CultureInvariant);
}

internal sealed record ChartEntry(string Title, string Artist, string? TitleKana, string[] Aliases,
    string Type, int Difficulty, string? Level, VideoSource? Video)
{
    public bool Matches(string[] terms) => terms.All(term => Contains(Title, term) || Contains(Artist, term)
        || Contains(TitleKana, term) || Aliases.Any(alias => Contains(alias, term)));

    private static bool Contains(string? field, string term) =>
        field?.Contains(term, StringComparison.OrdinalIgnoreCase) == true;
}

internal sealed record ChartCatalogResult(ChartEntry[] Charts, bool UsedOfflineCache);
internal sealed record ChartCacheInfo(string Version, DateTimeOffset CheckedAt, int ChartCount, int MatchedCount);
internal sealed record ChartCacheUpdate(ChartCacheInfo Info, bool Changed);

internal sealed class ChartCatalog(HttpClient client, string cacheDirectory)
{
    private static readonly Uri Root = new("https://nickbit-maigen-images.oss-cn-shanghai.aliyuncs.com/metadata_json/");
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };
    private const string ChartsFile = "mai_fusion_data.json";
    private const string AssetsFile = "asset-manifest.json";
    private const int CacheSchema = 1;
    private readonly SemaphoreSlim cacheLock = new(1);

    public string CachePath { get; } = Path.Combine(cacheDirectory, "catalog.json");

    private sealed record Release(string? Kind, int SchemaVersion, string? GameType, string? ReleaseRevision,
        string? MetadataStoreVersion, long StateRowVersion, Dictionary<string, string>? Files);
    private sealed record Song(string? Title, string? Artist, string? TitleKana, string[]? Aliases, Chart[] ChartsInfo);
    private sealed record Chart(string Type, int Difficulty, string? LevelCn, string? LevelLatest);
    private sealed record Manifest(string? GameType, string? ReleaseRevision, string? MetadataStoreVersion, Asset[] Assets);
    private sealed record Asset(string? SongTitle, string? Artist, string ChartType, int Difficulty,
        string? SourceId, int? SourcePid, string? SourceUrl, string? ReviewStatus, bool IsPlaceholder);
    private sealed record Snapshot(int Schema, DateTimeOffset CheckedAt, string Revision, string Version, ChartEntry[] Charts);

    public async Task<ChartCatalogResult> LoadAsync(CancellationToken token)
    {
        await cacheLock.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var cache = await ReadCacheAsync(CachePath, token).ConfigureAwait(false);
            if (cache is not null && DateTimeOffset.UtcNow - cache.CheckedAt < TimeSpan.FromDays(1))
                return new(cache.Charts, false);

            Snapshot updated;
            try { updated = await CheckOnlineAsync(cache, token).ConfigureAwait(false); }
            catch (IOException) when (cache is not null) { return new(cache.Charts, true); }

            try { await WriteCacheAsync(CachePath, updated, token).ConfigureAwait(false); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Trace.TraceWarning("谱面目录缓存写入失败：{0}", ex.Message);
            }
            return new(updated.Charts, false);
        }
        finally { cacheLock.Release(); }
    }

    public async Task<ChartCacheInfo?> GetCacheInfoAsync(CancellationToken token)
    {
        var cache = await ReadCacheAsync(CachePath, token).ConfigureAwait(false);
        return cache is null ? null : Describe(cache);
    }

    public async Task<ChartCacheUpdate> RefreshAsync(CancellationToken token)
    {
        await cacheLock.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var cache = await ReadCacheAsync(CachePath, token).ConfigureAwait(false);
            var updated = await CheckOnlineAsync(cache, token).ConfigureAwait(false);
            await WriteCacheAsync(CachePath, updated, token).ConfigureAwait(false);
            return new(Describe(updated), !HasSameRelease(cache, updated.Revision, updated.Version));
        }
        finally { cacheLock.Release(); }
    }

    public async Task ClearAsync(CancellationToken token)
    {
        await cacheLock.WaitAsync(token).ConfigureAwait(false);
        try { File.Delete(CachePath); }
        catch (DirectoryNotFoundException) { }
        finally { cacheLock.Release(); }
    }

    private static ChartCacheInfo Describe(Snapshot snapshot) => new(snapshot.Version, snapshot.CheckedAt,
        snapshot.Charts.Length, snapshot.Charts.Count(chart => chart.Video is not null));

    private static bool HasSameRelease(Snapshot? cache, string revision, string version) =>
        cache is not null && cache.Revision == revision && cache.Version == version;

    private async Task<Snapshot> CheckOnlineAsync(Snapshot? cache, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            return await FetchAsync(cache, timeout.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (!token.IsCancellationRequested &&
            ex is HttpRequestException or IOException or JsonException or InvalidDataException or OperationCanceledException)
        {
            Trace.TraceWarning("谱面目录更新失败：{0}", ex.Message);
            throw new IOException("无法获取谱面目录，请检查网络后重试。", ex);
        }
    }

    private async Task<Snapshot> FetchAsync(Snapshot? cache, CancellationToken token)
    {
        var active = await FetchJsonAsync<Release>(new(Root, "active-release.json"), token).ConfigureAwait(false);
        if (active is not { Kind: "catalog_active_release", SchemaVersion: 1, GameType: "maimai",
                ReleaseRevision: { } revision, MetadataStoreVersion: { Length: > 0 } version, StateRowVersion: > 0 }
            || !Regex.IsMatch(revision, @"\A[A-Za-z0-9][A-Za-z0-9_.-]{0,159}\z", RegexOptions.CultureInvariant))
            throw new InvalidDataException("谱面目录发布索引格式无效。");

        if (cache is not null && HasSameRelease(cache, revision, version))
            return cache with { CheckedAt = DateTimeOffset.UtcNow };

        var releaseRoot = new Uri(Root, $"releases/{revision}/");
        var descriptor = await FetchJsonAsync<Release>(new(releaseRoot, "release.json"), token).ConfigureAwait(false);
        if (descriptor is not { SchemaVersion: 1, GameType: "maimai", Files: { } files }
            || descriptor.ReleaseRevision != revision || descriptor.MetadataStoreVersion != version
            || files.GetValueOrDefault("chart_metadata") != ChartsFile || files.GetValueOrDefault("asset_manifest") != AssetsFile)
            throw new InvalidDataException("谱面目录发布描述与索引版本不一致。");

        var songsTask = FetchJsonAsync<Song[]>(new(releaseRoot, ChartsFile), token);
        var manifestTask = FetchJsonAsync<Manifest>(new(releaseRoot, AssetsFile), token);
        await Task.WhenAll(songsTask, manifestTask).ConfigureAwait(false);
        var manifest = await manifestTask.ConfigureAwait(false);
        if (manifest is not { GameType: "maimai", Assets: { } assets } || manifest.MetadataStoreVersion != version
            || (manifest.ReleaseRevision is not null && manifest.ReleaseRevision != revision))
            throw new InvalidDataException("视频清单与谱面目录版本不一致。");

        var charts = Join(await songsTask.ConfigureAwait(false), assets);
        return new(CacheSchema, DateTimeOffset.UtcNow, revision, version, charts);
    }

    private static ChartEntry[] Join(Song[] songs, Asset[] assets)
    {
        var videos = new Dictionary<(string Title, string Artist, string Type, int Difficulty), VideoSource>();
        foreach (var asset in assets)
        {
            if (asset is not { ReviewStatus: "reviewed", IsPlaceholder: false, SourcePid: { } page }
                || NormalizeTitle(asset.SongTitle) is not { } title || !HasValidReference(asset, page)) continue;
            // A manually reviewed entry can have source_type "manual" and still point to Bilibili.
            var key = (title, asset.Artist?.Trim() ?? "", asset.ChartType, asset.Difficulty);
            if (!videos.TryAdd(key, new(asset.SourceId!, page)))
                throw new InvalidDataException("视频清单存在重复的谱面匹配。");
        }

        var entries = new List<ChartEntry>();
        foreach (var song in songs)
        {
            if (song is null || NormalizeTitle(song.Title) is not { } title || song.ChartsInfo is null)
                throw new InvalidDataException("曲目表缺少歌曲或谱面信息。");
            var artist = song.Artist?.Trim() ?? "";
            var aliases = song.Aliases ?? [];
            foreach (var chart in song.ChartsInfo)
            {
                if (chart?.Type is not ("standard" or "dx" or "utage" or "buddy"))
                    throw new InvalidDataException("曲目表包含未知的谱面类型。");
                videos.Remove((title, artist, chart.Type, chart.Difficulty), out var video);
                entries.Add(new(title, artist, song.TitleKana, aliases, chart.Type, chart.Difficulty,
                    chart.LevelCn ?? chart.LevelLatest, video));
            }
        }
        if (entries.Count == 0 || videos.Count > 0)
            throw new InvalidDataException("曲目表为空或视频清单包含未关联的谱面。");
        return entries.OrderBy(entry => entry.Title, StringComparer.OrdinalIgnoreCase)
            .ThenBy(entry => entry.Artist, StringComparer.OrdinalIgnoreCase)
            .ThenBy(entry => entry.Type == "standard" ? 0 : 1)
            .ThenBy(entry => entry.Difficulty).ToArray();
    }

    private static string? NormalizeTitle(string? title) => title == "\u3000" ? title
        : string.IsNullOrWhiteSpace(title) ? null : title.Trim();

    private static bool HasValidReference(Asset asset, int sourcePage)
    {
        if (!VideoSource.IsValid(asset.SourceId, sourcePage)
            || !Uri.TryCreate(asset.SourceUrl, UriKind.Absolute, out var url)
            || url.Scheme is not ("https" or "http")
            || !(url.Host == "bilibili.com" || url.Host.EndsWith(".bilibili.com", StringComparison.Ordinal))
            || url.AbsolutePath.TrimEnd('/') != $"/video/{asset.SourceId}") return false;

        var page = url.Query.TrimStart('?').Split('&').FirstOrDefault(value => value.StartsWith("p=", StringComparison.Ordinal));
        return page is null || (int.TryParse(page.AsSpan(2), out var number) && number == sourcePage);
    }

    private async Task<T> FetchJsonAsync<T>(Uri uri, CancellationToken token)
    {
        using var response = await client.GetAsync(uri, token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var bytes = await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false);
        var json = bytes.AsMemory();
        if (bytes.AsSpan().StartsWith("\uFEFF"u8)) json = json[3..];
        return JsonSerializer.Deserialize<T>(json.Span, Json) ?? throw new InvalidDataException("谱面目录数据为空。");
    }

    private static async Task<Snapshot?> ReadCacheAsync(string path, CancellationToken token)
    {
        try
        {
            await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 4096, useAsync: true);
            var cache = await JsonSerializer.DeserializeAsync<Snapshot>(file, Json, token).ConfigureAwait(false);
            return cache is { Schema: CacheSchema, Revision.Length: > 0, Version.Length: > 0, Charts.Length: > 0 }
                && Array.TrueForAll(cache.Charts, chart => chart is { Title: not null, Artist: not null, Aliases: not null }) ? cache : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private static async Task WriteCacheAsync(string path, Snapshot snapshot, CancellationToken token)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            await using (var file = File.Create(temporary))
                await JsonSerializer.SerializeAsync(file, snapshot, Json, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            File.Move(temporary, path, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }
}
