namespace ClashVerge.Core.Infrastructure;

/// <summary>
/// <c>clash://</c> 深链解析器。
/// <para>
/// 支持的链接形式（与 clash-verge-rev 保持一致）：
/// <list type="bullet">
/// <item><c>clash://install-config?url=&lt;订阅地址&gt;&amp;name=&lt;名称&gt;</c></item>
/// <item><c>clash://install-config/?url=...</c>（尾部斜杠）</item>
/// <item><c>clash://import?url=...</c>（等价别名）</item>
/// </list>
/// 订阅地址必须经过 URL 编码，未编码的地址按原样取第一个 <c>url</c> 参数值。
/// </para>
/// </summary>
public static class DeepLinkParser
{
    /// <summary>协议名。</summary>
    public const string Scheme = "clash";

    /// <summary>
    /// 尝试解析深链。
    /// </summary>
    /// <param name="text">链接文本（也可直接传入订阅地址）。</param>
    /// <param name="request">解析结果。</param>
    /// <returns>是有效的导入类深链时返回 <c>true</c>。</returns>
    public static bool TryParse(string? text, out DeepLinkRequest request)
    {
        request = default!;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var raw = text.Trim().Trim('"');

        // 允许直接把 http(s) 订阅地址当作深链内容（命令行 --url 形式）。
        if (Uri.TryCreate(raw, UriKind.Absolute, out var direct)
            && (direct.Scheme == Uri.UriSchemeHttp || direct.Scheme == Uri.UriSchemeHttps))
        {
            request = new DeepLinkRequest("install-config", raw, null);
            return true;
        }

        if (!Uri.TryCreate(raw, UriKind.Absolute, out var uri)
            || !string.Equals(uri.Scheme, Scheme, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var action = (uri.Host + uri.AbsolutePath).Trim('/').ToLowerInvariant();
        if (action is not ("install-config" or "import" or "install" or ""))
        {
            return false;
        }

        var query = ParseQuery(uri.Query);
        var url = Get(query, "url") ?? Get(query, "link");
        if (string.IsNullOrWhiteSpace(url))
        {
            return false;
        }

        // 未编码的参数里可能带 & 被拆开，这里把多余的片段拼回去。
        var name = Get(query, "name");
        request = new DeepLinkRequest("install-config", url, string.IsNullOrWhiteSpace(name) ? null : name);
        return true;
    }

    /// <summary>
    /// 从命令行参数中提取深链或订阅地址。
    /// </summary>
    /// <param name="args">命令行参数（不含可执行文件）。</param>
    /// <param name="request">解析结果。</param>
    /// <returns>找到有效目标时返回 <c>true</c>。</returns>
    public static bool TryParseArgs(IEnumerable<string> args, out DeepLinkRequest request)
    {
        request = default!;
        var list = args as IReadOnlyList<string> ?? args.ToList();
        for (var i = 0; i < list.Count; i++)
        {
            var arg = list[i];

            // --url <地址> / --import <地址>
            if (arg is "--url" or "--import" && i + 1 < list.Count)
            {
                if (TryParse(list[i + 1], out request))
                {
                    return true;
                }

                continue;
            }

            if (TryParse(arg, out request))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// 解析查询串（保留未编码的 <c>?</c> 与 <c>:</c>）。
    /// </summary>
    /// <param name="query">以 <c>?</c> 开头的查询串。</param>
    /// <returns>键值集合。</returns>
    private static Dictionary<string, string> ParseQuery(string query)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var pair = part.Split('=', 2);
            var key = Uri.UnescapeDataString(pair[0]);
            if (key.Length == 0)
            {
                continue;
            }

            result[key] = pair.Length == 2 ? Uri.UnescapeDataString(pair[1]) : string.Empty;
        }

        return result;
    }

    /// <summary>
    /// 读取查询参数。
    /// </summary>
    /// <param name="query">键值集合。</param>
    /// <param name="key">键名。</param>
    /// <returns>值；不存在返回 <c>null</c>。</returns>
    private static string? Get(IReadOnlyDictionary<string, string> query, string key)
        => query.TryGetValue(key, out var value) ? value : null;
}

/// <summary>
/// 深链请求。
/// </summary>
/// <param name="Action">动作（当前仅 <c>install-config</c>）。</param>
/// <param name="Url">订阅地址。</param>
/// <param name="Name">订阅名称（可空）。</param>
public sealed record DeepLinkRequest(string Action, string Url, string? Name);
