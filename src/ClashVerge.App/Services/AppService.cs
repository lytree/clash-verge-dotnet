using System.Reflection;
using System.Runtime.InteropServices;
using ClashVerge.Core;
using ClashVerge.Core.Core;
using ClashVerge.Core.Infrastructure;
using ClashVerge.Core.Models;
using ClashVerge.Core.Profiles;
using ClashVerge.Core.SystemIntegration;
using Microsoft.Extensions.Logging;
using Wails.Net.Application.Bindings;

namespace ClashVerge.App.Services;

/// <summary>
/// 应用级绑定服务：启动引导数据、内核启停与安装、应用信息与退出。
/// <para>
/// 前端通过 <c>wails.call("AppService.GetBootstrapAsync")</c> 获取首屏数据，
/// 之后通过 <c>cv:*</c> 事件接收实时状态。
/// </para>
/// </summary>
public sealed class AppService
{
    private readonly AppPaths _paths;
    private readonly VergeStore _store;
    private readonly MihomoService _mihomo;
    private readonly MihomoProcess _process;
    private readonly ProfileManager _profiles;
    private readonly SystemProxyService _systemProxy;
    private readonly AutostartService _autostart;
    private readonly AppHost _host;
    private readonly ILogger<AppService> _logger;

    /// <summary>
    /// 构造应用服务。
    /// </summary>
    /// <param name="paths">目录布局。</param>
    /// <param name="store">状态仓库。</param>
    /// <param name="mihomo">内核服务。</param>
    /// <param name="process">进程封装。</param>
    /// <param name="profiles">订阅管理器。</param>
    /// <param name="systemProxy">系统代理服务。</param>
    /// <param name="autostart">自启服务。</param>
    /// <param name="host">宿主上下文。</param>
    /// <param name="logger">日志。</param>
    public AppService(
        AppPaths paths,
        VergeStore store,
        MihomoService mihomo,
        MihomoProcess process,
        ProfileManager profiles,
        SystemProxyService systemProxy,
        AutostartService autostart,
        AppHost host,
        ILogger<AppService> logger)
    {
        _paths = paths;
        _store = store;
        _mihomo = mihomo;
        _process = process;
        _profiles = profiles;
        _systemProxy = systemProxy;
        _autostart = autostart;
        _host = host;
        _logger = logger;
    }

    /// <summary>
    /// 获取首屏引导数据（内核状态、设置、订阅、系统集成开关、应用信息）。
    /// </summary>
    /// <returns>引导数据。</returns>
    [Binding]
    public async Task<BootstrapDto> GetBootstrapAsync()
    {
        var core = await _mihomo.GetStatusAsync().ConfigureAwait(false);
        return new BootstrapDto(
            core,
            _store.Settings,
            _profiles.List(),
            _store.Settings.CurrentProfileId,
            _systemProxy.IsEnabled(),
            _autostart.IsEnabled(),
            BuildAppInfo(),
            new PathsDto(_paths.Root, _paths.ProfilesDir, _paths.LogsDir, _paths.CoreDir));
    }

    /// <summary>
    /// 获取内核状态。
    /// </summary>
    /// <returns>内核状态。</returns>
    [Binding]
    public Task<CoreStatusDto> GetCoreStatusAsync() => _mihomo.GetStatusAsync();

    /// <summary>
    /// 启动内核。
    /// </summary>
    /// <returns>操作结果。</returns>
    [Binding]
    public async Task<OperationResult> StartCoreAsync()
    {
        var ok = await _mihomo.StartAsync().ConfigureAwait(false);
        return ok ? OperationResult.Success("内核已启动") : OperationResult.Fail(_store.Core.Message ?? "内核启动失败");
    }

    /// <summary>
    /// 停止内核。
    /// </summary>
    /// <returns>操作结果。</returns>
    [Binding]
    public async Task<OperationResult> StopCoreAsync()
    {
        await _mihomo.StopAsync().ConfigureAwait(false);
        return OperationResult.Success("内核已停止");
    }

    /// <summary>
    /// 重启内核（应用新的运行时配置）。
    /// </summary>
    /// <returns>操作结果。</returns>
    [Binding]
    public async Task<OperationResult> RestartCoreAsync()
    {
        var ok = await _mihomo.RestartAsync().ConfigureAwait(false);
        return ok ? OperationResult.Success("内核已重启") : OperationResult.Fail(_store.Core.Message ?? "内核重启失败");
    }

    /// <summary>
    /// 下载并安装内核（过程中通过 <c>cv:core-download</c> 事件推送进度）。
    /// </summary>
    /// <param name="channel">通道：latest / alpha。</param>
    /// <returns>操作结果。</returns>
    [Binding]
    public async Task<OperationResult> DownloadCoreAsync(string channel)
    {
        try
        {
            var progress = new Progress<double>(value =>
                _store.Publish("cv:core-download", new { progress = value, channel }));

            var path = await _mihomo.InstallCoreAsync(channel, progress).ConfigureAwait(false);
            if (path is null)
            {
                return OperationResult.Fail("内核下载失败，请检查网络或稍后重试");
            }

            var status = await _mihomo.GetStatusAsync().ConfigureAwait(false);
            _store.Publish("cv:core", status);
            return OperationResult.Success("内核已更新");
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidOperationException or TaskCanceledException)
        {
            _logger.LogError(ex, "下载内核失败");
            return OperationResult.Fail($"下载内核失败：{ex.Message}");
        }
    }

    /// <summary>
    /// 强制更新地理数据库（geoip.dat / geosite.dat / country.mmdb）。
    /// </summary>
    /// <returns>操作结果。</returns>
    [Binding]
    public async Task<OperationResult> UpdateGeoDataAsync()
    {
        var ok = await _mihomo.UpdateGeoDataAsync().ConfigureAwait(false);
        return ok
            ? OperationResult.Success("地理数据库已更新")
            : OperationResult.Fail("地理数据库更新失败：所有下载镜像均不可用");
    }

    /// <summary>
    /// 从本地文件导入内核。
    /// </summary>
    /// <param name="filePath">内核文件路径（zip / gz / 可执行文件）。</param>
    /// <returns>操作结果。</returns>
    [Binding]
    public async Task<OperationResult> ImportCoreAsync(string filePath)
    {
        try
        {
            _mihomo.InstallCoreFromFile(filePath);
            var status = await _mihomo.GetStatusAsync().ConfigureAwait(false);
            _store.Publish("cv:core", status);
            return OperationResult.Success("内核已导入");
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException)
        {
            _logger.LogError(ex, "导入内核失败");
            return OperationResult.Fail($"导入内核失败：{ex.Message}");
        }
    }

    /// <summary>
    /// 弹出系统文件选择框（仅 Windows 桌面）。
    /// </summary>
    /// <param name="filter">文件过滤器，如 <c>配置文件|*.yaml;*.yml</c>。</param>
    /// <returns>选中路径；取消返回 <c>null</c>。</returns>
    [Binding]
    public string? PickFile(string? filter)
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        using var dialog = new System.Windows.Forms.OpenFileDialog
        {
            Filter = string.IsNullOrWhiteSpace(filter) ? "所有文件|*.*" : filter,
            CheckFileExists = true,
        };

        return dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK ? dialog.FileName : null;
    }

    /// <summary>
    /// 获取应用信息。
    /// </summary>
    /// <returns>应用信息。</returns>
    [Binding]
    public AppInfoDto GetAppInfo() => BuildAppInfo();

    /// <summary>
    /// 查询内核进程是否在运行。
    /// </summary>
    /// <returns>运行中返回 <c>true</c>。</returns>
    [Binding]
    public bool IsCoreRunning() => _process.IsRunning;

    /// <summary>
    /// 写入系统剪贴板。
    /// </summary>
    /// <param name="text">待复制文本。</param>
    /// <returns>操作结果。</returns>
    [Binding]
    public OperationResult CopyToClipboard(string text)
    {
        var value = text ?? string.Empty;

        // 优先使用宿主平台的剪贴板管理器（Linux/macOS 走各自的实现）。
        var clipboard = _host.Application?.ClipboardManager;
        if (clipboard is not null)
        {
            try
            {
                clipboard.SetText(value);
                return OperationResult.Success("已复制到剪贴板");
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException)
            {
                _logger.LogDebug(ex, "宿主剪贴板写入失败，尝试平台兜底");
            }
        }

        if (!OperatingSystem.IsWindows())
        {
            return OperationResult.Fail("当前平台不支持剪贴板");
        }

        try
        {
            // WinForms 剪贴板必须在 STA 线程访问；绑定调用可能落在线程池线程上。
            Exception? error = null;
            var thread = new Thread(() =>
            {
                try
                {
                    System.Windows.Forms.Clipboard.SetText(value);
                }
                catch (Exception ex) when (ex is System.Runtime.InteropServices.ExternalException or ThreadStateException)
                {
                    error = ex;
                }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.IsBackground = true;
            thread.Start();
            thread.Join(TimeSpan.FromSeconds(2));

            return error is null
                ? OperationResult.Success("已复制到剪贴板")
                : OperationResult.Fail($"写入剪贴板失败：{error.Message}");
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.ExternalException)
        {
            _logger.LogWarning(ex, "写入剪贴板失败");
            return OperationResult.Fail($"写入剪贴板失败：{ex.Message}");
        }
    }

    /// <summary>
    /// 退出应用（关闭内核并清理系统代理）。
    /// </summary>
    /// <returns>操作结果。</returns>
    [Binding]
    public OperationResult Quit()
    {
        _host.Quit();
        return OperationResult.Success();
    }

    /// <summary>
    /// 组装应用信息。
    /// </summary>
    /// <returns>应用信息。</returns>
    private static AppInfoDto BuildAppInfo()
    {
        var assembly = typeof(AppService).Assembly;
        var version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? assembly.GetName().Version?.ToString()
            ?? "0.0.0";

        // 去掉 SourceLink 附加的 +commit 后缀，避免界面显示过长。
        var plusIndex = version.IndexOf('+', StringComparison.Ordinal);
        if (plusIndex > 0)
        {
            version = version[..plusIndex];
        }

        return new AppInfoDto(
            "ClashVerge.Net",
            version,
            RuntimeInformation.FrameworkDescription,
            RuntimeInformation.OSDescription,
            RuntimeInformation.ProcessArchitecture.ToString());
    }
}
