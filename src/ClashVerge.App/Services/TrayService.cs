using System.Diagnostics;
using ClashVerge.Core;
using ClashVerge.Core.Core;
using ClashVerge.Core.Infrastructure;
using ClashVerge.Core.SystemIntegration;
using Microsoft.Extensions.Logging;
using WailsMenu = Wails.Net.Application.Menus.Menu;

namespace ClashVerge.App.Services;

/// <summary>
/// 系统托盘服务：构建并维护托盘菜单（显示面板 / 系统代理 / TUN / 代理模式 / 重启内核 / 退出）。
/// <para>
/// 菜单每次状态变化后重建（托盘菜单项不可变），并通过「状态指纹」避免重复重建。
/// </para>
/// </summary>
public sealed class TrayService
{
    private readonly AppHost _host;
    private readonly VergeStore _store;
    private readonly MihomoService _mihomo;
    private readonly SystemProxyService _systemProxy;
    private readonly ClashApiClient _api;
    private readonly AppPaths _paths;
    private readonly ILogger<TrayService> _logger;
    private readonly object _gate = new();
    private string _fingerprint = string.Empty;

    /// <summary>
    /// 构造托盘服务。
    /// </summary>
    /// <param name="host">宿主上下文。</param>
    /// <param name="store">状态仓库。</param>
    /// <param name="mihomo">内核服务。</param>
    /// <param name="systemProxy">系统代理服务。</param>
    /// <param name="api">API 客户端。</param>
    /// <param name="paths">目录布局。</param>
    /// <param name="logger">日志。</param>
    public TrayService(
        AppHost host,
        VergeStore store,
        MihomoService mihomo,
        SystemProxyService systemProxy,
        ClashApiClient api,
        AppPaths paths,
        ILogger<TrayService> logger)
    {
        _host = host;
        _store = store;
        _mihomo = mihomo;
        _systemProxy = systemProxy;
        _api = api;
        _paths = paths;
        _logger = logger;

        _store.Published += OnPublished;
    }

    /// <summary>
    /// 创建托盘并挂上初始菜单。
    /// </summary>
    /// <param name="icon">托盘图标 PNG 字节。</param>
    public void Initialize(byte[] icon)
    {
        var manager = _host.Application?.SystemTrayManager;
        if (manager is null)
        {
            _logger.LogWarning("当前平台不支持系统托盘");
            return;
        }

        var tray = manager.CreateSystemTray(icon);
        _host.Tray = tray;
        manager.SetTooltip(tray, "ClashVerge.Net");
        manager.SetLabel(tray, "ClashVerge.Net");

        tray.OnTrayClick += () => _host.ShowMainWindow();

        Refresh(force: true);
        _logger.LogInformation("系统托盘已创建");
    }

    /// <summary>
    /// 重建托盘菜单（状态未变化时跳过）。
    /// </summary>
    /// <param name="force">是否强制重建。</param>
    public void Refresh(bool force = false)
    {
        var manager = _host.Application?.SystemTrayManager;
        var tray = _host.Tray;
        if (manager is null || tray is null)
        {
            return;
        }

        lock (_gate)
        {
            var fingerprint = BuildFingerprint();
            if (!force && fingerprint == _fingerprint)
            {
                return;
            }

            _fingerprint = fingerprint;
            try
            {
                manager.SetTooltip(tray, $"ClashVerge.Net · {_store.CurrentProfile?.Name ?? "未选择订阅"}");

                // 托盘图标随「内核状态 + 代理模式」换色，直观反映当前是否在代理、走哪种模式。
                var icon = _store.Settings.TrayIconDynamic
                    ? IconFactory.CreateForState(_store.Settings.ClashMode, _store.Core.Status, 32)
                    : IconFactory.Create(32);
                manager.SetIcon(tray, icon);

                manager.SetMenu(tray, BuildMenu());
            }
            catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException)
            {
                _logger.LogDebug(ex, "刷新托盘菜单失败");
            }
        }
    }

    /// <summary>
    /// 构建托盘菜单。
    /// </summary>
    /// <returns>菜单实例。</returns>
    private WailsMenu BuildMenu()
    {
        var menu = new WailsMenu();
        menu.AddMenuItem("打开面板", _host.ShowMainWindow);

        menu.AddSeparator();

        menu.AddCheckboxMenuItem("系统代理", _systemProxy.IsEnabled(), () => Run(async () =>
        {
            var enable = !_systemProxy.IsEnabled();
            var ok = _systemProxy.Set(enable, "127.0.0.1", _store.Settings.MixedPort);
            if (ok)
            {
                _store.Settings.EnableSystemProxy = enable;
                _store.SaveSettings();
                _store.Publish("cv:settings", _store.Settings);
            }
        }));

        menu.AddCheckboxMenuItem("TUN 模式", _store.Settings.EnableTun, () => Run(async () =>
        {
            var enable = !_store.Settings.EnableTun;
            _store.Settings.EnableTun = enable;
            _store.SaveSettings();
            if (_mihomo.IsRunning)
            {
                var ok = await _mihomo.RestartAsync().ConfigureAwait(false);
                if (!ok)
                {
                    _store.Settings.EnableTun = !enable;
                    _store.SaveSettings();
                }
            }

            _store.Publish("cv:settings", _store.Settings);
        }));

        menu.AddSeparator();

        var mode = _store.Settings.ClashMode;
        menu.AddRadioMenuItem("规则模式", mode == "rule", () => Run(() => SwitchModeAsync("rule")));
        menu.AddRadioMenuItem("全局模式", mode == "global", () => Run(() => SwitchModeAsync("global")));
        menu.AddRadioMenuItem("直连模式", mode == "direct", () => Run(() => SwitchModeAsync("direct")));

        menu.AddSeparator();

        menu.AddMenuItem("重启内核", () => Run(async () =>
        {
            await _mihomo.RestartAsync().ConfigureAwait(false);
        }));

        menu.AddMenuItem("打开配置目录", () =>
        {
            try
            {
                if (OperatingSystem.IsWindows())
                {
                    Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_paths.Root}\"") { UseShellExecute = true });
                }
                else
                {
                    Process.Start(OperatingSystem.IsMacOS() ? "open" : "xdg-open", $"\"{_paths.Root}\"");
                }
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                _logger.LogWarning(ex, "打开配置目录失败");
            }
        });

        menu.AddSeparator();

        menu.AddMenuItem("退出", () => Run(async () =>
        {
            // 退出前关闭系统代理，避免用户断网。
            if (_systemProxy.IsEnabled())
            {
                _systemProxy.Set(false, "127.0.0.1", _store.Settings.MixedPort);
            }

            await _mihomo.StopAsync().ConfigureAwait(false);
            _host.Quit();
        }));

        return menu;
    }

    /// <summary>
    /// 切换代理模式。
    /// </summary>
    /// <param name="mode">目标模式。</param>
    /// <returns>异步任务。</returns>
    private async Task SwitchModeAsync(string mode)
    {
        _store.Settings.ClashMode = mode;
        _store.SaveSettings();
        if (_mihomo.IsRunning)
        {
            await _api.SetModeAsync(mode).ConfigureAwait(false);
            _mihomo.WriteRuntimeConfig();
        }

        _store.Publish("cv:settings", _store.Settings);
    }

    /// <summary>
    /// 执行托盘回调（吞掉异常并记录，避免拖垮托盘线程）。
    /// </summary>
    /// <param name="action">异步动作。</param>
    private void Run(Func<Task> action)
    {
        _ = Task.Run(async () =>
        {
            try
            {
                await action().ConfigureAwait(false);
                Refresh();
            }
            catch (Exception ex) when (ex is InvalidOperationException or IOException or HttpRequestException)
            {
                _logger.LogWarning(ex, "托盘操作失败");
            }
        });
    }

    /// <summary>
    /// 生成状态指纹（用于跳过无意义重建）。
    /// </summary>
    /// <returns>指纹字符串。</returns>
    private string BuildFingerprint()
        => string.Join('|',
            _store.Core.Status,
            _store.Settings.ClashMode,
            _store.Settings.EnableTun,
            _store.Settings.TrayIconDynamic,
            _systemProxy.IsEnabled(),
            _store.CurrentProfile?.Name ?? "-");

    /// <summary>
    /// 订阅状态广播：内核/设置/订阅变化时刷新菜单。
    /// </summary>
    /// <param name="name">事件名。</param>
    /// <param name="payload">载荷。</param>
    private void OnPublished(string name, object? payload)
    {
        if (name is "cv:core" or "cv:settings" or "cv:profiles")
        {
            Refresh();
        }
    }
}
