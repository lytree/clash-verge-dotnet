using ClashVerge.Core.Configuration;
using ClashVerge.Core.Infrastructure;
using ClashVerge.Core.Models;
using System.Text.Json;
using TUnit.Assertions;
using TUnit.Core;

namespace ClashVerge.Core.Tests;

/// <summary>
/// 配置文档的 JSON 互转测试：订阅 Script 依赖 YAML ↔ JSON 往返，
/// 重点是字符串标量不能被改写成数字/布尔。
/// </summary>
public class YamlJsonTests
{
    [Test]
    public async Task ToJson_KeepsQuotedScalarAsString()
    {
        var document = YamlConfigDocument.Parse("""
            mixed-port: 7897
            secret: "123456"
            ipv6: false
            """);

        var json = document.ToJson();

        await Assert.That(json).Contains("\"mixed-port\":7897");
        await Assert.That(json).Contains("\"secret\":\"123456\"");
        await Assert.That(json).Contains("\"ipv6\":false");
    }

    [Test]
    public async Task LoadJson_QuotesNumericLookingString()
    {
        var document = new YamlConfigDocument();
        document.LoadJson("""{"secret":"123456","name":"abc","flag":true,"port":9097}""");
        var yaml = document.ToYaml();

        await Assert.That(yaml).Contains("secret: \"123456\"");
        await Assert.That(yaml).Contains("name: abc");
        await Assert.That(yaml).Contains("port: 9097");
    }

    [Test]
    public async Task RoundTrip_PreservesNestedStructures()
    {
        const string yaml = """
            proxies:
              - name: node1
                type: ss
                port: 443
            rules:
              - MATCH,DIRECT
            """;

        var document = YamlConfigDocument.Parse(yaml);
        var json = document.ToJson();
        var restored = new YamlConfigDocument();
        restored.LoadJson(json);

        await Assert.That(restored.ReadMappingValues("proxies", "name")).Contains("node1");
        await Assert.That(restored.ReadScalarSequence("rules")).Contains("MATCH,DIRECT");
        await Assert.That(restored.ReadMappingValues("proxies", "name").Count).IsEqualTo(1);
    }
}

/// <summary>
/// 订阅 Script 运行时测试。
/// </summary>
public class ScriptRunnerTests
{
    [Test]
    public async Task Run_ModifiesConfigInPlace()
    {
        const string yaml = """
            proxies:
              - name: keep
                type: ss
              - name: drop
                type: ss
            proxy-groups: []
            rules:
              - MATCH,DIRECT
            """;
        const string script = """
            function main(config, profileName) {
              config.proxies = config.proxies.filter(p => p.name !== "drop");
              config["mixed-port"] = 1234;
              console.log("profile:", profileName);
              return config;
            }
            """;

        var output = ScriptRunner.Run(script, yaml, "测试订阅", out var logs);
        var document = YamlConfigDocument.Parse(output);

        await Assert.That(document.ReadMappingValues("proxies", "name").Count).IsEqualTo(1);
        await Assert.That(document.ReadMappingValues("proxies", "name")[0]).IsEqualTo("keep");
        await Assert.That(document.TryGetScalar("mixed-port", out var port) && port == "1234").IsTrue();
        await Assert.That(logs.Count).IsEqualTo(1);
        await Assert.That(logs[0]).Contains("测试订阅");
    }

    [Test]
    public async Task Run_RequiresMainFunction()
    {
        await Assert.That(() => ScriptRunner.Run("var a = 1;", "proxies: []", null, out _))
            .Throws<InvalidOperationException>();
    }

    [Test]
    public async Task CanCompile_RejectsSyntaxError()
    {
        await Assert.That(ScriptRunner.CanCompile("function main( {", out var error)).IsFalse();
        await Assert.That(error).IsNotNull();
        await Assert.That(ScriptRunner.CanCompile("function main(c){return c}", out _)).IsTrue();
    }
}

/// <summary>
/// Enhanced 模式与脚本在配置合成流水线中的位置。
/// </summary>
public class EnhancedModeTests
{
    private const string Profile = """
        proxies:
          - name: node1
            type: ss
          - name: node2
            type: ss
        proxy-groups: []
        rules:
          - MATCH,DIRECT
        """;

    [Test]
    public async Task Enhanced_InjectsGroupAndRedirectsMatch()
    {
        var settings = new VergeSettings { Secret = "s", EnableEnhancedMode = true };
        var yaml = new ConfigBuilder().Build(settings, Profile);
        var document = YamlConfigDocument.Parse(yaml);

        await Assert.That(document.ReadMappingValues("proxy-groups", "name")).Contains("🚀 节点选择");
        await Assert.That(yaml).Contains("GEOIP,CN,DIRECT");

        var rules = document.ReadScalarSequence("rules");
        await Assert.That(rules.Contains("MATCH,🚀 节点选择")).IsTrue();
        await Assert.That(rules.Contains("MATCH,DIRECT")).IsFalse();
    }

    [Test]
    public async Task Enhanced_Disabled_LeavesRulesUntouched()
    {
        var settings = new VergeSettings { Secret = "s" };
        var yaml = new ConfigBuilder().Build(settings, Profile);

        await Assert.That(yaml).Contains("MATCH,DIRECT");
        await Assert.That(yaml).DoesNotContain("🚀 节点选择");
    }

    [Test]
    public async Task Script_RunsBeforeSettingsOverrides()
    {
        var settings = new VergeSettings { Secret = "s", MixedPort = 7897 };
        const string script = """
            function main(config) {
              config["mixed-port"] = 1234;
              config.mode = "global";
              return config;
            }
            """;

        var yaml = new ConfigBuilder().Build(settings, Profile, null, script, "p");
        var document = YamlConfigDocument.Parse(yaml);

        // 应用设置覆盖脚本结果：端口回到 7897。
        await Assert.That(document.TryGetScalar("mixed-port", out var port) && port == "7897").IsTrue();
        await Assert.That(yaml).Contains("mode: rule");
    }

    [Test]
    public async Task ScriptDisabled_IsSkipped()
    {
        var settings = new VergeSettings { Secret = "s", EnableScript = false };
        const string script = """
            function main(config) { config["mixed-port"] = 1234; return config; }
            """;

        var yaml = new ConfigBuilder().Build(settings, Profile, null, script, "p");

        await Assert.That(yaml).DoesNotContain("mixed-port: 1234");
    }

    [Test]
    public async Task ScriptFailure_FallsBackToUnmodifiedConfig()
    {
        var settings = new VergeSettings { Secret = "s" };
        const string script = """
            function main(config) { throw new Error("boom"); }
            """;

        var yaml = new ConfigBuilder().Build(settings, Profile, null, script, "p");

        await Assert.That(yaml).Contains("跳过");
        await Assert.That(yaml).Contains("MATCH,DIRECT");
    }
}

/// <summary>
/// <c>clash://</c> 深链解析测试。
/// </summary>
public class DeepLinkParserTests
{
    [Test]
    public async Task Parse_EncodedUrl()
    {
        var ok = DeepLinkParser.TryParse(
            "clash://install-config?url=https%3A%2F%2Fexample.com%2Fsub%3Ftoken%3D1&name=%E6%9C%BA%E5%9C%BA",
            out var request);

        await Assert.That(ok).IsTrue();
        await Assert.That(request.Url).IsEqualTo("https://example.com/sub?token=1");
        await Assert.That(request.Name).IsEqualTo("机场");
    }

    [Test]
    public async Task Parse_PlainSubscriptionUrl()
    {
        var ok = DeepLinkParser.TryParse("https://example.com/api/v1/client/subscribe?token=abc", out var request);

        await Assert.That(ok).IsTrue();
        await Assert.That(request.Url).Contains("token=abc");
    }

    [Test]
    public async Task Parse_RejectsUnknownActionOrScheme()
    {
        await Assert.That(DeepLinkParser.TryParse("https://example.com/ok", out _)).IsTrue();
        await Assert.That(DeepLinkParser.TryParse("clash://unknown?url=https%3A%2F%2Fa.com", out _)).IsFalse();
        await Assert.That(DeepLinkParser.TryParse("other://install-config?url=x", out _)).IsFalse();
        await Assert.That(DeepLinkParser.TryParse(null, out _)).IsFalse();
    }

    [Test]
    public async Task ParseArgs_PicksUrlFlagAndBareScheme()
    {
        await Assert.That(DeepLinkParser.TryParseArgs(["--url", "https://a.com/sub"], out var first)).IsTrue();
        await Assert.That(first.Url).IsEqualTo("https://a.com/sub");

        await Assert.That(DeepLinkParser.TryParseArgs(["--silent", "clash://install-config?url=https%3A%2F%2Fb.com"], out var second)).IsTrue();
        await Assert.That(second.Url).IsEqualTo("https://b.com");
    }
}

/// <summary>
/// 连接快照反序列化：内核退出/重载时会返回 "connections": null，
/// System.Text.Json 会把显式 null 直接写进属性、绕过初始化器，
/// 若不归一化，监控循环与界面都会拿到 null 而抛 NullReferenceException。
/// </summary>
public class ConnectionsSnapshotTests
{
    [Test]
    public async Task Deserialize_NullConnectionsBecomesEmptyList()
    {
        var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
        var snapshot = JsonSerializer.Deserialize<ConnectionsSnapshot>(
            """{"downloadTotal":1024,"uploadTotal":2048,"connections":null}""", options);

        await Assert.That(snapshot).IsNotNull();
        await Assert.That(snapshot!.Connections).IsNotNull();
        await Assert.That(snapshot.Connections.Count).IsEqualTo(0);
        await Assert.That(snapshot.DownloadTotal).IsEqualTo(1024L);
    }

    [Test]
    public async Task Assign_NullBecomesEmptyList()
    {
        var snapshot = new ConnectionsSnapshot { Connections = null! };

        await Assert.That(snapshot.Connections).IsNotNull();
        await Assert.That(snapshot.Connections.Count).IsEqualTo(0);
    }
}
