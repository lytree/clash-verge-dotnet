using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Microsoft.Extensions.Logging;

namespace ClashVerge.Core.Services;

/// <summary>
/// 极简 WebDAV 客户端：只覆盖备份场景需要的三个动作
/// （<c>PROPFIND</c> 探测目录、<c>PUT</c> 上传、<c>GET</c> 下载）。
/// <para>
/// 与 clash-verge-rev 的 WebDAV 备份对齐：用户填写目录 URL 与 Basic 认证账号，
/// 应用把配置打包成一个 zip 放在该目录下。
/// </para>
/// </summary>
public sealed class WebDavClient
{
    private readonly ILogger<WebDavClient> _logger;
    private readonly HttpClient _http;

    /// <summary>
    /// 构造客户端。
    /// </summary>
    /// <param name="logger">日志。</param>
    public WebDavClient(ILogger<WebDavClient> logger)
    {
        _logger = logger;

        // WebDAV 服务器可能在自建网络内（NAS/局域网），不能走系统代理，否则会被内核拦走。
        _http = new HttpClient(new SocketsHttpHandler
        {
            UseProxy = false,
            AutomaticDecompression = DecompressionMethods.All,
        })
        {
            Timeout = TimeSpan.FromSeconds(60),
        };
    }

    /// <summary>
    /// 探测目录是否可访问。
    /// </summary>
    /// <param name="url">目录 URL。</param>
    /// <param name="username">用户名。</param>
    /// <param name="password">密码。</param>
    /// <returns>可访问返回 <c>true</c>；<paramref name="error"/> 给出失败原因。</returns>
    public async Task<(bool Ok, string? Error)> TestAsync(string url, string? username, string? password)
    {
        if (!TryNormalize(url, out var baseUri, out var error))
        {
            return (false, error);
        }

        try
        {
            using var request = CreateRequest(new HttpMethod("PROPFIND"), baseUri, username, password);
            request.Headers.TryAddWithoutValidation("Depth", "0");
            request.Content = new StringContent(
                "<?xml version=\"1.0\"?><d:propfind xmlns:d=\"DAV:\"><d:prop><d:resourcetype/></d:prop></d:propfind>",
                Encoding.UTF8,
                "application/xml");

            using var response = await _http.SendAsync(request).ConfigureAwait(false);
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                return (false, "认证失败，请检查用户名与密码");
            }

            if ((int)response.StatusCode >= 400 && response.StatusCode != HttpStatusCode.NotFound)
            {
                return (false, $"服务器返回 {(int)response.StatusCode}");
            }

            return (true, null);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or UriFormatException)
        {
            _logger.LogWarning(ex, "WebDAV 连接测试失败");
            return (false, $"连接失败：{ex.Message}");
        }
    }

    /// <summary>
    /// 上传文件（覆盖同名文件）。
    /// </summary>
    /// <param name="url">目录 URL。</param>
    /// <param name="fileName">文件名。</param>
    /// <param name="content">文件内容。</param>
    /// <param name="username">用户名。</param>
    /// <param name="password">密码。</param>
    /// <returns>成功返回 <c>true</c>。</returns>
    public async Task<(bool Ok, string? Error)> UploadAsync(
        string url,
        string fileName,
        byte[] content,
        string? username,
        string? password)
    {
        if (!TryNormalize(url, out var baseUri, out var error))
        {
            return (false, error);
        }

        var target = new Uri(baseUri.ToString().TrimEnd('/') + "/" + Uri.EscapeDataString(fileName));

        try
        {
            using var request = CreateRequest(HttpMethod.Put, target, username, password);
            request.Content = new ByteArrayContent(content);
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/zip");

            using var response = await _http.SendAsync(request).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return (false, $"上传失败：服务器返回 {(int)response.StatusCode}");
            }

            return (true, null);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            _logger.LogWarning(ex, "WebDAV 上传失败");
            return (false, $"上传失败：{ex.Message}");
        }
    }

    /// <summary>
    /// 下载文件。
    /// </summary>
    /// <param name="url">目录 URL。</param>
    /// <param name="fileName">文件名。</param>
    /// <param name="username">用户名。</param>
    /// <param name="password">密码。</param>
    /// <returns>文件内容；不存在或失败返回 <c>null</c>。</returns>
    public async Task<(byte[]? Content, string? Error)> DownloadAsync(
        string url,
        string fileName,
        string? username,
        string? password)
    {
        if (!TryNormalize(url, out var baseUri, out var error))
        {
            return (null, error);
        }

        var target = new Uri(baseUri.ToString().TrimEnd('/') + "/" + Uri.EscapeDataString(fileName));

        try
        {
            using var request = CreateRequest(HttpMethod.Get, target, username, password);
            using var response = await _http.SendAsync(request).ConfigureAwait(false);

            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                return (null, "云端没有备份文件");
            }

            if (!response.IsSuccessStatusCode)
            {
                return (null, $"下载失败：服务器返回 {(int)response.StatusCode}");
            }

            var bytes = await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
            return (bytes, null);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            _logger.LogWarning(ex, "WebDAV 下载失败");
            return (null, $"下载失败：{ex.Message}");
        }
    }

    /// <summary>
    /// 构造带认证头的请求。
    /// </summary>
    /// <param name="method">HTTP 方法。</param>
    /// <param name="uri">目标地址。</param>
    /// <param name="username">用户名。</param>
    /// <param name="password">密码。</param>
    /// <returns>请求对象。</returns>
    private static HttpRequestMessage CreateRequest(HttpMethod method, Uri uri, string? username, string? password)
    {
        var request = new HttpRequestMessage(method, uri);
        if (!string.IsNullOrWhiteSpace(username))
        {
            var raw = $"{username}:{password}";
            var token = Convert.ToBase64String(Encoding.UTF8.GetBytes(raw));
            request.Headers.Authorization = new AuthenticationHeaderValue("Basic", token);
        }

        return request;
    }

    /// <summary>
    /// 校验并规范化用户填写的目录 URL。
    /// </summary>
    /// <param name="url">原始 URL。</param>
    /// <param name="uri">规范化结果。</param>
    /// <param name="error">错误信息。</param>
    /// <returns>合法返回 <c>true</c>。</returns>
    private static bool TryNormalize(string url, out Uri uri, out string? error)
    {
        uri = null!;
        error = null;

        if (string.IsNullOrWhiteSpace(url))
        {
            error = "请先填写 WebDAV 地址";
            return false;
        }

        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var parsed)
            || (parsed.Scheme != Uri.UriSchemeHttp && parsed.Scheme != Uri.UriSchemeHttps))
        {
            error = "WebDAV 地址必须是 http(s) 链接";
            return false;
        }

        uri = parsed;
        return true;
    }
}
