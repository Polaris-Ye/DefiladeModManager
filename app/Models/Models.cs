using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DefiladeModManager.Models;

// ---------------------------------------------------------------------------
// 通用 JSON 选项：Nexus API 可能返回字符串/数字混用，宽松一点
// ---------------------------------------------------------------------------

public static class Json
{
    public static readonly JsonSerializerOptions Options = new JsonSerializerOptions
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        PropertyNameCaseInsensitive = true,
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        WriteIndented = false,
    };

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Options);

    public static T? Deserialize<T>(string json) => JsonSerializer.Deserialize<T>(json, Options);
}

// ---------------------------------------------------------------------------
// 游戏检测
// ---------------------------------------------------------------------------

public sealed class DetectedGame
{
    public string Name { get; set; } = "Defilade";
    public string InstallDir { get; set; } = "";
    public string Executable { get; set; } = "";
    public string Engine { get; set; } = "godot";
    public string NexusDomain { get; set; } = "defilade";
    public string ModsDir { get; set; } = "";
    public bool ModsDirExists { get; set; }
    public int ModCount { get; set; }
}

// ---------------------------------------------------------------------------
// mod.json（宽松解析）
// ---------------------------------------------------------------------------

public sealed class ModJson
{
    public string? Id { get; set; }
    public string? Name { get; set; }
    public string? Version { get; set; }
    public string? Author { get; set; }
    public string? Description { get; set; }
    public List<string>? Requires { get; set; }
    public bool? Disabled { get; set; }
}

// ---------------------------------------------------------------------------
// 存储行
// ---------------------------------------------------------------------------

public sealed class GameRow
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string? InstallDir { get; set; }
    public string? Executable { get; set; }
    public string Engine { get; set; } = "godot";
    public string NexusDomain { get; set; } = "defilade";
}

public sealed class ModRow : INotifyPropertyChanged
{
    private bool _enabled = true;
    private string? _latestVersion;

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Id { get; set; } = "";
    public string DirName { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Version { get; set; }
    public string? Author { get; set; }
    public string Path { get; set; } = "";
    /// <summary>local | nexus</summary>
    public string Source { get; set; } = "local";
    public long? NexusModId { get; set; }
    public long? NexusFileId { get; set; }
    public string? LatestVersion
    {
        get => _latestVersion;
        set
        {
            if (_latestVersion == value) return;
            _latestVersion = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasUpdate));
            OnPropertyChanged(nameof(LatestVersionText));
        }
    }
    public bool Enabled
    {
        get => _enabled;
        set
        {
            if (_enabled == value) return;
            _enabled = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ToggleLabel));
            OnPropertyChanged(nameof(RowOpacity));
        }
    }
    public long ImportedAt { get; set; }
    public string MetaJson { get; set; } = "{}";

    // ---- 仅供界面展示的派生属性（不参与 JSON/存储） ----
    [JsonIgnore] public bool HasUpdate => Services.PrereqService.IsNewer(LatestVersion, Version);
    [JsonIgnore] public string LatestVersionText => "发现新版本 " + LatestVersion;
    [JsonIgnore] public string VersionText => string.IsNullOrEmpty(Version) ? "" : "v" + Version.TrimStart('v', 'V');
    [JsonIgnore] public bool HasNexusId => NexusModId is > 0;
    [JsonIgnore] public double RowOpacity => Enabled ? 1.0 : 0.58;
    [JsonIgnore] public string Subtitle =>
        DirName + (string.IsNullOrEmpty(Author) ? "" : " · " + Author) +
        (Source == "nexus" ? $" · Nexus #{NexusModId?.ToString() ?? "?"}" : " · 本地");
    [JsonIgnore] public string ToggleLabel => Enabled ? "停用" : "启用";
    [JsonIgnore] public string? Description
    {
        get
        {
            try
            {
                var meta = Json.Deserialize<ModJson>(MetaJson);
                return string.IsNullOrWhiteSpace(meta?.Description) ? null : meta!.Description!.Trim();
            }
            catch { return null; }
        }
    }

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

// ---------------------------------------------------------------------------
// 导入
// ---------------------------------------------------------------------------

public sealed class ImportedMod
{
    public string DirName { get; set; } = "";
    public string Path { get; set; } = "";
    public string ArchiveName { get; set; } = "";
    public string ArchiveFingerprint { get; set; } = "";
    public int FileCount { get; set; }
    public long TotalBytes { get; set; }
    public ModJson Meta { get; set; } = new();
    public string? MetaPath { get; set; }
    public string ArchiveLayout { get; set; } = "generic";
}

public sealed class ImportResult
{
    public ImportedMod Imported { get; set; } = new();
    public ModRow ModRow { get; set; } = new();
}

// ---------------------------------------------------------------------------
// Nexus DTO
// ---------------------------------------------------------------------------

public sealed class NexusModListItem
{
    public long ModId { get; set; }
    public string Name { get; set; } = "";
    public string Summary { get; set; } = "";
    public string Version { get; set; } = "";
    public string Author { get; set; } = "";
    public long Endorsements { get; set; }
    public long Downloads { get; set; }
    public string Category { get; set; } = "";
    public bool Adult { get; set; }
    public long CreatedTimestamp { get; set; }
    public long UpdatedTimestamp { get; set; }
    public string? PictureUrl { get; set; }

    [JsonIgnore] public string MetaText => $"{Author} · v{(string.IsNullOrEmpty(Version) ? "—" : Version.TrimStart('v', 'V'))} · {(string.IsNullOrEmpty(Category) ? "—" : Category)}";
    [JsonIgnore] public string SummaryText => TextUtil.StripHtml(Summary);
    [JsonIgnore] public string BadgeId => "#" + ModId;
    [JsonIgnore] public string DownloadsText => Downloads.ToString("N0") + " 下载";
    [JsonIgnore] public string EndorsementsText => Endorsements.ToString("N0") + " 推荐";
}

public sealed class NexusModDetail
{
    public long ModId { get; set; }
    public string Name { get; set; } = "";
    public string Summary { get; set; } = "";
    public string Description { get; set; } = "";
    public string Version { get; set; } = "";
    public string Author { get; set; } = "";
    public string Category { get; set; } = "";
    public bool Adult { get; set; }
    public long Downloads { get; set; }
    public long Endorsements { get; set; }
    public long CreatedTimestamp { get; set; }
    public long UpdatedTimestamp { get; set; }
    public string? PictureUrl { get; set; }
    public string? Homepage { get; set; }
}

public sealed class NexusFile
{
    public long FileId { get; set; }
    public long ModId { get; set; }
    public string Name { get; set; } = "";
    public string Version { get; set; } = "";
    public string FileName { get; set; } = "";
    public string CategoryName { get; set; } = "";
    public string Description { get; set; } = "";
    public long Size { get; set; }
    public long SizeKb { get; set; }
    public string? Md5 { get; set; }
    public long UploadedTimestamp { get; set; }
    public string? UploadedTime { get; set; }
    public string? UploadedBy { get; set; }
    /// <summary>文件分类（旧 v1 接口有 category_name；GraphQL 只有数字 category_id）。</summary>
    public int CategoryId { get; set; }
    /// <summary>是否主文件（GraphQL 的 primary；旧 v1 接口有 is_primary）。</summary>
    public bool IsPrimary { get; set; }
    /// <summary>更新说明（Nexus 返回的 changelog_html，仅部分接口带）。</summary>
    public string? ChangelogHtml { get; set; }

    [JsonIgnore] public string CategoryText =>
        IsPrimary ? "MAIN" :
        !string.IsNullOrEmpty(CategoryName) ? CategoryName :
        CategoryId == 3 ? "OPT" : CategoryId == 4 ? "OLD" : CategoryId == 2 ? "MISC" : "FILE";
    [JsonIgnore] public string SizeText => TextUtil.FmtBytes(SizeKBOrBytes());
    [JsonIgnore] public string VersionText => "v" + (string.IsNullOrEmpty(Version) ? "—" : Version.TrimStart('v', 'V'));

    private long SizeKBOrBytes() => Size > 0 ? Size : SizeKb * 1024;
}

public sealed class NexusListQuery
{
    public string? Sort { get; set; }
    public string? TimeRange { get; set; }
    public string? Category { get; set; }
    public int? Page { get; set; }
    public int? PageSize { get; set; }
}

public sealed class UpdateInfo
{
    public long ModId { get; set; }
    public string? LocalVersion { get; set; }
    public string? RemoteVersion { get; set; }
    public bool HasUpdate { get; set; }
    public long? LatestFileId { get; set; }
    public string? LatestFileName { get; set; }
}

// ---------------------------------------------------------------------------
// 配组（Mod 配置组 / Preset）
// ---------------------------------------------------------------------------

public sealed class ModGroup
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public long CreatedAt { get; set; }

    /// <summary>该组内每个 mod 的启用状态（mod_id → enabled）。</summary>
    public Dictionary<string, bool> Items { get; set; } = new();

    [JsonIgnore] public string CountText => $"{Items.Count} 个 Mod";
}

// ---------------------------------------------------------------------------
// 小工具
// ---------------------------------------------------------------------------

/// <summary>粗体/斜体/下划线等内联样式标记（位组合）。</summary>
[Flags]
public enum BbStyle
{
    None = 0,
    Bold = 1,
    Italic = 2,
    Underline = 4,
    Strike = 8,
    Code = 16,
}

/// <summary>BBCode 解析后的一个文本片段：文本 + 样式 + 颜色 + 字号 + 链接。</summary>
public sealed class BbSpan
{
    public string Text = "";
    public BbStyle Style = BbStyle.None;
    public string? ColorHex;
    public int Size;
    public string? LinkUrl;
}

/// <summary>一个段落（一行 / 一个列表项 / 一个引用段）。</summary>
public sealed class BbBlock
{
    public List<BbSpan> Spans = new();
    public bool IsListItem;
    public bool IsQuote;
    public bool IsCode;
    public int Indent;
    public bool Centered;
    /// <summary>单独的图片地址（[img]url[/img] 独占一段）。</summary>
    public string? ImageUrl;
}

/// <summary>
/// Nexus Mods 的 description 字段是 BBCode（不是 HTML）：[center] [b] [size=5] [color=#xxx]
/// [font=Courier New] [url=] [quote] [code] [list]/[*] [img] [line] 等。
/// 这里做一个最小的容错解析器：能识别的标签转成结构，认不出的一律保留原文，绝不抛异常。
/// </summary>
public static class BbCodeParser
{
    // [b]…[/b] 与 <b>…</b> 两种写法都出现过；同时把 <br /> 当换行。
    public static List<BbBlock> Parse(string? input)
    {
        var blocks = new List<BbBlock>();
        if (string.IsNullOrEmpty(input)) return blocks;

        // 统一换行：<br>, <br/>, <br /> 都转成 \n
        var text = System.Text.RegularExpressions.Regex.Replace(
            input, @"<br\s*/?>", "\n", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        text = System.Net.WebUtility.HtmlDecode(text);

        var cur = new BbBlock();
        var styleStack = new Stack<BbStyle>();
        var colorStack = new Stack<string?>();
        var sizeStack = new Stack<int>();
        var linkStack = new Stack<string?>();
        var quoteDepth = 0;
        var codeDepth = 0;
        var listDepth = 0;
        var centerDepth = 0;

        BbStyle StyleNow()
        {
            var s = BbStyle.None;
            foreach (var x in styleStack) s |= x;
            return s;
        }
        string? ColorNow() => colorStack.Count > 0 ? colorStack.Peek() : null;
        int SizeNow() => sizeStack.Count > 0 ? sizeStack.Peek() : 0;
        string? LinkNow() => linkStack.Count > 0 ? linkStack.Peek() : null;

        void FlushLine()
        {
            if (cur.Spans.Count > 0 || cur.IsListItem || cur.IsQuote || cur.IsCode || cur.ImageUrl != null)
            {
                blocks.Add(cur);
            }
            cur = new BbBlock
            {
                // 列表项标记只对「当前这一项」有效：换行后清掉，直到下一个 [*]
                IsListItem = false,
                IsQuote = quoteDepth > 0,
                IsCode = codeDepth > 0,
                Indent = listDepth > 0 ? listDepth : 0,
                Centered = centerDepth > 0,
            };
        }

        void AddText(string s)
        {
            if (s.Length == 0) return;
            if (cur.Spans.Count > 0)
            {
                var last = cur.Spans[^1];
                if (last.Style == StyleNow() && last.ColorHex == ColorNow() && last.Size == SizeNow() && last.LinkUrl == LinkNow())
                {
                    last.Text += s;
                    return;
                }
            }
            cur.Spans.Add(new BbSpan
            {
                Text = s,
                Style = StyleNow(),
                ColorHex = ColorNow(),
                Size = SizeNow(),
                LinkUrl = LinkNow(),
            });
        }

        var i = 0;
        var n = text.Length;
        while (i < n)
        {
            var c = text[i];
            if (c == '\r') { i++; continue; }
            if (c == '\n')
            {
                // 引用块/代码块内的换行也切段；列表项内换行保留同一项
                FlushLine();
                i++;
                continue;
            }
            if (c != '[') { AddText(c.ToString()); i++; continue; }

            // 找对应的 ']'（属性里不会再有 ']'）
            var close = text.IndexOf(']', i + 1);
            if (close < 0) { AddText(text[i..]); break; }
            var raw = text[i..(close + 1)];
            // 只接受 [a-z]+ 或 [a-z]+=值 形式，避免把 [1]、[TODO] 这类正常方括号当标签
            var m = System.Text.RegularExpressions.Regex.Match(raw, @"^\[(/?)([a-zA-Z*]+)(=[^\]]*)?\]$");
            if (!m.Success) { AddText("["); i++; continue; }

            var isClose = m.Groups[1].Value == "/";
            var name = m.Groups[2].Value.ToLowerInvariant();
            var arg = m.Groups[3].Success ? m.Groups[3].Value[1..] : null;

            switch (name)
            {
                case "b": case "i": case "u": case "code": case "s":
                    if (!isClose)
                    {
                        var bit = name switch { "b" => BbStyle.Bold, "i" => BbStyle.Italic, "u" => BbStyle.Underline, "s" => BbStyle.Strike, _ => BbStyle.Code };
                        styleStack.Push(bit);
                        if (name == "code") codeDepth++;
                    }
                    else
                    {
                        if (styleStack.Count > 0) styleStack.Pop();
                        if (name == "code" && codeDepth > 0) codeDepth--;
                    }
                    i = close + 1; continue;

                case "color":
                    if (!isClose) colorStack.Push(NormalizeColor(arg));
                    else if (colorStack.Count > 0) colorStack.Pop();
                    i = close + 1; continue;

                case "size":
                    if (!isClose) sizeStack.Push(ParseSize(arg));
                    else if (sizeStack.Count > 0) sizeStack.Pop();
                    i = close + 1; continue;

                case "url":
                    if (!isClose) linkStack.Push(string.IsNullOrWhiteSpace(arg) ? null : arg);
                    else if (linkStack.Count > 0) linkStack.Pop();
                    i = close + 1; continue;

                case "center":
                    if (!isClose) centerDepth++; else if (centerDepth > 0) centerDepth--;
                    i = close + 1; continue;

                case "quote":
                    if (!isClose)
                    {
                        FlushLine();
                        quoteDepth++;
                        cur.IsQuote = true;
                    }
                    else if (quoteDepth > 0) quoteDepth--;
                    i = close + 1; continue;

                case "list":
                    if (!isClose) listDepth++;
                    else if (listDepth > 0) listDepth--;
                    i = close + 1; continue;

                case "line":
                    // [line] 是分隔线：切段并塞一个占位段落
                    FlushLine();
                    cur.Spans.Add(new BbSpan { Text = "────────────────────────" });
                    FlushLine();
                    i = close + 1; continue;

                case "img":
                    if (!isClose)
                    {
                        var urlClose = text.IndexOf("[/img]", close + 1, StringComparison.OrdinalIgnoreCase);
                        if (urlClose > close)
                        {
                            var url = text[(close + 1)..urlClose].Trim();
                            FlushLine();
                            cur.ImageUrl = url.Length > 0 && (url.StartsWith("http://") || url.StartsWith("https://")) ? url : null;
                            FlushLine();
                            i = urlClose + 6;
                            continue;
                        }
                    }
                    i = close + 1; continue;

                case "*":
                    // [*] 列表项：切段并标记；[/*] 关闭项只切段
                    FlushLine();
                    if (!isClose)
                    {
                        cur.IsListItem = listDepth > 0;
                        cur.Indent = Math.Max(1, listDepth);
                    }
                    i = close + 1; continue;

                case "spoiler":
                    // 折叠剧透：直接展示内容，不折叠
                    i = close + 1; continue;

                case "pushed":
                    i = close + 1; continue;

                case "font":
                    // [font=Courier New]：字体名不保证存在，直接忽略样式，保留文字
                    i = close + 1; continue;

                default:
                    // 未知标签：保留原样，不吞内容
                    AddText(raw);
                    i = close + 1; continue;
            }
        }
        FlushLine();
        return blocks;
    }

    private static string? NormalizeColor(string? c)
    {
        if (string.IsNullOrWhiteSpace(c)) return null;
        c = c.Trim();
        if (c.StartsWith("#")) c = c[1..];
        if (c.Length == 3) c = string.Concat(c[0], c[0], c[1], c[1], c[2], c[2]);
        if (c.Length == 6 && int.TryParse(c, System.Globalization.NumberStyles.HexNumber, null, out _))
            return "#" + c.ToUpperInvariant();
        return null;
    }

    private static int ParseSize(string? a)
    {
        if (int.TryParse(a, out var v)) return Math.Clamp(v, 1, 7);
        return 0;
    }

    /// <summary>把任意 HTML/BBCode 文本压成纯文本（用于摘要、搜索、翻译等只需要文字的地方）。</summary>
    public static string ToPlainText(string? input)
    {
        var blocks = Parse(input);
        var parts = new List<string>();
        foreach (var b in blocks)
        {
            if (b.ImageUrl != null) continue;
            var t = string.Concat(b.Spans.Select(s => s.Text)).Trim();
            if (t.Length > 0) parts.Add(t);
        }
        return string.Join("\n", parts);
    }
}

public static class TextUtil
{
    public static string StripHtml(string? s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        var outSb = new System.Text.StringBuilder(s.Length);
        var inTag = false;
        foreach (var ch in s)
        {
            if (ch == '<') { inTag = true; continue; }
            if (ch == '>') { inTag = false; outSb.Append(' '); continue; }
            if (!inTag) outSb.Append(ch);
        }
        var t = System.Net.WebUtility.HtmlDecode(outSb.ToString());
        return string.Join(' ', t.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    public static string FmtBytes(long n)
    {
        if (n <= 0) return "0 B";
        string[] units = { "B", "KB", "MB", "GB", "TB" };
        double v = n;
        int i = 0;
        while (v >= 1024 && i < units.Length - 1) { v /= 1024; i++; }
        return i == 0 ? $"{v:0} {units[i]}" : $"{v:0.0} {units[i]}";
    }

    public static string FmtTimestamp(long unixSeconds)
    {
        if (unixSeconds <= 0) return "—";
        try
        {
            return DateTimeOffset.FromUnixTimeSeconds(unixSeconds).LocalDateTime.ToString("yyyy-MM-dd");
        }
        catch
        {
            return "—";
        }
    }
}
