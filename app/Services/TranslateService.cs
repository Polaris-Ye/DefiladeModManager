using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace DefiladeModManager.Services;

/// <summary>
/// 自动翻译：面向任意 OpenAI 兼容的 /chat/completions 接口。
/// 用户只填 BaseUrl / ApiKey / Model，提示词内置不可改（保证行为一致）。
/// </summary>
public static class TranslateService
{
    /// <summary>内置系统提示词（不可修改）。</summary>
    public const string SystemPrompt =
        "你是一名专业的游戏 Mod 说明翻译。请把用户给出的英文（或其它语言）Mod 描述翻译成自然、通顺、简洁的简体中文。\n" +
        "要求：\n" +
        "1. 只输出译文本身，不要解释、不要加引言、不要加引号或 Markdown 代码块。\n" +
        "2. 保留专有名词、Mod 名称、文件名、命令、变量名和代码原样不译（如 Defilade、DefiladeSE、.pck、.zip、GDScript）。\n" +
        "3. 遇到换行就保留换行，列表项保持列表结构。\n" +
        "4. 语气自然，像给中文玩家看的说明，不要逐字硬译。";

    /// <summary>连通性/翻译效果测试用例句（6 句，每次随机取一句）。</summary>
    public static readonly (string En, string Source)[] Samples =
    {
        ("Every Communist must grasp the truth: 'Political power grows out of the barrel of a gun.'",
         "《战争和战略问题》（1938）· Selected Works, Vol. II, p. 224"),
        ("'War is the continuation of politics.' In this sense war is politics and war itself is a political action...",
         "《论持久战》第63节（1938）"),
        ("It can therefore be said that politics is war without bloodshed while war is politics with bloodshed.",
         "《论持久战》第63节（1938）· Selected Works, Vol. II, p. 131"),
        ("The object of war is specifically 'to preserve oneself and destroy the enemy'...",
         "《论持久战》"),
        ("The seizure of power by armed force, the settlement of the issue by war, is the central task and the highest form of revolution.",
         "《战争和战略问题》"),
        ("War is the highest form of struggle for resolving contradictions, when they have developed to a certain stage, between classes, nations, states, or political groups...",
         "《中国革命战争的战略问题》· Selected Works, Vol. I, p. 180"),
        ("War, this monster of mutual slaughter among men, will be finally eliminated by the progress of human society... there is only one way to eliminate it and that is to oppose war with war, to oppose counterrevolutionary war with revolutionary war...",
         "《中国革命战争的战略问题》"),
    };

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(60) };

    // 供设置页读取
    public const string KeyBaseUrl = "tr_base_url";
    public const string KeyApiKey = "tr_api_key";
    public const string KeyModel = "tr_model";
    public const string DefaultBaseUrl = "https://api.openai.com/v1";
    public const string DefaultModel = "gpt-4o-mini";

    private static string? Setting(string key)
    {
        var v = AppState.Instance.GetUserSetting(key);
        return string.IsNullOrWhiteSpace(v) ? null : v;
    }

    public static string? BaseUrl => Setting(KeyBaseUrl) ?? DefaultBaseUrl;
    public static string? ApiKey
    {
        get
        {
            try
            {
                var v = AppState.Instance.Store.GetSecretSetting(KeyApiKey);
                return string.IsNullOrWhiteSpace(v) ? null : v;
            }
            catch { return null; }
        }
    }
    public static string? Model => Setting(KeyModel) ?? DefaultModel;
    public static bool Configured => !string.IsNullOrWhiteSpace(ApiKey);

    public static void Save(string baseUrl, string? apiKey, string model)
    {
        var s = AppState.Instance;
        s.SetUserSetting(KeyBaseUrl, (baseUrl ?? "").Trim().TrimEnd('/'));
        if (!string.IsNullOrWhiteSpace(apiKey))
            s.Store.SetSecretSetting(KeyApiKey, apiKey.Trim());
        s.SetUserSetting(KeyModel, (model ?? "").Trim());
    }

    /// <summary>翻译一段文本；未配置时抛 InvalidOperationException。</summary>
    public static async Task<string> TranslateAsync(string text, CancellationToken ct = default)
    {
        var apiKey = ApiKey;
        if (string.IsNullOrWhiteSpace(apiKey))
            throw new InvalidOperationException("未配置翻译 API Key，请先在设置中填写");
        var baseUrl = (BaseUrl ?? DefaultBaseUrl).Trim().TrimEnd('/');
        var url = baseUrl.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase)
            ? baseUrl
            : baseUrl + "/chat/completions";

        var payload = new
        {
            model = Model,
            temperature = 0.2,
            messages = new object[]
            {
                new { role = "system", content = SystemPrompt },
                new { role = "user", content = text },
            },
        };
        using var req = new HttpRequestMessage(HttpMethod.Post, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        req.Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");

        using var resp = await Http.SendAsync(req, ct);
        var body = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode)
        {
            var msg = TryExtractError(body) ?? $"HTTP {(int)resp.StatusCode}";
            throw new InvalidOperationException("翻译失败：" + msg);
        }

        using var doc = JsonDocument.Parse(body);
        if (doc.RootElement.TryGetProperty("choices", out var choices) && choices.GetArrayLength() > 0)
        {
            var c0 = choices[0];
            if (c0.TryGetProperty("message", out var msgEl) &&
                msgEl.TryGetProperty("content", out var contentEl) &&
                contentEl.ValueKind == JsonValueKind.String)
            {
                var result = (contentEl.GetString() ?? "").Trim();
                return result;
            }
        }
        throw new InvalidOperationException("翻译接口返回格式异常");
    }

    private static string? TryExtractError(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("error", out var err))
            {
                if (err.ValueKind == JsonValueKind.Object && err.TryGetProperty("message", out var m))
                    return m.GetString();
                if (err.ValueKind == JsonValueKind.String) return err.GetString();
            }
        }
        catch { /* ignore */ }
        return null;
    }
}
