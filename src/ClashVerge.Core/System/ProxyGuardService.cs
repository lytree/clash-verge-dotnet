using ClashVerge.Core.Models;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ClashVerge.Core.SystemIntegration;

/// <summary>
/// 系统代理守卫（Proxy Guard）。
/// <para>
/// 当「系统代理」开启时，第三方软件（安全软件、其他代理客户端、系统优化工具）
/// 可能把 WinINet 代理设置改回直连或改成它们的端口，导致流量不经内核。
/// 本服务按固定间隔校验 <see cref="SystemProxyService.MatchesDesired"/>，
/// 一旦发现被改写即重新写回，并通过 <c>cv:guard</c> 事件通知界面。
/// </para>
/// </summary>
public sealed class ProxyGuardService : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(8);

    private readonly SystemProxyService _systemProxy;
    private readonly VergeStore _store;
    private readonly ILogger<ProxyGuardService> _logger;

    private int _repairCount;
    private long _lastRepairUnix;

    /// <summary>
    /// 构造守卫服务。
    /// </summary>
    /// <param name="systemProxy">系统代理服务。</param>
    /// <param name="store">状态仓库。</param>
    /// <param name="logger">日志。</param>
    public ProxyGuardService(SystemProxyService systemProxy, VergeStore store, ILogger<ProxyGuardService> logger)
    {
        _systemProxy = systemProxy;
        _store = store;
        _logger = logger;
    }

    /// <summary>累计修复次数。</summary>
    public int RepairCount => Volatile.Read(ref _repairCount);

    /// <summary>最近一次修复时间（Unix 秒，0 表示从未修复）。</summary>
    public long LastRepairUnix => Interlocked.Read(ref _lastRepairUnix);

    /// <summary>
    /// 后台循环：每 8 秒校验一次系统代理状态。
    /// </summary>
    /// <param name="stoppingToken">停止令牌。</param>
    /// <returns>异步任务。</returns>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                CheckAndRepair();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException
                or System.ComponentModel.Win32Exception)
            {
                _logger.LogDebug(ex, "系统代理守卫校验失败");
            }

            try
            {
                await Task.Delay(Interval, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    /// <summary>
    /// 立即执行一次校验（供界面上的「立即检查」调用）。
    /// </summary>
    /// <returns>本次是否执行了修复。</returns>
    public bool CheckAndRepair()
    {
        var settings = _store.Settings;

        // 守卫只在本应用开启了系统代理、且用户打开守卫开关时工作，
        // 否则会与「用户故意关闭系统代理」或登录其他代理客户端的行为冲突。
        if (!settings.EnableSystemProxy || !settings.EnableProxyGuard)
        {
            return false;
        }

        if (_systemProxy.MatchesDesired())
        {
            return false;
        }

        _logger.LogInformation("检测到系统代理被改写，正在恢复为 127.0.0.1:{Port}", settings.MixedPort);
        var ok = _systemProxy.Set(true, "127.0.0.1", settings.MixedPort);

        if (ok)
        {
            Interlocked.Increment(ref _repairCount);
            Interlocked.Exchange(ref _lastRepairUnix, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            _store.Publish("cv:guard", new { repaired = true, count = RepairCount, lastRepair = LastRepairUnix });
        }
        else
        {
            _logger.LogWarning("系统代理恢复失败，可能缺少权限");
        }

        return ok;
    }
}
