using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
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
            if (string.IsNullOrEmpty(name) || name.StartsWith('.')) continue;
            var mj = Path.Combine(dir, "mod.json");
            ModJson meta = new();
            bool has = File.Exists(mj);
            if (has)
            {
                try
                {
                    var raw = File.ReadAllText(mj, Encoding.UTF8);
                    meta = Json.Deserialize<ModJson>(raw) ?? new ModJson();
                }
                catch
                {
                    meta = new ModJson();
                }
            }
            list.Add(new ScannedMod { DirName = name, Path = dir, HasModJson = has, Meta = meta });
        }
        list.Sort((a, b) => string.Compare(a.DirName, b.DirName, StringComparison.OrdinalIgnoreCase));
        return list;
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

    private static ModJson ReadArchiveModJson(ZipArchive zip)
    {
        foreach (var e in zip.Entries)
        {
            var norm = e.FullName.Replace('\\', '/');
            var parts = norm.Split('/', StringSplitOptions.RemoveEmptyEntries);
            bool isMeta = (parts.Length == 3 && parts[0] == "mods" && parts[2] == "mod.json")
                          || (parts.Length == 1 && parts[0] == "mod.json");
            if (!isMeta) continue;
            try
            {
                using var s = e.Open();
                using var r = new StreamReader(s, Encoding.UTF8);
                var text = r.ReadToEnd();
                return Json.Deserialize<ModJson>(text) ?? new ModJson();
            }
            catch
            {
                return new ModJson();
            }
        }
        return new ModJson();
    }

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

    public static ImportedMod ImportArchive(string archive, string modsRoot)
    {
        if (!File.Exists(archive))
            throw new FileNotFoundException($"压缩包不存在: {archive}", archive);

        var archiveName = Path.GetFileName(archive);
        string layoutName = "generic";
        ArchiveLayout layout;
        ModJson meta;
        var fileCount = 0;
        long totalBytes = 0;

        string tmpRoot = Path.Combine(modsRoot, ".import-" + RandomSuffix());
        string extractDest = Path.Combine(tmpRoot, "x");
        try
        {
            using (var fs = File.OpenRead(archive))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Read))
            {
                layout = DetectLayout(zip);
                layoutName = layout switch
                {
                    ArchiveLayout.ModsDir => "mods_dir",
                    ArchiveLayout.RootModJson => "root_mod_json",
                    _ => "generic",
                };
                meta = ReadArchiveModJson(zip);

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

            var fp = FileFingerprint(archive);
            Directory.CreateDirectory(modsRoot);

            string dirName;
            string finalDir;
            string? metaPath;

            if (layout == ArchiveLayout.ModsDir)
            {
                var srcMods = Path.Combine(extractDest, "mods");
                string? found = null;
                if (Directory.Exists(srcMods))
                {
                    foreach (var d in Directory.EnumerateDirectories(srcMods))
                    {
                        found = Path.GetFileName(d);
                        break;
                    }
                }
                dirName = string.IsNullOrEmpty(found) ? SanitizeDirName(archiveName) : found!;
                finalDir = Path.Combine(modsRoot, dirName);

                foreach (var e in Directory.EnumerateFileSystemEntries(srcMods))
                {
                    var name = Path.GetFileName(e);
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
                }
                metaPath = "mod.json";
            }
            else
            {
                dirName = SanitizeDirName(archiveName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)
                    ? archiveName[..^4]
                    : archiveName);
                finalDir = Path.Combine(modsRoot, dirName);
                if (Directory.Exists(finalDir)) Directory.Delete(finalDir, true);
                Directory.Move(extractDest, finalDir);
                bool hasMeta = !string.IsNullOrEmpty(meta.Name) || !string.IsNullOrEmpty(meta.Id) || !string.IsNullOrEmpty(meta.Version);
                metaPath = hasMeta ? "mod.json" : null;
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
