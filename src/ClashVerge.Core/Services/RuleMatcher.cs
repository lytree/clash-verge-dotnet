using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using ClashVerge.Core.Models;

namespace ClashVerge.Core.Services;

/// <summary>
/// 规则匹配结果。
/// </summary>
/// <param name="Matched">是否命中。</param>
/// <param name="Type">命中的规则类型。</param>
/// <param name="Payload">命中的规则内容。</param>
/// <param name="Proxy">命中的策略（代理组 / DIRECT / REJECT）。</param>
/// <param name="Note">无法本地判定的原因（如 GEOIP 需内核数据库）。</param>
public sealed record RuleMatchResult(bool Matched, string? Type, string? Payload, string? Proxy, string? Note)
{
    /// <summary>未命中。</summary>
    public static RuleMatchResult Miss() => new(false, null, null, null, null);

    /// <summary>需要内核参与才能判定。</summary>
    /// <param name="type">规则类型。</param>
    /// <param name="payload">规则内容。</param>
    /// <param name="reason">说明。</param>
    /// <returns>结果。</returns>
    public static RuleMatchResult Undecidable(string type, string payload, string reason)
        => new(false, type, payload, null, reason);
}

/// <summary>
/// 规则匹配器：按规则顺序模拟内核的分流判定。
/// <para>
/// 覆盖域名类（DOMAIN / DOMAIN-SUFFIX / DOMAIN-KEYWORD / DOMAIN-REGEX）、
/// IP 类（IP-CIDR / IP-CIDR6 / IP-SUFFIX）与 MATCH 兜底；
/// <c>GEOIP</c> / <c>GEOSITE</c> / <c>RULE-SET</c> / 进程类规则依赖内核内置数据库或本机进程表，
/// 无法在界面侧等价模拟，命中到这类规则时返回 <see cref="RuleMatchResult.Note"/> 说明原因。
/// </para>
/// </summary>
public static class RuleMatcher
{
    /// <summary>
    /// 在给定规则集中匹配输入（域名或 IP）。
    /// </summary>
    /// <param name="rules">规则列表（顺序即优先级）。</param>
    /// <param name="input">待匹配的域名或 IP。</param>
    /// <returns>匹配结果。</returns>
    public static RuleMatchResult Match(IEnumerable<RuleItem> rules, string input)
    {
        var target = (input ?? string.Empty).Trim().TrimEnd('.');
        if (target.Length == 0)
        {
            return RuleMatchResult.Miss();
        }

        var isIp = IPAddress.TryParse(target, out var ip);

        foreach (var rule in rules)
        {
            // mihomo 新版把类型写成 DomainSuffix / IpCidr 这种 Camel 形式，
            // 旧配置又写成 DOMAIN-SUFFIX，这里统一归一化后再比较。
            var type = NormalizeType(rule.Type);
            var rawType = string.IsNullOrWhiteSpace(rule.Type) ? type : rule.Type;
            var payload = rule.Payload ?? string.Empty;

            switch (type)
            {
                case "MATCH":
                case "FINAL":
                    return new RuleMatchResult(true, rawType, payload, rule.Proxy, null);

                case "DOMAIN":
                    if (isIp)
                    {
                        break;
                    }

                    if (string.Equals(target, payload, StringComparison.OrdinalIgnoreCase))
                    {
                        return new RuleMatchResult(true, rawType, payload, rule.Proxy, null);
                    }

                    break;

                case "DOMAINSUFFIX":
                    if (isIp)
                    {
                        break;
                    }

                    if (string.Equals(target, payload, StringComparison.OrdinalIgnoreCase)
                        || target.EndsWith("." + payload, StringComparison.OrdinalIgnoreCase))
                    {
                        return new RuleMatchResult(true, rawType, payload, rule.Proxy, null);
                    }

                    break;

                case "DOMAINKEYWORD":
                    if (isIp)
                    {
                        break;
                    }

                    if (target.Contains(payload, StringComparison.OrdinalIgnoreCase))
                    {
                        return new RuleMatchResult(true, rawType, payload, rule.Proxy, null);
                    }

                    break;

                case "DOMAINREGEX":
                    if (!isIp && SafeRegexMatch(payload, target))
                    {
                        return new RuleMatchResult(true, rawType, payload, rule.Proxy, null);
                    }

                    break;

                case "IPCIDR":
                case "IPCIDR6":
                    if (ip is not null && CidrContains(payload, ip))
                    {
                        return new RuleMatchResult(true, rawType, payload, rule.Proxy, null);
                    }

                    break;

                case "IPSUFFIX":
                    if (ip is not null && CidrContains(payload, ip, suffixOnly: true))
                    {
                        return new RuleMatchResult(true, rawType, payload, rule.Proxy, null);
                    }

                    break;

                case "GEOIP":
                case "GEOSITE":
                case "RULESET":
                    // 依赖内核内置数据库/规则集，界面侧无法等价判定：
                    // 明确告知用户「命中了需要内核判断的规则」，而不是给出可能错误的结论。
                    return RuleMatchResult.Undecidable(rawType, payload, "该规则依赖内核内置数据库，需实际连接才能确定");

                case "PROCESSNAME":
                case "PROCESSPATH":
                case "PROCESSNAMEREGEX":
                case "PROCESSPATHREGEX":
                case "SRCPORT":
                case "DSTPORT":
                case "NETWORK":
                    return RuleMatchResult.Undecidable(rawType, payload, "该规则依赖连接上下文（进程/端口），域名输入无法判定");

                default:
                    break;
            }
        }

        return RuleMatchResult.Miss();
    }

    /// <summary>
    /// 归一化规则类型：去掉分隔符并转大写（<c>DomainSuffix</c> / <c>DOMAIN-SUFFIX</c> → <c>DOMAINSUFFIX</c>）。
    /// </summary>
    /// <param name="type">原始类型。</param>
    /// <returns>归一化结果。</returns>
    public static string NormalizeType(string? type)
        => (type ?? string.Empty)
            .Trim()
            .ToUpperInvariant()
            .Replace("-", string.Empty, StringComparison.Ordinal)
            .Replace("_", string.Empty, StringComparison.Ordinal);

    /// <summary>
    /// 安全执行正则匹配（非法表达式视为不匹配，避免界面崩溃）。
    /// </summary>
    /// <param name="pattern">正则表达式。</param>
    /// <param name="input">输入。</param>
    /// <returns>是否匹配。</returns>
    private static bool SafeRegexMatch(string pattern, string input)
    {
        try
        {
            return Regex.IsMatch(input, pattern, RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(200));
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch (RegexMatchTimeoutException)
        {
            return false;
        }
    }

    /// <summary>
    /// 判断 IP 是否落在给定的 CIDR 内。
    /// </summary>
    /// <param name="cidr">CIDR（可带 <c>no-resolve</c> 等参数）。</param>
    /// <param name="ip">待判断 IP。</param>
    /// <param name="suffixOnly">是否按 IP-SUFFIX 语义（仅比较给定长度的前缀，缺省 /32）。</param>
    /// <returns>落在网段内返回 <c>true</c>。</returns>
    private static bool CidrContains(string cidr, IPAddress ip, bool suffixOnly = false)
    {
        var token = cidr.Split(',')[0].Trim();
        var slash = token.IndexOf('/');
        var addressPart = slash < 0 ? token : token[..slash];
        var prefixPart = slash < 0 ? (suffixOnly ? "32" : "32") : token[(slash + 1)..];

        if (!IPAddress.TryParse(addressPart, out var network) || !int.TryParse(prefixPart, out var prefix))
        {
            return false;
        }

        var addressBytes = ip.GetAddressBytes();
        var networkBytes = network.GetAddressBytes();
        if (addressBytes.Length != networkBytes.Length)
        {
            return false;
        }

        var maxBits = addressBytes.Length * 8;
        prefix = Math.Clamp(prefix, 0, maxBits);

        var fullBytes = prefix / 8;
        var remainingBits = prefix % 8;

        for (var i = 0; i < fullBytes; i++)
        {
            if (addressBytes[i] != networkBytes[i])
            {
                return false;
            }
        }

        if (remainingBits == 0)
        {
            return true;
        }

        var mask = (byte)(0xFF << (8 - remainingBits));
        return (addressBytes[fullBytes] & mask) == (networkBytes[fullBytes] & mask);
    }

    /// <summary>
    /// 判断输入是否更像 IP（供界面提示使用）。
    /// </summary>
    /// <param name="input">输入。</param>
    /// <returns>是 IP 返回 <c>true</c>。</returns>
    public static bool LooksLikeIp(string input)
        => IPAddress.TryParse((input ?? string.Empty).Trim(), out var address)
           && address.AddressFamily is AddressFamily.InterNetwork or AddressFamily.InterNetworkV6;
}
