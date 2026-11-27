using ClashVerge.Core;
using ClashVerge.Core.Core;
using ClashVerge.Core.Models;
using ClashVerge.Core.Profiles;
using Microsoft.Extensions.Logging;
using Wails.Net.Application.Bindings;

namespace ClashVerge.App.Services;

/// <summary>
/// 订阅（Profile）绑定服务：增删改查、更新、排序、内容编辑与 Merge 补丁。
/// <para>
/// 任何影响当前生效配置的操作都会在返回前完成「写配置 + 重启内核」，
/// 保证界面状态与实际网络行为一致。
/// </para>
/// </summary>
public sealed class ProfileService
{
    private readonly VergeStore _store;
    private readonly ProfileManager _profiles;
    private readonly MihomoService _mihomo;
    private readonly ILogger<ProfileService> _logger;

    /// <summary>
    /// 构造订阅服务。
    /// </summary>
    /// <param name="store">状态仓库。</param>
    /// <param name="profiles">订阅管理器。</param>
    /// <param name="mihomo">内核服务。</param>
    /// <param name="logger">日志。</param>
    public ProfileService(VergeStore store, ProfileManager profiles, MihomoService mihomo, ILogger<ProfileService> logger)
    {
        _store = store;
        _profiles = profiles;
        _mihomo = mihomo;
        _logger = logger;
    }

    /// <summary>
    /// 列出全部订阅。
    /// </summary>
    /// <returns>订阅列表。</returns>
    [Binding]
    public List<ProfileItem> List() => _profiles.List();

    /// <summary>
    /// 通过订阅链接添加配置。
    /// </summary>
    /// <param name="url">订阅链接。</param>
    /// <param name="name">显示名称（可空）。</param>
    /// <returns>操作结果。</returns>
    [Binding]
    public async Task<OperationResult> AddFromUrlAsync(string url, string? name)
    {
        try
        {
            var item = await _profiles.AddFromUrlAsync(url, name).ConfigureAwait(false);
            await ApplyCurrentAsync(item.Id).ConfigureAwait(false);
            return OperationResult.Success($"已添加订阅「{item.Name}」（{item.NodeCount} 个节点）");
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidOperationException or TaskCanceledException)
        {
            _logger.LogWarning(ex, "添加订阅失败");
            return OperationResult.Fail($"添加订阅失败：{ex.Message}");
        }
    }

    /// <summary>
    /// 通过粘贴文本添加配置（Clash YAML 或分享链接列表）。
    /// </summary>
    /// <param name="name">显示名称。</param>
    /// <param name="content">配置内容。</param>
    /// <returns>操作结果。</returns>
    [Binding]
    public async Task<OperationResult> AddFromTextAsync(string name, string content)
    {
        try
        {
            var item = _profiles.AddFromText(content, name);
            await ApplyCurrentAsync(item.Id).ConfigureAwait(false);
            return OperationResult.Success($"已导入本地配置「{item.Name}」（{item.NodeCount} 个节点）");
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException)
        {
            _logger.LogWarning(ex, "导入配置失败");
            return OperationResult.Fail($"导入配置失败：{ex.Message}");
        }
    }

    /// <summary>
    /// 从本地文件导入配置。
    /// </summary>
    /// <param name="filePath">文件路径。</param>
    /// <param name="name">显示名称（可空）。</param>
    /// <returns>操作结果。</returns>
    [Binding]
    public async Task<OperationResult> AddFromFileAsync(string filePath, string? name)
    {
        try
        {
            var item = _profiles.AddFromFile(filePath, name);
            await ApplyCurrentAsync(item.Id).ConfigureAwait(false);
            return OperationResult.Success($"已导入配置「{item.Name}」");
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "导入配置文件失败");
            return OperationResult.Fail($"导入失败：{ex.Message}");
        }
    }

    /// <summary>
    /// 更新指定订阅。
    /// </summary>
    /// <param name="id">订阅 ID。</param>
    /// <returns>操作结果。</returns>
    [Binding]
    public async Task<OperationResult> UpdateAsync(string id)
    {
        try
        {
            var ok = await _profiles.UpdateAsync(id).ConfigureAwait(false);
            if (!ok)
            {
                return OperationResult.Fail("该订阅是本地配置或已失效，无法更新");
            }

            _store.Publish("cv:profiles", _profiles.List());
            if (_store.Settings.CurrentProfileId == id)
            {
                await _mihomo.ApplyAsync().ConfigureAwait(false);
            }

            return OperationResult.Success("订阅已更新");
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidOperationException or TaskCanceledException)
        {
            _logger.LogWarning(ex, "更新订阅失败");
            return OperationResult.Fail($"更新失败：{ex.Message}");
        }
    }

    /// <summary>
    /// 更新全部可更新订阅。
    /// </summary>
    /// <returns>操作结果。</returns>
    [Binding]
    public async Task<OperationResult> UpdateAllAsync()
    {
        try
        {
            var count = await _profiles.UpdateAllAsync().ConfigureAwait(false);
            if (count > 0)
            {
                await _mihomo.ApplyAsync().ConfigureAwait(false);
            }

            return OperationResult.Success($"已更新 {count} 个订阅");
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidOperationException or TaskCanceledException)
        {
            _logger.LogWarning(ex, "批量更新订阅失败");
            return OperationResult.Fail($"更新失败：{ex.Message}");
        }
    }

    /// <summary>
    /// 删除订阅。
    /// </summary>
    /// <param name="id">订阅 ID。</param>
    /// <returns>操作结果。</returns>
    [Binding]
    public async Task<OperationResult> DeleteAsync(string id)
    {
        var wasCurrent = _store.Settings.CurrentProfileId == id;
        _profiles.Remove(id);
        _store.Publish("cv:profiles", _profiles.List());

        if (wasCurrent)
        {
            if (_store.CurrentProfile is null)
            {
                await _mihomo.StopAsync().ConfigureAwait(false);
            }
            else
            {
                await _mihomo.RestartAsync().ConfigureAwait(false);
            }
        }

        return OperationResult.Success("订阅已删除");
    }

    /// <summary>
    /// 重命名订阅。
    /// </summary>
    /// <param name="id">订阅 ID。</param>
    /// <param name="name">新名称。</param>
    /// <returns>操作结果。</returns>
    [Binding]
    public OperationResult Rename(string id, string name)
    {
        try
        {
            _profiles.Rename(id, name);
            _store.Publish("cv:profiles", _profiles.List());
            return OperationResult.Success();
        }
        catch (InvalidOperationException ex)
        {
            return OperationResult.Fail(ex.Message);
        }
    }

    /// <summary>
    /// 切换当前生效订阅。
    /// </summary>
    /// <param name="id">订阅 ID。</param>
    /// <returns>操作结果。</returns>
    [Binding]
    public async Task<OperationResult> SetCurrentAsync(string id)
    {
        try
        {
            _profiles.SetCurrent(id);
            _store.Publish("cv:profiles", _profiles.List());
            var ok = _mihomo.IsRunning ? await _mihomo.RestartAsync().ConfigureAwait(false) : await _mihomo.StartAsync().ConfigureAwait(false);
            return ok ? OperationResult.Success("已切换订阅") : OperationResult.Fail(_store.Core.Message ?? "内核启动失败");
        }
        catch (InvalidOperationException ex)
        {
            return OperationResult.Fail(ex.Message);
        }
    }

    /// <summary>
    /// 调整订阅顺序。
    /// </summary>
    /// <param name="orderedIds">新顺序的订阅 ID 列表。</param>
    /// <returns>操作结果。</returns>
    [Binding]
    public OperationResult Reorder(string[] orderedIds)
    {
        _profiles.Reorder(orderedIds);
        _store.Publish("cv:profiles", _profiles.List());
        return OperationResult.Success();
    }

    /// <summary>
    /// 读取订阅配置原文。
    /// </summary>
    /// <param name="id">订阅 ID。</param>
    /// <returns>YAML 文本。</returns>
    [Binding]
    public string? GetContent(string id) => _profiles.ReadContent(id);

    /// <summary>
    /// 保存订阅配置原文（会重启内核使其生效）。
    /// </summary>
    /// <param name="id">订阅 ID。</param>
    /// <param name="content">YAML 文本。</param>
    /// <returns>操作结果。</returns>
    [Binding]
    public async Task<OperationResult> SaveContentAsync(string id, string content)
    {
        try
        {
            _profiles.SaveContent(id, content);
            _store.Publish("cv:profiles", _profiles.List());
            if (_store.Settings.CurrentProfileId == id)
            {
                await _mihomo.ApplyAsync().ConfigureAwait(false);
            }

            return OperationResult.Success("配置已保存");
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            return OperationResult.Fail($"保存失败：{ex.Message}");
        }
    }

    /// <summary>
    /// 读取订阅的 Merge 补丁。
    /// </summary>
    /// <param name="id">订阅 ID。</param>
    /// <returns>Merge YAML 文本。</returns>
    [Binding]
    public string? GetMerge(string id) => _profiles.ReadMerge(id);

    /// <summary>
    /// 保存订阅的 Merge 补丁。
    /// </summary>
    /// <param name="id">订阅 ID。</param>
    /// <param name="content">Merge YAML 文本（留空删除）。</param>
    /// <returns>操作结果。</returns>
    [Binding]
    public async Task<OperationResult> SaveMergeAsync(string id, string content)
    {
        try
        {
            _profiles.SaveMerge(id, content);
            if (_store.Settings.CurrentProfileId == id)
            {
                await _mihomo.ApplyAsync().ConfigureAwait(false);
            }

            return OperationResult.Success("Merge 配置已保存");
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException)
        {
            return OperationResult.Fail($"保存失败：{ex.Message}");
        }
    }

    /// <summary>
    /// 读取订阅 Script。
    /// </summary>
    /// <param name="id">订阅 ID。</param>
    /// <returns>JS 文本；不存在返回 <c>null</c>。</returns>
    [Binding]
    public string? GetScript(string id) => _profiles.ReadScript(id);

    /// <summary>
    /// 保存订阅 Script（保存后立即重新合成配置）。
    /// </summary>
    /// <param name="id">订阅 ID。</param>
    /// <param name="content">JS 文本（留空删除脚本）。</param>
    /// <returns>操作结果。</returns>
    [Binding]
    public async Task<OperationResult> SaveScriptAsync(string id, string content)
    {
        try
        {
            _profiles.SaveScript(id, content);
            if (_store.Settings.CurrentProfileId == id)
            {
                await _mihomo.ApplyAsync().ConfigureAwait(false);
            }

            return OperationResult.Success(string.IsNullOrWhiteSpace(content) ? "脚本已删除" : "脚本已保存");
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException)
        {
            return OperationResult.Fail($"保存脚本失败：{ex.Message}");
        }
    }

    /// <summary>
    /// 设置订阅图标。
    /// </summary>
    /// <param name="id">订阅 ID。</param>
    /// <param name="icon">图标（emoji 或短文本，留空清除）。</param>
    /// <returns>操作结果。</returns>
    [Binding]
    public OperationResult SetIcon(string id, string icon)
    {
        if (_profiles.Find(id) is null)
        {
            return OperationResult.Fail("订阅不存在");
        }

        _profiles.SetIcon(id, icon);
        return OperationResult.Success("图标已更新");
    }

    /// <summary>
    /// 导出订阅配置到文件。
    /// </summary>
    /// <param name="id">订阅 ID。</param>
    /// <returns>操作结果，<see cref="OperationResult.Message"/> 为导出路径。</returns>
    [Binding]
    public OperationResult Export(string id)
    {
        try
        {
            var path = _profiles.Export(id);
            return OperationResult.Success(path);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            return OperationResult.Fail($"导出失败：{ex.Message}");
        }
    }

    /// <summary>
    /// 新订阅添加后按需设为当前并启动内核。
    /// </summary>
    /// <param name="id">订阅 ID。</param>
    /// <returns>异步任务。</returns>
    private async Task ApplyCurrentAsync(string id)
    {
        var isCurrent = _store.Settings.CurrentProfileId == id;
        _store.Publish("cv:profiles", _profiles.List());
        if (!isCurrent)
        {
            return;
        }

        if (_mihomo.IsRunning)
        {
            await _mihomo.RestartAsync().ConfigureAwait(false);
        }
        else if (_store.Settings.AutoStartCore)
        {
            await _mihomo.StartAsync().ConfigureAwait(false);
        }
    }
}
