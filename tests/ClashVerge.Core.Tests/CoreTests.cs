using System.Text.Json;
using ClashVerge.Core.Configuration;
using ClashVerge.Core.Infrastructure;
using ClashVerge.Core.Models;
using ClashVerge.Core.Services;
using ClashVerge.Core.Profiles;
using TUnit.Assertions;
using TUnit.Core;

namespace ClashVerge.Core.Tests;

/// <summary>
/// 配置合成测试：验证「默认值 → 订阅 → Merge → 设置覆盖」的优先级顺序，
/// 以及 mihomo 必需段落（proxies / proxy-groups / rules）的兜底。
/// </summary>
public class ConfigBuilderTests
{
    [Test]
    public async Task Build_AppliesPortsAndControllerFromSettings()
    {
        var settings = new VergeSettings
        {
            MixedPort = 7890,
            ExternalControllerPort = 9090,
            Secret = "test-secret",
            ClashMode = "global",
        };

        var yaml = new ConfigBuilder().Build(settings, "proxies: []\nproxy-groups: []\nrules:\n  - MATCH,DIRECT\n");

        await Assert.That(yaml).Contains("mixed-port: 7890");
        await Assert.That(yaml).Contains("external-controller: 127.0.0.1:9090");
        await Assert.That(yaml).Contains("secret: test-secret");
        await Assert.That(yaml).Contains("mode: global");
    }

    [Test]
    public async Task Build_SettingsOverrideProfileValues()
    {
        var settings = new VergeSettings { MixedPort = 1234, Secret = "s" };
        const string profile = """
            mixed-port: 9999
            proxies: []
            proxy-groups: []
            rules:
              - MATCH,DIRECT
            """;

        var yaml = new ConfigBuilder().Build(settings, profile);

        await Assert.That(yaml).Contains("mixed-port: 1234");
        await Assert.That(yaml).DoesNotContain("mixed-port: 9999");
    }

    [Test]
    public async Task Build_MergePatchOverridesProfile()
    {
        var settings = new VergeSettings { Secret = "s" };
        const string profile = """
            proxies: []
            proxy-groups: []
            rules:
              - MATCH,DIRECT
            dns:
              enable: true
              enhanced-mode: redir-host
            """;
        const string merge = """
            dns:
              enhanced-mode: fake-ip
            """;

        var yaml = new ConfigBuilder().Build(settings, profile, merge);

        await Assert.That(yaml).Contains("enhanced-mode: fake-ip");
        await Assert.That(yaml).DoesNotContain("redir-host");
    }

    [Test]
    public async Task Build_ProvidesDefaultRule_WhenProfileHasNoRules()
    {
        var yaml = new ConfigBuilder().Build(new VergeSettings { Secret = "s" }, "proxies: []\nproxy-groups: []\n");

        await Assert.That(yaml).Contains("MATCH,DIRECT");
    }

    [Test]
    public async Task Build_TunSection_OnlyWhenEnabled()
    {
        var disabled = new ConfigBuilder().Build(new VergeSettings { Secret = "s", EnableTun = false }, "proxies: []");
        var enabled = new ConfigBuilder().Build(new VergeSettings { Secret = "s", EnableTun = true }, "proxies: []");

        await Assert.That(disabled).Contains("tun:\n  enable: false");
        await Assert.That(enabled).Contains("enable: true");
        await Assert.That(enabled).Contains("dns-hijack");
    }
}

/// <summary>
/// YAML 文档测试：深度合并语义与序列替换语义必须与 mihomo / clash-verge 一致。
/// </summary>
public class YamlConfigDocumentTests
{
    [Test]
    public async Task MergeWith_DeepMergesMappings()
    {
        var document = YamlConfigDocument.Parse("""
            dns:
              enable: true
              nameserver:
                - 1.1.1.1
            """);

        document.MergeWith("""
            dns:
              fallback:
                - 8.8.8.8
            """);

        var yaml = document.ToYaml();
        await Assert.That(yaml).Contains("nameserver");
        await Assert.That(yaml).Contains("fallback");
    }

    [Test]
    public async Task MergeWith_ReplacesSequences()
    {
        var document = YamlConfigDocument.Parse("""
            rules:
              - MATCH,DIRECT
              - DOMAIN,a.com,DIRECT
            """);

        document.MergeWith("""
            rules:
              - MATCH,PROXY
            """);

        await Assert.That(document.CountSequence("rules")).IsEqualTo(1);
        await Assert.That(document.ToYaml()).Contains("MATCH,PROXY");
    }

    [Test]
    public async Task SetAndRemove_WorkWithNestedPaths()
    {
        var document = new YamlConfigDocument();
        document.Set("tun.enable", true);
        document.Set("tun.stack", "gvisor");

        await Assert.That(document.TryGetScalar("tun.stack", out var stack)).IsTrue();
        await Assert.That(stack).IsEqualTo("gvisor");

        await Assert.That(document.Remove("tun.stack")).IsTrue();
        await Assert.That(document.TryGetScalar("tun.stack", out _)).IsFalse();
    }
}

/// <summary>
/// 分享链接解析测试：base64 链接列表必须能转成可用的 Clash 配置。
/// </summary>
public class NodeLinkParserTests
{
    [Test]
    public async Task ConvertToClashConfig_ParsesShadowsocksLink()
    {
        // ss://YWVzLTI1Ni1nY206cGFzcw==@1.2.3.4:8388#节点A
        const string links = "ss://YWVzLTI1Ni1nY206cGFzcw==@1.2.3.4:8388#%E8%8A%82%E7%82%B9A";

        var yaml = NodeLinkParser.ConvertToClashConfig(links);

        await Assert.That(yaml).IsNotNull();
        await Assert.That(yaml!).Contains("type: ss");
        await Assert.That(yaml!).Contains("aes-256-gcm");
        await Assert.That(yaml!).Contains("server: \"1.2.3.4\"");
        await Assert.That(yaml!).Contains("节点A");
    }

    [Test]
    public async Task ConvertToClashConfig_ReturnsNull_WhenNoLinks()
    {
        await Assert.That(NodeLinkParser.ConvertToClashConfig("not-a-link")).IsNull();
    }

    [Test]
    public async Task LooksLikeLinkList_RejectsClashYaml()
    {
        await Assert.That(NodeLinkParser.LooksLikeLinkList("proxies:\n  - name: a")).IsFalse();
        await Assert.That(NodeLinkParser.LooksLikeLinkList("trojan://pass@host:443#n")).IsTrue();
    }
}

/// <summary>
/// 设置与路径安全测试。
/// </summary>
public class VergeSettingsTests
{
    [Test]
    public async Task Normalize_GeneratesSecretAndFixesPorts()
    {
        var settings = new VergeSettings { Secret = "", MixedPort = 0, ExternalControllerPort = 70000 };

        settings.Normalize();

        await Assert.That(settings.Secret.Length).IsGreaterThan(8);
        await Assert.That(settings.MixedPort).IsEqualTo(7897);
        await Assert.That(settings.ExternalControllerPort).IsEqualTo(9097);
    }

    [Test]
    public async Task Normalize_FallsBackToRuleMode()
    {
        var settings = new VergeSettings { ClashMode = "unknown" };

        settings.Normalize();

        await Assert.That(settings.ClashMode).IsEqualTo("rule");
    }
}

/// <summary>
/// 目录安全测试：订阅文件名必须被约束在 profiles 目录内。
/// </summary>
public class AppPathsTests
{
    [Test]
    public async Task ResolveProfileFile_RejectsTraversal()
    {
        var root = Path.Combine(Path.GetTempPath(), "cv-paths-" + Guid.NewGuid().ToString("N"));
        try
        {
            var paths = new AppPaths(root);

            await Assert.That(paths.ResolveProfileFile("ok.yaml")).IsNotNull();
            await Assert.That(paths.ResolveProfileFile("../evil.yaml")).IsNull();
            await Assert.That(paths.ResolveProfileFile(@"sub\evil.yaml")).IsNull();
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }
}

/// <summary>
/// 内核响应解析测试：mihomo 的 history[].time 在不同版本分别是 Unix 秒与 RFC3339 字符串，
/// 二者都不能导致 /proxies 整体解析失败（否则界面会显示「没有节点」）。
/// </summary>
public class ClashPayloadTests
{
    private const string ProxiesJson = """
        {
          "proxies": {
            "节点选择": {
              "name": "节点选择",
              "type": "Selector",
              "now": "测试节点A",
              "all": ["自动选择", "测试节点A"],
              "history": [],
              "hidden": false
            },
            "测试节点A": {
              "name": "测试节点A",
              "type": "Shadowsocks",
              "udp": true,
              "extra": { "http://www.gstatic.com/generate_204": { "alive": false } },
              "history": [{ "time": "2026-11-27T13:02:06.9465464+08:00", "delay": 128 }]
            },
            "测试节点B": {
              "name": "测试节点B",
              "type": "Shadowsocks",
              "history": [{ "time": 1795755706, "delay": 0 }]
            }
          }
        }
        """;

    [Test]
    public async Task Proxies_WithRfc3339History_Deserializes()
    {
        var payload = JsonSerializer.Deserialize<ProxiesPayload>(ProxiesJson, JsonStore.Options);

        await Assert.That(payload).IsNotNull();
        await Assert.That(payload!.Proxies!.Count).IsEqualTo(3);

        var group = payload.Proxies["节点选择"];
        await Assert.That(group.IsGroup).IsTrue();
        await Assert.That(group.Now).IsEqualTo("测试节点A");

        var node = payload.Proxies["测试节点A"];
        await Assert.That(node.IsGroup).IsFalse();
        await Assert.That(node.History![0].Delay).IsEqualTo(128);
        // RFC3339 折算为 Unix 秒，前端读取的仍是数字。
        await Assert.That(node.History[0].Time).IsEqualTo(1795755726L);

        var legacy = payload.Proxies["测试节点B"];
        await Assert.That(legacy.History![0].Time).IsEqualTo(1795755706L);
    }
}

/// <summary>
/// 规则匹配测试：覆盖域名类、IP 类、MATCH 兜底，以及 GEOIP 等需内核参与的规则。
/// </summary>
public class RuleMatcherTests
{
    private static List<RuleItem> SampleRules() =>
    [
        new() { Type = "DOMAIN-SUFFIX", Payload = "github.com", Proxy = "节点选择" },
        new() { Type = "DOMAIN-KEYWORD", Payload = "netflix", Proxy = "流媒体" },
        new() { Type = "DOMAIN", Payload = "exact.example.com", Proxy = "DIRECT" },
        new() { Type = "IP-CIDR", Payload = "10.0.0.0/8", Proxy = "DIRECT" },
        new() { Type = "GEOIP", Payload = "CN", Proxy = "DIRECT" },
        new() { Type = "MATCH", Payload = string.Empty, Proxy = "节点选择" },
    ];

    [Test]
    public async Task DomainSuffix_MatchesSubdomain()
    {
        var result = RuleMatcher.Match(SampleRules(), "api.github.com");
        await Assert.That(result.Matched).IsTrue();
        await Assert.That(result.Type).IsEqualTo("DOMAIN-SUFFIX");
        await Assert.That(result.Proxy).IsEqualTo("节点选择");
    }

    [Test]
    public async Task DomainKeyword_Matches()
    {
        var result = RuleMatcher.Match(SampleRules(), "www.netflix.com");
        await Assert.That(result.Type).IsEqualTo("DOMAIN-KEYWORD");
    }

    [Test]
    public async Task ExactDomain_Matches()
    {
        var result = RuleMatcher.Match(SampleRules(), "exact.example.com");
        await Assert.That(result.Type).IsEqualTo("DOMAIN");
        await Assert.That(result.Proxy).IsEqualTo("DIRECT");
    }

    [Test]
    public async Task IpCidr_Matches()
    {
        var result = RuleMatcher.Match(SampleRules(), "10.20.30.40");
        await Assert.That(result.Type).IsEqualTo("IP-CIDR");
    }

    [Test]
    public async Task GeoipRule_ReportsUndecidable()
    {
        // 8.8.8.8 不命中前面的域名/CIDR 规则，遇到 GEOIP 时应明确说明无法本地判定。
        var result = RuleMatcher.Match(SampleRules(), "8.8.8.8");
        await Assert.That(result.Type).IsEqualTo("GEOIP");
        await Assert.That(result.Note).IsNotNull();
    }

    [Test]
    public async Task Fallback_MatchesWhenNoOtherRuleHits()
    {
        var rules = new List<RuleItem>
        {
            new() { Type = "DOMAIN-SUFFIX", Payload = "github.com", Proxy = "节点选择" },
            new() { Type = "MATCH", Payload = string.Empty, Proxy = "DIRECT" },
        };

        var result = RuleMatcher.Match(rules, "unknown.example.org");
        await Assert.That(result.Matched).IsTrue();
        await Assert.That(result.Type).IsEqualTo("MATCH");
        await Assert.That(result.Proxy).IsEqualTo("DIRECT");
    }

    [Test]
    public async Task EmptyInput_DoesNotMatch()
    {
        var result = RuleMatcher.Match(SampleRules(), "   ");
        await Assert.That(result.Matched).IsFalse();
    }

    [Test]
    public async Task CamelCaseRuleType_IsNormalized()
    {
        // mihomo 新版返回 DomainSuffix / IpCidr 这类 Camel 形式，必须同样能匹配。
        var rules = new List<RuleItem>
        {
            new() { Type = "DomainSuffix", Payload = "github.com", Proxy = "节点选择" },
            new() { Type = "Match", Payload = string.Empty, Proxy = "DIRECT" },
        };

        var result = RuleMatcher.Match(rules, "api.github.com");
        await Assert.That(result.Matched).IsTrue();
        await Assert.That(result.Proxy).IsEqualTo("节点选择");
        await Assert.That(result.Type).IsEqualTo("DomainSuffix");
    }
}


/// <summary>
/// 设置迁移测试：新增字段必须在旧版 verge.json 上补出安全默认值。
/// </summary>
public class SettingsMigrationTests
{
    [Test]
    public async Task Normalize_FillsNewFields()
    {
        var settings = new VergeSettings
        {
            ProxyBypass = null!,
            WebDavUrl = null!,
            WebDavUsername = null!,
            WebDavPassword = null!,
            SpeedTestUrl = "  ",
            NodeSortMode = "bogus",
        };

        settings.Normalize();

        await Assert.That(settings.ProxyBypass).IsEqualTo(string.Empty);
        await Assert.That(settings.WebDavUrl).IsEqualTo(string.Empty);
        await Assert.That(settings.SpeedTestUrl).Contains("cloudflare");
        await Assert.That(settings.NodeSortMode).IsEqualTo("default");
        // 守卫默认开启，但只有在系统代理也开启时才动作。
        await Assert.That(new VergeSettings().EnableProxyGuard).IsTrue();
    }
}
