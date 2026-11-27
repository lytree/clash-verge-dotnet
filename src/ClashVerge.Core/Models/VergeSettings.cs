namespace ClashVerge.Core.Models;

/// <summary>
/// 应用设置（持久化到 <c>verge.json</c>）。
/// 对应 clash-verge-rev 的 <c>IVerge</c> 配置结构，字段按本项目实际能力裁剪。
/// </summary>
public sealed class VergeSettings
{
    /// <summary>当前生效的订阅 ID。</summary>
    public string? CurrentProfileId { get; set; }

    /// <summary>内核代理模式：rule（规则）/ global（全局）/ direct（直连）。</summary>
    public string ClashMode { get; set; } = "rule";

    /// <summary>HTTP/SOCKS 混合代理端口。</summary>
    public int MixedPort { get; set; } = 7897;

    /// <summary>Mihomo 外部控制器（REST/WS API）端口。</summary>
    public int ExternalControllerPort { get; set; } = 9097;

    /// <summary>外部控制器密钥（首次启动自动生成）。</summary>
    public string Secret { get; set; } = string.Empty;

    /// <summary>是否允许局域网连接。</summary>
    public bool AllowLan { get; set; }

    /// <summary>是否启用 IPv6。</summary>
    public bool EnableIpv6 { get; set; }

    /// <summary>内核日志级别：silent / error / warning / info / debug。</summary>
    public string LogLevel { get; set; } = "info";

    /// <summary>是否启用系统代理。</summary>
    public bool EnableSystemProxy { get; set; }

    /// <summary>
    /// 系统代理守卫：启用后每隔数秒校验系统代理仍指向本机混合端口，
    /// 被其他程序改写时自动恢复（对应 clash-verge-rev 的 Proxy Guard）。
    /// </summary>
    public bool EnableProxyGuard { get; set; } = true;

    /// <summary>
    /// 系统代理绕过列表（Windows <c>ProxyOverride</c> / GSettings <c>ignore-hosts</c> 语义）。
    /// 为空时使用内置默认值（保留局域网与 localhost）。
    /// </summary>
    public string ProxyBypass { get; set; } = string.Empty;

    /// <summary>是否启用 TUN（虚拟网卡）模式。</summary>
    public bool EnableTun { get; set; }

    /// <summary>TUN 协议栈：mixed / gvisor / system。</summary>
    public string TunStack { get; set; } = "mixed";

    /// <summary>是否启用增强 DNS（fake-ip）。</summary>
    public bool EnableDns { get; set; } = true;

    /// <summary>DNS 主服务器列表。</summary>
    public List<string> DnsNameserver { get; set; } = ["https://doh.pub/dns-query", "https://dns.alidns.com/dns-query"];

    /// <summary>DNS 回落服务器列表。</summary>
    public List<string> DnsFallback { get; set; } = ["https://1.1.1.1/dns-query", "https://dns.google/dns-query"];

    /// <summary>延迟测试地址。</summary>
    public string DelayTestUrl { get; set; } = "https://www.gstatic.com/generate_204";

    /// <summary>延迟测试超时（毫秒）。</summary>
    public int DelayTestTimeoutMs { get; set; } = 5000;

    /// <summary>启动应用时自动启动内核。</summary>
    public bool AutoStartCore { get; set; } = true;

    /// <summary>开机自启。</summary>
    public bool EnableAutoLaunch { get; set; }

    /// <summary>静默启动（不显示主窗口）。</summary>
    public bool SilentStart { get; set; }

    /// <summary>是否显示系统托盘图标。</summary>
    public bool EnableTray { get; set; } = true;

    /// <summary>关闭主窗口时最小化到托盘而不是退出。</summary>
    public bool CloseToTray { get; set; } = true;

    /// <summary>是否开启订阅自动更新。</summary>
    public bool AutoUpdateProfiles { get; set; } = true;

    /// <summary>订阅自动更新间隔（小时）。</summary>
    public int ProfileUpdateIntervalHours { get; set; } = 24;

    /// <summary>订阅下载使用的 User-Agent。</summary>
    public string SubscriptionUserAgent { get; set; } = "clash-verge/v2.4.3";

    /// <summary>内核更新通道：latest（稳定）/ alpha（预览）。</summary>
    public string CoreChannel { get; set; } = "latest";

    /// <summary>代理页节点排序方式：default（内核顺序）/ delay（按延迟）/ name（按名称）。</summary>
    public string NodeSortMode { get; set; } = "default";

    /// <summary>
    /// 内核进程查找模式：off / strict / always。
    /// 开启后连接列表可显示发起连接的进程名，进程类规则也可生效，代价是额外的系统调用开销。
    /// </summary>
    public string FindProcessMode { get; set; } = "off";

    /// <summary>代理页是否隐藏延迟超时的节点。</summary>
    public bool HideUnavailableNodes { get; set; }

    /// <summary>节点下载测速使用的地址。</summary>
    public string SpeedTestUrl { get; set; } = "https://speed.cloudflare.com/__down?bytes=10000000";

    /// <summary>
    /// 是否启用订阅 Script（<c>profiles/&lt;id&gt;.js</c>）改写配置。
    /// 关闭后脚本文件保留但不参与配置合成。
    /// </summary>
    public bool EnableScript { get; set; } = true;

    /// <summary>
    /// Enhanced 模式：自动注入局域网直连规则，并在订阅没有任何分流规则时
    /// 创建「🚀 节点选择」组并把 MATCH 指向它。
    /// </summary>
    public bool EnableEnhancedMode { get; set; }

    /// <summary>界面主色（十六进制，如 <c>#3b82f6</c>）。</summary>
    public string AccentColor { get; set; } = "#3b82f6";

    /// <summary>自定义 CSS（追加到界面样式末尾，可用于微调主题）。</summary>
    public string CustomCss { get; set; } = string.Empty;

    /// <summary>托盘图标是否随代理模式/内核状态变色。</summary>
    public bool TrayIconDynamic { get; set; } = true;

    /// <summary>启动时注册 <c>clash://</c> 深链协议。</summary>
    public bool EnableDeepLink { get; set; } = true;

    /// <summary>WebDAV 备份地址（目录 URL）。</summary>
    public string WebDavUrl { get; set; } = string.Empty;

    /// <summary>WebDAV 用户名（Basic 认证）。</summary>
    public string WebDavUsername { get; set; } = string.Empty;

    /// <summary>WebDAV 密码（Basic 认证，明文保存于 verge.json）。</summary>
    public string WebDavPassword { get; set; } = string.Empty;

    /// <summary>界面主题：light / dark / system。</summary>
    public string Theme { get; set; } = "light";

    /// <summary>界面语言：zh / en。</summary>
    public string Language { get; set; } = "zh";

    /// <summary>主窗口宽度。</summary>
    public int WindowWidth { get; set; } = 1040;

    /// <summary>主窗口高度。</summary>
    public int WindowHeight { get; set; } = 720;

    /// <summary>
    /// 补全缺省值（用于读取旧版本设置文件后的一致性修正）。
    /// </summary>
    public void Normalize()
    {
        if (string.IsNullOrWhiteSpace(Secret))
        {
            Secret = Guid.NewGuid().ToString("N")[..16];
        }

        if (MixedPort is < 1 or > 65535)
        {
            MixedPort = 7897;
        }

        if (ExternalControllerPort is < 1 or > 65535)
        {
            ExternalControllerPort = 9097;
        }

        if (ClashMode is not ("rule" or "global" or "direct"))
        {
            ClashMode = "rule";
        }

        if (ProfileUpdateIntervalHours < 1)
        {
            ProfileUpdateIntervalHours = 24;
        }

        DnsNameserver ??= [];
        DnsFallback ??= [];

        if (NodeSortMode is not ("default" or "delay" or "name"))
        {
            NodeSortMode = "default";
        }

        if (FindProcessMode is not ("off" or "strict" or "always"))
        {
            FindProcessMode = "off";
        }

        if (string.IsNullOrWhiteSpace(SpeedTestUrl))
        {
            SpeedTestUrl = "https://speed.cloudflare.com/__down?bytes=10000000";
        }

        ProxyBypass ??= string.Empty;
        WebDavUrl ??= string.Empty;
        WebDavUsername ??= string.Empty;
        WebDavPassword ??= string.Empty;
        CustomCss ??= string.Empty;

        if (string.IsNullOrWhiteSpace(AccentColor) || !IsHexColor(AccentColor))
        {
            AccentColor = "#3b82f6";
        }
    }

    /// <summary>
    /// 判断文本是否为 <c>#RRGGBB</c> 形式的主色。
    /// </summary>
    /// <param name="value">待校验文本。</param>
    /// <returns>合法返回 <c>true</c>。</returns>
    private static bool IsHexColor(string value)
    {
        var text = value.Trim();
        return text.Length == 7
               && text[0] == '#'
               && text.Skip(1).All(Uri.IsHexDigit);
    }
}
