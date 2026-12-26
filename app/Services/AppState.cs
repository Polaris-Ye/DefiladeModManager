using System.IO;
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
    public string DataDir { get; }
    public string NexusCacheDir { get; }
    public string DbPath => Store.DbPath;
    public NexusClient Nexus { get; }
    public string AppVersion => "0.2.1";

    /// <summary>最近一次检测到的 Defilade 安装目录。</summary>
    public string? GameDir { get; private set; }

    private AppState()
    {
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        DataDir = Path.Combine(appData, AppFolderName);
        Directory.CreateDirectory(DataDir);
        NexusCacheDir = Path.Combine(DataDir, "nexus-cache");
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
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var rows = new List<ModRow>();
        foreach (var s in scanned)
        {
            var existing = Store.GetModByDir(s.DirName);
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
                Enabled = existing?.Enabled ?? true,
                ImportedAt = existing?.ImportedAt ?? now,
                MetaJson = Json.Serialize(s.Meta),
            };
            Store.UpsertMod(row);
            rows.Add(row);
        }
        return rows;
    }

    public List<ModRow> ListMods() => Store.GetMods();

    public ImportResult ImportMod(string archivePath)
    {
        var dir = RequireGameDir();
        var modsRoot = Path.Combine(dir, GameService.ModsDirName);
        var imported = GameService.ImportArchive(archivePath, modsRoot);
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var row = new ModRow
        {
            Id = $"{dir}:{imported.DirName}",
            DirName = imported.DirName,
            Name = string.IsNullOrEmpty(imported.Meta.Name) ? imported.DirName : imported.Meta.Name!,
            Version = imported.Meta.Version,
            Author = imported.Meta.Author,
            Path = imported.Path,
            Source = "local",
            NexusModId = null,
            NexusFileId = null,
            LatestVersion = null,
            Enabled = true,
            ImportedAt = now,
            MetaJson = Json.Serialize(imported.Meta),
        };
        Store.UpsertMod(row);
        return new ImportResult { Imported = imported, ModRow = row };
    }

    public bool SetModEnabled(string id, bool enabled) => Store.SetModEnabled(id, enabled);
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
        foreach (var m in mods)
        {
            if (!g.Items.TryGetValue(m.Id, out var on)) continue;
            if (m.Enabled == on) continue;
            Store.SetModEnabled(m.Id, on);
            changed++;
        }
        Store.SetSetting("active_group", groupId);
        return changed;
    }

    // ---- Nexus ----

    public void SetNexusApiKey(string apiKey) => Store.SetSetting("nexus_api_key", apiKey.Trim());
    public bool NexusConfigured => !string.IsNullOrWhiteSpace(Store.GetSetting("nexus_api_key"));

    public string RequireNexusKey()
    {
        var k = Store.GetSetting("nexus_api_key");
        if (string.IsNullOrWhiteSpace(k))
            throw new InvalidOperationException("未配置 Nexus API Key，请先在设置中填写 Personal API Key");
        return k!;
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
