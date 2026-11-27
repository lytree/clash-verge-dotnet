using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace ClashVerge.Core.Services;

/// <summary>
/// 应用更新检查器：查询 GitHub Releases 最新正式版并与当前版本比较。
/// <para>
/// 只做「检查 + 引导到下载页」，不在运行时替换自身可执行文件
/// （进程内替换 Windows 上会触发文件占用，且缺少签名校验时风险较高）。
/// </para>
/// </summary>
public sealed class AppUpdateChecker
{
    private const string Owner = "lytree";
    private const string Repository = "clash-verge-dotnet";

    private readonly HttpClient _http;
    private readonly ILogger<AppUpdateChecker> _logger;

    /// <summary>
    /// 构造更新检查器。
    /// </summary>
    /// <param name="logger">日志。</param>
    public AppUpdateChecker(ILogger<AppUpdateChecker> logger)
    {
        _logger = logger;
        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        _http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("ClashVerge.Net", "1.0"));
        _http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
    }

    /// <summary>
    /// 检查是否有新版本。
    /// </summary>
    /// <param name="currentVersion">当前版本号。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>检查结果（网络失败时 <see cref="UpdateInfo.Available"/> 为 <c>false</c> 并带说明）。</returns>
    public async Task<UpdateInfo> CheckAsync(string currentVersion, CancellationToken cancellationToken = default)
    {
        var url = $"https://api.github.com/repos/{Owner}/{Repository}/releases/latest";
        try
        {
            using var response = await _http.GetAsync(url, cancellationToken).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                return new UpdateInfo(false, currentVersion, null, $"https://github.com/{Owner}/{Repository}/releases", null,
                    "当前仓库还没有发布版本");
            }

            if (!response.IsSuccessStatusCode)
            {
                return new UpdateInfo(false, currentVersion, null, $"https://github.com/{Owner}/{Repository}/releases", null,
                    $"GitHub 返回 HTTP {(int)response.StatusCode}");
            }

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            using var json = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
            var root = json.RootElement;

            var tag = root.TryGetProperty("tag_name", out var tagElement) ? tagElement.GetString() : null;
            var page = root.TryGetProperty("html_url", out var pageElement) ? pageElement.GetString() : null;
            var notes = root.TryGetProperty("body", out var bodyElement) ? bodyElement.GetString() : null;

            if (string.IsNullOrWhiteSpace(tag))
            {
                return new UpdateInfo(false, currentVersion, null, page, null, "发布信息缺少版本号");
            }

            var latest = Normalize(tag);
            var current = Normalize(currentVersion);
            var available = Compare(latest, current) > 0;

            return new UpdateInfo(
                available,
                currentVersion,
                tag,
                page ?? $"https://github.com/{Owner}/{Repository}/releases",
                Truncate(notes, 400),
                available ? $"发现新版本 {tag}" : "已是最新版本");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or IOException)
        {
            _logger.LogWarning(ex, "检查应用更新失败");
            return new UpdateInfo(false, currentVersion, null, $"https://github.com/{Owner}/{Repository}/releases", null,
                $"检查失败：{ex.Message}");
        }
    }

    /// <summary>
    /// 去掉版本号前缀（<c>v</c> 等），只保留数字与点。
    /// </summary>
    /// <param name="version">原始版本号。</param>
    /// <returns>规范化版本号。</returns>
    private static string Normalize(string version)
    {
        var digits = new string(version.Trim().TrimStart('v', 'V').TakeWhile(ch => char.IsDigit(ch) || ch == '.').ToArray());
        return digits.Trim('.');
    }

    /// <summary>
    /// 比较版本号（按段比较，缺失段视为 0）。
    /// </summary>
    /// <param name="left">版本 A。</param>
    /// <param name="right">版本 B。</param>
    /// <returns>A 大于 B 返回正数。</returns>
    private static int Compare(string left, string right)
    {
        var a = left.Split('.', StringSplitOptions.RemoveEmptyEntries);
        var b = right.Split('.', StringSplitOptions.RemoveEmptyEntries);
        var length = Math.Max(a.Length, b.Length);
        for (var i = 0; i < length; i++)
        {
            var va = i < a.Length && int.TryParse(a[i], out var pa) ? pa : 0;
            var vb = i < b.Length && int.TryParse(b[i], out var pb) ? pb : 0;
            if (va != vb)
            {
                return va.CompareTo(vb);
            }
        }

        return 0;
    }

    /// <summary>
    /// 截断更新说明，避免界面被超长文本撑开。
    /// </summary>
    /// <param name="text">原始文本。</param>
    /// <param name="max">最大长度。</param>
    /// <returns>截断后的文本。</returns>
    private static string? Truncate(string? text, int max)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var trimmed = text.Trim();
        return trimmed.Length <= max ? trimmed : trimmed[..max] + "…";
    }
}

/// <summary>
/// 更新检查结果。
/// </summary>
/// <param name="Available">是否有新版本。</param>
/// <param name="CurrentVersion">当前版本。</param>
/// <param name="LatestVersion">最新版本（无发布时为 <c>null</c>）。</param>
/// <param name="ReleaseUrl">发布页地址。</param>
/// <param name="Notes">更新说明摘要。</param>
/// <param name="Message">提示文本。</param>
public sealed record UpdateInfo(
    bool Available,
    string CurrentVersion,
    string? LatestVersion,
    string? ReleaseUrl,
    string? Notes,
    string? Message);
