using ClashVerge.Core.Models;
using ClashVerge.Core.Infrastructure;
using Microsoft.Extensions.Logging;

namespace ClashVerge.Core;

/// <summary>
/// 应用状态仓库：统一持有设置、订阅列表与内核运行时状态，
/// 负责持久化与「状态变化 → 前端事件」的广播。
/// <para>
/// 所有写操作在内部锁内完成，读取返回快照，避免绑定线程与后台监控线程竞争。
/// </para>
/// </summary>
public sealed class VergeStore
{
    private readonly AppPaths _paths;
    private readonly ILogger<VergeStore> _logger;
    private readonly object _gate = new();
    private readonly List<ProfileItem> _profiles;

    /// <summary>
    /// 加载设置与订阅列表。
    /// </summary>
    /// <param name="paths">目录布局。</param>
    /// <param name="logger">日志。</param>
    public VergeStore(AppPaths paths, ILogger<VergeStore> logger)
    {
        _paths = paths;
        _logger = logger;

        Settings = JsonStore.Load(_paths.SettingsFile, () => new VergeSettings());
        Settings.Normalize();
        _profiles = JsonStore.Load(_paths.ProfilesFile, () => new List<ProfileItem>()) ?? [];
    }

    /// <summary>状态变化事件：参数为（事件名，载荷）。由宿主转发为前端广播。</summary>
    public event Action<string, object?>? Published;

    /// <summary>应用设置（修改后需调用 <see cref="SaveSettings"/>）。</summary>
    public VergeSettings Settings { get; private set; }

    /// <summary>内核运行时状态。</summary>
    public CoreRuntimeState Core { get; } = new();

    /// <summary>目录布局。</summary>
    public AppPaths Paths => _paths;

    /// <summary>当前生效的订阅；未设置或已被删除时返回 <c>null</c>。</summary>
    public ProfileItem? CurrentProfile
    {
        get
        {
            lock (_gate)
            {
                var id = Settings.CurrentProfileId;
                return string.IsNullOrEmpty(id) ? null : _profiles.FirstOrDefault(p => p.Id == id);
            }
        }
    }

    /// <summary>
    /// 获取订阅列表快照（按列表顺序）。
    /// </summary>
    /// <returns>订阅副本列表。</returns>
    public List<ProfileItem> SnapshotProfiles()
    {
        lock (_gate)
        {
            return JsonStore.Clone(_profiles);
        }
    }

    /// <summary>
    /// 在锁内修改订阅列表并持久化。
    /// </summary>
    /// <param name="mutate">修改委托。</param>
    public void UpdateProfiles(Action<List<ProfileItem>> mutate)
    {
        lock (_gate)
        {
            mutate(_profiles);
            JsonStore.Save(_paths.ProfilesFile, _profiles);
        }
    }

    /// <summary>
    /// 持久化设置。
    /// </summary>
    public void SaveSettings()
    {
        lock (_gate)
        {
            Settings.Normalize();
            JsonStore.Save(_paths.SettingsFile, Settings);
        }
    }

    /// <summary>
    /// 替换设置为新实例（用于整体保存表单）。
    /// </summary>
    /// <param name="settings">新设置。</param>
    public void ReplaceSettings(VergeSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        lock (_gate)
        {
            settings.Normalize();
            Settings = settings;
            JsonStore.Save(_paths.SettingsFile, settings);
        }
    }

    /// <summary>
    /// 从磁盘重新加载设置与订阅列表（用于备份恢复后刷新内存状态）。
    /// </summary>
    public void Reload()
    {
        lock (_gate)
        {
            Settings = JsonStore.Load(_paths.SettingsFile, () => new VergeSettings());
            Settings.Normalize();

            var profiles = JsonStore.Load(_paths.ProfilesFile, () => new List<ProfileItem>()) ?? [];
            _profiles.Clear();
            _profiles.AddRange(profiles);
        }

        Publish("cv:settings", Settings);
        Publish("cv:profiles", SnapshotProfiles());
    }

    /// <summary>
    /// 更新内核运行时状态并广播。
    /// </summary>
    /// <param name="status">状态（stopped/starting/running/error/missing）。</param>
    /// <param name="message">附加说明。</param>
    /// <param name="version">内核版本（可选）。</param>
    public void SetCoreStatus(string status, string? message = null, string? version = null)
    {
        lock (_gate)
        {
            Core.Status = status;
            Core.Message = message;
            if (!string.IsNullOrWhiteSpace(version))
            {
                Core.Version = version;
            }

            if (status == "running")
            {
                Core.StartedAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            }
        }

        Publish("cv:core", CoreSnapshot());
    }

    /// <summary>
    /// 生成内核状态快照（供绑定方法返回）。
    /// </summary>
    /// <returns>状态对象。</returns>
    public object CoreSnapshot()
    {
        lock (_gate)
        {
            return new
            {
                status = Core.Status,
                version = Core.Version,
                message = Core.Message,
                startedAt = Core.StartedAt,
                processId = Core.ProcessId,
                uploadTotal = Core.UploadTotal,
                downloadTotal = Core.DownloadTotal,
                corePath = _paths.CoreExecutable,
                configPath = _paths.RuntimeConfigFile,
                configExists = File.Exists(_paths.RuntimeConfigFile),
                apiBase = $"http://127.0.0.1:{Settings.ExternalControllerPort}",
            };
        }
    }

    /// <summary>
    /// 广播事件到前端。
    /// </summary>
    /// <param name="name">事件名。</param>
    /// <param name="payload">载荷。</param>
    public void Publish(string name, object? payload)
    {
        try
        {
            Published?.Invoke(name, payload);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "广播事件 {Event} 失败", name);
        }
    }
}
