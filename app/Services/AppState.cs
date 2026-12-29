using System.IO;
using System.Reflection;
using DefiladeModManager.Models;

namespace DefiladeModManager.Services;

/// <summary>
/// 应用状态（单例）：SQLite 仓储 + 数据目录 + 最近一次检测到的游戏目录。
/// 对应旧栈 Tauri 侧的 AppState 与各 #[tauri::command] 的编排逻辑。
/// </summary>
public sealed class AppState
{
    public const string AppFolderName = "com.defilade.modmanager";

    private static readonly Lazy<AppState> _instance = new(() => new AppState());
    public static AppState Instance => _instance.Value;

    public AppStore Store { get; }
    public string DefaultDataDir { get; }
    public string DataDir { get; private set; }
    public string NexusCacheDir { get; private set; }
    public string DbPath => Store.DbPath;
    public NexusClient Nexus { get; }
    public string AppVersion => ReadAssemblyVersion();

    /// <summary>从程序集元数据（csproj &lt;Version&gt;）读取当前软件版本，剥离 +commit 与前导 v。</summary>
    public static string ReadAssemblyVersion()
    {
        try
        {
            var asm = typeof(AppState).Assembly;
            var info = asm.GetCustomAttribute<System.Reflection.AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            if (!string.IsNullOrWhiteSpace(info))
            {
                var cut = info.Split('+')[0].Split('-')[0].TrimStart('v', 'V');
                if (!string.IsNullOrWhiteSpace(cut)) return cut;
            }
            var v = asm.GetName().Version;
            return v is not null ? $"{v.Major}.{v.Minor}.{Math.Max(0, v.Build)}" : "0.0.0";
        }
        catch { return "0.0.0"; }
    }
    private bool _cacheCustomized;
    private string PathsConfigPath => Path.Combine(DefaultDataDir, "paths.json");

    /// <summary>最近一次检测到的 Defilade 安装目录。</summary>
    public string? GameDir { get; private set; }

    private sealed class PathsConfig
    {
        public string? DataDir { get; set; }
        public string? CacheDir { get; set; }
    }

    private AppState()
    {
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        DefaultDataDir = GameService.NormalizeDir(Path.Combine(appData, AppFolderName));
        Directory.CreateDirectory(DefaultDataDir);

        PathsConfig? cfg = null;
        try
        {
            if (File.Exists(PathsConfigPath))
                cfg = Json.Deserialize<PathsConfig>(File.ReadAllText(PathsConfigPath));
        }
        catch { /* ignore invalid config */ }

        DataDir = DefaultDataDir;
        if (!string.IsNullOrWhiteSpace(cfg?.DataDir))
        {
            var custom = GameService.NormalizeDir(cfg!.DataDir!);
            if (!string.IsNullOrWhiteSpace(custom))
            {
                try { Directory.CreateDirectory(custom); DataDir = custom; }
                catch { DataDir = DefaultDataDir; }
            }
        }

        NexusCacheDir = Path.Combine(DataDir, "nexus-cache");
        if (!string.IsNullOrWhiteSpace(cfg?.CacheDir))
        {
            var customCache = GameService.NormalizeDir(cfg!.CacheDir!);
            if (!string.IsNullOrWhiteSpace(customCache))
            {
                try { Directory.CreateDirectory(customCache); NexusCacheDir = customCache; _cacheCustomized = true; }
                catch { _cacheCustomized = false; }
            }
        }

        Directory.CreateDirectory(DataDir);
        Store = AppStore.Open(Path.Combine(DataDir, "defilade.db"));
        Nexus = new NexusClient(NexusCacheDir);
        // 启动时恢复上次已知的游戏目录
        try
        {
            GameDir = Store.GetGames().FirstOrDefault(g => g.Id == "defilade")?.InstallDir;
            if (!string.IsNullOrEmpty(GameDir)) GameDir = GameService.NormalizeDir(GameDir);
        }
        catch { /* ignore */ }
    }

    private void SavePathsConfig()
    {
        try
        {
            Directory.CreateDirectory(DefaultDataDir);
            var cfg = new PathsConfig
            {
                DataDir = string.Equals(DataDir, DefaultDataDir, StringComparison.OrdinalIgnoreCase) ? null : DataDir,
                CacheDir = _cacheCustomized ? NexusCacheDir : null,
            };
            File.WriteAllText(PathsConfigPath, Json.Serialize(cfg));
        }
        catch { /* ignore */ }
    }

    /// <summary>设置自定义数据目录（若新目录尚无数据库会热备份迁移；重启后生效）。</summary>
    public (bool Migrated, string Message) SetCustomDataDir(string? newDir)
    {
        var target = string.IsNullOrWhiteSpace(newDir)
            ? DefaultDataDir
            : GameService.NormalizeDir(newDir!);
        if (string.IsNullOrWhiteSpace(target))
            throw new InvalidOperationException("目录路径无效");
        Directory.CreateDirectory(target);
        if (string.Equals(target, DataDir, StringComparison.OrdinalIgnoreCase))
            return (false, "数据目录未变化");

        var destDb = Path.Combine(target, "defilade.db");
        var migrated = false;
        if (!File.Exists(destDb))
        {
            Store.BackupTo(destDb);
            migrated = true;
        }
        DataDir = target;
        if (!_cacheCustomized)
        {
            NexusCacheDir = Path.Combine(DataDir, "nexus-cache");
            Nexus.SetCacheDir(NexusCacheDir);
        }
        SavePathsConfig();
        return (migrated, migrated
            ? "已更改数据目录，并将当前数据库复制到新位置（重启后生效）"
            : "已更改数据目录（重启后生效）");
    }

    /// <summary>设置自定义 Nexus 缓存目录（立即生效）。</summary>
    public void SetCustomCacheDir(string? newDir)
    {
        if (string.IsNullOrWhiteSpace(newDir))
        {
            NexusCacheDir = Path.Combine(DataDir, "nexus-cache");
            _cacheCustomized = false;
        }
        else
        {
            var target = GameService.NormalizeDir(newDir!);
            Directory.CreateDirectory(target);
            NexusCacheDir = target;
            _cacheCustomized = true;
        }
        Nexus.SetCacheDir(NexusCacheDir);
        SavePathsConfig();
    }

    /// <summary>恢复数据目录和缓存目录为默认位置。</summary>
    public string ResetPathsToDefault()
    {
        var msg = "已恢复默认路径";
        if (!string.Equals(DataDir, DefaultDataDir, StringComparison.OrdinalIgnoreCase))
        {
            var (migrated, _) = SetCustomDataDir(DefaultDataDir);
            if (migrated) msg += "（并已复制数据库到默认目录，重启后生效）";
            else msg += "（重启后生效）";
        }
        SetCustomCacheDir(null);
        return msg;
    }

    // -----------------------------------------------------------------------
    // 命令级编排（对应旧 Tauri commands）
    // -----------------------------------------------------------------------

    public DetectedGame? DetectGame(string? extraDir = null)
    {
        var g = GameService.Detect(extraDir);
        if (g is null) return null;
        g = GameService.Inspect(g.InstallDir); // 规范化后的路径
        GameDir = g.InstallDir;
        try
        {
            Store.UpsertGame(new GameRow
            {
                Id = "defilade",
                Name = g.Name,
                InstallDir = g.InstallDir,
                Executable = g.Executable,
                Engine = g.Engine,
                NexusDomain = g.NexusDomain,
            });
        }
        catch { /* 存储失败不阻断检测 */ }
        return g;
    }

    public string RequireGameDir() =>
        !string.IsNullOrEmpty(GameDir) && Directory.Exists(GameDir)
            ? GameService.NormalizeDir(GameDir)
            : throw new InvalidOperationException("尚未检测到 Defilade 安装目录，请先「检测游戏」");

    public List<ModRow> ScanMods()
    {
        var dir = RequireGameDir();
        var scanned = GameService.ScanModsDir(Path.Combine(dir, GameService.ModsDirName));
        var disabledSet = GameService.ReadDisabledSeModIds();
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var rows = new List<ModRow>();
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in scanned)
        {
            var existing = Store.GetModByDir(s.DirName);
            var seModId = GameService.ResolveSeModId(s.Meta, s.DirName);
            var enabled = disabledSet is not null
                ? !disabledSet.Contains(seModId)
                : (existing?.Enabled ?? !(s.Meta.Disabled ?? false));
            var row = new ModRow
            {
                Id = $"{dir}:{s.DirName}",
                DirName = s.DirName,
                Name = string.IsNullOrEmpty(s.Meta.Name) ? s.DirName : s.Meta.Name!,
                Version = s.Meta.Version,
                Author = s.Meta.Author,
                Path = s.Path,
                Source = existing?.Source ?? "local",
                NexusModId = existing?.NexusModId,
                NexusFileId = existing?.NexusFileId,
                LatestVersion = existing?.LatestVersion,
                Enabled = enabled,
                ImportedAt = existing?.ImportedAt ?? now,
                MetaJson = Json.Serialize(s.Meta),
            };
            Store.UpsertMod(row);
            rows.Add(row);
            seenIds.Add(row.Id);
        }
        var prefix = dir + ":";
        foreach (var old in Store.GetMods())
        {
            if (old.Id.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && !seenIds.Contains(old.Id))
                Store.DeleteMod(old.Id);
        }
        return rows;
    }

    public List<ModRow> ListMods() => Store.GetMods();

    public ImportResult ImportMod(string archivePath, string? preferredArchiveName = null)
    {
        var dir = RequireGameDir();
        var modsRoot = Path.Combine(dir, GameService.ModsDirName);
        var imported = GameService.ImportArchive(archivePath, modsRoot, preferredArchiveName);
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var existing = Store.GetModByDir(imported.DirName);
        var row = new ModRow
        {
            Id = $"{dir}:{imported.DirName}",
            DirName = imported.DirName,
            Name = string.IsNullOrEmpty(imported.Meta.Name) ? imported.DirName : imported.Meta.Name!,
            Version = imported.Meta.Version,
            Author = imported.Meta.Author,
            Path = imported.Path,
            Source = existing?.Source ?? "local",
            NexusModId = existing?.NexusModId,
            NexusFileId = existing?.NexusFileId,
            LatestVersion = existing?.LatestVersion,
            Enabled = true,
            ImportedAt = now,
            MetaJson = Json.Serialize(imported.Meta),
        };
        Store.UpsertMod(row);
        try { GameService.SetSeModsEnabled(new[] { (GameService.GetSeModId(row), true) }); }
        catch { /* 同步失败不阻断导入 */ }
        return new ImportResult { Imported = imported, ModRow = row };
    }

    public bool SetModEnabled(string id, bool enabled)
    {
        var ok = Store.SetModEnabled(id, enabled);
        if (ok)
        {
            var row = Store.GetModById(id);
            if (row is not null)
            {
                try { GameService.SetSeModsEnabled(new[] { (GameService.GetSeModId(row), enabled) }); }
                catch { /* 同步失败不阻断数据库记录 */ }
            }
        }
        return ok;
    }

    public void UninstallMod(string id)
    {
        var row = Store.GetModById(id);
        if (row is null) return;
        var seModId = GameService.GetSeModId(row);
        if (!string.IsNullOrWhiteSpace(row.Path) && !string.IsNullOrWhiteSpace(GameDir))
        {
            var modsRoot = GameService.NormalizeDir(Path.Combine(GameDir, GameService.ModsDirName));
            var target = GameService.NormalizeDir(row.Path);
            var parent = Path.GetDirectoryName(target) ?? "";
            var dirName = Path.GetFileName(target);
            if (string.Equals(parent, modsRoot, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(dirName, PrereqService.RuntimeDirName, StringComparison.OrdinalIgnoreCase)
                && Directory.Exists(target))
            {
                Directory.Delete(target, recursive: true);
            }
        }
        try { GameService.SetSeModsEnabled(new[] { (seModId, true) }); }
        catch { /* ignore */ }
        Store.DeleteMod(id);
    }

    public bool DeleteMod(string id) => Store.DeleteMod(id);

    // ---- 配组 ----

    public List<ModGroup> ListGroups() => Store.GetGroups();

    /// <summary>把当前所有 mod 的启用状态快照成一个新配组。</summary>
    public ModGroup CreateGroupFromCurrent(string name)
    {
        var mods = Store.GetMods();
        var g = new ModGroup
        {
            Id = "g-" + DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString("x"),
            Name = name.Trim(),
            CreatedAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            Items = mods.ToDictionary(m => m.Id, m => m.Enabled, StringComparer.OrdinalIgnoreCase),
        };
        Store.SaveGroup(g);
        return g;
    }

    /// <summary>用当前状态覆盖已有配组的内容。</summary>
    public ModGroup UpdateGroupFromCurrent(string groupId)
    {
        var groups = Store.GetGroups();
        var g = groups.FirstOrDefault(x => x.Id == groupId)
                ?? throw new InvalidOperationException("找不到该配组");
        g.Items = Store.GetMods().ToDictionary(m => m.Id, m => m.Enabled, StringComparer.OrdinalIgnoreCase);
        Store.SaveGroup(g);
        return g;
    }

    public void RenameGroup(string groupId, string name)
    {
        var g = Store.GetGroups().FirstOrDefault(x => x.Id == groupId)
                ?? throw new InvalidOperationException("找不到该配组");
        g.Name = name.Trim();
        Store.SaveGroup(g);
    }

    public void DeleteGroup(string groupId) => Store.DeleteGroup(groupId);

    /// <summary>
    /// 应用配组：按组内记录切换每个 mod 的启用状态。
    /// 组里没有记录的 mod 保持原状（不强行改动）。
    /// </summary>
    public int ApplyGroup(string groupId)
    {
        var g = Store.GetGroups().FirstOrDefault(x => x.Id == groupId)
                ?? throw new InvalidOperationException("找不到该配组");
        var mods = Store.GetMods();
        var changed = 0;
        var syncList = new List<(string SeModId, bool Enabled)>();
        foreach (var m in mods)
        {
            if (!g.Items.TryGetValue(m.Id, out var on)) continue;
            syncList.Add((GameService.GetSeModId(m), on));
            if (m.Enabled == on) continue;
            Store.SetModEnabled(m.Id, on);
            changed++;
        }
        if (syncList.Count > 0)
        {
            try { GameService.SetSeModsEnabled(syncList); }
            catch { /* 同步失败不阻断数据库记录 */ }
        }
        Store.SetSetting("active_group", groupId);
        return changed;
    }

    // ---- Nexus ----

    public void SetNexusApiKey(string apiKey) => Store.SetSecretSetting("nexus_api_key", apiKey.Trim());
    public bool NexusConfigured
    {
        get
        {
            try { return !string.IsNullOrWhiteSpace(Store.GetSecretSetting("nexus_api_key")); }
            catch { return false; }
        }
    }

    public string RequireNexusKey()
    {
        var k = Store.GetSecretSetting("nexus_api_key");
        if (string.IsNullOrWhiteSpace(k))
            throw new InvalidOperationException("未配置 Nexus API Key，请先在设置中填写 Personal API Key");
        return k!;
    }

    public void LinkModToNexus(string modId, long? nexusModId)
    {
        var row = Store.GetModById(modId);
        if (row is null) return;
        if (nexusModId is long id && id > 0)
        {
            row.Source = "nexus";
            row.NexusModId = id;
        }
        else
        {
            row.Source = "local";
            row.NexusModId = null;
            row.NexusFileId = null;
            row.LatestVersion = null;
        }
        Store.UpsertMod(row);
    }

    private static string NormalizeMatchKey(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var sb = new System.Text.StringBuilder(text.Length);
        foreach (var ch in text)
        {
            if (char.IsLetterOrDigit(ch)) sb.Append(char.ToLowerInvariant(ch));
        }
        return sb.ToString();
    }

    /// <summary>将尚未关联 Nexus ID 的本地 Mod 按名称/目录名与目录列表自动关联。</summary>
    public int AutoLinkModsFromCatalog(IEnumerable<NexusModListItem> catalog)
    {
        var catalogList = catalog.Where(c => c.ModId > 0).ToList();
        if (catalogList.Count == 0) return 0;

        var byKey = new Dictionary<string, NexusModListItem>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in catalogList)
        {
            var nk = NormalizeMatchKey(item.Name);
            if (nk.Length >= 3 && !byKey.ContainsKey(nk)) byKey[nk] = item;
        }
        if (byKey.Count == 0) return 0;

        var mods = Store.GetMods();
        var usedIds = mods.Where(m => m.NexusModId is > 0).Select(m => m.NexusModId!.Value).ToHashSet();
        int linked = 0;

        foreach (var m in mods)
        {
            if (m.NexusModId is > 0) continue;
            var candidates = new[]
            {
                NormalizeMatchKey(m.Name),
                NormalizeMatchKey(m.DirName),
            };
            NexusModListItem? matched = null;
            foreach (var c in candidates)
            {
                if (c.Length < 3) continue;
                if (byKey.TryGetValue(c, out var hit) && !usedIds.Contains(hit.ModId))
                {
                    matched = hit;
                    break;
                }
            }
            if (matched is null) continue;
            m.Source = "nexus";
            m.NexusModId = matched.ModId;
            Store.UpsertMod(m);
            usedIds.Add(matched.ModId);
            linked++;
        }
        return linked;
    }

    /// <summary>
    /// 自动尝试关联本地 Mod 到 Nexus，并检查已关联 Mod 是否有新版本。
    /// 返回 (新关联数, 已检查数, 可更新数)。
    /// </summary>
    public async Task<(int newlyLinked, int checkedCount, int updatableCount)> CheckModsUpdatesAsync(CancellationToken ct = default)
    {
        var key = RequireNexusKey();
        int newlyLinked = 0;

        // 1) 对未关联的本地 Mod 尝试按名称搜索并自动关联
        var unlinked = Store.GetMods().Where(m => !(m.NexusModId is > 0)).ToList();
        var searchedCatalog = new List<NexusModListItem>();
        foreach (var m in unlinked)
        {
            ct.ThrowIfCancellationRequested();
            var queries = new[]
            {
                m.Name.Trim(),
                m.DirName.Replace('_', ' ').Trim(),
            }.Where(q => q.Length >= 2).Distinct(StringComparer.OrdinalIgnoreCase);

            bool found = false;
            foreach (var q in queries)
            {
                try
                {
                    var (_, nodes) = await Nexus.SearchModsAsync(key, q, "downloads", true, 0, 5, ct);
                    searchedCatalog.AddRange(nodes);
                    newlyLinked += AutoLinkModsFromCatalog(nodes);
                    if (Store.GetModById(m.Id)?.NexusModId is > 0)
                    {
                        found = true;
                        break;
                    }
                }
                catch (OperationCanceledException) { throw; }
                catch { /* 单条搜索失败不阻断其余检查 */ }
            }
            if (found) continue;
        }

        // 2) 检查所有已关联 Nexus ID 的 Mod 的最新版本
        var mods = Store.GetMods().Where(m => m.NexusModId is long mid && mid > 0).ToList();
        int updatable = 0;
        foreach (var m in mods)
        {
            ct.ThrowIfCancellationRequested();
            var mid = m.NexusModId!.Value;
            var detail = await Nexus.GetModDetailAsync(key, mid, ct);
            var remoteVer = (detail.Version ?? "").Trim().TrimStart('v', 'V');
            try
            {
                var files = await Nexus.GetModFilesAsync(key, mid, ct);
                var mainFile = files.Where(f => f.IsPrimary || f.CategoryId == 1)
                    .OrderByDescending(f => f.UploadedTimestamp)
                    .FirstOrDefault()
                    ?? files.OrderByDescending(f => f.UploadedTimestamp).FirstOrDefault();
                var fileVer = (mainFile?.Version ?? "").Trim().TrimStart('v', 'V');
                if (!string.IsNullOrWhiteSpace(fileVer)
                    && (string.IsNullOrWhiteSpace(remoteVer) || PrereqService.IsNewer(fileVer, remoteVer)))
                {
                    remoteVer = fileVer;
                }
            }
            catch (OperationCanceledException) { throw; }
            catch { /* 文件列表拉取失败时退回 mod 级 version */ }

            if (!string.IsNullOrWhiteSpace(remoteVer))
            {
                m.LatestVersion = remoteVer;
                Store.UpsertMod(m);
            }
            if (m.HasUpdate) updatable++;
        }
        return (newlyLinked, mods.Count, updatable);
    }

    /// <summary>Nexus 列表（GraphQL v2）。grep 为空 = 全部；否则按名称含该词过滤（服务端 WILDCARD 搜索）。</summary>
    public Task<(int total, List<NexusModListItem> nodes)> NexusSearchModsAsync(string? grep, string sort, int offset, int count, CancellationToken ct = default)
    {
        var key = RequireNexusKey();
        return Nexus.SearchModsAsync(key, grep, string.IsNullOrEmpty(sort) ? "downloads" : sort, descending: true, offset, count, ct);
    }

    public Task<NexusModDetail> NexusGetModAsync(long modId, CancellationToken ct = default)
    {
        var key = RequireNexusKey();
        return Nexus.GetModDetailAsync(key, modId, ct);
    }

    public Task<List<NexusFile>> NexusGetFilesAsync(long modId, CancellationToken ct = default)
    {
        var key = RequireNexusKey();
        return Nexus.GetModFilesAsync(key, modId, ct);
    }

    public string? GetUserSetting(string key) => Store.GetSetting(key);
    public void SetUserSetting(string key, string value) => Store.SetSetting(key, value);
}
