using System.Diagnostics;
using ClashVerge.Core;
using ClashVerge.Core.Core;
using ClashVerge.Core.Infrastructure;
using ClashVerge.Core.Models;
using ClashVerge.Core.Services;
using ClashVerge.Core.SystemIntegration;
using Microsoft.Extensions.Logging;
using Wails.Net.Application.Bindings;

namespace ClashVerge.App.Services;

/// <summary>
/// 系统集成与设置绑定服务：应用设置读写、系统代理 / TUN / 自启开关、目录打开与日志清理。
/// </summary>
public sealed class SystemService
{
    private readonly VergeStore _store;
    private readonly MihomoService _mihomo;
    private readonly SystemProxyService _systemProxy;
    private readonly ProxyGuardService _guard;
    private readonly AutostartService _autostart;
    private readonly AppPaths _paths;
    private readonly ClashApiClient _api;
    private readonly AppUpdateChecker _updates;
    private readonly DeepLinkService _deepLink;
    private readonly ILogger<SystemService> _logger;

    /// <summary>
    /// 构造系统服务。
    /// </summary>
    /// <param name="store">状态仓库。</param>
    /// <param name="mihomo">内核服务。</param>
    /// <param name="systemProxy">系统代理服务。</param>
    /// <param name="guard">系统代理守卫。</param>
    /// <param name="autostart">自启服务。</param>
    /// <param name="paths">目录布局。</param>
    /// <param name="api">API 客户端。</param>
    /// <param name="updates">应用更新检查器。</param>
    /// <param name="deepLink">深链服务。</param>
    /// <param name="logger">日志。</param>
    public SystemService(
        VergeStore store,
        MihomoService mihomo,
        SystemProxyService systemProxy,
        ProxyGuardService guard,
        AutostartService autostart,
        AppPaths paths,
        ClashApiClient api,
        AppUpdateChecker updates,
        DeepLinkService deepLink,
        ILogger<SystemService> logger)
    {
        _store = store;
        _mihomo = mihomo;
        _systemProxy = systemProxy;
        _guard = guard;
        _autostart = autostart;
        _paths = paths;
        _api = api;
        _updates = updates;
        _deepLink = deepLink;
        _logger = logger;
    }

    /// <summary>
    /// 读取当前设置。
    /// </summary>
    /// <returns>设置对象。</returns>
    [Binding]
    public VergeSettings GetSettings() => _store.Settings;

    /// <summary>
    /// 读取系统集成状态。
    /// </summary>
    /// <returns>状态。</returns>
    [Binding]
    public SystemStateDto GetState() => new(
        _systemProxy.IsEnabled(),
        _autostart.IsEnabled(),
        _store.Settings.EnableTun,
        _store.Settings.ClashMode,
        _store.Settings.MixedPort,
        _store.Settings.ExternalControllerPort);

    /// <summary>
    /// 读取内核运行时指标（内存占用与活动连接数）。
    /// </summary>
    /// <returns>指标快照；内核未运行时各项为 0。</returns>
    [Binding]
    public Task<RuntimeStatsDto> GetRuntimeStatsAsync()
    {
        if (!_mihomo.IsRunning)
        {
            return Task.FromResult(new RuntimeStatsDto(0, 0, 0));
        }

        long memory = 0;
        try
        {
            // 直接读内核进程的工作集：mihomo 的 /memory 端点会先触发一次 GC，
            // 实测在该版本上响应很慢（>8s），不适合作为界面轮询来源。
            using var process = Process.GetProcessById(_store.Core.ProcessId);
            memory = process.WorkingSet64;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            memory = 0;
        }

        return Task.FromResult(new RuntimeStatsDto(memory, 0, _store.Core.ConnectionCount));
    }

    /// <summary>
    /// 检查应用是否有新版本。
    /// </summary>
    /// <returns>检查结果。</returns>
    [Binding]
    public Task<UpdateInfo> CheckUpdateAsync()
    {
        var version = typeof(SystemService).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";
        return _updates.CheckAsync(version);
    }

    /// <summary>
    /// 用系统默认浏览器打开链接（仅允许 http/https）。
    /// </summary>
    /// <param name="url">目标地址。</param>
    /// <returns>操作结果。</returns>
    [Binding]
    public OperationResult OpenUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return OperationResult.Fail("只允许打开 http/https 链接");
        }

        try
        {
            Process.Start(new ProcessStartInfo(uri.ToString()) { UseShellExecute = true });
            return OperationResult.Success();
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            _logger.LogWarning(ex, "打开链接失败：{Url}", url);
            return OperationResult.Fail($"打开链接失败：{ex.Message}");
        }
    }

    /// <summary>
    /// 开关 <c>clash://</c> 协议注册。
    /// </summary>
    /// <param name="enable">是否启用。</param>
    /// <returns>操作结果。</returns>
    [Binding]
    public OperationResult SetDeepLink(bool enable)
    {
        var result = enable ? _deepLink.Register() : _deepLink.Unregister();
        if (!result.Ok)
        {
            return result;
        }

        PersistDeepLinkSetting(enable);
        return result;
    }

    /// <summary>
    /// 强制注册 <c>clash://</c>（覆盖其它程序已占用的协议）。
    /// </summary>
    /// <returns>操作结果。</returns>
    [Binding]
    public OperationResult SetDeepLinkForce()
    {
        var result = _deepLink.Register(true);
        if (result.Ok)
        {
            PersistDeepLinkSetting(true);
        }

        return result;
    }

    /// <summary>
    /// 持久化深链开关。
    /// </summary>
    /// <param name="enable">是否启用。</param>
    private void PersistDeepLinkSetting(bool enable)
    {
        _store.Settings.EnableDeepLink = enable;
        _store.SaveSettings();
        _store.Publish("cv:settings", _store.Settings);
    }

    /// <summary>
    /// 查询 <c>clash://</c> 协议是否已注册。
    /// </summary>
    /// <returns>已注册返回 <c>true</c>。</returns>
    [Binding]
    public DeepLinkStateDto GetDeepLinkState() => _deepLink.GetState();

    /// <summary>
    /// 保存设置（按变更内容决定热重载或重启内核）。
    /// </summary>
    /// <param name="settings">新设置。</param>
    /// <returns>操作结果。</returns>
    [Binding]
    public async Task<OperationResult> SaveSettingsAsync(VergeSettings settings)
    {
        if (settings is null)
        {
            return OperationResult.Fail("设置内容为空");
        }

        var old = _store.Settings;
        var restartNeeded = RequiresRestart(old, settings);
        var reloadNeeded = old.EnableScript != settings.EnableScript
                           || old.EnableEnhancedMode != settings.EnableEnhancedMode;
        var modeChanged = !string.Equals(old.ClashMode, settings.ClashMode, StringComparison.Ordinal);

        _store.ReplaceSettings(settings);

        if (old.EnableAutoLaunch != settings.EnableAutoLaunch)
        {
            _autostart.Set(settings.EnableAutoLaunch);
        }

        if (settings.EnableSystemProxy && (old.MixedPort != settings.MixedPort || !_systemProxy.IsEnabled()))
        {
            _systemProxy.Set(true, "127.0.0.1", settings.MixedPort);
        }
        else if (!settings.EnableSystemProxy && _systemProxy.IsEnabled())
        {
            _systemProxy.Set(false, "127.0.0.1", settings.MixedPort);
        }

        if (modeChanged && _mihomo.IsRunning)
        {
            await _api.SetModeAsync(settings.ClashMode).ConfigureAwait(false);
        }

        if (_mihomo.IsRunning && restartNeeded)
        {
            await _mihomo.RestartAsync().ConfigureAwait(false);
        }
        else if (_mihomo.IsRunning && reloadNeeded)
        {
            // 脚本 / Enhanced 开关只影响配置合成，热重载即可生效。
            await _mihomo.ApplyAsync().ConfigureAwait(false);
        }
        else if (restartNeeded || reloadNeeded)
        {
            // 未运行也要刷新配置，保证下次启动使用最新设置。
            _mihomo.WriteRuntimeConfig();
        }

        _store.Publish("cv:settings", _store.Settings);
        return OperationResult.Success("设置已保存");
    }

    /// <summary>
    /// 开关系统代理。
    /// </summary>
    /// <param name="enable">是否开启。</param>
    /// <returns>操作结果。</returns>
    [Binding]
    public OperationResult SetSystemProxy(bool enable)
    {
        var settings = _store.Settings;
        var ok = _systemProxy.Set(enable, "127.0.0.1", settings.MixedPort);
        if (!ok)
        {
            return OperationResult.Fail(enable ? "开启系统代理失败（可能需要管理员权限）" : "关闭系统代理失败");
        }

        settings.EnableSystemProxy = enable;
        _store.SaveSettings();
        _store.Publish("cv:settings", settings);
        return OperationResult.Success(enable ? "系统代理已开启" : "系统代理已关闭");
    }

    /// <summary>
    /// 读取系统代理守卫状态。
    /// </summary>
    /// <returns>守卫状态。</returns>
    [Binding]
    public ProxyGuardStateDto GetGuardState()
    {
        var settings = _store.Settings;
        return new ProxyGuardStateDto(
            settings.EnableProxyGuard,
            settings.EnableProxyGuard && settings.EnableSystemProxy,
            _guard.RepairCount,
            _guard.LastRepairUnix,
            _systemProxy.EffectiveBypass);
    }

    /// <summary>
    /// 开关系统代理守卫。
    /// </summary>
    /// <param name="enable">是否启用。</param>
    /// <returns>操作结果。</returns>
    [Binding]
    public OperationResult SetProxyGuard(bool enable)
    {
        _store.Settings.EnableProxyGuard = enable;
        _store.SaveSettings();
        _store.Publish("cv:settings", _store.Settings);
        return OperationResult.Success(enable ? "代理守卫已开启" : "代理守卫已关闭");
    }

    /// <summary>
    /// 立即执行一次代理守卫校验。
    /// </summary>
    /// <returns>操作结果（含本次是否修复）。</returns>
    [Binding]
    public OperationResult CheckProxyGuard()
    {
        if (!_store.Settings.EnableSystemProxy)
        {
            return OperationResult.Fail("系统代理未开启，守卫无需工作");
        }

        var repaired = _guard.CheckAndRepair();
        return OperationResult.Success(repaired ? "检测到系统代理被改写，已恢复" : "系统代理状态正常");
    }

    /// <summary>
    /// 保存代理绕过列表；若系统代理正在运行则立即重新应用。
    /// </summary>
    /// <param name="bypass">分号分隔的绕过规则。</param>
    /// <returns>操作结果。</returns>
    [Binding]
    public OperationResult SetProxyBypass(string bypass)
    {
        _store.Settings.ProxyBypass = bypass?.Trim() ?? string.Empty;
        _store.SaveSettings();

        if (_store.Settings.EnableSystemProxy)
        {
            _systemProxy.Set(true, "127.0.0.1", _store.Settings.MixedPort);
        }

        _store.Publish("cv:settings", _store.Settings);
        return OperationResult.Success("绕过列表已保存");
    }

    /// <summary>
    /// 开关 TUN 模式（会重启内核）。
    /// </summary>
    /// <param name="enable">是否开启。</param>
    /// <returns>操作结果。</returns>
    [Binding]
    public async Task<OperationResult> SetTunAsync(bool enable)
    {
        var settings = _store.Settings;
        settings.EnableTun = enable;
        _store.SaveSettings();

        if (_mihomo.IsRunning)
        {
            var ok = await _mihomo.RestartAsync().ConfigureAwait(false);
            if (!ok)
            {
                // 回滚设置，避免界面与真实状态不一致。
                settings.EnableTun = !enable;
                _store.SaveSettings();
                _store.Publish("cv:settings", settings);
                return OperationResult.Fail("TUN 模式启动失败：请以管理员身份运行应用");
            }
        }

        _store.Publish("cv:settings", settings);
        return OperationResult.Success(enable ? "TUN 模式已开启" : "TUN 模式已关闭");
    }

    /// <summary>
    /// 开关开机自启。
    /// </summary>
    /// <param name="enable">是否开启。</param>
    /// <returns>操作结果。</returns>
    [Binding]
    public OperationResult SetAutoLaunch(bool enable)
    {
        var ok = _autostart.Set(enable);
        if (!ok)
        {
            return OperationResult.Fail("设置开机自启失败");
        }

        _store.Settings.EnableAutoLaunch = enable;
        _store.SaveSettings();
        _store.Publish("cv:settings", _store.Settings);
        return OperationResult.Success(enable ? "已开启开机自启" : "已关闭开机自启");
    }

    /// <summary>
    /// 切换界面主题（仅影响前端渲染，后端负责持久化）。
    /// </summary>
    /// <param name="theme">light / dark / system。</param>
    /// <returns>操作结果。</returns>
    [Binding]
    public OperationResult SetTheme(string theme)
    {
        if (theme is not ("light" or "dark" or "system"))
        {
            return OperationResult.Fail("未知主题");
        }

        _store.Settings.Theme = theme;
        _store.SaveSettings();
        _store.Publish("cv:settings", _store.Settings);
        return OperationResult.Success();
    }

    /// <summary>
    /// 在系统文件管理器中打开目录或定位文件。
    /// </summary>
    /// <param name="kind">data / profiles / logs / core / config。</param>
    /// <returns>操作结果。</returns>
    [Binding]
    public OperationResult OpenPath(string kind)
    {
        var target = kind switch
        {
            "profiles" => _paths.ProfilesDir,
            "logs" => _paths.LogsDir,
            "core" => _paths.CoreDir,
            "config" => _paths.RuntimeDir,
            _ => _paths.Root,
        };

        try
        {
            if (OperatingSystem.IsWindows())
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{target}\"") { UseShellExecute = true });
            }
            else if (OperatingSystem.IsMacOS())
            {
                Process.Start("open", $"\"{target}\"");
            }
            else
            {
                Process.Start("xdg-open", $"\"{target}\"");
            }

            return OperationResult.Success();
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            _logger.LogWarning(ex, "打开目录失败：{Path}", target);
            return OperationResult.Fail($"打开目录失败：{ex.Message}");
        }
    }

    /// <summary>
    /// 清空内核与应用日志文件。
    /// </summary>
    /// <returns>操作结果。</returns>
    [Binding]
    public OperationResult ClearLogs()
    {
        foreach (var file in new[] { _paths.CoreLogFile, _paths.AppLogFile })
        {
            try
            {
                if (File.Exists(file))
                {
                    File.WriteAllText(file, string.Empty);
                }
            }
            catch (IOException ex)
            {
                _logger.LogWarning(ex, "清理日志失败：{Path}", file);
                return OperationResult.Fail("清理日志失败，文件可能被占用");
            }
        }

        return OperationResult.Success("日志已清空");
    }

    /// <summary>
    /// 判断设置变更是否需要重启内核（端口、TUN、DNS 等运行期不可热改项）。
    /// </summary>
    /// <param name="old">旧设置。</param>
    /// <param name="next">新设置。</param>
    /// <returns>需要重启返回 <c>true</c>。</returns>
    private static bool RequiresRestart(VergeSettings old, VergeSettings next)
        => old.MixedPort != next.MixedPort
           || old.ExternalControllerPort != next.ExternalControllerPort
           || old.EnableTun != next.EnableTun
           || old.TunStack != next.TunStack
           || old.EnableDns != next.EnableDns
           || old.EnableIpv6 != next.EnableIpv6
           || old.AllowLan != next.AllowLan
           || old.LogLevel != next.LogLevel
           || old.FindProcessMode != next.FindProcessMode
           || !old.DnsNameserver.SequenceEqual(next.DnsNameserver)
           || !old.DnsFallback.SequenceEqual(next.DnsFallback);
}
