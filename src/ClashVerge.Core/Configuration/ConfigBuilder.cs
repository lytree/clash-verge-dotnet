using System.Globalization;
using System.Text;
using ClashVerge.Core.Models;
using Microsoft.Extensions.Logging;

namespace ClashVerge.Core.Configuration;

/// <summary>
/// 运行时配置生成器：把「内置默认值 + 订阅内容 + Merge 补丁 + Script 改写 + 应用设置」合成为
/// mihomo 可直接加载的 <c>config.yaml</c>。
/// <para>
/// 合并顺序（后者覆盖前者）与 clash-verge-rev 一致：
/// <list type="number">
/// <item>内置默认值（端口、模式、日志级别、profile 存储开关等）；</item>
/// <item>订阅原始内容（proxies / proxy-groups / rules / rule-providers …）；</item>
/// <item>用户 Merge 补丁（<c>profiles/&lt;id&gt;.merge.yaml</c>）；</item>
/// <item>订阅 Script（<c>profiles/&lt;id&gt;.js</c>）对配置对象做任意改写；</item>
/// <item>Enhanced 模式注入的内置规则与默认选择组；</item>
/// <item>应用设置中的强制覆盖项（端口、控制器、模式、TUN、DNS 等）。</item>
/// </list>
/// </para>
/// </summary>
public sealed class ConfigBuilder
{
    private readonly ILogger<ConfigBuilder>? _logger;

    /// <summary>
    /// 构造配置生成器。
    /// </summary>
    /// <param name="logger">日志（脚本执行失败时记录原因；可为空以便单测直接 new）。</param>
    public ConfigBuilder(ILogger<ConfigBuilder>? logger = null)
    {
        _logger = logger;
    }

    /// <summary>
    /// 生成配置文本。
    /// </summary>
    /// <param name="settings">应用设置。</param>
    /// <param name="profileYaml">订阅 YAML 内容。</param>
    /// <param name="mergeYaml">Merge 补丁 YAML 内容（可为空）。</param>
    /// <param name="scriptText">订阅 Script 内容（可为空）。</param>
    /// <param name="profileName">订阅名称（传给脚本的第二个参数）。</param>
    /// <returns>可直接写入 <c>config.yaml</c> 的文本。</returns>
    public string Build(
        VergeSettings settings,
        string? profileYaml,
        string? mergeYaml = null,
        string? scriptText = null,
        string? profileName = null)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var document = new YamlConfigDocument();
        ApplyDefaults(document, settings);

        if (!string.IsNullOrWhiteSpace(profileYaml))
        {
            document.MergeWith(profileYaml);
        }

        if (!string.IsNullOrWhiteSpace(mergeYaml))
        {
            document.MergeWith(mergeYaml);
        }

        var note = ApplyScript(document, settings, scriptText, profileName);

        if (settings.EnableEnhancedMode)
        {
            ApplyEnhanced(document);
        }

        ApplySettingsOverrides(document, settings);
        EnsureMandatorySections(document);

        var header = new StringBuilder()
            .AppendLine("# 由 ClashVerge.Net 自动生成，请勿手工修改")
            .Append("# 生成时间：").AppendLine(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));

        if (note is not null)
        {
            header.Append("# ").AppendLine(note);
        }

        return header + document.ToYaml();
    }

    /// <summary>
    /// 执行订阅 Script 并回写配置内容。
    /// </summary>
    /// <param name="document">目标文档（执行成功时被替换）。</param>
    /// <param name="settings">应用设置。</param>
    /// <param name="scriptText">脚本内容。</param>
    /// <param name="profileName">订阅名称。</param>
    /// <returns>需要写入配置头部的提示（无提示返回 <c>null</c>）。</returns>
    private string? ApplyScript(
        YamlConfigDocument document,
        VergeSettings settings,
        string? scriptText,
        string? profileName)
    {
        if (!settings.EnableScript || string.IsNullOrWhiteSpace(scriptText))
        {
            return null;
        }

        try
        {
            var output = ScriptRunner.Run(scriptText, document.ToYaml(), profileName, out var logs);
            document.LoadYaml(output);

            if (logs.Count > 0)
            {
                _logger?.LogInformation("订阅脚本输出：{Output}", string.Join(" | ", logs.Take(20)));
            }

            return null;
        }
        catch (InvalidOperationException ex)
        {
            // 脚本出错时保留未改写的配置继续启动：网络可用性优先于配置增强。
            _logger?.LogWarning(ex, "订阅脚本执行失败，已使用未改写的配置");
            return $"订阅脚本执行失败，已跳过：{ex.Message}";
        }
    }

    /// <summary>
    /// Enhanced 模式：注入局域网直连规则，并在订阅没有自定义规则时把默认出站指向自动创建的选择组。
    /// </summary>
    /// <param name="document">目标文档。</param>
    private static void ApplyEnhanced(YamlConfigDocument document)
    {
        const string groupName = "🚀 节点选择";

        var proxies = document.ReadMappingValues("proxies", "name");
        if (proxies.Count > 0 && !document.ReadMappingValues("proxy-groups", "name").Contains(groupName, StringComparer.Ordinal))
        {
            document.AddMappingToSequence("proxy-groups", new Dictionary<string, object?>
            {
                ["name"] = groupName,
                ["type"] = "select",
                ["proxies"] = proxies.Concat(["DIRECT"]).ToList(),
            });
        }

        var existing = document.ReadScalarSequence("rules");
        var builtin = new List<string>
        {
            "DOMAIN-SUFFIX,local,DIRECT",
            "IP-CIDR,127.0.0.0/8,DIRECT,no-resolve",
            "IP-CIDR,10.0.0.0/8,DIRECT,no-resolve",
            "IP-CIDR,172.16.0.0/12,DIRECT,no-resolve",
            "IP-CIDR,192.168.0.0/16,DIRECT,no-resolve",
            "GEOIP,CN,DIRECT",
        };

        builtin.RemoveAll(rule => existing.Contains(rule, StringComparer.OrdinalIgnoreCase));
        document.PrependSequence("rules", builtin);

        // 订阅只写了 MATCH,DIRECT 说明没有任何分流规则；此时把出站指向节点选择组，
        // 否则 Enhanced 注入的节点根本不会被使用。
        if (proxies.Count > 0
            && existing.Count == 1
            && string.Equals(existing[0].Replace(" ", string.Empty, StringComparison.Ordinal), "MATCH,DIRECT", StringComparison.OrdinalIgnoreCase))
        {
            var rules = document.ReadScalarSequence("rules");
            var last = rules.Count - 1;
            if (last >= 0 && rules[last].StartsWith("MATCH", StringComparison.OrdinalIgnoreCase))
            {
                document.ReplaceSequenceScalar("rules", last, $"MATCH,{groupName}");
            }
        }
    }


    /// <summary>
    /// 写入内置默认值（不含订阅内容）。
    /// </summary>
    /// <param name="document">目标文档。</param>
    /// <param name="settings">应用设置。</param>
    private static void ApplyDefaults(YamlConfigDocument document, VergeSettings settings)
    {
        document.Set("mixed-port", settings.MixedPort);
        document.Set("allow-lan", settings.AllowLan);
        document.Set("bind-address", "*");
        document.Set("mode", settings.ClashMode);
        document.Set("log-level", settings.LogLevel);
        document.Set("ipv6", settings.EnableIpv6);

        // 降低握手开销；进程查找按设置决定（连接页展示进程名、进程类规则都需要它）。
        document.Set("unified-delay", true);
        document.Set("tcp-concurrent", true);
        document.Set("find-process-mode", settings.FindProcessMode);

        document.Set("external-controller", $"127.0.0.1:{settings.ExternalControllerPort}");
        document.Set("secret", settings.Secret);

        // 选中项与 fake-ip 映射需要持久化，否则重启内核后代理组选择与 DNS 缓存会丢。
        document.Set("profile.store-selected", true);
        document.Set("profile.store-fake-ip", true);

        // 地理数据来源：默认指向 GitHub，部分网络不可达，改用镜像前缀（mihomo 首次启动需下载）。
        document.Set("geo-auto-update", false);
        document.Set("geox-url.geoip", "https://gh-proxy.com/https://github.com/MetaCubeX/meta-rules-dat/releases/download/latest/geoip.dat");
        document.Set("geox-url.geosite", "https://gh-proxy.com/https://github.com/MetaCubeX/meta-rules-dat/releases/download/latest/geosite.dat");
        document.Set("geox-url.mmdb", "https://gh-proxy.com/https://github.com/MetaCubeX/meta-rules-dat/releases/download/latest/geoip.metadb");
    }

    /// <summary>
    /// 写入应用设置的强制覆盖项。
    /// </summary>
    /// <param name="document">目标文档。</param>
    /// <param name="settings">应用设置。</param>
    private static void ApplySettingsOverrides(YamlConfigDocument document, VergeSettings settings)
    {
        document.Set("mixed-port", settings.MixedPort);
        document.Set("allow-lan", settings.AllowLan);
        document.Set("mode", settings.ClashMode);
        document.Set("log-level", settings.LogLevel);
        document.Set("ipv6", settings.EnableIpv6);
        document.Set("external-controller", $"127.0.0.1:{settings.ExternalControllerPort}");
        document.Set("secret", settings.Secret);

        ApplyTun(document, settings);
        ApplyDns(document, settings);
    }

    /// <summary>
    /// 生成 TUN 配置段。
    /// </summary>
    /// <param name="document">目标文档。</param>
    /// <param name="settings">应用设置。</param>
    private static void ApplyTun(YamlConfigDocument document, VergeSettings settings)
    {
        document.Set("tun.enable", settings.EnableTun);
        if (!settings.EnableTun)
        {
            return;
        }

        document.Set("tun.stack", settings.TunStack);
        document.Set("tun.device", OperatingSystem.IsWindows() ? "Mihomo" : "mihomo");
        document.Set("tun.auto-route", true);
        document.Set("tun.auto-detect-interface", true);
        document.Set("tun.dns-hijack", new[] { "any:53", "tcp://any:53" });
        document.Set("tun.strict-route", false);
    }

    /// <summary>
    /// 生成增强 DNS 配置段（fake-ip + 国内外分流解析）。
    /// </summary>
    /// <param name="document">目标文档。</param>
    /// <param name="settings">应用设置。</param>
    private static void ApplyDns(YamlConfigDocument document, VergeSettings settings)
    {
        if (!settings.EnableDns)
        {
            return;
        }

        document.Set("dns.enable", true);
        document.Set("dns.listen", "0.0.0.0:1053");
        document.Set("dns.ipv6", settings.EnableIpv6);
        document.Set("dns.enhanced-mode", "fake-ip");
        document.Set("dns.fake-ip-range", "198.18.0.1/16");
        document.Set("dns.default-nameserver", new[] { "223.5.5.5", "119.29.29.29", "1.1.1.1" });
        document.Set("dns.nameserver", settings.DnsNameserver);
        document.Set("dns.fallback", settings.DnsFallback);
        document.Set("dns.fallback-filter.geoip", true);
        document.Set("dns.fallback-filter.geoip-code", "CN");
    }

    /// <summary>
    /// 保证 mihomo 必需的顶层段落存在：
    /// 缺少 <c>proxies</c> / <c>proxy-groups</c> 会让配置解析失败，
    /// 缺少 <c>rules</c> 时会拒绝启动。
    /// </summary>
    /// <param name="document">目标文档。</param>
    private static void EnsureMandatorySections(YamlConfigDocument document)
    {
        if (!document.HasKey("proxies"))
        {
            document.Set("proxies", Array.Empty<string>());
        }

        if (!document.HasKey("proxy-groups"))
        {
            document.Set("proxy-groups", Array.Empty<string>());
        }

        if (document.CountSequence("rules") == 0)
        {
            document.Set("rules", new[] { "MATCH,DIRECT" });
        }
    }
}
