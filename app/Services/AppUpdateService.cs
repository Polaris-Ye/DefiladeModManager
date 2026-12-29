using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace DefiladeModManager.Services;

/// <summary>
/// 软件本体（DMM）更新服务：从 GitHub Releases 检查最新版本，按当前安装形态自动选择对应资产，
/// 流式下载并执行覆盖升级（安装版静默运行 Setup.exe，便携版交由脱离脚本替换后重启）。
/// </summary>
public static class AppUpdateService
{
    public const string Repo = "Polaris-Ye/DefiladeModManager";
    public const string ReleasesUrl = "https://github.com/" + Repo + "/releases";
    private const string LatestApiUrl = "https://api.github.com/repos/" + Repo + "/releases/latest";

    private static readonly HttpClient Http = CreateHttp();

    private static HttpClient CreateHttp()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("DefiladeModManager/" + AppState.ReadAssemblyVersion());
        c.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return c;
    }

    public sealed class AppUpdateInfo
    {
        public bool HasUpdate { get; set; }
        public string CurrentVersion { get; set; } = "";
        public string LatestVersion { get; set; } = "";
        public string TagName { get; set; } = "";
        public string ReleaseNotes { get; set; } = "";
        public string HtmlUrl { get; set; } = ReleasesUrl;
        public string? AssetName { get; set; }
        public string? AssetDownloadUrl { get; set; }
        public long AssetSizeBytes { get; set; }
        public bool IsInstallerAsset { get; set; }
        public bool IsSelfContained { get; set; }
        public bool IsInstalledLayout { get; set; }
        public bool IsDevBuild { get; set; }
    }

    /// <summary>检测当前运行形态（安装版/便携版、是否自带运行时、是否本地调试目录）。</summary>
    public static (bool IsInstalled, bool IsSelfContained, bool IsDevBuild) DetectCurrentLayout()
    {
        var baseDir = AppContext.BaseDirectory;
        bool isDevBuild = baseDir.Contains("\\bin\\x64\\Debug\\", StringComparison.OrdinalIgnoreCase)
            || baseDir.Contains("\\bin\\x64\\Release\\", StringComparison.OrdinalIgnoreCase);
        bool isInstalled = File.Exists(Path.Combine(baseDir, "unins000.exe"));
        bool isSelfContained = File.Exists(Path.Combine(baseDir, "coreclr.dll"));
        return (isInstalled, isSelfContained, isDevBuild);
    }

    public static async Task<AppUpdateInfo> CheckLatestAsync(string? currentVersion = null, CancellationToken ct = default)
    {
        var cur = (currentVersion ?? AppState.ReadAssemblyVersion()).Trim().TrimStart('v', 'V');
        using var req = new HttpRequestMessage(HttpMethod.Get, LatestApiUrl);
        using var resp = await Http.SendAsync(req, ct);
        if (resp.StatusCode == System.Net.HttpStatusCode.NotFound)
            throw new InvalidOperationException("GitHub 上暂未发布任何 Release");
        var body = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode)
            throw new InvalidOperationException($"检查更新失败（HTTP {(int)resp.StatusCode}）：{Trim(body, 180)}");

        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        var tag = Str(root, "tag_name");
        var latestVer = tag.TrimStart('v', 'V').Trim();
        var notes = Str(root, "body");
        var htmlUrl = Str(root, "html_url");
        if (string.IsNullOrWhiteSpace(htmlUrl)) htmlUrl = ReleasesUrl;

        var (isInstalled, isSelfContained, isDevBuild) = DetectCurrentLayout();
        var assets = new List<(string Name, string Url, long Size)>();
        if (root.TryGetProperty("assets", out var arr) && arr.ValueKind == JsonValueKind.Array)
        {
            foreach (var a in arr.EnumerateArray())
            {
                var name = Str(a, "name");
                var url = Str(a, "browser_download_url");
                long size = a.TryGetProperty("size", out var sz) && sz.ValueKind == JsonValueKind.Number && sz.TryGetInt64(out var s) ? s : 0;
                if (!string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(url))
                    assets.Add((name, url, size));
            }
        }

        var picked = PickAsset(assets, isInstalled, isSelfContained);
        bool hasUpdate = PrereqService.IsNewer(latestVer, cur);

        return new AppUpdateInfo
        {
            HasUpdate = hasUpdate,
            CurrentVersion = cur,
            LatestVersion = latestVer,
            TagName = tag,
            ReleaseNotes = notes,
            HtmlUrl = htmlUrl,
            AssetName = picked.Name,
            AssetDownloadUrl = picked.Url,
            AssetSizeBytes = picked.Size,
            IsInstallerAsset = picked.Name?.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) == true,
            IsSelfContained = isSelfContained,
            IsInstalledLayout = isInstalled,
            IsDevBuild = isDevBuild,
        };
    }

    private static (string? Name, string? Url, long Size) PickAsset(
        List<(string Name, string Url, long Size)> assets,
        bool isInstalled,
        bool isSelfContained)
    {
        if (assets.Count == 0) return (null, null, 0);

        // 优先精确匹配：安装版 → Setup.exe，便携版 → Portable.zip
        (string Name, string Url, long Size)? best = null;
        int bestScore = -1;
        foreach (var a in assets)
        {
            var n = a.Name;
            bool isSetup = n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && n.Contains("Setup", StringComparison.OrdinalIgnoreCase);
            bool isPortable = n.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);
            bool isFd = n.Contains("FrameworkDependent", StringComparison.OrdinalIgnoreCase);

            int score = 0;
            if (isInstalled)
            {
                if (isSetup) score += 40;
                else if (n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) score += 20;
                if (isSelfContained && !isFd) score += 20;
                if (!isSelfContained && isFd) score += 20;
            }
            else
            {
                if (isPortable) score += 40;
                else if (isSetup) score += 15;
                if (isSelfContained && !isFd) score += 20;
                if (!isSelfContained && isFd) score += 20;
            }
            if (score > bestScore && score >= 20)
            {
                bestScore = score;
                best = a;
            }
        }
        if (best is not null) return (best.Value.Name, best.Value.Url, best.Value.Size);
        var first = assets[0];
        return (first.Name, first.Url, first.Size);
    }

    /// <summary>
    /// 下载更新资产并准备应用。返回 true 表示调用方应尽快退出当前进程以完成替换/升级。
    /// </summary>
    public static async Task<(bool ShouldExit, string Message)> DownloadAndApplyAsync(
        AppUpdateInfo info,
        IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(info.AssetDownloadUrl) || string.IsNullOrWhiteSpace(info.AssetName))
        {
            try { Process.Start(new ProcessStartInfo { FileName = info.HtmlUrl, UseShellExecute = true }); } catch { }
            return (false, "该版本未附带自动更新包，已为您打开 GitHub Releases 页面");
        }

        if (info.IsDevBuild)
        {
            try { Process.Start(new ProcessStartInfo { FileName = info.HtmlUrl, UseShellExecute = true }); } catch { }
            return (false, "当前处于源码开发构建目录（bin），已打开 Releases 页面，请手动下载安装包");
        }

        var workDir = Path.Combine(Path.GetTempPath(), "dmm-update-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workDir);
        var localFile = Path.Combine(workDir, info.AssetName);

        using (var req = new HttpRequestMessage(HttpMethod.Get, info.AssetDownloadUrl))
        using (var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct))
        {
            resp.EnsureSuccessStatusCode();
            var total = resp.Content.Headers.ContentLength ?? info.AssetSizeBytes;
            await using var input = await resp.Content.ReadAsStreamAsync(ct);
            await using var output = File.Create(localFile);
            var buf = new byte[81920];
            long readTotal = 0;
            int n;
            while ((n = await input.ReadAsync(buf, ct)) > 0)
            {
                await output.WriteAsync(buf.AsMemory(0, n), ct);
                readTotal += n;
                if (total > 0)
                    progress?.Report(Math.Clamp(readTotal * 100.0 / total, 0, 100));
            }
        }

        if (info.IsInstallerAsset)
        {
            // 安装版：静默执行中文安装包（自动关闭旧进程，覆盖安装并重启）
            Process.Start(new ProcessStartInfo
            {
                FileName = localFile,
                Arguments = "/SILENT /CLOSEAPPLICATIONS /NORESTARTAPPLICATIONS /SP-",
                UseShellExecute = true,
            });
            return (true, "安装程序已启动，正在自动升级并重启软件…");
        }

        // 便携版：解压到 stage 后通过分离的 PowerShell 脚本等待退出 → 覆盖文件 → 重启
        var stageDir = Path.Combine(workDir, "stage");
        Directory.CreateDirectory(stageDir);
        ZipFile.ExtractToDirectory(localFile, stageDir, overwriteFiles: true);

        var appDir = AppContext.BaseDirectory.TrimEnd('\\');
        var exePath = Path.Combine(appDir, "DefiladeModManager.exe");
        var psPath = Path.Combine(workDir, "apply_update.ps1");
        var script = @"
            param([int]$ProcId, [string]$Stage, [string]$Target, [string]$Exe)
            try { Wait-Process -Id $ProcId -Timeout 30 -ErrorAction SilentlyContinue } catch {}
            Start-Sleep -Milliseconds 700
            Copy-Item -Path (Join-Path $Stage '*') -Destination $Target -Recurse -Force
            Start-Process -FilePath $Exe -WorkingDirectory $Target
            Start-Sleep -Seconds 2
            Remove-Item -Path $Stage -Recurse -Force -ErrorAction SilentlyContinue
            Remove-Item -Path (Split-Path $Stage -Parent) -Recurse -Force -ErrorAction SilentlyContinue
            ";
        await File.WriteAllTextAsync(psPath, script, new UTF8Encoding(true), ct);

        var myPid = Environment.ProcessId;
        var psi = new ProcessStartInfo
        {
            FileName = "powershell.exe",
            Arguments = $"-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{psPath}\" -ProcId {myPid} -Stage \"{stageDir}\" -Target \"{appDir}\" -Exe \"{exePath}\"",
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        Process.Start(psi);
        return (true, "即将退出并自动替换文件、重启软件…");
    }

    private static string Str(JsonElement e, string prop) =>
        e.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    private static string Trim(string s, int max) =>
        s.Length <= max ? s : s[..max] + "…";
}
