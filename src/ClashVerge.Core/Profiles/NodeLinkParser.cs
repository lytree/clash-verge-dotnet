using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace ClashVerge.Core.Profiles;

/// <summary>
/// 节点分享链接解析器：把 <c>ss://</c> / <c>vmess://</c> / <c>trojan://</c> / <c>vless://</c>
/// 形式的分享链接转换为 mihomo 可用的 YAML 配置片段。
/// <para>
/// 许多机场只提供 base64 编码的链接列表而非 Clash 配置，本类负责兜底转换，
/// 生成的配置包含一个「节点选择」代理组与 <c>MATCH</c> 兜底规则。
/// </para>
/// </summary>
public static class NodeLinkParser
{
    /// <summary>
    /// 判断文本是否为分享链接列表（而非 Clash YAML）。
    /// </summary>
    /// <param name="text">待判定文本。</param>
    /// <returns>是链接列表返回 <c>true</c>。</returns>
    public static bool LooksLikeLinkList(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var trimmed = text.TrimStart();
        if (trimmed.Contains("proxies:", StringComparison.Ordinal)
            || trimmed.Contains("proxy-groups:", StringComparison.Ordinal))
        {
            return false;
        }

        var decoded = TryDecodeBase64(trimmed) ?? trimmed;
        return decoded.Contains("://", StringComparison.Ordinal);
    }

    /// <summary>
    /// 把分享链接列表转换为 Clash YAML 配置。
    /// </summary>
    /// <param name="rawText">原始文本（可为 base64 编码）。</param>
    /// <returns>Clash 配置 YAML；无法解析任何节点时返回 <c>null</c>。</returns>
    public static string? ConvertToClashConfig(string rawText)
    {
        var text = TryDecodeBase64(rawText.Trim()) ?? rawText;
        var lines = text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        var proxies = new List<string>();
        var names = new List<string>();
        var usedNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var line in lines)
        {
            var yaml = ParseLink(line);
            if (yaml is null)
            {
                continue;
            }

            var name = yaml.Value.Name;
            if (!usedNames.Add(name))
            {
                var index = 2;
                while (!usedNames.Add($"{name} #{index}"))
                {
                    index++;
                }

                name = $"{name} #{index}";
            }

            proxies.Add(yaml.Value.Fragment.Replace("__NAME__", Quote(name), StringComparison.Ordinal));
            names.Add(name);
        }

        if (proxies.Count == 0)
        {
            return null;
        }

        var builder = new StringBuilder();
        builder.AppendLine("proxies:");
        foreach (var proxy in proxies)
        {
            builder.AppendLine(proxy);
        }

        builder.AppendLine("proxy-groups:");
        builder.AppendLine("  - name: \"节点选择\"");
        builder.AppendLine("    type: select");
        builder.Append("    proxies: [");
        builder.Append(string.Join(", ", names.Select(Quote)));
        builder.AppendLine(", \"DIRECT\"]");
        builder.AppendLine("rules:");
        builder.AppendLine("  - \"MATCH,节点选择\"");
        return builder.ToString();
    }

    /// <summary>
    /// 解析单条分享链接。
    /// </summary>
    /// <param name="link">分享链接。</param>
    /// <returns>节点名与 YAML 片段（片段内 <c>__NAME__</c> 为名称占位符）。</returns>
    private static (string Name, string Fragment)? ParseLink(string link)
    {
        if (string.IsNullOrWhiteSpace(link))
        {
            return null;
        }

        try
        {
            return link.StartsWith("ss://", StringComparison.OrdinalIgnoreCase) ? ParseShadowsocks(link)
                : link.StartsWith("vmess://", StringComparison.OrdinalIgnoreCase) ? ParseVmess(link)
                : link.StartsWith("trojan://", StringComparison.OrdinalIgnoreCase) ? ParseTrojan(link)
                : link.StartsWith("vless://", StringComparison.OrdinalIgnoreCase) ? ParseVless(link)
                : null;
        }
        catch (Exception ex) when (ex is FormatException or UriFormatException or JsonException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>
    /// 解析 Shadowsocks 链接（SIP002 与旧格式）。
    /// </summary>
    /// <param name="link">链接。</param>
    /// <returns>节点信息。</returns>
    private static (string Name, string Fragment)? ParseShadowsocks(string link)
    {
        var body = link["ss://".Length..];
        var (main, name) = SplitFragment(body);

        string method;
        string password;
        string host;
        int port;

        if (main.Contains('@', StringComparison.Ordinal))
        {
            var at = main.LastIndexOf('@');
            var userInfo = main[..at];
            var hostPort = main[(at + 1)..];
            hostPort = hostPort.Split('?')[0];

            var decodedUser = TryDecodeBase64(userInfo) ?? Uri.UnescapeDataString(userInfo);
            var colon = decodedUser.IndexOf(':');
            if (colon <= 0)
            {
                return null;
            }

            method = decodedUser[..colon];
            password = decodedUser[(colon + 1)..];
            (host, port) = SplitHostPort(hostPort);
        }
        else
        {
            var decoded = TryDecodeBase64(main.Split('?')[0]);
            if (decoded is null)
            {
                return null;
            }

            var at = decoded.LastIndexOf('@');
            if (at <= 0)
            {
                return null;
            }

            var userInfo = decoded[..at];
            var hostPort = decoded[(at + 1)..];
            var colon = userInfo.IndexOf(':');
            if (colon <= 0)
            {
                return null;
            }

            method = userInfo[..colon];
            password = userInfo[(colon + 1)..];
            (host, port) = SplitHostPort(hostPort);
        }

        if (port <= 0 || string.IsNullOrWhiteSpace(host))
        {
            return null;
        }

        var yaml = $"""
              - name: __NAME__
                type: ss
                server: {Quote(host)}
                port: {port}
                cipher: {Quote(method)}
                password: {Quote(password)}
                udp: true
        """;
        return (string.IsNullOrWhiteSpace(name) ? $"{host}:{port}" : name, yaml);
    }

    /// <summary>
    /// 解析 VMess 链接（base64 JSON）。
    /// </summary>
    /// <param name="link">链接。</param>
    /// <returns>节点信息。</returns>
    private static (string Name, string Fragment)? ParseVmess(string link)
    {
        var body = link["vmess://".Length..].Split('?')[0];
        var decoded = TryDecodeBase64(body);
        if (decoded is null)
        {
            return null;
        }

        using var json = JsonDocument.Parse(decoded);
        var root = json.RootElement;

        string Get(string key, string fallback = "")
            => root.TryGetProperty(key, out var element)
                ? element.ValueKind == JsonValueKind.Number ? element.ToString() : element.GetString() ?? fallback
                : fallback;

        var host = Get("add");
        var portText = Get("port");
        var uuid = Get("id");
        if (string.IsNullOrWhiteSpace(host) || !int.TryParse(portText, out var port) || string.IsNullOrWhiteSpace(uuid))
        {
            return null;
        }

        var name = Get("ps");
        var network = Get("net", "tcp");
        var tls = Get("tls");
        var path = Get("path");
        var sni = Get("sni", Get("host"));
        var wsHost = Get("host");

        var builder = new StringBuilder();
        builder.AppendLine("  - name: __NAME__");
        builder.AppendLine("    type: vmess");
        builder.AppendLine($"    server: {Quote(host)}");
        builder.AppendLine($"    port: {port}");
        builder.AppendLine($"    uuid: {Quote(uuid)}");
        builder.AppendLine($"    alterId: {(int.TryParse(Get("aid", "0"), out var aid) ? aid : 0)}");
        builder.AppendLine($"    cipher: {Quote(string.IsNullOrWhiteSpace(Get("scy")) ? "auto" : Get("scy"))}");
        builder.AppendLine("    udp: true");
        if (string.Equals(tls, "tls", StringComparison.OrdinalIgnoreCase))
        {
            builder.AppendLine("    tls: true");
            if (!string.IsNullOrWhiteSpace(sni))
            {
                builder.AppendLine($"    servername: {Quote(sni)}");
            }
        }

        if (string.Equals(network, "ws", StringComparison.OrdinalIgnoreCase))
        {
            builder.AppendLine("    network: ws");
            builder.AppendLine("    ws-opts:");
            builder.AppendLine($"      path: {Quote(string.IsNullOrWhiteSpace(path) ? "/" : path)}");
            if (!string.IsNullOrWhiteSpace(wsHost))
            {
                builder.AppendLine("      headers:");
                builder.AppendLine($"        Host: {Quote(wsHost)}");
            }
        }
        else if (string.Equals(network, "grpc", StringComparison.OrdinalIgnoreCase))
        {
            builder.AppendLine("    network: grpc");
            builder.AppendLine("    grpc-opts:");
            builder.AppendLine($"      grpc-service-name: {Quote(path)}");
        }

        return (string.IsNullOrWhiteSpace(name) ? host : name, builder.ToString());
    }

    /// <summary>
    /// 解析 Trojan 链接。
    /// </summary>
    /// <param name="link">链接。</param>
    /// <returns>节点信息。</returns>
    private static (string Name, string Fragment)? ParseTrojan(string link)
    {
        var uri = new Uri(link);
        var port = uri.Port;
        var password = Uri.UnescapeDataString(uri.UserInfo);
        if (port <= 0 || string.IsNullOrWhiteSpace(uri.Host) || string.IsNullOrWhiteSpace(password))
        {
            return null;
        }

        var query = ParseQuery(uri.Query);
        var sni = query.GetValueOrDefault("sni") ?? query.GetValueOrDefault("peer") ?? uri.Host;
        var skipVerify = query.GetValueOrDefault("allowInsecure") == "1";

        var yaml = new StringBuilder();
        yaml.AppendLine("  - name: __NAME__");
        yaml.AppendLine("    type: trojan");
        yaml.AppendLine($"    server: {Quote(uri.Host)}");
        yaml.AppendLine($"    port: {port}");
        yaml.AppendLine($"    password: {Quote(password)}");
        yaml.AppendLine($"    sni: {Quote(sni)}");
        if (skipVerify)
        {
            yaml.AppendLine("    skip-cert-verify: true");
        }

        yaml.AppendLine("    udp: true");
        var name = string.IsNullOrWhiteSpace(uri.Fragment) ? uri.Host : Uri.UnescapeDataString(uri.Fragment.TrimStart('#'));
        return (name, yaml.ToString());
    }

    /// <summary>
    /// 解析 VLESS 链接。
    /// </summary>
    /// <param name="link">链接。</param>
    /// <returns>节点信息。</returns>
    private static (string Name, string Fragment)? ParseVless(string link)
    {
        var uri = new Uri(link);
        var uuid = Uri.UnescapeDataString(uri.UserInfo);
        if (uri.Port <= 0 || string.IsNullOrWhiteSpace(uri.Host) || string.IsNullOrWhiteSpace(uuid))
        {
            return null;
        }

        var query = ParseQuery(uri.Query);
        var security = query.GetValueOrDefault("security") ?? "none";
        var transport = query.GetValueOrDefault("type") ?? "tcp";
        var sni = query.GetValueOrDefault("sni") ?? uri.Host;
        var path = query.GetValueOrDefault("path") ?? "/";

        var yaml = new StringBuilder();
        yaml.AppendLine("  - name: __NAME__");
        yaml.AppendLine("    type: vless");
        yaml.AppendLine($"    server: {Quote(uri.Host)}");
        yaml.AppendLine($"    port: {uri.Port}");
        yaml.AppendLine($"    uuid: {Quote(uuid)}");
        yaml.AppendLine("    udp: true");
        if (string.Equals(security, "tls", StringComparison.OrdinalIgnoreCase)
            || string.Equals(security, "reality", StringComparison.OrdinalIgnoreCase))
        {
            yaml.AppendLine("    tls: true");
            yaml.AppendLine($"    servername: {Quote(sni)}");
            if (string.Equals(security, "reality", StringComparison.OrdinalIgnoreCase))
            {
                yaml.AppendLine("    reality-opts:");
                yaml.AppendLine($"      public-key: {Quote(query.GetValueOrDefault("pbk") ?? string.Empty)}");
                if (query.TryGetValue("sid", out var shortId))
                {
                    yaml.AppendLine($"      short-id: {Quote(shortId)}");
                }
            }
        }

        if (string.Equals(transport, "ws", StringComparison.OrdinalIgnoreCase))
        {
            yaml.AppendLine("    network: ws");
            yaml.AppendLine("    ws-opts:");
            yaml.AppendLine($"      path: {Quote(path)}");
        }
        else if (string.Equals(transport, "grpc", StringComparison.OrdinalIgnoreCase))
        {
            yaml.AppendLine("    network: grpc");
            yaml.AppendLine("    grpc-opts:");
            yaml.AppendLine($"      grpc-service-name: {Quote(query.GetValueOrDefault("serviceName") ?? string.Empty)}");
        }

        var name = string.IsNullOrWhiteSpace(uri.Fragment) ? uri.Host : Uri.UnescapeDataString(uri.Fragment.TrimStart('#'));
        return (name, yaml.ToString());
    }

    /// <summary>
    /// 拆分出 <c>#</c> 片段名称。
    /// </summary>
    /// <param name="body">链接主体。</param>
    /// <returns>主体与名称。</returns>
    private static (string Main, string Name) SplitFragment(string body)
    {
        var hash = body.IndexOf('#');
        if (hash < 0)
        {
            return (body, string.Empty);
        }

        return (body[..hash], Uri.UnescapeDataString(body[(hash + 1)..]));
    }

    /// <summary>
    /// 拆分 host:port。
    /// </summary>
    /// <param name="hostPort">文本。</param>
    /// <returns>主机与端口。</returns>
    private static (string Host, int Port) SplitHostPort(string hostPort)
    {
        var colon = hostPort.LastIndexOf(':');
        if (colon <= 0)
        {
            return (hostPort, 0);
        }

        return (hostPort[..colon], int.TryParse(hostPort[(colon + 1)..], out var port) ? port : 0);
    }

    /// <summary>
    /// 解析查询串。
    /// </summary>
    /// <param name="query">查询串（含 ?）。</param>
    /// <returns>键值映射。</returns>
    private static Dictionary<string, string> ParseQuery(string query)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var index = pair.IndexOf('=');
            if (index <= 0)
            {
                continue;
            }

            result[Uri.UnescapeDataString(pair[..index])] = Uri.UnescapeDataString(pair[(index + 1)..]);
        }

        return result;
    }

    /// <summary>
    /// 尝试 base64 解码（容错 URL-safe 与缺失填充）。
    /// </summary>
    /// <param name="text">文本。</param>
    /// <returns>解码结果；不是 base64 时返回 <c>null</c>。</returns>
    private static string? TryDecodeBase64(string text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Contains("://", StringComparison.Ordinal))
        {
            return null;
        }

        var normalized = text.Replace('-', '+').Replace('_', '/').Replace("\r", string.Empty).Replace("\n", string.Empty);
        var padding = normalized.Length % 4;
        if (padding != 0)
        {
            normalized = normalized.PadRight(normalized.Length + (4 - padding), '=');
        }

        try
        {
            var bytes = Convert.FromBase64String(normalized);
            var decoded = Encoding.UTF8.GetString(bytes);
            // 合法 base64 解码后通常包含可打印字符与链接分隔符。
            return decoded.Any(char.IsControl) ? null : decoded;
        }
        catch (FormatException)
        {
            return null;
        }
    }

    /// <summary>
    /// 以 YAML 双引号标量形式输出字符串（JSON 字符串即合法的 YAML 双引号标量）。
    /// 使用宽松编码器，保留中文节点名而不转义为 \uXXXX。
    /// </summary>
    /// <param name="value">字符串。</param>
    /// <returns>带引号的字面量。</returns>
    private static string Quote(string value) => JsonSerializer.Serialize(value, QuoteOptions);

    /// <summary>节点名/参数序列化选项（不转义非 ASCII）。</summary>
    private static readonly JsonSerializerOptions QuoteOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };
}
