namespace ClashVerge.Core.Infrastructure;

/// <summary>
/// GitHub 资源加速镜像。
/// <para>
/// 与 clash-verge-rev 的策略一致：仅对 release 直链做前缀代理，
/// 直连失败时按顺序回退到镜像，避免单一源不可达导致内核/地理数据安装失败。
/// </para>
/// </summary>
public static class GitHubMirror
{
    /// <summary>镜像前缀（按优先级排列）。</summary>
    public static readonly string[] Prefixes =
    [
        "https://gh-proxy.com/",
        "https://ghproxy.net/",
        "https://ghfast.top/",
    ];

    /// <summary>
    /// 生成某个直链的候选下载地址：首个为原始地址，其后为各镜像代理地址。
    /// </summary>
    /// <param name="url">原始下载地址。</param>
    /// <returns>按优先级排列的候选地址。</returns>
    public static IEnumerable<string> Candidates(string url)
    {
        yield return url;

        foreach (var prefix in Prefixes)
        {
            yield return prefix + url;
        }
    }
}
