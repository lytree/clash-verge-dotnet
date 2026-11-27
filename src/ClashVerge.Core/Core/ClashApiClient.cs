using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using ClashVerge.Core.Infrastructure;
using ClashVerge.Core.Models;
using Microsoft.Extensions.Logging;

namespace ClashVerge.Core.Core;

/// <summary>
/// mihomo 外部控制器（REST API）客户端。
/// <para>
/// 负责代理组切换、延迟测试、规则与连接查询、模式切换、配置热重载。
/// 端口与密钥每次调用时从 <see cref="VergeStore.Settings"/> 读取，
/// 因此用户在设置页修改端口后无需重建客户端。
/// </para>
/// </summary>
public sealed class ClashApiClient
{
    private readonly VergeStore _store;
    private readonly ILogger<ClashApiClient> _logger;
    private readonly HttpClient _http;

    /// <summary>
    /// 构造 API 客户端。
    /// </summary>
    /// <param name="store">状态仓库（提供端口与密钥）。</param>
    /// <param name="logger">日志。</param>
    public ClashApiClient(VergeStore store, ILogger<ClashApiClient> logger)
    {
        _store = store;
        _logger = logger;

        // 访问 127.0.0.1 的本地控制器必须绕过系统代理：
        // 系统代理一旦指向尚未启动（或已失效）的本地端口，API 请求会全部失败。
        _http = new HttpClient(new SocketsHttpHandler { UseProxy = false })
        {
            Timeout = TimeSpan.FromSeconds(15),
        };
    }

    /// <summary>当前 API 基地址。</summary>
    public string BaseUrl => $"http://127.0.0.1:{_store.Settings.ExternalControllerPort}";

    /// <summary>WebSocket 基地址（ws://...）。</summary>
    public string WebSocketBaseUrl => $"ws://127.0.0.1:{_store.Settings.ExternalControllerPort}";

    /// <summary>当前控制器密钥。</summary>
    public string Secret => _store.Settings.Secret;

    /// <summary>
    /// 探测内核是否响应 API。
    /// </summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>可用返回 <c>true</c>。</returns>
    public async Task<bool> PingAsync(CancellationToken cancellationToken = default)
        => await GetVersionAsync(cancellationToken).ConfigureAwait(false) is not null;

    /// <summary>
    /// 读取内核版本。
    /// </summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>版本信息；API 不可用返回 <c>null</c>。</returns>
    public Task<VersionInfo?> GetVersionAsync(CancellationToken cancellationToken = default)
        => SendAsync<VersionInfo>(HttpMethod.Get, "/version", null, cancellationToken);

    /// <summary>
    /// 读取全部代理与代理组。
    /// </summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>名称到代理的映射；失败返回 <c>null</c>。</returns>
    public async Task<Dictionary<string, ProxyNode>?> GetProxiesAsync(CancellationToken cancellationToken = default)
    {
        var payload = await SendAsync<ProxiesPayload>(HttpMethod.Get, "/proxies", null, cancellationToken).ConfigureAwait(false);
        return payload?.Proxies;
    }

    /// <summary>
    /// 切换代理组选中的节点。
    /// </summary>
    /// <param name="group">代理组名称。</param>
    /// <param name="proxy">节点名称。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>是否成功。</returns>
    public Task<bool> SelectProxyAsync(string group, string proxy, CancellationToken cancellationToken = default)
    {
        var body = new { name = proxy };
        return SendNoContentAsync(HttpMethod.Put, $"/proxies/{Uri.EscapeDataString(group)}", body, cancellationToken);
    }

    /// <summary>
    /// 测试单个节点延迟。
    /// </summary>
    /// <param name="name">节点名称。</param>
    /// <param name="url">测试地址。</param>
    /// <param name="timeoutMs">超时毫秒。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>延迟毫秒；失败返回 -1。</returns>
    public async Task<int> TestDelayAsync(string name, string url, int timeoutMs, CancellationToken cancellationToken = default)
    {
        var path = $"/proxies/{Uri.EscapeDataString(name)}/delay?timeout={timeoutMs}&url={Uri.EscapeDataString(url)}";
        var result = await SendAsync<DelayResult>(HttpMethod.Get, path, null, cancellationToken).ConfigureAwait(false);
        return result?.Delay ?? -1;
    }

    /// <summary>
    /// 测试代理组内全部节点延迟（mihomo 返回「节点名 → 延迟」映射）。
    /// </summary>
    /// <param name="group">代理组名称。</param>
    /// <param name="url">测试地址。</param>
    /// <param name="timeoutMs">超时毫秒。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>延迟映射；失败返回 <c>null</c>。</returns>
    public Task<Dictionary<string, int>?> TestGroupDelayAsync(
        string group,
        string url,
        int timeoutMs,
        CancellationToken cancellationToken = default)
    {
        var path = $"/group/{Uri.EscapeDataString(group)}/delay?timeout={timeoutMs}&url={Uri.EscapeDataString(url)}";
        return SendAsync<Dictionary<string, int>>(HttpMethod.Get, path, null, cancellationToken);
    }

    /// <summary>
    /// 读取规则列表。
    /// </summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>规则列表。</returns>
    public async Task<List<RuleItem>> GetRulesAsync(CancellationToken cancellationToken = default)
    {
        var snapshot = await SendAsync<RuleSnapshot>(HttpMethod.Get, "/rules", null, cancellationToken).ConfigureAwait(false);
        return snapshot?.Rules ?? [];
    }

    /// <summary>
    /// 读取代理提供者（<c>proxy-providers</c>）列表。
    /// </summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>提供者列表；失败返回空集合。</returns>
    public async Task<List<ProxyProviderInfo>> GetProxyProvidersAsync(CancellationToken cancellationToken = default)
    {
        var payload = await SendAsync<ProviderSnapshot>(HttpMethod.Get, "/providers/proxies", null, cancellationToken)
            .ConfigureAwait(false);

        if (payload?.Providers is null)
        {
            return [];
        }

        return payload.Providers
            // mihomo 会把每个代理组也作为 vehicleType=Compatible 的条目录入 /providers/proxies，
            // 这些条目与「代理组」重复，真正的 proxy-provider 是 HTTP/File/Inline 等传输方式。
            .Where(pair => !string.Equals(pair.Value.VehicleType, "Compatible", StringComparison.OrdinalIgnoreCase))
            .Select(pair => new ProxyProviderInfo(
                pair.Key,
                pair.Value.VehicleType ?? "-",
                pair.Value.Type ?? "-",
                pair.Value.Proxies?.Count ?? 0,
                DescribeTime(pair.Value.UpdatedAt)))
            .OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// 读取规则提供者（<c>rule-providers</c>）列表。
    /// </summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>提供者列表；失败返回空集合。</returns>
    public async Task<List<ProxyProviderInfo>> GetRuleProvidersAsync(CancellationToken cancellationToken = default)
    {
        var payload = await SendAsync<RuleProviderSnapshot>(HttpMethod.Get, "/providers/rules", null, cancellationToken)
            .ConfigureAwait(false);

        if (payload?.Providers is null)
        {
            return [];
        }

        return payload.Providers
            .Select(pair => new ProxyProviderInfo(
                pair.Key,
                pair.Value.VehicleType ?? "-",
                pair.Value.Behavior ?? "-",
                pair.Value.RuleCount ?? 0,
                DescribeTime(pair.Value.UpdatedAt)))
            .OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// 读取当前连接快照。
    /// </summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>连接快照；失败返回 <c>null</c>。</returns>
    public Task<ConnectionsSnapshot?> GetConnectionsAsync(CancellationToken cancellationToken = default)
        => SendAsync<ConnectionsSnapshot>(HttpMethod.Get, "/connections", null, cancellationToken);

    /// <summary>
    /// 关闭单条连接。
    /// </summary>
    /// <param name="id">连接 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>是否成功。</returns>
    public Task<bool> CloseConnectionAsync(string id, CancellationToken cancellationToken = default)
        => SendNoContentAsync(HttpMethod.Delete, $"/connections/{Uri.EscapeDataString(id)}", null, cancellationToken);

    /// <summary>
    /// 关闭全部连接。
    /// </summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>是否成功。</returns>
    public Task<bool> CloseAllConnectionsAsync(CancellationToken cancellationToken = default)
        => SendNoContentAsync(HttpMethod.Delete, "/connections", null, cancellationToken);

    /// <summary>
    /// 切换内核代理模式。
    /// </summary>
    /// <param name="mode">rule / global / direct。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>是否成功。</returns>
    public Task<bool> SetModeAsync(string mode, CancellationToken cancellationToken = default)
        => SendNoContentAsync(HttpMethod.Patch, "/configs", new { mode }, cancellationToken);

    /// <summary>
    /// 热重载配置文件（<c>PUT /configs?force=true</c>）。
    /// </summary>
    /// <param name="configPath">配置文件绝对路径。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>是否成功。</returns>
    public Task<bool> ReloadConfigAsync(string configPath, CancellationToken cancellationToken = default)
        => SendNoContentAsync(HttpMethod.Put, "/configs?force=true", new { path = configPath }, cancellationToken);

    /// <summary>
    /// 发起请求并反序列化响应体。
    /// </summary>
    /// <typeparam name="T">响应类型。</typeparam>
    /// <param name="method">HTTP 方法。</param>
    /// <param name="path">相对路径。</param>
    /// <param name="body">请求体（可为空）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>反序列化结果；失败返回 <c>default</c>。</returns>
    private async Task<T?> SendAsync<T>(
        HttpMethod method,
        string path,
        object? body,
        CancellationToken cancellationToken)
    {
        try
        {
            using var request = CreateRequest(method, path, body);
            using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                _logger.LogDebug("API {Method} {Path} 返回 {Code}", method, path, (int)response.StatusCode);
                return default;
            }

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            return await JsonSerializer.DeserializeAsync<T>(stream, JsonStore.Options, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (JsonException ex)
        {
            // 反序列化失败往往意味着内核返回的结构与模型不符，
            // 这类问题必须可见，否则界面上只会表现为「空列表」。
            _logger.LogWarning(ex, "API 响应解析失败：{Method} {Path}", method, path);
            return default;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
        {
            _logger.LogDebug(ex, "API 调用失败：{Method} {Path}", method, path);
            return default;
        }
    }

    /// <summary>
    /// 发起请求并只关心是否成功。
    /// </summary>
    /// <param name="method">HTTP 方法。</param>
    /// <param name="path">相对路径。</param>
    /// <param name="body">请求体。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>成功返回 <c>true</c>。</returns>
    private async Task<bool> SendNoContentAsync(
        HttpMethod method,
        string path,
        object? body,
        CancellationToken cancellationToken)
    {
        try
        {
            using var request = CreateRequest(method, path, body);
            using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.NoContent || response.IsSuccessStatusCode)
            {
                return true;
            }

            var text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            _logger.LogDebug("API {Method} {Path} 失败 {Code}：{Text}", method, path, (int)response.StatusCode, text);
            return false;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
        {
            _logger.LogDebug(ex, "API 调用失败：{Method} {Path}", method, path);
            return false;
        }
    }

    /// <summary>
    /// 构造带鉴权头的请求。
    /// </summary>
    /// <param name="method">HTTP 方法。</param>
    /// <param name="path">相对路径。</param>
    /// <param name="body">请求体对象（序列化为 JSON）。</param>
    /// <returns>请求消息。</returns>
    private HttpRequestMessage CreateRequest(HttpMethod method, string path, object? body)
    {
        var request = new HttpRequestMessage(method, BaseUrl + path);
        if (!string.IsNullOrEmpty(Secret))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Secret);
        }

        if (body is not null)
        {
            var json = JsonSerializer.Serialize(body, JsonStore.Options);
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        }

        return request;
    }

    /// <summary>延迟测试响应。</summary>
    private sealed class DelayResult
    {
        /// <summary>延迟毫秒。</summary>
        public int Delay { get; set; }
    }

    /// <summary><c>GET /providers/proxies</c> 的响应包装。</summary>
    private sealed class ProviderSnapshot
    {
        /// <summary>提供者映射。</summary>
        public Dictionary<string, ProviderEntry>? Providers { get; set; }
    }

    /// <summary><c>GET /providers/rules</c> 的响应包装。</summary>
    private sealed class RuleProviderSnapshot
    {
        /// <summary>提供者映射。</summary>
        public Dictionary<string, RuleProviderEntry>? Providers { get; set; }
    }

    /// <summary>代理提供者条目。</summary>
    private sealed class ProviderEntry
    {
        /// <summary>提供者类型。</summary>
        public string? Type { get; set; }

        /// <summary>传输方式。</summary>
        public string? VehicleType { get; set; }

        /// <summary>包含的节点。</summary>
        public List<ProxyNode>? Proxies { get; set; }

        /// <summary>更新时间（内核可能返回字符串或 Unix 秒）。</summary>
        public JsonElement? UpdatedAt { get; set; }
    }

    /// <summary>规则提供者条目。</summary>
    private sealed class RuleProviderEntry
    {
        /// <summary>行为类型（domain / ipcidr / classical）。</summary>
        public string? Behavior { get; set; }

        /// <summary>传输方式。</summary>
        public string? VehicleType { get; set; }

        /// <summary>规则条数。</summary>
        public int? RuleCount { get; set; }

        /// <summary>更新时间。</summary>
        public JsonElement? UpdatedAt { get; set; }
    }

    /// <summary>
    /// 把 <c>updatedAt</c> 字段的两种可能表示（RFC3339 字符串 / Unix 秒）统一成字符串。
    /// </summary>
    /// <param name="element">原始 JSON 元素。</param>
    /// <returns>可直接展示的时间文本。</returns>
    private static string DescribeTime(JsonElement? element)
    {
        if (element is null)
        {
            return string.Empty;
        }

        var value = element.Value;
        switch (value.ValueKind)
        {
            case JsonValueKind.String:
                var text = value.GetString() ?? string.Empty;
                // 内核在「内联/分组」场景会返回零值时间，界面上显示为 - 更直观。
                return text.StartsWith("0001-01-01", StringComparison.Ordinal) ? string.Empty : text;

            case JsonValueKind.Number when value.TryGetInt64(out var seconds) && seconds > 0:
                return DateTimeOffset.FromUnixTimeSeconds(seconds).LocalDateTime.ToString("yyyy-MM-dd HH:mm:ss");

            default:
                return string.Empty;
        }
    }
}
