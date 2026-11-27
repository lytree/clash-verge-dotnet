using ClashVerge.Core.Core;
using ClashVerge.Core.Models;

namespace ClashVerge.App.Services;

/// <summary>操作结果（前后端统一返回结构，避免异常跨 IPC 传播）。</summary>
/// <param name="Ok">是否成功。</param>
/// <param name="Message">附加说明。</param>
public sealed record OperationResult(bool Ok, string? Message = null)
{
    /// <summary>构造成功结果。</summary>
    /// <param name="message">提示文本。</param>
    /// <returns>结果。</returns>
    public static OperationResult Success(string? message = null) => new(true, message);

    /// <summary>构造失败结果。</summary>
    /// <param name="message">错误原因。</param>
    /// <returns>结果。</returns>
    public static OperationResult Fail(string message) => new(false, message);
}

/// <summary>应用信息。</summary>
/// <param name="Name">应用名称。</param>
/// <param name="Version">版本号。</param>
/// <param name="Runtime">.NET 运行时版本。</param>
/// <param name="Os">操作系统描述。</param>
/// <param name="Arch">进程架构。</param>
public sealed record AppInfoDto(string Name, string Version, string Runtime, string Os, string Arch);

/// <summary>数据目录。</summary>
/// <param name="Data">数据根目录。</param>
/// <param name="Profiles">订阅目录。</param>
/// <param name="Logs">日志目录。</param>
/// <param name="Core">内核目录。</param>
public sealed record PathsDto(string Data, string Profiles, string Logs, string Core);

/// <summary>启动引导数据：一次调用返回首页所需的全部状态。</summary>
/// <param name="Core">内核状态。</param>
/// <param name="Settings">应用设置。</param>
/// <param name="Profiles">订阅列表。</param>
/// <param name="CurrentProfileId">当前订阅 ID。</param>
/// <param name="SystemProxyEnabled">系统代理是否开启。</param>
/// <param name="AutoLaunchEnabled">开机自启是否开启。</param>
/// <param name="Info">应用信息。</param>
/// <param name="Paths">数据目录。</param>
public sealed record BootstrapDto(
    CoreStatusDto Core,
    VergeSettings Settings,
    List<ProfileItem> Profiles,
    string? CurrentProfileId,
    bool SystemProxyEnabled,
    bool AutoLaunchEnabled,
    AppInfoDto Info,
    PathsDto Paths);

/// <summary>代理组（用于前端渲染分组与节点）。</summary>
/// <param name="Name">组名。</param>
/// <param name="Type">组类型。</param>
/// <param name="Now">当前选中节点。</param>
/// <param name="Nodes">组内节点名。</param>
/// <param name="Icon">图标地址。</param>
public sealed record ProxyGroupDto(string Name, string Type, string? Now, List<string> Nodes, string? Icon);

/// <summary>代理快照。</summary>
/// <param name="Groups">代理组列表。</param>
/// <param name="Nodes">全部节点（含延迟历史）。</param>
public sealed record ProxySnapshotDto(List<ProxyGroupDto> Groups, List<ProxyNode> Nodes);

/// <summary>系统集成状态。</summary>
/// <param name="SystemProxy">系统代理开关。</param>
/// <param name="AutoLaunch">开机自启开关。</param>
/// <param name="Tun">TUN 开关。</param>
/// <param name="Mode">代理模式。</param>
/// <param name="MixedPort">混合端口。</param>
/// <param name="ControllerPort">控制器端口。</param>
public sealed record SystemStateDto(
    bool SystemProxy,
    bool AutoLaunch,
    bool Tun,
    string Mode,
    int MixedPort,
    int ControllerPort);

/// <summary>
/// 系统代理守卫状态。
/// </summary>
/// <param name="Enabled">守卫开关是否打开。</param>
/// <param name="Active">是否正在生效（需同时开启系统代理）。</param>
/// <param name="RepairCount">累计修复次数。</param>
/// <param name="LastRepair">最近修复时间（Unix 秒，0 表示从未修复）。</param>
/// <param name="Bypass">当前生效的绕过列表。</param>
public sealed record ProxyGuardStateDto(
    bool Enabled,
    bool Active,
    int RepairCount,
    long LastRepair,
    string Bypass);

/// <summary>
/// 代理/规则提供者汇总。
/// </summary>
/// <param name="Proxies">代理提供者（proxy-providers）。</param>
/// <param name="Rules">规则提供者（rule-providers）。</param>
public sealed record ProviderSnapshotDto(
    IReadOnlyList<ClashVerge.Core.Models.ProxyProviderInfo> Proxies,
    IReadOnlyList<ClashVerge.Core.Models.ProxyProviderInfo> Rules);

/// <summary>
/// <c>clash://</c> 协议注册状态。
/// </summary>
/// <param name="Registered">是否已由本应用注册。</param>
/// <param name="OccupiedByOther">是否被其它程序占用。</param>
/// <param name="Owner">当前注册的命令行（未注册为 <c>null</c>）。</param>
public sealed record DeepLinkStateDto(bool Registered, bool OccupiedByOther, string? Owner);

/// <summary>
/// 内核运行时指标。
/// </summary>
/// <param name="MemoryInUse">内核驻留内存（字节）。</param>
/// <param name="MemoryLimit">系统内存上限（字节，0 表示未设置）。</param>
/// <param name="Connections">当前活动连接数。</param>
public sealed record RuntimeStatsDto(long MemoryInUse, long MemoryLimit, int Connections);

/// <summary>
/// 链路下载测速结果。
/// </summary>
/// <param name="Ok">是否成功取到数据。</param>
/// <param name="BytesPerSecond">平均速率（字节/秒）。</param>
/// <param name="BytesRead">实际读取字节数。</param>
/// <param name="ElapsedMs">耗时（毫秒）。</param>
/// <param name="Message">失败原因或提示。</param>
public sealed record SpeedTestDto(
    bool Ok,
    double BytesPerSecond,
    long BytesRead,
    int ElapsedMs,
    string? Message);

/// <summary>
/// 服务可达性检测结果。
/// </summary>
/// <param name="Service">服务标识。</param>
/// <param name="Name">展示名。</param>
/// <param name="Group">使用的代理组。</param>
/// <param name="Node">实际测试的节点（该组当前选中）。</param>
/// <param name="Delay">延迟毫秒（-1 表示不可达）。</param>
public sealed record ServiceProbeDto(
    string Service,
    string Name,
    string Group,
    string? Node,
    int Delay);
