namespace ClashVerge.Core.Models;

/// <summary>
/// 订阅（Profile）条目。
/// 对应 clash-verge-rev 的 <c>IProfileItem</c>，支持远程订阅与本地配置两种来源。
/// </summary>
public sealed class ProfileItem
{
    /// <summary>订阅唯一标识（时间戳型短 ID，作为文件名）。</summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>显示名称。</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>来源类型：remote（远程订阅）/ local（本地导入）。</summary>
    public string Kind { get; set; } = "remote";

    /// <summary>订阅链接（本地配置为空）。</summary>
    public string? Url { get; set; }

    /// <summary>订阅内容文件名（相对 <c>profiles/</c> 目录）。</summary>
    public string? FileName { get; set; }

    /// <summary>备注描述。</summary>
    public string? Description { get; set; }

    /// <summary>上次更新时间（Unix 秒）。</summary>
    public long UpdatedAt { get; set; }

    /// <summary>机场首页地址（由响应头 profile-web-page-url 提供）。</summary>
    public string? HomePage { get; set; }

    /// <summary>是否参与自动更新。</summary>
    public bool AutoUpdate { get; set; } = true;

    /// <summary>订阅流量与到期信息（由响应头 subscription-userinfo 解析）。</summary>
    public SubscriptionUsage? Usage { get; set; }

    /// <summary>节点数量（更新时统计）。</summary>
    public int NodeCount { get; set; }

    /// <summary>
    /// 订阅图标：单个 emoji 或短文本（如 <c>🇭🇰</c>）。
    /// 对应 clash-verge-rev 的 profile 图标，用于在列表中快速区分机场。
    /// </summary>
    public string? Icon { get; set; }
}

/// <summary>
/// 订阅用量信息。
/// </summary>
public sealed class SubscriptionUsage
{
    /// <summary>已上传字节数。</summary>
    public long Upload { get; set; }

    /// <summary>已下载字节数。</summary>
    public long Download { get; set; }

    /// <summary>总流量字节数（0 表示不限）。</summary>
    public long Total { get; set; }

    /// <summary>到期时间（Unix 秒，0 表示长期有效）。</summary>
    public long Expire { get; set; }
}
