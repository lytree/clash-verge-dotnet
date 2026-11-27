using System.Text.Json.Serialization;
using ClashVerge.Core.Infrastructure;

namespace ClashVerge.Core.Models;

/// <summary>mihomo 内核版本信息（<c>GET /version</c>）。</summary>
public sealed class VersionInfo
{
    /// <summary>版本号，如 <c>v1.19.14</c>。</summary>
    public string? Version { get; set; }

    /// <summary>是否为 Meta（mihomo）内核。</summary>
    public bool Meta { get; set; }
}

/// <summary>代理延迟历史采样点。</summary>
public sealed class DelayHistory
{
    /// <summary>采样时间（Unix 秒；内核可能返回 RFC3339 字符串，由转换器统一折算）。</summary>
    [JsonConverter(typeof(EpochSecondsConverter))]
    public long Time { get; set; }

    /// <summary>延迟毫秒数（0 表示超时）。</summary>
    public int Delay { get; set; }
}

/// <summary>
/// 代理节点或代理组（<c>GET /proxies</c> 的条目）。
/// 组与节点共用同一结构：组带 <see cref="All"/> 与 <see cref="Now"/>，节点带 <see cref="History"/>。
/// </summary>
public sealed class ProxyNode
{
    /// <summary>名称。</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>类型：Selector / URLTest / Fallback / LoadBalance / Direct / Reject / 协议名等。</summary>
    public string Type { get; set; } = string.Empty;

    /// <summary>是否支持 UDP。</summary>
    public bool Udp { get; set; }

    /// <summary>延迟历史。</summary>
    public List<DelayHistory>? History { get; set; }

    /// <summary>代理组当前选中的节点名。</summary>
    public string? Now { get; set; }

    /// <summary>代理组包含的节点名列表。</summary>
    public List<string>? All { get; set; }

    /// <summary>是否在面板中隐藏。</summary>
    public bool Hidden { get; set; }

    /// <summary>图标 URL。</summary>
    public string? Icon { get; set; }

    /// <summary>是否为代理组（依据 <see cref="All"/> 判定）。</summary>
    [JsonIgnore]
    public bool IsGroup => All is { Count: > 0 };
}

/// <summary>规则条目（<c>GET /rules</c>）。</summary>
public sealed class RuleItem
{
    /// <summary>规则类型，如 DOMAIN-SUFFIX / GEOIP / MATCH。</summary>
    public string Type { get; set; } = string.Empty;

    /// <summary>规则内容。</summary>
    public string Payload { get; set; } = string.Empty;

    /// <summary>命中后使用的策略（代理组名 / DIRECT / REJECT）。</summary>
    public string Proxy { get; set; } = string.Empty;

    /// <summary>内部索引。</summary>
    public int Size { get; set; }
}

/// <summary>规则集合响应。</summary>
public sealed class RuleSnapshot
{
    /// <summary>规则列表。</summary>
    public List<RuleItem> Rules { get; set; } = [];
}

/// <summary>连接元数据。</summary>
public sealed class ConnectionMetadata
{
    /// <summary>网络类型（tcp / udp）。</summary>
    public string? Network { get; set; }

    /// <summary>连接类型（如 HTTP / HTTPS / SOCKS）。</summary>
    public string? Type { get; set; }

    /// <summary>来源地址。</summary>
    public string? SourceIP { get; set; }

    /// <summary>目标地址。</summary>
    public string? DestinationIP { get; set; }

    /// <summary>来源端口。</summary>
    public string? SourcePort { get; set; }

    /// <summary>目标端口。</summary>
    public string? DestinationPort { get; set; }

    /// <summary>目标域名。</summary>
    public string? Host { get; set; }

    /// <summary>进程名。</summary>
    public string? Process { get; set; }

    /// <summary>进程路径。</summary>
    public string? ProcessPath { get; set; }

    /// <summary>命中的规则。</summary>
    public string? Rule { get; set; }

    /// <summary>命中的规则内容。</summary>
    public string? RulePayload { get; set; }

    /// <summary>DNS 模式。</summary>
    public string? DnsMode { get; set; }
}

/// <summary>活动连接条目。</summary>
public sealed class ConnectionItem
{
    /// <summary>连接 ID。</summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>连接元数据。</summary>
    public ConnectionMetadata? Metadata { get; set; }

    /// <summary>上传字节数。</summary>
    public long Upload { get; set; }

    /// <summary>下载字节数。</summary>
    public long Download { get; set; }

    /// <summary>建立时间（RFC3339）。</summary>
    public string? Start { get; set; }

    /// <summary>代理链。</summary>
    public List<string> Chains { get; set; } = [];

    /// <summary>命中的规则。</summary>
    public string? Rule { get; set; }

    /// <summary>规则内容。</summary>
    public string? RulePayload { get; set; }
}

/// <summary>连接快照（<c>GET /connections</c>）。</summary>
public sealed class ConnectionsSnapshot
{
    /// <summary>累计下载字节。</summary>
    public long DownloadTotal { get; set; }

    /// <summary>累计上传字节。</summary>
    public long UploadTotal { get; set; }

    /// <summary>
    /// 当前连接列表。
    /// <para>
    /// 内核在退出/重载过程中会返回 <c>"connections": null</c>，而 <see cref="System.Text.Json"/> 会把显式 null
    /// 直接写进属性、绕过初始化器。这里用 setter 归一化，避免调用方（监控循环、界面）拿到 null 抛
    /// <see cref="NullReferenceException"/>。
    /// </para>
    /// </summary>
    public List<ConnectionItem> Connections
    {
        get => _connections;
        set => _connections = value ?? [];
    }

    private List<ConnectionItem> _connections = [];
}

/// <summary>实时流量采样（<c>/traffic</c> WebSocket）。</summary>
public sealed class TrafficSample
{
    /// <summary>上传速率（字节/秒）。</summary>
    public long Up { get; set; }

    /// <summary>下载速率（字节/秒）。</summary>
    public long Down { get; set; }
}

/// <summary>内核日志条目（<c>/logs</c> WebSocket）。</summary>
public sealed class LogEntry
{
    /// <summary>日志级别。</summary>
    public string Level { get; set; } = "info";

    /// <summary>日志内容。</summary>
    public string Payload { get; set; } = string.Empty;

    /// <summary>本地接收时间（HH:mm:ss）。</summary>
    public string Time { get; set; } = string.Empty;
}

/// <summary>内核运行时状态。</summary>
public sealed class CoreRuntimeState
{
    /// <summary>状态：stopped / starting / running / error / missing。</summary>
    public string Status { get; set; } = "stopped";

    /// <summary>内核版本。</summary>
    public string? Version { get; set; }

    /// <summary>附加说明（错误原因等）。</summary>
    public string? Message { get; set; }

    /// <summary>启动时间（Unix 秒）。</summary>
    public long StartedAt { get; set; }

    /// <summary>进程 ID。</summary>
    public int ProcessId { get; set; }

    /// <summary>累计上行字节（来自 connections 快照）。</summary>
    public long UploadTotal { get; set; }

    /// <summary>累计下行字节（来自 connections 快照）。</summary>
    public long DownloadTotal { get; set; }

    /// <summary>当前活动连接数（由监控服务按快照更新，供首页指标展示）。</summary>
    public int ConnectionCount { get; set; }
}

/// <summary><c>GET /proxies</c> 的响应包装。</summary>
public sealed class ProxiesPayload
{
    /// <summary>代理映射（键为名称，含代理组与节点）。</summary>
    public Dictionary<string, ProxyNode>? Proxies { get; set; }
}

/// <summary>
/// 代理/规则提供者摘要（<c>GET /providers/proxies</c> 与 <c>GET /providers/rules</c>）。
/// </summary>
/// <param name="Name">提供者名称。</param>
/// <param name="VehicleType">传输方式：HTTP / File / Inline 等。</param>
/// <param name="Type">类型或行为（代理为该提供者类型，规则为 behavior）。</param>
/// <param name="Count">代理节点数或规则条数。</param>
/// <param name="UpdatedAt">最近更新时间（内核返回的原始字符串）。</param>
public sealed record ProxyProviderInfo(
    string Name,
    string VehicleType,
    string Type,
    int Count,
    string UpdatedAt);
