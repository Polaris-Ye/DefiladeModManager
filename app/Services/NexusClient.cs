using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DefiladeModManager.Models;

namespace DefiladeModManager.Services;

/// <summary>Nexus API 异常（携带可读中文消息）。</summary>
public sealed class NexusException : Exception
{
    public NexusException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>
/// Nexus Mods API v1 客户端。对应旧栈 defilade-nexus。
/// 负责：拼 URL、apikey 头、错误映射、令牌桶限流（1 req/s）、429 指数退避、磁盘缓存。
/// </summary>
public sealed class NexusClient
{
    public const string ApiBase = "https://api.nexusmods.com/v1";
    public const string GraphQlBase = "https://api.nexusmods.com/v2/graphql";
    public const string GameDomain = "defilade";
    /// <summary>Defilade 在 Nexus 内部的数字游戏 ID（GET /v1/games/defilade.json 返回 id=11349）。</summary>
    public const int GameId = 11349;

    private static readonly HttpClient Http = CreateHttp();

    private static HttpClient CreateHttp()
    {
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = System.Net.DecompressionMethods.All,
            ConnectTimeout = TimeSpan.FromSeconds(15),
            PooledConnectionLifetime = TimeSpan.FromMinutes(10),
        };
        var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(30) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("DefiladeModManager/" + AppState.ReadAssemblyVersion());
        client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        return client;
    }

    private string _cacheDir;
    private readonly string _domain;
    private readonly TimeSpan _listTtl = TimeSpan.FromMinutes(10);
    private readonly TimeSpan _detailTtl = TimeSpan.FromHours(1);
    private readonly int _maxRetries = 3;

    // 令牌桶（1 req/s，突发 30）
    private readonly SemaphoreSlim _limitLock = new(1, 1);
    private readonly object _tokenGate = new();
    private double _tokens = 30;
    private const double Capacity = 30;
    private const double RefillPerSec = 1.0;
    private DateTime _lastRefill = DateTime.UtcNow;

    public NexusClient(string cacheDir, string domain = GameDomain)
    {
        _cacheDir = cacheDir;
        _domain = domain;
        try { Directory.CreateDirectory(cacheDir); } catch { /* ignore */ }
    }

    /// <summary>切换磁盘缓存目录（立即生效）。</summary>
    public void SetCacheDir(string cacheDir)
    {
        _cacheDir = cacheDir;
        try { Directory.CreateDirectory(cacheDir); } catch { /* ignore */ }
    }

    private static long UnixNow() => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    // -----------------------------------------------------------------------
    // 限流
    // -----------------------------------------------------------------------

    private async Task WaitTokenAsync(CancellationToken ct)
    {
        while (true)
        {
            TimeSpan wait;
            lock (_tokenGate)
            {
                var now = DateTime.UtcNow;
                var elapsed = (now - _lastRefill).TotalSeconds;
                _lastRefill = now;
                _tokens = Math.Min(Capacity, _tokens + elapsed * RefillPerSec);
                if (_tokens >= 1.0)
                {
                    _tokens -= 1.0;
                    return;
                }
                wait = TimeSpan.FromSeconds((1.0 - _tokens) / RefillPerSec);
            }
            await Task.Delay(wait, ct);
        }
    }

    // -----------------------------------------------------------------------
    // 磁盘缓存
    // -----------------------------------------------------------------------

    private string CachePath(string key)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(key));
        return Path.Combine(_cacheDir, Convert.ToHexString(bytes, 0, 16).ToLowerInvariant() + ".cache");
    }

    private sealed class CachedEntry
    {
        public long FetchedAt { get; set; }
        public string Body { get; set; } = "";
    }

    private string? CacheGet(string key, TimeSpan ttl)
    {
        try
        {
            var path = CachePath(key);
            if (!File.Exists(path)) return null;
            var entry = Json.Deserialize<CachedEntry>(File.ReadAllText(path, Encoding.UTF8));
            if (entry is null) return null;
            if (UnixNow() - entry.FetchedAt <= (long)ttl.TotalSeconds) return entry.Body;
        }
        catch { /* ignore */ }
        return null;
    }

    private void CachePut(string key, string body)
    {
        try
        {
            var entry = new CachedEntry { FetchedAt = UnixNow(), Body = body };
            File.WriteAllText(CachePath(key), Json.Serialize(entry), Encoding.UTF8);
        }
        catch { /* ignore */ }
    }

    // -----------------------------------------------------------------------
    // HTTP
    // -----------------------------------------------------------------------

    private static string Trim200(string s)
    {
        var t = s.Trim();
        return t.Length > 200 ? t[..200] + "…" : t;
    }

    private async Task<string> FetchRawAsync(string url, string apiKey, CancellationToken ct)
    {
        var backoff = TimeSpan.FromSeconds(1);
        for (int attempt = 0; attempt <= _maxRetries; attempt++)
        {
            await WaitTokenAsync(ct);
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                if (!string.IsNullOrEmpty(apiKey))
                {
                    req.Headers.TryAddWithoutValidation("apikey", apiKey);
                    req.Headers.TryAddWithoutValidation("X-Api-Key", apiKey);
                }
                using var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseContentRead, ct);
                var body = await resp.Content.ReadAsStringAsync(ct);
                int code = (int)resp.StatusCode;
                if (code == 200) return body;
                if (code == 401 || code == 403)
                    throw new NexusException($"鉴权失败（API key 无效或缺失）: {Trim200(body)}");
                if (code == 404)
                    throw new NexusException($"未找到: {Trim200(body)}");
                if (code == 429)
                {
                    if (attempt < _maxRetries)
                    {
                        await Task.Delay(backoff, ct);
                        backoff = TimeSpan.FromSeconds(Math.Min(60, backoff.TotalSeconds * 2));
                        continue;
                    }
                    throw new NexusException($"请求过于频繁（429），已重试 {attempt} 次");
                }
                throw new NexusException($"HTTP {code}: {Trim200(body)} ({url})");
            }
            catch (NexusException)
            {
                throw;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                if (attempt >= _maxRetries)
                    throw new NexusException($"网络/HTTP 错误: {ex.Message}", ex);
                await Task.Delay(backoff, ct);
                backoff = TimeSpan.FromSeconds(Math.Min(60, backoff.TotalSeconds * 2));
            }
        }
        throw new NexusException("重试耗尽");
    }

    private async Task<T> GetJsonAsync<T>(string url, string apiKey, TimeSpan ttl, CancellationToken ct)
    {
        var cached = CacheGet(url, ttl);
        if (cached is not null)
        {
            try
            {
                var v = Json.Deserialize<T>(cached);
                if (v is not null) return v;
            }
            catch { /* 缓存坏了就走网络 */ }
        }
        var body = await FetchRawAsync(url, apiKey, ct);
        T? parsed;
        try
        {
            parsed = Json.Deserialize<T>(body);
        }
        catch (JsonException ex)
        {
            throw new NexusException($"解析失败: {ex.Message}: {url}", ex);
        }
        if (parsed is null) throw new NexusException($"解析失败: 空响应: {url}");
        CachePut(url, body);
        return parsed;
    }

    // -----------------------------------------------------------------------
    // GraphQL（Nexus API v2）：列表 / 搜索 / 文件（v1 的 mods.json 列表端点返回 404，已不可用）
    // -----------------------------------------------------------------------

    /// <summary>POST 一个 GraphQL 查询，返回 data 节点（解析失败抛 NexusException）。</summary>
    private async Task<JsonElement> GraphQlAsync(string apiKey, string query, object? variables, TimeSpan ttl, CancellationToken ct)
    {
        var key = "gql:" + query + Json.Serialize(variables ?? new { });
        var cached = CacheGet(key, ttl);
        if (cached is not null)
        {
            try
            {
                using var doc = JsonDocument.Parse(cached);
                if (doc.RootElement.TryGetProperty("data", out var data)) return data.Clone();
            }
            catch { /* 缓存坏了走网络 */ }
        }

        var backoff = TimeSpan.FromSeconds(1);
        for (int attempt = 0; attempt <= _maxRetries; attempt++)
        {
            await WaitTokenAsync(ct);
            try
            {
                var payload = JsonSerializer.Serialize(new { query, variables = variables ?? new { } });
                using var req = new HttpRequestMessage(HttpMethod.Post, GraphQlBase)
                {
                    Content = new StringContent(payload, Encoding.UTF8, "application/json"),
                };
                if (!string.IsNullOrEmpty(apiKey))
                {
                    req.Headers.TryAddWithoutValidation("apikey", apiKey);
                    req.Headers.TryAddWithoutValidation("X-Api-Key", apiKey);
                }
                using var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseContentRead, ct);
                var body = await resp.Content.ReadAsStringAsync(ct);
                int code = (int)resp.StatusCode;
                if (code == 401 || code == 403)
                    throw new NexusException($"鉴权失败（API key 无效或缺失）: {Trim200(body)}");
                if (code == 404)
                    throw new NexusException($"未找到: {Trim200(body)}");
                if (code == 429)
                {
                    if (attempt < _maxRetries)
                    {
                        await Task.Delay(backoff, ct);
                        backoff = TimeSpan.FromSeconds(Math.Min(60, backoff.TotalSeconds * 2));
                        continue;
                    }
                    throw new NexusException($"请求过于频繁（429），已重试 {attempt} 次");
                }
                if (code != 200)
                    throw new NexusException($"HTTP {code}: {Trim200(body)}");

                using var doc = JsonDocument.Parse(body);
                var root = doc.RootElement;
                if (root.TryGetProperty("errors", out var errorsEl) && errorsEl.ValueKind == JsonValueKind.Array && errorsEl.GetArrayLength() > 0)
                {
                    var msg = errorsEl[0].TryGetProperty("message", out var m) ? m.GetString() : errorsEl.ToString();
                    throw new NexusException("GraphQL 错误: " + Trim200(msg ?? body));
                }
                if (!root.TryGetProperty("data", out var dataEl) || dataEl.ValueKind != JsonValueKind.Object)
                    throw new NexusException("GraphQL 返回格式异常: " + Trim200(body));

                var data = dataEl.Clone();
                CachePut(key, body);
                return data;
            }
            catch (NexusException)
            {
                throw;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                if (attempt >= _maxRetries)
                    throw new NexusException($"网络/HTTP 错误: {ex.Message}", ex);
                await Task.Delay(backoff, ct);
                backoff = TimeSpan.FromSeconds(Math.Min(60, backoff.TotalSeconds * 2));
            }
        }
        throw new NexusException("重试耗尽");
    }

    private const string ModsNodeFields =
        "modId name summary version downloads endorsements createdAt updatedAt author category adultContent pictureUrl";

    /// <summary>GraphQL：按游戏取 mod 列表（可按名称通配搜索、按下载/推荐/更新时间排序）。</summary>
    public async Task<(int total, List<NexusModListItem> nodes)> SearchModsAsync(string apiKey, string? grep, string sortField, bool descending, int offset, int count, CancellationToken ct = default)
    {
        // 排序字段（枚举不能作为变量传，只能拼进查询串；取值白名单化防注入）
        var field = sortField switch
        {
            "endorsements" => "endorsements",
            "last_updated" or "updatedAt" => "updatedAt",
            "created" or "createdAt" => "createdAt",
            _ => "downloads",
        };
        var dir = descending ? "DESC" : "ASC";
        var hasGrep = !string.IsNullOrWhiteSpace(grep);
        var filter = hasGrep
            ? "filter:{gameId:{value:$gameId}, name:{value:$name, op:WILDCARD}}"
            : "filter:{gameId:{value:$gameId}}";
        var paramList = hasGrep
            ? "$gameId:String!, $name:String, $offset:Int, $count:Int"
            : "$gameId:String!, $offset:Int, $count:Int";
        var q = $"query({paramList}) {{ mods({filter}, sort:{{{field}:{{direction:{dir}}}}}, offset:$offset, count:$count) {{ totalCount nodes {{ {ModsNodeFields} }} }} }}";
        var vars = new Dictionary<string, object?>
        {
            ["gameId"] = GameId.ToString(),
            ["offset"] = offset,
            ["count"] = count,
        };
        if (hasGrep) vars["name"] = grep!.Trim();
        var data = await GraphQlAsync(apiKey, q, vars, _listTtl, ct);
        if (!data.TryGetProperty("mods", out var modsEl) || modsEl.ValueKind != JsonValueKind.Object)
            throw new NexusException("GraphQL 响应缺少 mods 字段");
        int total = modsEl.TryGetProperty("totalCount", out var tc) && tc.TryGetInt32(out var t) ? t : 0;
        var list = new List<NexusModListItem>();
        if (modsEl.TryGetProperty("nodes", out var nodesEl) && nodesEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var n in nodesEl.EnumerateArray())
            {
                list.Add(MapModNode(n));
            }
        }
        return (total, list);
    }

    private static NexusModListItem MapModNode(JsonElement n)
    {
        static string Str(JsonElement e, string p) => e.TryGetProperty(p, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
        static long Num(JsonElement e, string p) => e.TryGetProperty(p, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var x) ? x : 0;
        static bool Bool(JsonElement e, string p) => e.TryGetProperty(p, out var v) && v.ValueKind == JsonValueKind.True;
        static long Ts(JsonElement e, string p)
        {
            if (e.TryGetProperty(p, out var v) && v.ValueKind == JsonValueKind.String &&
                DateTimeOffset.TryParse(v.GetString(), out var dto)) return dto.ToUnixTimeSeconds();
            return 0;
        }
        return new NexusModListItem
        {
            ModId = Num(n, "modId"),
            Name = Str(n, "name"),
            Summary = Str(n, "summary"),
            Version = Str(n, "version"),
            Author = Str(n, "author"),
            Endorsements = Num(n, "endorsements"),
            Downloads = Num(n, "downloads"),
            Category = Str(n, "category"),
            Adult = Bool(n, "adultContent"),
            CreatedTimestamp = Ts(n, "createdAt"),
            UpdatedTimestamp = Ts(n, "updatedAt"),
            PictureUrl = Str(n, "pictureUrl"),
        };
    }

    /// <summary>GraphQL：单个 mod 的详情（描述、版本、下载量等）。</summary>
    public async Task<NexusModDetail> GetModDetailAsync(string apiKey, long modId, CancellationToken ct = default)
    {
        const string q =
            "query($gid:ID!, $mid:ID!) { mod(gameId:$gid, modId:$mid) { modId name summary description version author category downloads endorsements createdAt updatedAt adultContent pictureUrl } }";
        var data = await GraphQlAsync(apiKey, q, new { gid = GameId.ToString(), mid = modId.ToString() }, _detailTtl, ct);
        if (!data.TryGetProperty("mod", out var m) || m.ValueKind != JsonValueKind.Object)
            throw new NexusException($"Nexus 上没有 mod #{modId}");
        var li = MapModNode(m);
        return new NexusModDetail
        {
            ModId = li.ModId == 0 ? modId : li.ModId,
            Name = li.Name,
            Summary = li.Summary,
            Description = m.TryGetProperty("description", out var d) && d.ValueKind == JsonValueKind.String ? d.GetString() ?? "" : "",
            Version = li.Version,
            Author = li.Author,
            Category = li.Category,
            Adult = li.Adult,
            Downloads = li.Downloads,
            Endorsements = li.Endorsements,
            CreatedTimestamp = li.CreatedTimestamp,
            UpdatedTimestamp = li.UpdatedTimestamp,
            PictureUrl = li.PictureUrl,
        };
    }

    /// <summary>GraphQL：某个 mod 的文件列表。</summary>
    public async Task<List<NexusFile>> GetModFilesAsync(string apiKey, long modId, CancellationToken ct = default)
    {
        const string q =
            "query($gid:ID!, $mid:ID!) { modFiles(gameId:$gid, modId:$mid) { fileId name version categoryId primary sizeInBytes date changelogText description uri } }";
        var data = await GraphQlAsync(apiKey, q, new { gid = GameId.ToString(), mid = modId.ToString() }, _detailTtl, ct);
        var list = new List<NexusFile>();
        if (data.TryGetProperty("modFiles", out var arr) && arr.ValueKind == JsonValueKind.Array)
        {
            foreach (var f in arr.EnumerateArray())
            {
                static string Str(JsonElement e, string p) => e.TryGetProperty(p, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
                static string StrOrJoin(JsonElement e, string p)
                {
                    if (!e.TryGetProperty(p, out var v)) return "";
                    if (v.ValueKind == JsonValueKind.String) return v.GetString() ?? "";
                    if (v.ValueKind == JsonValueKind.Array)
                        return string.Join("\n", v.EnumerateArray()
                            .Where(x => x.ValueKind == JsonValueKind.String)
                            .Select(x => x.GetString() ?? ""));
                    return "";
                }
                static long Num(JsonElement e, string p)
                {
                    if (!e.TryGetProperty(p, out var v)) return 0;
                    if (v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var x)) return x;
                    if (v.ValueKind == JsonValueKind.String && long.TryParse(v.GetString(), out var y)) return y;
                    return 0;
                }
                var fileId = Num(f, "fileId");
                if (fileId == 0) continue;
                var sizeBytes = Num(f, "sizeInBytes");
                if (sizeBytes == 0) sizeBytes = Num(f, "size") * 1024;
                list.Add(new NexusFile
                {
                    FileId = fileId,
                    ModId = modId,
                    Name = Str(f, "name"),
                    Version = Str(f, "version"),
                    FileName = Str(f, "name"),
                    CategoryId = (int)Num(f, "categoryId"),
                    IsPrimary = Num(f, "primary") == 1,
                    CategoryName = Num(f, "primary") == 1 ? "MAIN" : "",
                    Size = sizeBytes,
                    UploadedTimestamp = Num(f, "date"),
                    Description = Str(f, "description"),
                    ChangelogHtml = StrOrJoin(f, "changelogText"),
                });
            }
        }
        list.Sort((a, b) => b.UploadedTimestamp.CompareTo(a.UploadedTimestamp));
        return list;
    }

    // -----------------------------------------------------------------------
    // 公共 API（v1）
    // -----------------------------------------------------------------------

    /// <summary>GET /v1/games/{domain}/mods.json?...（v1 端点现在返回 404；保留给旧调用方/参考，列表请用 SearchModsAsync）</summary>
    public async Task<List<NexusModListItem>> ListModsAsync(string apiKey, NexusListQuery q, CancellationToken ct = default)
    {
        var parts = new List<string> { "sort=" + Uri.EscapeDataString(string.IsNullOrEmpty(q.Sort) ? "downloads" : q.Sort) };
        if (!string.IsNullOrEmpty(q.TimeRange)) parts.Add("time_range=" + Uri.EscapeDataString(q.TimeRange));
        if (!string.IsNullOrEmpty(q.Category)) parts.Add("category=" + Uri.EscapeDataString(q.Category));
        if (q.Page is int p) parts.Add("page=" + p);
        if (q.PageSize is int ps) parts.Add("page_size=" + ps);
        var url = $"{ApiBase}/games/{_domain}/mods.json?{string.Join("&", parts)}";
        return await GetJsonAsync<List<NexusModListItem>>(url, apiKey, _listTtl, ct);
    }

    /// <summary>GET /v1/games/{domain}/mods/{id}.json</summary>
    public Task<NexusModDetail> GetModAsync(string apiKey, long modId, CancellationToken ct = default)
    {
        var url = $"{ApiBase}/games/{_domain}/mods/{modId}.json";
        return GetJsonAsync<NexusModDetail>(url, apiKey, _detailTtl, ct);
    }

    /// <summary>GET /v1/games/{domain}/mods/{id}/files.json（兼容 {"files":[…]} 与直接数组）</summary>
    public async Task<List<NexusFile>> GetFilesAsync(string apiKey, long modId, CancellationToken ct = default)
    {
        var url = $"{ApiBase}/games/{_domain}/mods/{modId}/files.json";
        var body = await FetchBodyCachedAsync(url, apiKey, _detailTtl, ct);
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind == JsonValueKind.Array)
            {
                return Json.Deserialize<List<NexusFile>>(body) ?? new List<NexusFile>();
            }
            if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                doc.RootElement.TryGetProperty("files", out var filesEl) &&
                filesEl.ValueKind == JsonValueKind.Array)
            {
                return filesEl.Deserialize<List<NexusFile>>(new JsonSerializerOptions
                {
                    PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
                    PropertyNameCaseInsensitive = true,
                    NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowReadingFromString,
                }) ?? new List<NexusFile>();
            }
            return new List<NexusFile>();
        }
        catch (JsonException ex)
        {
            throw new NexusException($"解析失败: {ex.Message}: {url}", ex);
        }
    }

    /// <summary>直接从 Nexus 取 /mods/{id}/files.json 的原始响应体（不做缓存，给「检查更新」用）。</summary>
    public Task<string> GetFilesRawAsync(string apiKey, long modId, CancellationToken ct = default)
    {
        var url = $"{ApiBase}/games/{_domain}/mods/{modId}/files.json";
        return FetchRawAsync(url, apiKey, ct);
    }

    private async Task<string> FetchBodyCachedAsync(string url, string apiKey, TimeSpan ttl, CancellationToken ct)
    {
        var cached = CacheGet(url, ttl);
        if (cached is not null) return cached;
        var body = await FetchRawAsync(url, apiKey, ct);
        CachePut(url, body);
        return body;
    }

    /// <summary>用本地 version / file_id 对比远端最新文件。</summary>
    public async Task<UpdateInfo> CheckUpdateAsync(string apiKey, long modId, string? localVersion, long? localFileId, CancellationToken ct = default)
    {
        var files = await GetFilesAsync(apiKey, modId, ct);
        var latest = files.OrderByDescending(f => f.UploadedTimestamp).ThenByDescending(f => f.FileId).FirstOrDefault();
        bool hasUpdate;
        if (latest is null) hasUpdate = false;
        else if (localFileId is long lf) hasUpdate = latest.FileId != lf;
        else if (!string.IsNullOrEmpty(localVersion)) hasUpdate = !latest.Version.Equals(localVersion, StringComparison.OrdinalIgnoreCase);
        else hasUpdate = true;
        return new UpdateInfo
        {
            ModId = modId,
            LocalVersion = localVersion,
            RemoteVersion = latest?.Version,
            HasUpdate = hasUpdate,
            LatestFileId = latest?.FileId,
            LatestFileName = latest?.FileName,
        };
    }
}
