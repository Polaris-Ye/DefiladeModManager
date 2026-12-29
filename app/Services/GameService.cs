using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DefiladeModManager.Models;

namespace DefiladeModManager.Services;

/// <summary>
/// 游戏检测 + Mod 扫描 + 压缩包导入。对应旧栈的 defilade-mods + defilade-fs。
/// 约定：游戏可执行文件 Defilade.exe；Mod 目录 &lt;install&gt;/mods/&lt;name&gt;/mod.json；Nexus 域 defilade。
/// </summary>
public static class GameService
{
    public const string GameExe = "Defilade.exe";
    public const string ModsDirName = "mods";
    public const string NexusDomain = "defilade";

    // -----------------------------------------------------------------------
    // 检测
    // -----------------------------------------------------------------------

    public static List<string> CandidateDirs(string? extra = null)
    {
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Add(string p)
        {
            if (string.IsNullOrWhiteSpace(p)) return;
            var full = Path.GetFullPath(p.Trim());
            if (seen.Add(full)) result.Add(NormalizeDir(full));
        }

        if (!string.IsNullOrWhiteSpace(extra)) Add(extra);

        var steamLib = Environment.GetEnvironmentVariable("STEAM_LIBRARY_FOLDERS");
        if (!string.IsNullOrWhiteSpace(steamLib))
        {
            foreach (var line in steamLib.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var t = line.Trim();
                if (t.Length > 0) Add(Path.Combine(t, "steamapps", "common", "Defilade"));
            }
        }

        string[] subs =
        {
            "SteamLibrary/steamapps/common/Defilade",
            "Program Files (x86)/Steam/steamapps/common/Defilade",
            "Program Files/Steam/steamapps/common/Defilade",
            "Games/Defilade",
            "SteamLibrary/steamapps/common/Defilade Demo",
            "SteamLibrary/steamapps/common/Defilade Demo Build",
        };

        // 当前盘 + C..G（环境变量指向的 Steam 盘也算）
        var drives = new List<char>();
        foreach (var drive in new[] { DriveInfo.GetDrives() })
        {
            foreach (var d in drive)
            {
                if (d.IsReady && d.DriveType == DriveType.Fixed) drives.Add(d.Name[0]);
            }
        }
        foreach (var c in "CDEFG")
        {
            if (!drives.Contains(c)) drives.Add(c);
        }

        foreach (var drv in drives)
        {
            var root = $"{drv}:/";
            foreach (var sub in subs)
            {
                Add(root + sub);
            }
        }

        return result;
    }

    /// <summary>
    /// 规范化目录路径：统一 Windows 分隔符（\）并去掉尾部分隔符。
    /// 必须用于所有「拼进数据库 id 的目录」，否则 D:/a/b 与 D:\a\b 会被当成两个不同目录，
    /// 同一批 Mod 在库里出现两份。
    /// </summary>
    public static string NormalizeDir(string dir)
    {
        if (string.IsNullOrWhiteSpace(dir)) return string.Empty;
        try
        {
            var full = Path.GetFullPath(dir.Trim());
            full = full.Replace('/', '\\');
            var root = Path.GetPathRoot(full);
            while (full.Length > (root?.Length ?? 0) + 1
                   && (full.EndsWith('\\') || full.EndsWith('/')))
            {
                full = full[..^1];
            }
            return full;
        }
        catch
        {
            return dir.Trim().Replace('/', '\\').TrimEnd('\\');
        }
    }

    public static bool IsInstallDir(string dir) =>
        File.Exists(Path.Combine(dir, GameExe));

    /// <summary>检查 Defilade 游戏进程是否正在运行。</summary>
    public static bool IsGameRunning()
    {
        try
        {
            var procs = System.Diagnostics.Process.GetProcessesByName("Defilade");
            try { return procs.Length > 0; }
            finally { foreach (var p in procs) p.Dispose(); }
        }
        catch { return false; }
    }

    /// <summary>启动 Defilade 游戏。</summary>
    public static void LaunchGame(string gameDir)
    {
        var dir = NormalizeDir(gameDir);
        var exe = Path.Combine(dir, GameExe);
        if (!File.Exists(exe))
            throw new FileNotFoundException("未找到 Defilade.exe，请重新检测游戏目录", exe);
        if (IsGameRunning())
            throw new InvalidOperationException("Defilade 已经在运行中");
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
        {
            FileName = exe,
            WorkingDirectory = dir,
            UseShellExecute = true,
        });
    }

    /// <summary>在候选目录中查找游戏；找不到返回 null。</summary>
    public static DetectedGame? Detect(string? extra = null)
    {
        foreach (var dir in CandidateDirs(extra))
        {
            if (IsInstallDir(dir)) return Inspect(dir);
        }
        return null;
    }

    /// <summary>给定游戏根目录做检测（不校验 exe 是否存在，但会标记）。</summary>
    public static DetectedGame Inspect(string installDir)
    {
        installDir = NormalizeDir(installDir);
        var modsDir = Path.Combine(installDir, ModsDirName);
        bool exists = Directory.Exists(modsDir);
        return new DetectedGame
        {
            Name = "Defilade",
            InstallDir = installDir,
            Executable = Path.Combine(installDir, GameExe),
            Engine = "godot",
            NexusDomain = NexusDomain,
            ModsDir = modsDir,
            ModsDirExists = exists,
            ModCount = exists ? ScanModsDir(modsDir).Count : 0,
        };
    }

    // -----------------------------------------------------------------------
    // 扫描 mods 目录
    // -----------------------------------------------------------------------

    public sealed class ScannedMod
    {
        public string DirName { get; set; } = "";
        public string Path { get; set; } = "";
        public bool HasModJson { get; set; }
        public ModJson Meta { get; set; } = new();
    }

    public static List<ScannedMod> ScanModsDir(string modsRoot)
    {
        var list = new List<ScannedMod>();
        if (!Directory.Exists(modsRoot)) return list;
        foreach (var dir in Directory.EnumerateDirectories(modsRoot))
        {
            var name = Path.GetFileName(dir);
            if (IsIgnoredModsEntryName(name)) continue;
            var mj = Path.Combine(dir, "mod.json");
            ModJson meta = new();
            bool has = File.Exists(mj);
            if (has)
            {
                meta = TryReadModJson(mj) ?? new ModJson();
            }
            else
            {
                // 兼容曾被解压成双层目录（mods/<zip>/<real_mod>/mod.json）的已有结构
                try
                {
                    var subDirs = Directory.EnumerateDirectories(dir)
                        .Where(d => !IsIgnoredModsEntryName(Path.GetFileName(d)))
                        .ToList();
                    if (subDirs.Count == 1)
                    {
                        var nested = Path.Combine(subDirs[0], "mod.json");
                        if (File.Exists(nested))
                        {
                            meta = TryReadModJson(nested) ?? new ModJson();
                            has = true;
                        }
                    }
                }
                catch { /* ignore */ }
            }
            list.Add(new ScannedMod { DirName = name, Path = dir, HasModJson = has, Meta = meta });
        }
        list.Sort((a, b) => string.Compare(a.DirName, b.DirName, StringComparison.OrdinalIgnoreCase));
        return list;
    }

    private static bool IsIgnoredModsEntryName(string name) =>
        string.IsNullOrEmpty(name)
        || name.StartsWith('.')
        || string.Equals(name, "DefiladeSE", StringComparison.OrdinalIgnoreCase)
        || string.Equals(name, "dumps", StringComparison.OrdinalIgnoreCase)
        || string.Equals(name, "__MACOSX", StringComparison.OrdinalIgnoreCase);

    private static ModJson? TryReadModJson(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            var raw = File.ReadAllText(path, Encoding.UTF8);
            return Json.Deserialize<ModJson>(raw) ?? new ModJson();
        }
        catch
        {
            return new ModJson();
        }
    }

    // -----------------------------------------------------------------------
    // DefiladeSE 启停协议（%APPDATA%\Godot\app_userdata\Defilade\defiladese_config.json）
    // -----------------------------------------------------------------------

    public static string GetDefiladeSeConfigPath(string? customConfigPath = null) =>
        !string.IsNullOrWhiteSpace(customConfigPath)
            ? customConfigPath
            : Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "Godot", "app_userdata", "Defilade", "defiladese_config.json");

    public static string ResolveSeModId(ModJson? meta, string fallbackDirName) =>
        !string.IsNullOrWhiteSpace(meta?.Id) ? meta!.Id!.Trim() : fallbackDirName;

    public static string GetSeModId(ModRow row)
    {
        ModJson? meta = null;
        try { meta = Json.Deserialize<ModJson>(row.MetaJson); } catch { /* ignore */ }
        return ResolveSeModId(meta, row.DirName);
    }

    /// <summary>读取 DefiladeSE 的 disabled_mods 列表；文件不存在或无法解析时返回 null。</summary>
    public static HashSet<string>? ReadDisabledSeModIds(string? customConfigPath = null)
    {
        var path = GetDefiladeSeConfigPath(customConfigPath);
        if (!File.Exists(path)) return null;
        try
        {
            var json = File.ReadAllText(path, Encoding.UTF8).TrimStart('\uFEFF');
            var node = JsonNode.Parse(json) as JsonObject;
            if (node?["disabled_mods"] is not JsonArray arr) return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in arr)
            {
                if (item is JsonValue v && v.TryGetValue<string>(out var s) && !string.IsNullOrWhiteSpace(s))
                    set.Add(s.Trim());
            }
            return set;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// 同步更新 DefiladeSE 的 defiladese_config.json 中的 disabled_mods 字段。
    /// 完整保留其余配置（mod_settings、menu_hotkey、dock_pos 等），使用临时文件原子替换。
    /// </summary>
    public static void SetSeModsEnabled(IEnumerable<(string SeModId, bool Enabled)> changes, string? customConfigPath = null)
    {
        var changeList = changes?
            .Where(c => !string.IsNullOrWhiteSpace(c.SeModId))
            .Select(c => (SeModId: c.SeModId.Trim(), c.Enabled))
            .ToList();
        if (changeList is null || changeList.Count == 0) return;

        var path = GetDefiladeSeConfigPath(customConfigPath);
        JsonObject root = new();
        if (File.Exists(path))
        {
            var raw = File.ReadAllText(path, Encoding.UTF8).TrimStart('\uFEFF');
            if (!string.IsNullOrWhiteSpace(raw))
            {
                try { root = JsonNode.Parse(raw) as JsonObject ?? new JsonObject(); }
                catch (JsonException ex) { throw new InvalidOperationException("无法解析 defiladese_config.json：" + ex.Message, ex); }
            }
        }

        var disabled = new List<string>();
        if (root["disabled_mods"] is JsonArray existingArr)
        {
            foreach (var item in existingArr)
            {
                if (item is JsonValue v && v.TryGetValue<string>(out var s) && !string.IsNullOrWhiteSpace(s))
                    disabled.Add(s.Trim());
            }
        }

        foreach (var (seModId, enabled) in changeList)
        {
            if (enabled)
            {
                disabled.RemoveAll(x => string.Equals(x, seModId, StringComparison.OrdinalIgnoreCase));
            }
            else
            {
                if (!disabled.Any(x => string.Equals(x, seModId, StringComparison.OrdinalIgnoreCase)))
                    disabled.Add(seModId);
            }
        }

        var newArr = new JsonArray();
        foreach (var id in disabled) newArr.Add(id);
        root["disabled_mods"] = newArr;

        var parent = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);

        var tmp = path + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            using var ms = new MemoryStream();
            using (var writer = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true }))
            {
                root.WriteTo(writer);
            }
            var json = Encoding.UTF8.GetString(ms.ToArray());
            File.WriteAllText(tmp, json, new UTF8Encoding(false));
            File.Move(tmp, path, overwrite: true);
        }
        finally
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { /* ignore */ }
        }
    }

    // -----------------------------------------------------------------------
    // 导入压缩包
    // -----------------------------------------------------------------------

    public enum ArchiveLayout { ModsDir, RootModJson, Generic }

    /// <summary>规范化 zip 条目路径为安全相对路径；不安全返回 null。</summary>
    public static string? SafeEntryPath(string raw)
    {
        var norm = raw.Replace('\\', '/');
        if (norm.StartsWith('/') || norm.Contains('\0')) return null;
        if (norm.Length >= 2 && norm[1] == ':') return null;
        var segs = norm.Split('/');
        var keep = new List<string>();
        foreach (var seg in segs)
        {
            if (seg.Length == 0 || seg == ".") continue;
            if (seg == "..") return null;
            // Windows 非法字符 / 保留名一律视为不安全
            if (seg.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return null;
            keep.Add(seg);
        }
        if (keep.Count == 0) return null;
        return string.Join(Path.DirectorySeparatorChar, keep);
    }

    private static ArchiveLayout DetectLayout(ZipArchive zip)
    {
        var layout = ArchiveLayout.Generic;
        foreach (var e in zip.Entries)
        {
            var norm = e.FullName.Replace('\\', '/');
            var parts = norm.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 3 && parts[0] == "mods" && parts[2] == "mod.json")
                return ArchiveLayout.ModsDir;
            if (parts.Length == 1 && parts[0] == "mod.json")
                layout = ArchiveLayout.RootModJson;
        }
        return layout;
    }

    private static bool IsIgnoredArchiveJunkName(string name) =>
        name.Equals(".DS_Store", StringComparison.OrdinalIgnoreCase)
        || name.Equals("Thumbs.db", StringComparison.OrdinalIgnoreCase)
        || name.Equals("__MACOSX", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith('.');

    private static void CleanupMacOsMetadata(string root)
    {
        try
        {
            foreach (var mac in Directory.EnumerateDirectories(root, "__MACOSX", SearchOption.AllDirectories).ToList())
            {
                try { Directory.Delete(mac, recursive: true); } catch { /* ignore */ }
            }
            foreach (var ds in Directory.EnumerateFiles(root, ".DS_Store", SearchOption.AllDirectories).ToList())
            {
                try { File.Delete(ds); } catch { /* ignore */ }
            }
        }
        catch { /* ignore */ }
    }

    private static bool LooksLikeDefiladeSeArchive(string root)
    {
        // 检查根、单层子目录、mods/DefiladeSE
        var candidates = new List<string> { root };
        try
        {
            foreach (var d in Directory.EnumerateDirectories(root))
            {
                var n = Path.GetFileName(d);
                if (IsIgnoredArchiveJunkName(n)) continue;
                candidates.Add(d);
            }
        }
        catch { /* ignore */ }

        foreach (var dir in candidates)
        {
            if (File.Exists(Path.Combine(dir, "libsentry.windows.release.x86_64.dll"))) return true;
            if (File.Exists(Path.Combine(dir, "core", "DefiladeSE.gd"))) return true;
            if (File.Exists(Path.Combine(dir, "mods", "DefiladeSE", "core", "DefiladeSE.gd"))) return true;
        }
        return false;
    }

    private static string StripZipExt(string name) =>
        name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;

    private static string SanitizeDirName(string name)
    {
        var sb = new StringBuilder(name.Length);
        foreach (var c in name)
        {
            sb.Append(char.IsLetterOrDigit(c) || c == '-' || c == '_' || c == '.' || c == ' ' ? c : '_');
        }
        var t = sb.ToString().Trim().Trim('.');
        return t.Length == 0 ? "mod" : t;
    }

    private static string RandomSuffix() => DateTime.UtcNow.Ticks.ToString("x");

    private static string FileFingerprint(string path)
    {
        const ulong offset = 14695981039346656037UL;
        const ulong prime = 1099511628211UL;
        ulong h = offset;
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            var buf = new byte[64 * 1024];
            int n;
            while ((n = fs.Read(buf, 0, buf.Length)) > 0)
            {
                for (int i = 0; i < n; i++)
                {
                    h ^= buf[i];
                    h *= prime;
                }
            }
        }
        catch
        {
            // 读不了就按空指纹处理
        }
        return $"fnv64:{h:x16}";
    }

    public static ImportedMod ImportArchive(string archive, string modsRoot, string? preferredArchiveName = null)
    {
        if (!File.Exists(archive))
            throw new FileNotFoundException($"压缩包不存在: {archive}", archive);

        var archiveName = Path.GetFileName(archive);
        var fallbackName = !string.IsNullOrWhiteSpace(preferredArchiveName)
            ? Path.GetFileName(preferredArchiveName!)
            : archiveName;
        string layoutName = "generic";
        ModJson meta = new();
        var fileCount = 0;
        long totalBytes = 0;

        string tmpRoot = Path.Combine(modsRoot, ".import-" + RandomSuffix());
        string extractDest = Path.Combine(tmpRoot, "x");
        try
        {
            using (var fs = File.OpenRead(archive))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Read))
            {
                // 先整体校验路径，避免中途失败留下半截
                foreach (var e in zip.Entries)
                {
                    var nm = e.FullName.Replace('\\', '/');
                    if (SafeEntryPath(nm) is null)
                        throw new InvalidDataException($"压缩包内包含不安全的路径: {nm}");
                }

                Directory.CreateDirectory(extractDest);
                foreach (var e in zip.Entries)
                {
                    var nm = e.FullName.Replace('\\', '/');
                    var rel = SafeEntryPath(nm)!;
                    var outPath = Path.Combine(extractDest, rel);
                    if (nm.EndsWith('/') || nm.EndsWith('\\'))
                    {
                        Directory.CreateDirectory(outPath);
                        continue;
                    }
                    var parent = Path.GetDirectoryName(outPath);
                    if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
                    try
                    {
                        using var src = e.Open();
                        using var dst = File.Create(outPath);
                        src.CopyTo(dst);
                        totalBytes += dst.Length;
                        fileCount++;
                    }
                    catch (InvalidDataException)
                    {
                        // 空目录条目的 Open 行为在不同版本下可能抛，忽略
                        continue;
                    }
                }
            }

            CleanupMacOsMetadata(extractDest);

            if (LooksLikeDefiladeSeArchive(extractDest))
            {
                throw new InvalidOperationException("这是 DefiladeSE 前置运行时压缩包，请到左下角「安装 Mod 前置」页进行安装。");
            }

            var fp = FileFingerprint(archive);
            Directory.CreateDirectory(modsRoot);

            // 自动剥离单层/双层外包文件夹（最多 2 层）
            var workDir = extractDest;
            for (int depth = 0; depth < 2; depth++)
            {
                if (File.Exists(Path.Combine(workDir, "mod.json")) || Directory.Exists(Path.Combine(workDir, "mods")))
                    break;
                var files = Directory.EnumerateFiles(workDir)
                    .Where(f => !IsIgnoredArchiveJunkName(Path.GetFileName(f)))
                    .ToList();
                var dirs = Directory.EnumerateDirectories(workDir)
                    .Where(d => !IsIgnoredArchiveJunkName(Path.GetFileName(d)))
                    .ToList();
                if (files.Count == 0 && dirs.Count == 1)
                {
                    workDir = dirs[0];
                }
                else
                {
                    break;
                }
            }

            string dirName;
            string finalDir;
            string? metaPath;

            if (Directory.Exists(Path.Combine(workDir, "mods")))
            {
                var srcMods = Path.Combine(workDir, "mods");
                layoutName = "mods_dir";
                string? found = null;
                foreach (var e in Directory.EnumerateFileSystemEntries(srcMods))
                {
                    var name = Path.GetFileName(e);
                    if (IsIgnoredModsEntryName(name)) continue;
                    var dst = Path.Combine(modsRoot, name);
                    if (Directory.Exists(dst))
                    {
                        var backup = Path.Combine(modsRoot, $".{name}.bak-{RandomSuffix()}");
                        try
                        {
                            Directory.Move(dst, backup);
                            Directory.Delete(backup, true);
                        }
                        catch
                        {
                            Directory.Delete(dst, true);
                        }
                    }
                    else if (File.Exists(dst))
                    {
                        File.Delete(dst);
                    }
                    if (Directory.Exists(e)) Directory.Move(e, dst);
                    else File.Move(e, dst);
                    if (Directory.Exists(dst) && found is null && File.Exists(Path.Combine(dst, "mod.json")))
                    {
                        found = name;
                        meta = TryReadModJson(Path.Combine(dst, "mod.json")) ?? new ModJson();
                    }
                    else if (found is null && Directory.Exists(dst))
                    {
                        found = name;
                    }
                }
                dirName = string.IsNullOrEmpty(found) ? SanitizeDirName(StripZipExt(fallbackName)) : found!;
                finalDir = Path.Combine(modsRoot, dirName);
                if (string.IsNullOrEmpty(meta.Id) && string.IsNullOrEmpty(meta.Name))
                {
                    var mj = Path.Combine(finalDir, "mod.json");
                    if (File.Exists(mj)) meta = TryReadModJson(mj) ?? new ModJson();
                }
                metaPath = "mod.json";
            }
            else if (File.Exists(Path.Combine(workDir, "mod.json")))
            {
                meta = TryReadModJson(Path.Combine(workDir, "mod.json")) ?? new ModJson();
                bool wasWrapped = !string.Equals(workDir, extractDest, StringComparison.OrdinalIgnoreCase);
                layoutName = wasWrapped ? "wrapped_mod_json" : "root_mod_json";
                if (!string.IsNullOrWhiteSpace(meta.Id))
                    dirName = SanitizeDirName(meta.Id!.Trim());
                else if (wasWrapped)
                    dirName = SanitizeDirName(Path.GetFileName(workDir));
                else if (!string.IsNullOrWhiteSpace(meta.Name))
                    dirName = SanitizeDirName(meta.Name!.Trim());
                else
                    dirName = SanitizeDirName(StripZipExt(fallbackName));
                finalDir = Path.Combine(modsRoot, dirName);
                if (Directory.Exists(finalDir)) Directory.Delete(finalDir, true);
                Directory.Move(workDir, finalDir);
                metaPath = "mod.json";
            }
            else
            {
                bool wasWrapped = !string.Equals(workDir, extractDest, StringComparison.OrdinalIgnoreCase);
                layoutName = wasWrapped ? "wrapped_dir" : "generic";
                dirName = wasWrapped
                    ? SanitizeDirName(Path.GetFileName(workDir))
                    : SanitizeDirName(StripZipExt(fallbackName));
                finalDir = Path.Combine(modsRoot, dirName);
                if (Directory.Exists(finalDir)) Directory.Delete(finalDir, true);
                Directory.Move(workDir, finalDir);
                metaPath = null;
            }

            return new ImportedMod
            {
                DirName = dirName,
                Path = finalDir,
                ArchiveName = archiveName,
                ArchiveFingerprint = fp,
                FileCount = fileCount,
                TotalBytes = totalBytes,
                Meta = meta,
                MetaPath = metaPath,
                ArchiveLayout = layoutName,
            };
        }
        finally
        {
            try { if (Directory.Exists(tmpRoot)) Directory.Delete(tmpRoot, true); } catch { /* ignore */ }
        }
    }
}
