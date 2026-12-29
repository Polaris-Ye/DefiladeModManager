using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace DefiladeModManager.Services;

/// <summary>
/// Defilade 汉化补丁（社区项目 Defilade_zh，https://github.com/Minidoracat/Defilade_zh）管理：
///   - 检测：游戏目录下 hid.dll + defilade_zh\bootstrap.gd，版本读 defilade_zh\VERSION，语言读 defilade_zh\config.cfg
///   - 最新版：GitHub Releases（api.github.com/repos/Minidoracat/Defilade_zh/releases/latest）
///   - 安装 / 更新 / 卸载：直接调用官方一行脚本（非交互）：
///       irm https://raw.githubusercontent.com/Minidoracat/Defilade_zh/main/install.ps1 | iex
///     -NoMenu 模式下直接安装/更新，不需要任何交互（-Lang zh_CN 指定简体，-GameDir 指定游戏目录）。
/// 先关闭游戏再安装/更新（脚本自己也会检查 Defilade 进程）。
/// </summary>
public static class LocalizationPatchService
{
    public const string Repo = "Minidoracat/Defilade_zh";
    public const string NexusUrl = "https://www.nexusmods.com/defilade/mods/36";
    private const string RepoApi = "https://api.github.com/repos/" + Repo;
    private const string InstallPs1Url = "https://raw.githubusercontent.com/Minidoracat/Defilade_zh/main/install.ps1";

    private static readonly HttpClient Http = CreateHttp();

    private static HttpClient CreateHttp()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("DefiladeModManager/" + AppState.ReadAssemblyVersion());
        c.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return c;
    }

    public sealed class PatchState
    {
        public bool Installed { get; set; }
        public string? Version { get; set; }
        public string Lang { get; set; } = "auto";
        public string? GameDir { get; set; }
        public string? LatestVersion { get; set; }
        public bool HasUpdate { get; set; }
        public string? Error { get; set; }
    }

    /// <summary>检测本地汉化安装状态（游戏目录下 hid.dll 是不是 Defilade_zh 的、defilade_zh 是否存在）。</summary>
    public static PatchState Check(string? gameDir)
    {
        var st = new PatchState { GameDir = gameDir };
        if (string.IsNullOrEmpty(gameDir)) { st.Error = "游戏目录未设置"; return st; }
        var dll = Path.Combine(gameDir, "hid.dll");
        var mod = Path.Combine(gameDir, "defilade_zh");
        var bootstrap = Path.Combine(mod, "bootstrap.gd");
        try
        {
            st.Installed = File.Exists(dll) && File.Exists(bootstrap) && IsOurHidDll(dll);
            if (st.Installed)
            {
                var verFile = Path.Combine(mod, "VERSION");
                if (File.Exists(verFile))
                {
                    try
                    {
                        var v = File.ReadAllText(verFile).Trim().TrimStart('v', 'V');
                        st.Version = string.IsNullOrWhiteSpace(v) ? null : v;
                    }
                    catch { /* ignore */ }
                }
                var cfg = Path.Combine(mod, "config.cfg");
                if (File.Exists(cfg))
                {
                    try
                    {
                        foreach (var line in File.ReadAllLines(cfg))
                        {
                            var m = System.Text.RegularExpressions.Regex.Match(line, @"^\s*lang\s*=\s*([""']?)([^""'\s;]+)\1");
                            if (m.Success) { st.Lang = m.Groups[2].Value.Trim(); break; }
                        }
                    }
                    catch { /* ignore */ }
                }
            }
        }
        catch (Exception ex)
        {
            st.Error = ex.Message;
        }
        return st;
    }

    /// <summary>hid.dll 是不是 Defilade_zh 的（里面含 defilade_zh_loader_version 标记）。</summary>
    private static bool IsOurHidDll(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            if (fs.Length > 8 * 1024 * 1024) return false;
            var bytes = new byte[(int)fs.Length];
            int read = 0;
            while (read < bytes.Length)
            {
                int n = fs.Read(bytes, read, bytes.Length - read);
                if (n <= 0) break;
                read += n;
            }
            var ascii = Encoding.ASCII.GetString(bytes, 0, read);
            return ascii.Contains("defilade_zh_loader_version", StringComparison.Ordinal);
        }
        catch { return false; }
    }

    /// <summary>查 GitHub Releases 最新 tag（vX.Y.Z）。失败返回 null 并抛异常。</summary>
    public static async Task<string?> GetLatestVersionAsync()
    {
        using var resp = await Http.GetAsync(RepoApi + "/releases/latest");
        resp.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        if (doc.RootElement.TryGetProperty("tag_name", out var tag))
        {
            var t = tag.GetString() ?? "";
            return t.StartsWith("v", StringComparison.OrdinalIgnoreCase) ? t[1..] : t;
        }
        return null;
    }

    /// <summary>比较版本号（v0.5.0 vs 0.5.0），本地低于远程则 hasUpdate。</summary>
    public static bool IsNewer(string? local, string? latest)
    {
        if (string.IsNullOrWhiteSpace(local) || string.IsNullOrWhiteSpace(latest)) return false;
        var a = local.TrimStart('v', 'V').Split('.');
        var b = latest.TrimStart('v', 'V').Split('.');
        for (int i = 0; i < Math.Max(a.Length, b.Length); i++)
        {
            int x = 0, y = 0;
            if (i < a.Length) int.TryParse(a[i], out x);
            if (i < b.Length) int.TryParse(b[i], out y);
            if (x != y) return x < y;
        }
        return false;
    }

    public sealed class RunResult
    {
        public bool Ok { get; set; }
        public int ExitCode { get; set; }
        public string Output { get; set; } = "";
    }

    /// <summary>
    /// 非交互执行官方安装脚本（安装 / 更新 / 切换语言 / 卸载）。
    /// </summary>
    /// <remarks>
    /// 脚本自己负责下载 zip、校验 SHA256、写入文件；这里只负责「把脚本跑起来」和「把结果/错误原样带回来」。
    /// 注意：官方 install.ps1 的 NoMenu 模式不会捕获异常——失败时它会以 5（拒绝访问）之类的原生退出码退出，
    /// 所以必须用 try 包一层，并把 $Error 里的错误信息写出来，UI 上才看得到真实原因。
    /// </remarks>
    public static async Task<RunResult> RunInstallAsync(string gameDir, string lang = "zh_CN", bool uninstall = false)
    {
        // 约定：子进程退出码 0 = 成功；2 = 没有放到标记文件里（脚本没跑完就退出）；
        // 1 = 捕获到异常（错误信息在错误标记里）。
        var okMarker = Path.Combine(Path.GetTempPath(), "defilade_zh_mgr_ok_" + Guid.NewGuid().ToString("N"));
        var errMarker = Path.Combine(Path.GetTempPath(), "defilade_zh_mgr_err_" + Guid.NewGuid().ToString("N"));
        try
        {
            var ps = new StringBuilder();
            ps.Append("$ErrorActionPreference='Stop';");
            ps.Append("$ProgressPreference='SilentlyContinue';");
            ps.Append("try {");
            ps.Append("$s=(Invoke-WebRequest -UseBasicParsing -Uri '").Append(InstallPs1Url).Append("' -TimeoutSec 60).Content;");
            ps.Append("$args2=@{NoMenu=$true;GameDir='").Append(gameDir.Replace("'", "''")).Append("'};");
            if (uninstall) ps.Append("$args2.Uninstall=$true;");
            else if (!string.IsNullOrEmpty(lang)) ps.Append("$args2.Lang='").Append(lang).Append("';");
            ps.Append("& ([scriptblock]::Create($s)) @args2;");
            ps.Append("Set-Content -LiteralPath '").Append(okMarker).Append("' -Value ok -Encoding ASCII;");
            ps.Append("exit 0;");
            ps.Append("} catch {");
            ps.Append("Set-Content -LiteralPath '").Append(errMarker).Append("' -Value ($_.Exception.Message) -Encoding UTF8;");
            ps.Append("exit 1 }");
            var script = ps.ToString();

            var psi = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = "-NoProfile -ExecutionPolicy Bypass -EncodedCommand " + Convert.ToBase64String(Encoding.Unicode.GetBytes(script)),
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };
            try
            {
                using var p = Process.Start(psi);
                if (p is null) return new RunResult { Ok = false, ExitCode = -1, Output = "无法启动 PowerShell" };
                var stdOutTask = p.StandardOutput.ReadToEndAsync();
                var stdErrTask = p.StandardError.ReadToEndAsync();
                using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(5));
                try
                {
                    await Task.WhenAll(p.WaitForExitAsync(cts.Token), stdOutTask, stdErrTask).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    try { p.Kill(entireProcessTree: true); } catch { /* ignore */ }
                    return new RunResult { Ok = false, ExitCode = -2, Output = "安装脚本执行超时（超过 5 分钟），已终止。" };
                }
                var code = p.ExitCode;
                // 以标记文件为准：Windows 上 PowerShell 的退出码受最后一条命令影响，不一定是这句话本身。
                if (File.Exists(okMarker))
                    return new RunResult { Ok = true, ExitCode = 0, Output = "" };
                if (File.Exists(errMarker))
                {
                    var msg = (File.ReadAllText(errMarker)).Trim();
                    return new RunResult { Ok = false, ExitCode = 1, Output = msg };
                }
                var stdOut = "";
                var stdErr = "";
                try { stdOut = (await stdOutTask).Trim(); } catch { /* ignore */ }
                try { stdErr = (await stdErrTask).Trim(); } catch { /* ignore */ }
                var fallback = !string.IsNullOrWhiteSpace(stdErr) ? stdErr : stdOut;
                return new RunResult { Ok = false, ExitCode = code, Output = fallback };
            }
            catch (Exception ex)
            {
                return new RunResult { Ok = false, ExitCode = -1, Output = ex.Message };
            }
        }
        finally
        {
            try { File.Delete(okMarker); } catch { /* ignore */ }
            try { File.Delete(errMarker); } catch { /* ignore */ }
        }
    }
}
