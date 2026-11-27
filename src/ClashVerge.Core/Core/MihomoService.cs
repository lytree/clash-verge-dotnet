using ClashVerge.Core.Configuration;
using ClashVerge.Core.Infrastructure;
using ClashVerge.Core.Profiles;
using Microsoft.Extensions.Logging;

namespace ClashVerge.Core.Core;

/// <summary>内核状态快照（返回给前端）。</summary>
/// <param name="Status">状态：stopped / starting / running / error / missing。</param>
/// <param name="Version">内核版本。</param>
/// <param name="Message">附加说明。</param>
/// <param name="ProcessId">进程 ID。</param>
/// <param name="CorePath">内核路径。</param>
/// <param name="ConfigPath">运行时配置路径。</param>
/// <param name="ApiBase">API 基地址。</param>
/// <param name="StartedAt">启动时间（Unix 秒）。</param>
/// <param name="ProfileName">当前订阅名称。</param>
/// <param name="UploadTotal">累计上行字节。</param>
/// <param name="DownloadTotal">累计下行字节。</param>
public sealed record CoreStatusDto(
    string Status,
    string? Version,
    string? Message,
    int ProcessId,
    string CorePath,
    string ConfigPath,
    string ApiBase,
    long StartedAt,
    string? ProfileName,
    long UploadTotal = 0,
    long DownloadTotal = 0);

/// <summary>
/// 内核生命周期服务：生成运行时配置、启停内核、热重载、安装/升级内核。
/// <para>
/// 这是「首页」各类开关背后的中枢：任何配置变化都通过
/// <see cref="ApplyAsync"/>（热重载）或 <see cref="RestartAsync"/> 生效。
/// </para>
/// </summary>
public sealed class MihomoService
{
    private readonly AppPaths _paths;
    private readonly VergeStore _store;
    private readonly MihomoProcess _process;
    private readonly ConfigBuilder _configBuilder;
    private readonly ClashApiClient _api;
    private readonly MihomoDownloader _downloader;
    private readonly ProfileManager _profiles;
    private readonly GeoDataInstaller _geoData;
    private readonly ILogger<MihomoService> _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>
    /// 构造内核服务。
    /// </summary>
    /// <param name="paths">目录布局。</param>
    /// <param name="store">状态仓库。</param>
    /// <param name="process">进程封装。</param>
    /// <param name="configBuilder">配置生成器。</param>
    /// <param name="api">API 客户端。</param>
    /// <param name="downloader">内核下载器。</param>
    /// <param name="profiles">订阅管理器。</param>
    /// <param name="geoData">地理数据库安装器。</param>
    /// <param name="logger">日志。</param>
    public MihomoService(
        AppPaths paths,
        VergeStore store,
        MihomoProcess process,
        ConfigBuilder configBuilder,
        ClashApiClient api,
        MihomoDownloader downloader,
        ProfileManager profiles,
        GeoDataInstaller geoData,
        ILogger<MihomoService> logger)
    {
        _paths = paths;
        _store = store;
        _process = process;
        _configBuilder = configBuilder;
        _api = api;
        _downloader = downloader;
        _profiles = profiles;
        _geoData = geoData;
        _logger = logger;
    }

    /// <summary>内核进程是否在运行。</summary>
    public bool IsRunning => _process.IsRunning;

    /// <summary>
    /// 确保地理数据库就绪（供界面上的「修复内核」等入口调用）。
    /// </summary>
    /// <param name="progress">进度回调（0-1）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>ready 表示 geoip/geosite 均可用。</returns>
    public Task<bool> EnsureGeoDataAsync(IProgress<double>? progress = null, CancellationToken cancellationToken = default)
        => _geoData.EnsureAsync(progress, cancellationToken);

    /// <summary>
    /// 强制重新下载地理数据库（供「更新 GeoData」入口调用）。
    /// </summary>
    /// <param name="progress">进度回调（0-1）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>ready 表示 geoip/geosite 均可用。</returns>
    public Task<bool> UpdateGeoDataAsync(IProgress<double>? progress = null, CancellationToken cancellationToken = default)
        => _geoData.EnsureAsync(progress, cancellationToken, force: true);

    /// <summary>
    /// 判断指定 TCP 端口是否已被其它进程监听。
    /// </summary>
    /// <param name="port">端口号。</param>
    /// <returns>被占用返回 <c>true</c>。</returns>
    private static bool DetectPortOwner(int port)
    {
        if (port <= 0)
        {
            return false;
        }

        try
        {
            return System.Net.NetworkInformation.IPGlobalProperties
                .GetIPGlobalProperties()
                .GetActiveTcpListeners()
                .Any(endpoint => endpoint.Port == port);
        }
        catch (Exception)
        {
            // 查询失败时不阻断启动流程。
            return false;
        }
    }

    /// <summary>
    /// 生成并写入运行时配置文件。
    /// </summary>
    /// <returns>配置文件路径。</returns>
    public string WriteRuntimeConfig()
    {
        var profile = _store.CurrentProfile;
        var content = profile is null ? null : _profiles.ReadContent(profile.Id);
        var merge = profile is null ? null : _profiles.ReadMerge(profile.Id);
        var script = profile is null ? null : _profiles.ReadScript(profile.Id);

        var yaml = _configBuilder.Build(_store.Settings, content, merge, script, profile?.Name);
        Directory.CreateDirectory(_paths.RuntimeDir);
        File.WriteAllText(_paths.RuntimeConfigFile, yaml);
        _logger.LogInformation("已生成运行时配置：{Path}", _paths.RuntimeConfigFile);
        return _paths.RuntimeConfigFile;
    }

    /// <summary>
    /// 启动内核（含配置生成与 API 就绪等待）。
    /// </summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>是否成功启动。</returns>
    public async Task<bool> StartAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!File.Exists(_paths.CoreExecutable))
            {
                _store.SetCoreStatus("missing", "未安装内核，请先在「设置 → 内核」中下载 mihomo");
                return false;
            }

            if (_store.CurrentProfile is null)
            {
                _store.SetCoreStatus("stopped", "尚未选择订阅");
                return false;
            }

            // 混合端口被其它程序占用时，mihomo 会直接 bind 失败退出；
            // 这里提前给出可读的提示，避免用户在日志里翻找 address already in use。
            if (DetectPortOwner(_store.Settings.MixedPort) && !_process.IsRunning)
            {
                _store.SetCoreStatus("error", $"混合端口 {_store.Settings.MixedPort} 已被其它程序占用，请在设置中调整端口");
                return false;
            }

            // 地理数据库必须就位，否则 mihomo 会在初始化阶段尝试在线下载并最终 fatal 退出。
            if (!_geoData.IsInstalled())
            {
                _store.SetCoreStatus("starting", "正在准备地理数据库…");
                await _geoData.EnsureAsync(null, cancellationToken).ConfigureAwait(false);
            }

            _store.SetCoreStatus("starting", "正在启动内核…");
            var configPath = WriteRuntimeConfig();

            var started = await _process.StartAsync(
                _paths.CoreExecutable,
                _paths.RuntimeDir,
                configPath,
                cancellationToken).ConfigureAwait(false);

            if (!started)
            {
                _store.SetCoreStatus("error", "内核启动失败，请查看日志");
                return false;
            }

            var version = await _process.ReadVersionAsync(_paths.CoreExecutable, cancellationToken).ConfigureAwait(false);
            _store.Core.ProcessId = _process.ProcessId;

            // 等待 API 就绪：首次启动时 mihomo 需要下载地理数据库，可能需要数十秒，
            // 因此这里给 30 秒窗口，超时但进程仍存活则标记为 starting，由监控服务继续探测。
            var deadline = DateTime.UtcNow.AddSeconds(30);
            while (DateTime.UtcNow < deadline)
            {
                if (await _api.PingAsync(cancellationToken).ConfigureAwait(false))
                {
                    _store.SetCoreStatus("running", null, version);
                    await _api.SetModeAsync(_store.Settings.ClashMode, cancellationToken).ConfigureAwait(false);
                    return true;
                }

                if (!_process.IsRunning)
                {
                    break;
                }

                await Task.Delay(300, cancellationToken).ConfigureAwait(false);
            }

            if (_process.IsRunning)
            {
                _store.SetCoreStatus("starting", "内核正在初始化（首次启动需下载地理数据库）", version);
                return true;
            }

            _store.SetCoreStatus("stopped", "内核进程意外退出", version);
            return false;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// 停止内核。
    /// </summary>
    /// <returns>异步任务。</returns>
    public async Task StopAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            await _process.StopAsync().ConfigureAwait(false);
            _store.SetCoreStatus("stopped", null);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// 重启内核。
    /// </summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>是否成功。</returns>
    public async Task<bool> RestartAsync(CancellationToken cancellationToken = default)
    {
        await StopAsync().ConfigureAwait(false);
        return await StartAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 热重载配置（不中断连接）。
    /// </summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>是否成功；内核未运行时返回 <c>false</c>。</returns>
    public async Task<bool> ReloadAsync(CancellationToken cancellationToken = default)
    {
        if (!_process.IsRunning)
        {
            return false;
        }

        var configPath = WriteRuntimeConfig();
        return await _api.ReloadConfigAsync(configPath, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 配置变化后的应用策略：运行中则热重载，否则什么都不做。
    /// </summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>异步任务。</returns>
    public async Task ApplyAsync(CancellationToken cancellationToken = default)
    {
        if (_process.IsRunning)
        {
            await ReloadAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 获取内核状态详情。
    /// </summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>状态快照。</returns>
    public async Task<CoreStatusDto> GetStatusAsync(CancellationToken cancellationToken = default)
    {
        var installed = File.Exists(_paths.CoreExecutable);
        var status = _store.Core.Status;

        if (!installed)
        {
            status = "missing";
        }
        else if (_process.IsRunning && status is "stopped" or "error")
        {
            // 进程在跑但状态被外部重置（如崩溃后重启）
            status = "running";
        }

        string? version = _store.Core.Version;
        if (installed && string.IsNullOrWhiteSpace(version))
        {
            version = await _process.ReadVersionAsync(_paths.CoreExecutable, cancellationToken).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(version))
            {
                _store.Core.Version = version;
            }
        }

        return new CoreStatusDto(
            status,
            version,
            _store.Core.Message,
            _process.ProcessId,
            _paths.CoreExecutable,
            _paths.RuntimeConfigFile,
            _api.BaseUrl,
            _store.Core.StartedAt,
            _store.CurrentProfile?.Name,
            _store.Core.UploadTotal,
            _store.Core.DownloadTotal);
    }

    /// <summary>
    /// 下载并安装内核。
    /// </summary>
    /// <param name="channel">通道：latest / alpha。</param>
    /// <param name="progress">下载进度（0–1）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>安装后的内核路径；失败返回 <c>null</c>。</returns>
    public async Task<string?> InstallCoreAsync(
        string channel,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var release = await _downloader.GetLatestAsync(channel, cancellationToken).ConfigureAwait(false);
        if (release is null)
        {
            return null;
        }

        _logger.LogInformation("开始下载内核 {Tag}（{Asset}）", release.Tag, release.AssetName);
        var path = await _downloader.DownloadAndInstallAsync(release, progress, cancellationToken).ConfigureAwait(false);
        if (path is not null)
        {
            _store.Core.Version = null;
            _store.SetCoreStatus(_process.IsRunning ? "running" : "stopped", $"内核已更新到 {release.Tag}", release.Tag);
        }

        return path;
    }

    /// <summary>
    /// 从本地文件安装内核。
    /// </summary>
    /// <param name="sourcePath">用户选择的文件路径。</param>
    /// <returns>安装后的路径。</returns>
    public string InstallCoreFromFile(string sourcePath)
    {
        var path = _downloader.InstallFromFile(sourcePath);
        _store.Core.Version = null;
        _store.SetCoreStatus(_process.IsRunning ? "running" : "stopped", "内核已导入", null);
        return path;
    }
}
