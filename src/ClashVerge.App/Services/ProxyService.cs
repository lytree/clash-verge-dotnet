using System.Diagnostics;
using System.Net;
using ClashVerge.Core;
using ClashVerge.Core.Core;
using ClashVerge.Core.Models;
using ClashVerge.Core.Services;
using Microsoft.Extensions.Logging;
using Wails.Net.Application.Bindings;

namespace ClashVerge.App.Services;

/// <summary>
/// 代理与内核运行时绑定服务：代理组/节点、延迟测试、规则、连接、模式切换。
/// <para>
/// 所有数据来自 mihomo 外部控制器；实时流量与连接列表走事件通道（<c>cv:traffic</c> / <c>cv:connections</c>）。
/// </para>
/// </summary>
public sealed class ProxyService
{
    private readonly VergeStore _store;
    private readonly ClashApiClient _api;
    private readonly MihomoService _mihomo;
    private readonly ILogger<ProxyService> _logger;

    /// <summary>
    /// 构造代理服务。
    /// </summary>
    /// <param name="store">状态仓库。</param>
    /// <param name="api">API 客户端。</param>
    /// <param name="mihomo">内核服务。</param>
    /// <param name="logger">日志。</param>
    public ProxyService(VergeStore store, ClashApiClient api, MihomoService mihomo, ILogger<ProxyService> logger)
    {
        _store = store;
        _api = api;
        _mihomo = mihomo;
        _logger = logger;
    }

    /// <summary>
    /// 获取代理组与节点快照。
    /// </summary>
    /// <returns>快照；内核未运行时返回空集合。</returns>
    [Binding]
    public async Task<ProxySnapshotDto> GetProxiesAsync()
    {
        var payload = await _api.GetProxiesAsync().ConfigureAwait(false);
        if (payload is null)
        {
            return new ProxySnapshotDto([], []);
        }

        var groups = new List<ProxyGroupDto>();
        var nodes = new List<ProxyNode>();

        foreach (var pair in payload)
        {
            var node = pair.Value;
            node.Name = string.IsNullOrEmpty(node.Name) ? pair.Key : node.Name;

            if (node.IsGroup)
            {
                // GLOBAL 是 mihomo 自动注入的兜底选择器，与订阅内容无关，
                // clash-verge-rev 同样不展示它，这里保持一致。
                if (node.Hidden || node.Name == "GLOBAL")
                {
                    continue;
                }

                groups.Add(new ProxyGroupDto(node.Name, node.Type, node.Now, node.All ?? [], node.Icon));
            }
            else if (!IsBuiltIn(node.Name))
            {
                nodes.Add(node);
            }
        }

        return new ProxySnapshotDto(groups, nodes);
    }

    /// <summary>
    /// 切换代理组选中节点。
    /// </summary>
    /// <param name="group">代理组名称。</param>
    /// <param name="proxy">节点名称。</param>
    /// <returns>操作结果。</returns>
    [Binding]
    public async Task<OperationResult> SelectAsync(string group, string proxy)
    {
        var ok = await _api.SelectProxyAsync(group, proxy).ConfigureAwait(false);
        return ok ? OperationResult.Success("已切换节点") : OperationResult.Fail("切换失败：内核未响应");
    }

    /// <summary>
    /// 测试代理组内所有节点延迟。
    /// </summary>
    /// <param name="group">代理组名称。</param>
    /// <returns>节点名到延迟（毫秒，-1 表示超时）的映射。</returns>
    [Binding]
    public async Task<Dictionary<string, int>> TestGroupDelayAsync(string group)
    {
        var settings = _store.Settings;
        var result = await _api.TestGroupDelayAsync(group, settings.DelayTestUrl, settings.DelayTestTimeoutMs)
            .ConfigureAwait(false);
        return result ?? [];
    }

    /// <summary>
    /// 测试单个节点延迟。
    /// </summary>
    /// <param name="name">节点名称。</param>
    /// <returns>延迟毫秒；失败返回 -1。</returns>
    [Binding]
    public Task<int> TestNodeDelayAsync(string name)
    {
        var settings = _store.Settings;
        return _api.TestDelayAsync(name, settings.DelayTestUrl, settings.DelayTestTimeoutMs);
    }

    /// <summary>
    /// 获取规则列表。
    /// </summary>
    /// <returns>规则列表。</returns>
    [Binding]
    public Task<List<RuleItem>> GetRulesAsync() => _api.GetRulesAsync();

    /// <summary>
    /// 获取当前连接快照（用于手动刷新；实时更新走事件）。
    /// </summary>
    /// <returns>连接快照。</returns>
    [Binding]
    public async Task<ConnectionsSnapshot> GetConnectionsAsync()
        => await _api.GetConnectionsAsync().ConfigureAwait(false) ?? new ConnectionsSnapshot();

    /// <summary>
    /// 关闭单条连接。
    /// </summary>
    /// <param name="id">连接 ID。</param>
    /// <returns>操作结果。</returns>
    [Binding]
    public async Task<OperationResult> CloseConnectionAsync(string id)
    {
        var ok = await _api.CloseConnectionAsync(id).ConfigureAwait(false);
        return ok ? OperationResult.Success() : OperationResult.Fail("关闭连接失败");
    }

    /// <summary>
    /// 关闭全部连接。
    /// </summary>
    /// <returns>操作结果。</returns>
    [Binding]
    public async Task<OperationResult> CloseAllConnectionsAsync()
    {
        var ok = await _api.CloseAllConnectionsAsync().ConfigureAwait(false);
        return ok ? OperationResult.Success("已关闭全部连接") : OperationResult.Fail("关闭连接失败");
    }

    /// <summary>
    /// 切换代理模式（规则 / 全局 / 直连）。
    /// </summary>
    /// <param name="mode">模式：rule、global、direct。</param>
    /// <returns>操作结果。</returns>
    [Binding]
    public async Task<OperationResult> SetModeAsync(string mode)
    {
        if (mode is not ("rule" or "global" or "direct"))
        {
            return OperationResult.Fail("未知的代理模式");
        }

        _store.Settings.ClashMode = mode;
        _store.SaveSettings();

        if (_mihomo.IsRunning)
        {
            var ok = await _api.SetModeAsync(mode).ConfigureAwait(false);
            if (!ok)
            {
                return OperationResult.Fail("切换模式失败：内核未响应");
            }

            // 同步写回配置文件，避免重启内核后模式被旧配置覆盖。
            _mihomo.WriteRuntimeConfig();
        }

        _store.Publish("cv:settings", _store.Settings);
        _logger.LogInformation("代理模式切换为 {Mode}", mode);
        return OperationResult.Success($"已切换到{DescribeMode(mode)}模式");
    }

    /// <summary>
    /// 读取代理与规则提供者列表。
    /// </summary>
    /// <returns>提供者汇总。</returns>
    [Binding]
    public async Task<ProviderSnapshotDto> GetProvidersAsync()
    {
        var proxies = await _api.GetProxyProvidersAsync().ConfigureAwait(false);
        var rules = await _api.GetRuleProvidersAsync().ConfigureAwait(false);
        return new ProviderSnapshotDto(proxies, rules);
    }

    /// <summary>
    /// 链路下载测速：通过本地混合端口下载测速文件，衡量「整条链路」的实际吞吐。
    /// <para>
    /// 该测量经过内核与当前规则命中的节点，因此结果反映的是真实使用体验，
    /// 而非单个节点的理论上限（mihomo 未提供按节点测速的接口）。
    /// </para>
    /// </summary>
    /// <returns>测速结果。</returns>
    [Binding]
    public async Task<SpeedTestDto> TestSpeedAsync()
    {
        var settings = _store.Settings;
        if (!_mihomo.IsRunning)
        {
            return new SpeedTestDto(false, 0, 0, 0, "内核未运行");
        }

        // 不同网络对测速源的连通性差异很大（Cloudflare 在部分大陆网络不可达，
        // 而国内镜像在海外又很慢），因此按「用户配置 → 内置备选」顺序依次尝试。
        var candidates = new[]
        {
            settings.SpeedTestUrl,
            "https://mirrors.cloud.tencent.com/ubuntu/ls-lR.gz",
            "https://speed.cloudflare.com/__down?bytes=10000000",
        }
        .Where(url => !string.IsNullOrWhiteSpace(url))
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToArray();

        SpeedTestDto? lastFailure = null;
        foreach (var url in candidates)
        {
            var result = await MeasureAsync(url, settings.MixedPort).ConfigureAwait(false);
            if (result.Ok)
            {
                return result with { Message = $"测速源：{new Uri(url).Host}" };
            }

            lastFailure = result;
        }

        return lastFailure ?? new SpeedTestDto(false, 0, 0, 0, "没有可用的测速地址");
    }

    /// <summary>
    /// 通过本地混合端口下载指定地址 5 秒，计算平均速率。
    /// </summary>
    /// <param name="url">测速地址。</param>
    /// <param name="port">混合端口。</param>
    /// <returns>测速结果。</returns>
    private async Task<SpeedTestDto> MeasureAsync(string url, int port)
    {
        using var handler = new SocketsHttpHandler
        {
            Proxy = new WebProxy($"http://127.0.0.1:{port}"),
            UseProxy = true,
            ConnectTimeout = TimeSpan.FromSeconds(8),
        };

        using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(20) };
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(6));
        var watch = Stopwatch.StartNew();

        try
        {
            using var response = await http
                .GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cts.Token)
                .ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                return new SpeedTestDto(false, 0, 0, (int)watch.ElapsedMilliseconds, $"测速地址返回 {(int)response.StatusCode}");
            }

            await using var stream = await response.Content.ReadAsStreamAsync(cts.Token).ConfigureAwait(false);
            var buffer = new byte[65536];
            long total = 0;

            while (watch.Elapsed < TimeSpan.FromSeconds(5))
            {
                var read = await stream.ReadAsync(buffer, cts.Token).ConfigureAwait(false);
                if (read <= 0)
                {
                    break;
                }

                total += read;
            }

            watch.Stop();
            if (total == 0)
            {
                return new SpeedTestDto(false, 0, 0, (int)watch.ElapsedMilliseconds, "测速地址没有返回数据");
            }

            var seconds = Math.Max(watch.Elapsed.TotalSeconds, 0.1);
            return new SpeedTestDto(true, total / seconds, total, (int)watch.ElapsedMilliseconds, null);
        }
        catch (OperationCanceledException)
        {
            watch.Stop();
            return new SpeedTestDto(false, 0, 0, (int)watch.ElapsedMilliseconds, "测速超时（6 秒内未取到数据）");
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            watch.Stop();
            _logger.LogDebug(ex, "测速源不可用：{Url}", url);
            return new SpeedTestDto(false, 0, 0, (int)watch.ElapsedMilliseconds, $"测速失败：{ex.Message}");
        }
    }

    /// <summary>
    /// 服务可达性检测：用代理组「当前选中节点」访问各服务的检测地址。
    /// </summary>
    /// <param name="group">代理组名称。</param>
    /// <param name="services">服务标识列表；为空时检测全部。</param>
    /// <returns>每个服务的检测结果。</returns>
    [Binding]
    public async Task<List<ServiceProbeDto>> TestServicesAsync(string group, string[]? services = null)
    {
        var targets = (services is { Length: > 0 } ? services : ServiceTargets.Keys.ToArray())
            .Where(key => ServiceTargets.ContainsKey(key))
            .ToArray();

        var snapshot = await _api.GetProxiesAsync().ConfigureAwait(false);
        var node = snapshot is not null && snapshot.TryGetValue(group, out var entry) ? entry.Now : null;

        if (string.IsNullOrWhiteSpace(node))
        {
            return targets
                .Select(key => new ServiceProbeDto(key, ServiceTargets[key].Name, group, null, -1))
                .ToList();
        }

        var settings = _store.Settings;
        var timeout = Math.Max(settings.DelayTestTimeoutMs, 5000);

        var tasks = targets.Select(async key =>
        {
            var (name, url) = ServiceTargets[key];
            var delay = await _api.TestDelayAsync(node!, url, timeout).ConfigureAwait(false);
            return new ServiceProbeDto(key, name, group, node, delay);
        });

        return [.. await Task.WhenAll(tasks).ConfigureAwait(false)];
    }

    /// <summary>
    /// 规则匹配测试：输入域名或 IP，返回会命中的规则。
    /// </summary>
    /// <param name="input">域名或 IP。</param>
    /// <returns>匹配结果。</returns>
    [Binding]
    public async Task<RuleMatchResult> MatchRuleAsync(string input)
    {
        var rules = await _api.GetRulesAsync().ConfigureAwait(false);
        return RuleMatcher.Match(rules, input);
    }

    /// <summary>
    /// 流媒体 / 常用服务的检测地址（名称, URL）。
    /// </summary>
    private static readonly Dictionary<string, (string Name, string Url)> ServiceTargets = new(StringComparer.OrdinalIgnoreCase)
    {
        ["youtube"] = ("YouTube", "https://www.youtube.com/generate_204"),
        ["netflix"] = ("Netflix", "https://www.netflix.com/title/70143836"),
        ["disney"] = ("Disney+", "https://www.disneyplus.com/"),
        ["openai"] = ("ChatGPT", "https://chatgpt.com/"),
        ["spotify"] = ("Spotify", "https://open.spotify.com/"),
        ["telegram"] = ("Telegram", "https://api.telegram.org/"),
    };

    /// <summary>
    /// 判断是否为 mihomo 内置出站（不作为可选节点展示）。
    /// </summary>
    /// <param name="name">节点名。</param>
    /// <returns>是内置出站返回 <c>true</c>。</returns>
    private static bool IsBuiltIn(string name)
        => name is "DIRECT" or "REJECT" or "REJECT-DROP" or "PASS" or "PASS-RULE" or "COMPATIBLE";

    /// <summary>
    /// 模式的中文描述。
    /// </summary>
    /// <param name="mode">模式。</param>
    /// <returns>描述文本。</returns>
    private static string DescribeMode(string mode) => mode switch
    {
        "global" => "全局",
        "direct" => "直连",
        _ => "规则",
    };
}
