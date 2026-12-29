using System.IO;
using System.IO.Compression;
using System.Text.Json;
using System.Text.RegularExpressions;
using DefiladeModManager.Models;

namespace DefiladeModManager.Services;

/// <summary>
/// 「安装 Mod 前置」：检测 / 安装 / 更新 / 卸载运行 Mod 所需的运行时（DefiladeSE）。
/// DefiladeSE 的安装形态（见游戏根目录 README）：
///   - 游戏根目录的 libsentry.windows.release.x86_64.dll 被 DefiladeSE 的引导 DLL 替换
///   - mods/DefiladeSE/{core/DefiladeSE.gd, core/DefiladeAPI.gd, ui/...}
/// 全部用标准 IO/压缩/正则 API，不依赖外部工具；Nexus 元数据复用 NexusClient（限流 + 缓存）。
/// </summary>
public static class PrereqService
{
    public const string RuntimeDirName = "DefiladeSE";
    public const string RuntimeEntry = "DefiladeSE.gd";
    public const string BootstrapDll = "libsentry.windows.release.x86_64.dll";
    public const string BootstrapBackup = "libsentry_orig.dll";

    /// <summary>Nexus 上 DefiladeSE（Defilade Script Extender and Mod Menu）的 Mod 编号。</summary>
    public const long NexusModId = 3;
    public const string NexusUrl = "https://www.nexusmods.com/defilade/mods/3";

    public sealed class PrereqState
    {
        public string Name { get; set; } = "DefiladeSE 运行时";
        public string Description { get; set; } = "";
        public bool Installed { get; set; }
        /// <summary>已安装的版本号（读不到时为空）。</summary>
        public string? Version { get; set; }
        /// <summary>详细信息（运行时/引导 DLL/原版 DLL 备份 是否就绪）。</summary>
        public string? Details { get; set; }
        /// <summary>运行时的实现文件是哪个（用于读版本号）。</summary>
        public string? VersionSource { get; set; }
        /// <summary>是否缺少原版 DLL 备份（卸载时无法还原原版）。</summary>
        public bool MissingBackup { get; set; }
        /// <summary>本地特征文件指纹（用于「更新后是否变化」的判断）。</summary>
        public string ContentHash { get; set; } = "";

        // ---- 远程信息（CheckRemoteAsync 填充） ----
        public string? LatestVersion { get; set; }
        public string? ChangelogText { get; set; }
        public string? RemoteFileName { get; set; }
        public string? RemoteSizeText { get; set; }
        public string? RemoteUploadedText { get; set; }
        public string? Error { get; set; }
        public bool NeedsUpdate { get; set; }
        public bool HasRemoteInfo => !string.IsNullOrEmpty(LatestVersion);
    }

    /// <summary>要下载的 Nexus 主文件（MAIN 分类里最新的 Release）。</summary>
    public sealed class RemoteRelease
    {
        public long ModId { get; set; }
        public long FileId { get; set; }
        public string Version { get; set; } = "";
        public string FileName { get; set; } = "";
        public string SizeText { get; set; } = "";
        public string UploadedText { get; set; } = "";
        public string ChangelogText { get; set; } = "";
    }

    // -----------------------------------------------------------------------
    // 本地检测
    // -----------------------------------------------------------------------

    /// <summary>检测 DefiladeSE 是否已安装到游戏目录，以及已安装版本。</summary>
    public static PrereqState Check(string gameDir)
    {
        var state = new PrereqState
        {
            Description = "Mod 运行时的前置（脚本扩展 + Mod 加载器）。缺了它，大多数 Mod 不会生效。",
        };
        if (string.IsNullOrWhiteSpace(gameDir) || !Directory.Exists(gameDir))
        {
            state.Installed = false;
            state.Details = "尚未检测到游戏目录";
            return state;
        }

        var runtimeDir = Path.Combine(gameDir, "mods", RuntimeDirName);
        var entry = Path.Combine(runtimeDir, "core", RuntimeEntry);
        var dll = Path.Combine(gameDir, BootstrapDll);

        var hasRuntime = File.Exists(entry);
        var hasDll = File.Exists(dll);
        state.Installed = hasRuntime && hasDll;
        state.MissingBackup = !File.Exists(Path.Combine(gameDir, BootstrapBackup));

        var parts = new List<string>();
        parts.Add(hasRuntime ? "运行时：已装" : "运行时：未装");
        parts.Add(hasDll ? "引导 DLL：已装" : "引导 DLL：未装");
        parts.Add(state.MissingBackup ? "原版 DLL：无备份" : "原版 DLL：已备份为 libsentry_orig.dll");
        state.Details = string.Join(" · ", parts);

        if (hasRuntime || hasDll)
        {
            var (ver, source) = DetectLocalVersion(gameDir);
            state.Version = string.IsNullOrWhiteSpace(ver) ? null : ver.Trim().TrimStart('v', 'V');
            state.VersionSource = source;
            state.ContentHash = ComputeContentHash(gameDir);
        }
        return state;
    }

    /// <summary>从安装位置读版本号：配置文件 → 运行时脚本 → GDExtension 配置 / DLL 版本信息。</summary>
    private static (string? version, string? source) DetectLocalVersion(string gameDir)
    {
        var runtimeDir = Path.Combine(gameDir, "mods", RuntimeDirName);

        // 1) 常见的版本配置文件
        foreach (var name in new[] { "version.json", "defiladese_version.json", "defiladese_config.json", "manifest.json" })
        {
            var p = Path.Combine(runtimeDir, name);
            var v = TryReadVersionFromJson(p);
            if (!string.IsNullOrEmpty(v)) return (v, name);
        }

        // 2) 运行时脚本头部：v1.2.3 / Version: 1.2.3
        var entry = Path.Combine(runtimeDir, "core", RuntimeEntry);
        if (File.Exists(entry))
        {
            try
            {
                var head = ReadHead(entry, 16 * 1024);
                var v = Regex.Match(head, @"(?i)\bv?(\d+\.\d+\.\d+(?:[.\-][0-9A-Za-z]+)?)");
                if (v.Success) return (v.Groups[1].Value, RuntimeEntry);
            }
            catch { /* ignore */ }
        }

        // 3) GDExtension 配置（版本字段 / 引用的 DLL）
        foreach (var name in new[] { "defiladese.gdextension", "DefiladeSE.gdextension", "libsentry.gdextension" })
        {
            var p = Path.Combine(runtimeDir, name);
            if (!File.Exists(p)) continue;
            try
            {
                var text = File.ReadAllText(p);
                var m = Regex.Match(text, @"(?i)(?:version|v)\s*[=:]\s*""?(\d+\.\d+\.\d+[^""\s]*)""?");
                if (m.Success) return (m.Groups[1].Value, name);
            }
            catch { /* ignore */ }
        }

        // 4) 引导 DLL 的 FileVersion
        var dll = Path.Combine(gameDir, BootstrapDll);
        try
        {
            if (File.Exists(dll))
            {
                var vi = System.Diagnostics.FileVersionInfo.GetVersionInfo(dll);
                var v = vi.ProductVersion ?? vi.FileVersion;
                if (!string.IsNullOrWhiteSpace(v))
                {
                    var m = Regex.Match(v!, @"(\d+\.\d+\.\d+(?:\.\d+)?)");
                    if (m.Success && m.Groups[1].Value != "0.0.0") return (m.Groups[1].Value, "libsentry 引导 DLL");
                }
            }
        }
        catch { /* ignore */ }

        return (null, null);
    }

    private static string? TryReadVersionFromJson(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;
            foreach (var key in new[] { "version", "Version", "mod_version", "defiladese_version" })
            {
                if (doc.RootElement.TryGetProperty(key, out var el) && el.ValueKind == JsonValueKind.String)
                {
                    var s = el.GetString();
                    if (!string.IsNullOrWhiteSpace(s)) return s!.Trim();
                }
            }
        }
        catch { /* ignore */ }
        return null;
    }

    private static string ReadHead(string path, int maxBytes)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var buf = new byte[Math.Min(maxBytes, (int)Math.Min(fs.Length, int.MaxValue))];
        var n = fs.Read(buf, 0, buf.Length);
        return System.Text.Encoding.UTF8.GetString(buf, 0, n);
    }

    /// <summary>本地安装内容指纹：文件名+大小+修改时间，用于判断「是否已更新」。</summary>
    private static string ComputeContentHash(string gameDir)
    {
        try
        {
            var sb = new System.Text.StringBuilder();
            var runtimeDir = Path.Combine(gameDir, "mods", RuntimeDirName);
            if (Directory.Exists(runtimeDir))
            {
                foreach (var f in Directory.EnumerateFiles(runtimeDir, "*", SearchOption.AllDirectories)
                             .OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
                {
                    var fi = new FileInfo(f);
                    sb.Append(fi.FullName).Append('|').Append(fi.Length).Append('|').Append(fi.LastWriteTimeUtc.Ticks).Append('\n');
                }
            }
            var dll = Path.Combine(gameDir, BootstrapDll);
            if (File.Exists(dll))
            {
                var fi = new FileInfo(dll);
                sb.Append(fi.Length).Append('|').Append(fi.LastWriteTimeUtc.Ticks).Append('\n');
            }
            var bytes = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(sb.ToString()));
            return Convert.ToHexString(bytes, 0, 12).ToLowerInvariant();
        }
        catch
        {
            return "";
        }
    }

    // -----------------------------------------------------------------------
    // 远程（Nexus）
    // -----------------------------------------------------------------------

    /// <summary>
    /// 从 Nexus 取 DefiladeSE 的最新 Release：版本、文件、更新说明。
    /// 取不到（无 key / 网络问题 / 未付费账号拿不到直链）时抛 NexusException，由调用方降级处理。
    /// </summary>
    public static async Task<RemoteRelease> GetRemoteReleaseAsync(AppState state, CancellationToken ct = default)
    {
        var key = state.RequireNexusKey();
        // 直接取原始响应体（不走缓存），保证「检查更新」拿到的是实时结果；
        // 若 v1 端点失效则回退到 GraphQL v2 modFiles。
        List<NexusFile> files = new();
        try
        {
            var body = await state.Nexus.GetFilesRawAsync(key, NexusModId, ct);
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind == JsonValueKind.Array)
            {
                files = Json.Deserialize<List<NexusFile>>(body) ?? new List<NexusFile>();
            }
            else if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                     doc.RootElement.TryGetProperty("files", out var filesEl) &&
                     filesEl.ValueKind == JsonValueKind.Array)
            {
                files = filesEl.Deserialize<List<NexusFile>>(Json.Options) ?? new List<NexusFile>();
            }
        }
        catch (JsonException ex)
        {
            throw new NexusException($"解析失败: {ex.Message}", ex);
        }
        catch (NexusException)
        {
            files = await state.Nexus.GetModFilesAsync(key, NexusModId, ct);
        }
        if (files.Count == 0)
            files = await state.Nexus.GetModFilesAsync(key, NexusModId, ct);

        if (files.Count == 0)
            throw new NexusException("Nexus 上没有返回 DefiladeSE 的文件列表");

        // 只取 MAIN 分类（跳过 macOS 可选文件 / 旧版本）
        var main = files.Where(f => string.Equals(f.CategoryName, "MAIN", StringComparison.OrdinalIgnoreCase)).ToList();
        var latest = (main.Count > 0 ? main : files)
            .OrderByDescending(f => f.UploadedTimestamp)
            .ThenByDescending(f => f.FileId)
            .First();

        var changelog = latest.ChangelogHtml ?? latest.Description ?? "";
        var ver = NormalizeVersion(changelog, latest.Version);
        return new RemoteRelease
        {
            ModId = NexusModId,
            FileId = latest.FileId,
            Version = ver,
            FileName = latest.FileName,
            SizeText = latest.SizeText,
            UploadedText = latest.UploadedTime ?? TextUtil.FmtTimestamp(latest.UploadedTimestamp),
            ChangelogText = ShortenChangelog(TextUtil.StripHtml(changelog)),
        };
    }

    /// <summary>
    /// 半自动下载入口：在系统默认浏览器中打开 DefiladeSE 的 Nexus「Files」页并定位到主文件，
    /// 用户点「Manual download」（免费账号无需 Premium 也能手动下载）后，管理器轮询下载目录，
    /// 一旦出现新 zip 就自动开始安装，用户无需再回来手动选文件。
    /// 返回按 Nexus 命名习惯推测的文件名前缀（用于识别新下载的压缩包）。
    /// </summary>
    public static string OpenNexusDownloadPage(string? remoteFileName)
    {
        var url = NexusUrl + "?tab=files";
        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo { FileName = url, UseShellExecute = true };
            System.Diagnostics.Process.Start(psi);
        }
        catch
        {
            // 打不开浏览器就退回到由调用方提示「复制链接」
        }
        // 形如 DefiladeSE_v1.3.0.zip → 取 "DefiladeSE" 作为识别前缀
        if (string.IsNullOrWhiteSpace(remoteFileName)) return "DefiladeSE";
        var stem = Path.GetFileNameWithoutExtension(remoteFileName);
        var idx = stem.IndexOf('_');
        return idx > 0 ? stem[..idx] : stem;
    }

    /// <summary>按前缀在下载目录里找「本次新出现」的 zip（修改时间不早于 since）。</summary>
    public static string? FindNewDownloadZip(string downloadsDir, string namePrefix, DateTime since)
    {
        try
        {
            if (!Directory.Exists(downloadsDir)) return null;
            var candidates = Directory.EnumerateFiles(downloadsDir, "*.zip")
                .Select(f => new FileInfo(f))
                .Where(fi => fi.LastWriteTime >= since.AddSeconds(-5) &&
                             fi.Name.StartsWith(namePrefix, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(fi => fi.LastWriteTime)
                .ToList();
            return candidates.FirstOrDefault()?.FullName;
        }
        catch
        {
            return null;
        }
    }

    private static string ShortenChangelog(string text, int max = 1200)
    {
        if (string.IsNullOrEmpty(text)) return "";
        return text.Length <= max ? text : text[..max].TrimEnd() + " …";
    }

    /// <summary>
    /// 版本号归一：Nexus 文件列表的 version 字段是「文件版本」数字（10），
    /// 真正的 DefiladeSE 版本写在 changelog 的 "v1.3.0 (API v4)" 里，优先取它。
    /// </summary>
    public static string NormalizeVersion(string? changelog, string? fileVersion)
    {
        if (!string.IsNullOrWhiteSpace(changelog))
        {
            var m = Regex.Match(changelog!, @"(?<![0-9A-Za-z])v(\d+\.\d+\.\d+)");
            if (m.Success) return m.Groups[1].Value;
        }
        return (fileVersion ?? "").Trim();
    }

    /// <summary>把远程结果写回 state，并算出 NeedsUpdate。</summary>
    public static void ApplyRemote(PrereqState state, RemoteRelease? remote, string? error = null)
    {
        state.Error = error;
        if (remote is null)
        {
            state.NeedsUpdate = false;
            return;
        }
        state.LatestVersion = remote.Version;
        state.ChangelogText = remote.ChangelogText;
        state.RemoteFileName = remote.FileName;
        state.RemoteSizeText = remote.SizeText;
        state.RemoteUploadedText = remote.UploadedText;
        state.NeedsUpdate = state.Installed && IsNewer(remote.Version, state.Version);
    }

    /// <summary>
    /// 已安装时判断「待更新」：优先用 Nexus 远程版本号比大小；
    /// 拿不到远程信息时（无 key / 离线 / 请求失败），用上次记录的最新版本 + 安装后内容指纹是否变化来兜底。
    /// </summary>
    public static bool ResolveNeedsUpdate(AppState state, PrereqState st, string? remoteLatestVersion)
    {
        if (!st.Installed) return false;
        if (!string.IsNullOrWhiteSpace(remoteLatestVersion))
        {
            state.SetUserSetting("prereq_latest_version", remoteLatestVersion!);
            state.SetUserSetting("prereq_updated_hash", st.ContentHash);
            return IsNewer(remoteLatestVersion, st.Version);
        }
        var cachedLatest = state.GetUserSetting("prereq_latest_version");
        if (!string.IsNullOrWhiteSpace(cachedLatest)) return IsNewer(cachedLatest, st.Version);
        var updatedHash = state.GetUserSetting("prereq_updated_hash");
        if (!string.IsNullOrEmpty(updatedHash) && !string.IsNullOrEmpty(st.ContentHash) && updatedHash != st.ContentHash)
            return true;
        return false;
    }

    /// <summary>比较版本号：remote 比 local 新则 true；local 读不到版本时，只要远程有版本就算待更新。</summary>
    public static bool IsNewer(string? remote, string? local)
    {
        if (string.IsNullOrWhiteSpace(remote)) return false;
        if (string.IsNullOrWhiteSpace(local)) return true;
        var r = ParseVersion(remote!);
        var l = ParseVersion(local!);
        if (r is null || l is null) return !string.Equals(remote!.Trim(), local!.Trim(), StringComparison.OrdinalIgnoreCase);
        for (int i = 0; i < Math.Max(r.Count, l.Count); i++)
        {
            int rv = i < r.Count ? r[i] : 0;
            int lv = i < l.Count ? l[i] : 0;
            if (rv != lv) return rv > lv;
        }
        return false;
    }

    private static List<int>? ParseVersion(string s)
    {
        var m = Regex.Match(s.Trim(), @"(\d+(?:\.\d+)*)");
        if (!m.Success) return null;
        var list = new List<int>();
        foreach (var p in m.Groups[1].Value.Split('.'))
            if (int.TryParse(p, out var n)) list.Add(n);
        return list.Count == 0 ? null : list;
    }

    // -----------------------------------------------------------------------
    // 安装 / 更新
    // -----------------------------------------------------------------------

    /// <summary>
    /// 从 DefiladeSE 的 zip 压缩包安装/更新前置到游戏目录。
    /// 兼容两种打包：zip 根就是 DefiladeSE 内容（core/…, ui/…, libsentry….dll），
    /// 或 zip 里带一层目录 / 带 mods/DefiladeSE/ 前缀。
    /// </summary>
    public static void InstallFromZip(string gameDir, string zipPath)
    {
        if (string.IsNullOrWhiteSpace(gameDir) || !Directory.Exists(gameDir))
            throw new InvalidOperationException("尚未检测到游戏目录，无法安装前置");
        if (!File.Exists(zipPath))
            throw new FileNotFoundException("找不到压缩包：" + zipPath, zipPath);

        var runtimeDir = Path.Combine(gameDir, "mods", RuntimeDirName);
        Directory.CreateDirectory(runtimeDir);

        using var fs = File.OpenRead(zipPath);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Read);

        // 先校验所有路径安全
        foreach (var e in zip.Entries)
        {
            var nm = e.FullName.Replace('\\', '/');
            if (GameService.SafeEntryPath(nm) is null)
                throw new InvalidDataException($"压缩包内包含不安全的路径: {nm}");
        }

        // 备份原版引导 DLL（只在还没备份过时做；覆盖前执行，保证备份的是原版）
        var origDll = Path.Combine(gameDir, BootstrapDll);
        var bak = Path.Combine(gameDir, BootstrapBackup);
        if (File.Exists(origDll) && !File.Exists(bak))
        {
            try { File.Copy(origDll, bak); } catch { /* 备份失败不阻断安装 */ }
        }

        foreach (var e in zip.Entries)
        {
            var nm = e.FullName.Replace('\\', '/');
            if (string.IsNullOrEmpty(nm) || nm.EndsWith('/')) continue;
            var rel = GameService.SafeEntryPath(nm);
            if (rel is null) continue;

            // 去掉可能的前缀：mods/DefiladeSE/、DefiladeSE/、DefiladeSE_v1.x.y/
            var segs = rel.Split(Path.DirectorySeparatorChar).ToList();
            while (segs.Count > 0)
            {
                var first = segs[0];
                if (first.Equals("mods", StringComparison.OrdinalIgnoreCase)
                    || first.Equals(RuntimeDirName, StringComparison.OrdinalIgnoreCase)
                    || first.StartsWith(RuntimeDirName + "_", StringComparison.OrdinalIgnoreCase))
                {
                    segs.RemoveAt(0);
                    continue;
                }
                break;
            }
            if (segs.Count == 0) continue;

            var clean = string.Join(Path.DirectorySeparatorChar, segs);
            var leaf = Path.GetFileName(clean);

            // 引导 DLL 要落到游戏根目录；其它文件落到 mods/DefiladeSE
            string dst;
            if (leaf.Equals(BootstrapDll, StringComparison.OrdinalIgnoreCase) && segs.Count == 1)
                dst = Path.Combine(gameDir, leaf);
            else
                dst = Path.Combine(runtimeDir, clean);

            var parent = Path.GetDirectoryName(dst);
            if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);

            try
            {
                using var src = e.Open();
                using var outFs = File.Create(dst);
                src.CopyTo(outFs);
            }
            catch (InvalidDataException)
            {
                // 空目录条目等，忽略
            }
        }
    }

    // -----------------------------------------------------------------------
    // 卸载
    // -----------------------------------------------------------------------

    public sealed class UninstallResult
    {
        public bool RemovedRuntimeDir { get; set; }
        public bool RestoredBackup { get; set; }
        public bool RemovedBootstrapDll { get; set; }
        public List<string> Warnings { get; set; } = new();
    }

    /// <summary>
    /// 卸载前置：删除 mods/DefiladeSE；
    /// 若存在原版备份 libsentry_orig.dll 则改回 libsentry.windows.release.x86_64.dll，
    /// 否则提示用户通过 Steam「验证文件完整性」恢复原版 DLL。
    /// </summary>
    public static UninstallResult Uninstall(string gameDir)
    {
        var result = new UninstallResult();
        if (string.IsNullOrWhiteSpace(gameDir) || !Directory.Exists(gameDir))
            throw new InvalidOperationException("尚未检测到游戏目录，无法卸载前置");

        var runtimeDir = Path.Combine(gameDir, "mods", RuntimeDirName);
        if (Directory.Exists(runtimeDir))
        {
            try
            {
                Directory.Delete(runtimeDir, recursive: true);
                result.RemovedRuntimeDir = true;
            }
            catch (Exception ex)
            {
                result.Warnings.Add("删除 mods\\DefiladeSE 失败：" + ex.Message);
            }
        }

        var dll = Path.Combine(gameDir, BootstrapDll);
        var bak = Path.Combine(gameDir, BootstrapBackup);
        if (File.Exists(bak))
        {
            try
            {
                File.Move(bak, dll, overwrite: true);
                result.RestoredBackup = true;
            }
            catch (Exception ex)
            {
                result.Warnings.Add("还原原版 DLL 失败（请确认游戏已关闭）：" + ex.Message);
            }
        }
        else
        {
            // 没有原版备份：删掉被替换的引导 DLL，让 Steam 校验时可以补回原版
            if (File.Exists(dll))
            {
                try
                {
                    File.Delete(dll);
                    result.RemovedBootstrapDll = true;
                }
                catch (Exception ex)
                {
                    result.Warnings.Add("删除引导 DLL 失败：" + ex.Message);
                }
            }
            result.Warnings.Add("没有原版 DLL 备份（libsentry_orig.dll）。如需恢复原版 Sentry，请在 Steam 中对该游戏执行「验证文件完整性」。");
        }

        return result;
    }
}
