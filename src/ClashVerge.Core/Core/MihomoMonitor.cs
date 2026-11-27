using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using ClashVerge.Core.Infrastructure;
using ClashVerge.Core.Models;
using ClashVerge.Core.Profiles;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ClashVerge.Core.Core;

/// <summary>
/// 内核事件监控后台服务：把 mihomo 的实时数据转成前端事件。
/// <para>
/// 负责四类后台任务：
/// <list type="bullet">
/// <item>订阅 <c>/traffic</c> WebSocket，推送实时上下行速率（首页折线图）；</item>
/// <item>订阅 <c>/logs</c> WebSocket，推送内核日志（日志页）；</item>
/// <item>轮询 <c>/connections</c>，推送连接列表与累计流量；</item>
/// <item>定时自动更新订阅、探测内核进程是否意外退出。</item>
/// </list>
/// </para>
/// </summary>
public sealed class MihomoMonitor : IHostedService, IAsyncDisposable
{
    private readonly VergeStore _store;
    private readonly MihomoService _mihomo;
    private readonly MihomoProcess _process;
    private readonly ClashApiClient _api;
    private readonly ProfileManager _profiles;
    private readonly ILogger<MihomoMonitor> _logger;
    private CancellationTokenSource? _cts;
    private readonly List<Task> _workers = [];

    /// <summary>
    /// 构造监控服务。
    /// </summary>
    /// <param name="store">状态仓库。</param>
    /// <param name="mihomo">内核服务。</param>
    /// <param name="process">进程封装（用于接管 stdout 日志）。</param>
    /// <param name="api">API 客户端。</param>
    /// <param name="profiles">订阅管理器。</param>
    /// <param name="logger">日志。</param>
    public MihomoMonitor(
        VergeStore store,
        MihomoService mihomo,
        MihomoProcess process,
        ClashApiClient api,
        ProfileManager profiles,
        ILogger<MihomoMonitor> logger)
    {
        _store = store;
        _mihomo = mihomo;
        _process = process;
        _api = api;
        _profiles = profiles;
        _logger = logger;
    }

    /// <summary>
    /// 启动后台监控。
    /// </summary>
    /// <param name="cancellationToken">宿主取消令牌。</param>
    /// <returns>已完成任务。</returns>
    public Task StartAsync(CancellationToken cancellationToken)
    {
        _cts = new CancellationTokenSource();
        var token = _cts.Token;

        _process.OutputReceived += OnCoreOutput;

        _workers.Add(Task.Run(() => TrafficLoopAsync(token), token));
        _workers.Add(Task.Run(() => LogLoopAsync(token), token));
        _workers.Add(Task.Run(() => ConnectionsLoopAsync(token), token));
        _workers.Add(Task.Run(() => StateLoopAsync(token), token));
        _workers.Add(Task.Run(() => AutoUpdateLoopAsync(token), token));

        _logger.LogInformation("内核监控已启动");
        return Task.CompletedTask;
    }

    /// <summary>
    /// 停止后台监控。
    /// </summary>
    /// <param name="cancellationToken">宿主取消令牌。</param>
    /// <returns>异步任务。</returns>
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        _process.OutputReceived -= OnCoreOutput;
        if (_cts is null)
        {
            return;
        }

        await _cts.CancelAsync().ConfigureAwait(false);
        try
        {
            await Task.WhenAll(_workers).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // 正常停止。
        }
        catch (Exception ex)
        {
            // 关闭路径上的异常（例如内核恰好在响应途中被终止导致解析失败）不应把宿主一起拖垮：
            // 这里只记录，不向上抛，否则 Host.StopAsync 会失败、进程以非零码退出。
            _logger.LogWarning(ex, "停止内核监控时后台循环抛出异常（已忽略）");
        }
        finally
        {
            _workers.Clear();
            _cts.Dispose();
            _cts = null;
        }
    }

    /// <summary>
    /// 释放资源。
    /// </summary>
    /// <returns>异步任务。</returns>
    public async ValueTask DisposeAsync()
    {
        await StopAsync(CancellationToken.None).ConfigureAwait(false);
    }

    /// <summary>
    /// 内核 stdout → 前端日志事件。
    /// </summary>
    /// <param name="line">输出行。</param>
    private void OnCoreOutput(string line)
    {
        var level = line.Contains("error", StringComparison.OrdinalIgnoreCase) ? "error"
            : line.Contains("warn", StringComparison.OrdinalIgnoreCase) ? "warning"
            : "info";

        _store.Publish("cv:log", new LogEntry
        {
            Level = level,
            Payload = line,
            Time = DateTime.Now.ToString("HH:mm:ss"),
        });
    }

    /// <summary>
    /// 流量 WebSocket 循环（断线自动重连）。
    /// </summary>
    /// <param name="token">取消令牌。</param>
    /// <returns>异步任务。</returns>
    private async Task TrafficLoopAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            if (_store.Core.Status != "running")
            {
                await DelayAsync(1000, token).ConfigureAwait(false);
                continue;
            }

            using var socket = new ClientWebSocket();
            try
            {
                await ConnectAsync(socket, "/traffic", token).ConfigureAwait(false);
                await ReceiveLoopAsync(socket, payload =>
                {
                    using var json = JsonDocument.Parse(payload);
                    var up = json.RootElement.TryGetProperty("up", out var u) ? u.GetInt64() : 0;
                    var down = json.RootElement.TryGetProperty("down", out var d) ? d.GetInt64() : 0;
                    _store.Publish("cv:traffic", new TrafficSample { Up = up, Down = down });
                }, token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is WebSocketException or HttpRequestException or OperationCanceledException or JsonException)
            {
                if (token.IsCancellationRequested)
                {
                    return;
                }

                _logger.LogDebug(ex, "流量 WebSocket 断开，1 秒后重连");
                await DelayAsync(1000, token).ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// 日志 WebSocket 循环。
    /// </summary>
    /// <param name="token">取消令牌。</param>
    /// <returns>异步任务。</returns>
    private async Task LogLoopAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            if (_store.Core.Status != "running")
            {
                await DelayAsync(1000, token).ConfigureAwait(false);
                continue;
            }

            using var socket = new ClientWebSocket();
            try
            {
                await ConnectAsync(socket, "/logs?level=info", token).ConfigureAwait(false);
                await ReceiveLoopAsync(socket, payload =>
                {
                    using var json = JsonDocument.Parse(payload);
                    var level = json.RootElement.TryGetProperty("type", out var t) ? t.GetString() ?? "info" : "info";
                    var message = json.RootElement.TryGetProperty("payload", out var p) ? p.GetString() ?? string.Empty : string.Empty;
                    _store.Publish("cv:log", new LogEntry
                    {
                        Level = level,
                        Payload = message,
                        Time = DateTime.Now.ToString("HH:mm:ss"),
                    });
                }, token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is WebSocketException or HttpRequestException or OperationCanceledException or JsonException)
            {
                if (token.IsCancellationRequested)
                {
                    return;
                }

                _logger.LogDebug(ex, "日志 WebSocket 断开，1 秒后重连");
                await DelayAsync(1000, token).ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// 连接列表轮询循环。
    /// </summary>
    /// <param name="token">取消令牌。</param>
    /// <returns>异步任务。</returns>
    private async Task ConnectionsLoopAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            if (_store.Core.Status == "running")
            {
                var snapshot = await _api.GetConnectionsAsync(token).ConfigureAwait(false);
                if (snapshot is not null)
                {
                    _store.Core.UploadTotal = snapshot.UploadTotal;
                    _store.Core.DownloadTotal = snapshot.DownloadTotal;
                    _store.Core.ConnectionCount = snapshot.Connections.Count;
                    _store.Publish("cv:connections", snapshot);
                }
            }

            await DelayAsync(2500, token).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 进程状态巡检：发现崩溃或状态漂移时纠正并广播。
    /// </summary>
    /// <param name="token">取消令牌。</param>
    /// <returns>异步任务。</returns>
    private async Task StateLoopAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            await DelayAsync(3000, token).ConfigureAwait(false);
            if (token.IsCancellationRequested)
            {
                return;
            }

            var running = _mihomo.IsRunning;
            var status = _store.Core.Status;
            if (running && status is "stopped" or "error")
            {
                _store.SetCoreStatus("running");
            }
            else if (!running && status == "running")
            {
                _store.SetCoreStatus("error", "内核进程已退出");
            }
        }
    }

    /// <summary>
    /// 订阅自动更新循环。
    /// </summary>
    /// <param name="token">取消令牌。</param>
    /// <returns>异步任务。</returns>
    private async Task AutoUpdateLoopAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            await DelayAsync(TimeSpan.FromMinutes(5), token).ConfigureAwait(false);
            if (token.IsCancellationRequested)
            {
                return;
            }

            var settings = _store.Settings;
            if (!settings.AutoUpdateProfiles)
            {
                continue;
            }

            var intervalSeconds = Math.Max(1, settings.ProfileUpdateIntervalHours) * 3600L;
            var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var due = _profiles.List().Any(p =>
                p.AutoUpdate
                && !string.IsNullOrWhiteSpace(p.Url)
                && now - p.UpdatedAt >= intervalSeconds);

            if (!due)
            {
                continue;
            }

            try
            {
                var updated = await _profiles.UpdateAllAsync(token).ConfigureAwait(false);
                if (updated > 0)
                {
                    _store.Publish("cv:notify", new { title = "订阅已更新", message = $"共更新 {updated} 个订阅" });
                    await _mihomo.ApplyAsync(token).ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidOperationException)
            {
                _logger.LogWarning(ex, "自动更新订阅失败");
            }
        }
    }

    /// <summary>
    /// 建立带鉴权的 WebSocket 连接。
    /// </summary>
    /// <param name="socket">WebSocket 实例。</param>
    /// <param name="path">相对路径。</param>
    /// <param name="token">取消令牌。</param>
    /// <returns>异步任务。</returns>
    private async Task ConnectAsync(ClientWebSocket socket, string path, CancellationToken token)
    {
        if (!string.IsNullOrEmpty(_api.Secret))
        {
            socket.Options.SetRequestHeader("Authorization", $"Bearer {_api.Secret}");
        }

        await socket.ConnectAsync(new Uri(_api.WebSocketBaseUrl + path), token).ConfigureAwait(false);
    }

    /// <summary>
    /// 逐条读取 WebSocket 文本消息。
    /// </summary>
    /// <param name="socket">WebSocket 实例。</param>
    /// <param name="onMessage">消息回调。</param>
    /// <param name="token">取消令牌。</param>
    /// <returns>异步任务。</returns>
    private static async Task ReceiveLoopAsync(
        ClientWebSocket socket,
        Action<string> onMessage,
        CancellationToken token)
    {
        var buffer = new byte[8192];
        var builder = new StringBuilder();
        while (!token.IsCancellationRequested && socket.State == WebSocketState.Open)
        {
            var result = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), token).ConfigureAwait(false);
            if (result.MessageType == WebSocketMessageType.Close)
            {
                return;
            }

            builder.Append(Encoding.UTF8.GetString(buffer, 0, result.Count));
            if (!result.EndOfMessage)
            {
                continue;
            }

            var payload = builder.ToString();
            builder.Clear();
            if (payload.Length > 0)
            {
                onMessage(payload);
            }
        }
    }

    /// <summary>
    /// 可取消的延时。
    /// </summary>
    /// <param name="milliseconds">毫秒。</param>
    /// <param name="token">取消令牌。</param>
    /// <returns>异步任务。</returns>
    private static Task DelayAsync(int milliseconds, CancellationToken token)
        => DelayAsync(TimeSpan.FromMilliseconds(milliseconds), token);

    /// <summary>
    /// 可取消的延时。
    /// </summary>
    /// <param name="delay">时长。</param>
    /// <param name="token">取消令牌。</param>
    /// <returns>异步任务。</returns>
    private static async Task DelayAsync(TimeSpan delay, CancellationToken token)
    {
        try
        {
            await Task.Delay(delay, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // 取消是正常路径。
        }
    }
}
