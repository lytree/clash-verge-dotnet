using System.IO.Compression;
using ClashVerge.Core;
using ClashVerge.Core.Core;
using ClashVerge.Core.Infrastructure;
using ClashVerge.Core.Services;
using Microsoft.Extensions.Logging;
using Wails.Net.Application.Bindings;

namespace ClashVerge.App.Services;

/// <summary>
/// WebDAV 备份与恢复：把设置、订阅索引与订阅内容打包上传，或从云端拉取覆盖本地。
/// <para>
/// 备份包结构（扁平，便于人工检查）：
/// <c>verge.json</c>、<c>profiles.json</c>、<c>profiles/&lt;id&gt;.yaml</c>、<c>profiles/&lt;id&gt;.merge.yaml</c>、
/// <c>profiles/&lt;id&gt;.js</c>（订阅 Script）。
/// </para>
/// </summary>
public sealed class BackupService
{
    private const string BackupFileName = "clash-verge-net-backup.zip";

    private readonly VergeStore _store;
    private readonly AppPaths _paths;
    private readonly WebDavClient _webDav;
    private readonly MihomoService _mihomo;
    private readonly ILogger<BackupService> _logger;

    /// <summary>
    /// 构造备份服务。
    /// </summary>
    /// <param name="store">状态仓库。</param>
    /// <param name="paths">目录布局。</param>
    /// <param name="webDav">WebDAV 客户端。</param>
    /// <param name="mihomo">内核服务（恢复后重启）。</param>
    /// <param name="logger">日志。</param>
    public BackupService(
        VergeStore store,
        AppPaths paths,
        WebDavClient webDav,
        MihomoService mihomo,
        ILogger<BackupService> logger)
    {
        _store = store;
        _paths = paths;
        _webDav = webDav;
        _mihomo = mihomo;
        _logger = logger;
    }

    /// <summary>
    /// 保存 WebDAV 配置并测试连通性。
    /// </summary>
    /// <param name="url">目录 URL。</param>
    /// <param name="username">用户名。</param>
    /// <param name="password">密码。</param>
    /// <returns>操作结果。</returns>
    [Binding]
    public async Task<OperationResult> TestWebDavAsync(string url, string username, string password)
    {
        _store.Settings.WebDavUrl = url?.Trim() ?? string.Empty;
        _store.Settings.WebDavUsername = username?.Trim() ?? string.Empty;
        _store.Settings.WebDavPassword = password ?? string.Empty;
        _store.SaveSettings();

        var (ok, error) = await _webDav
            .TestAsync(_store.Settings.WebDavUrl, _store.Settings.WebDavUsername, _store.Settings.WebDavPassword)
            .ConfigureAwait(false);

        _store.Publish("cv:settings", _store.Settings);
        return ok ? OperationResult.Success("WebDAV 连接正常") : OperationResult.Fail(error ?? "连接失败");
    }

    /// <summary>
    /// 立即备份到 WebDAV。
    /// </summary>
    /// <returns>操作结果。</returns>
    [Binding]
    public async Task<OperationResult> BackupNowAsync()
    {
        var settings = _store.Settings;
        if (string.IsNullOrWhiteSpace(settings.WebDavUrl))
        {
            return OperationResult.Fail("请先在设置中填写 WebDAV 地址");
        }

        byte[] archive;
        try
        {
            archive = BuildArchive();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogError(ex, "打包备份失败");
            return OperationResult.Fail($"打包备份失败：{ex.Message}");
        }

        var (ok, error) = await _webDav
            .UploadAsync(settings.WebDavUrl, BackupFileName, archive, settings.WebDavUsername, settings.WebDavPassword)
            .ConfigureAwait(false);

        return ok
            ? OperationResult.Success($"已备份 {archive.Length / 1024} KB 到云端")
            : OperationResult.Fail(error ?? "备份失败");
    }

    /// <summary>
    /// 从 WebDAV 恢复（覆盖本地设置与订阅，并重启内核）。
    /// </summary>
    /// <returns>操作结果。</returns>
    [Binding]
    public async Task<OperationResult> RestoreAsync()
    {
        var settings = _store.Settings;
        if (string.IsNullOrWhiteSpace(settings.WebDavUrl))
        {
            return OperationResult.Fail("请先在设置中填写 WebDAV 地址");
        }

        var (content, error) = await _webDav
            .DownloadAsync(settings.WebDavUrl, BackupFileName, settings.WebDavUsername, settings.WebDavPassword)
            .ConfigureAwait(false);

        if (content is null || content.Length == 0)
        {
            return OperationResult.Fail(error ?? "云端没有可用的备份");
        }

        try
        {
            ApplyArchive(content);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            _logger.LogError(ex, "恢复备份失败");
            return OperationResult.Fail($"恢复失败：{ex.Message}");
        }

        _store.Reload();

        if (_mihomo.IsRunning)
        {
            await _mihomo.RestartAsync().ConfigureAwait(false);
        }
        else
        {
            _mihomo.WriteRuntimeConfig();
        }

        return OperationResult.Success("已从云端恢复，内核已按新配置重启");
    }

    /// <summary>
    /// 打包当前配置为 zip。
    /// </summary>
    /// <returns>zip 字节。</returns>
    private byte[] BuildArchive()
    {
        using var buffer = new MemoryStream();

        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            AddFile(zip, _paths.SettingsFile, "verge.json");
            AddFile(zip, _paths.ProfilesFile, "profiles.json");

            if (Directory.Exists(_paths.ProfilesDir))
            {
                foreach (var file in Directory.EnumerateFiles(_paths.ProfilesDir))
                {
                    var name = Path.GetFileName(file);
                    if (name.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase)
                        || name.EndsWith(".yml", StringComparison.OrdinalIgnoreCase)
                        || name.EndsWith(".js", StringComparison.OrdinalIgnoreCase))
                    {
                        AddFile(zip, file, "profiles/" + name);
                    }
                }
            }
        }

        return buffer.ToArray();
    }

    /// <summary>
    /// 把单个文件写入 zip。
    /// </summary>
    /// <param name="zip">zip 归档。</param>
    /// <param name="sourcePath">源文件。</param>
    /// <param name="entryName">归档内名称。</param>
    private static void AddFile(ZipArchive zip, string sourcePath, string entryName)
    {
        if (!File.Exists(sourcePath))
        {
            return;
        }

        var entry = zip.CreateEntry(entryName, CompressionLevel.Optimal);
        using var entryStream = entry.Open();
        using var fileStream = File.OpenRead(sourcePath);
        fileStream.CopyTo(entryStream);
    }

    /// <summary>
    /// 解包并覆盖本地文件（先备份当前配置，且严格限制可写入的路径）。
    /// </summary>
    /// <param name="content">zip 字节。</param>
    private void ApplyArchive(byte[] content)
    {
        using var buffer = new MemoryStream(content);
        using var zip = new ZipArchive(buffer, ZipArchiveMode.Read);

        var staging = Path.Combine(Path.GetTempPath(), "clash-verge-restore-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);

        try
        {
            foreach (var entry in zip.Entries)
            {
                var name = entry.FullName.Replace('\\', '/');

                // 只接受备份包约定内的路径，杜绝路径穿越写入任意文件。
                var isRootFile = name is "verge.json" or "profiles.json";
                var isProfileFile = name.StartsWith("profiles/", StringComparison.Ordinal)
                                    && !name.Contains("..", StringComparison.Ordinal)
                                    && Path.GetFileName(name).Length > 0;

                if (!isRootFile && !isProfileFile)
                {
                    continue;
                }

                var destination = isRootFile
                    ? Path.Combine(staging, name)
                    : Path.Combine(staging, "profiles", Path.GetFileName(name));

                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                entry.ExtractToFile(destination, overwrite: true);
            }

            // 恢复前把当前状态另存一份，避免误操作造成不可逆丢失。
            var fallback = Path.Combine(_paths.Root, $"recovery-{DateTime.Now:yyyyMMddHHmmss}");
            Directory.CreateDirectory(fallback);
            foreach (var file in new[] { _paths.SettingsFile, _paths.ProfilesFile })
            {
                if (File.Exists(file))
                {
                    File.Copy(file, Path.Combine(fallback, Path.GetFileName(file)), overwrite: true);
                }
            }

            var stagedSettings = Path.Combine(staging, "verge.json");
            var stagedProfiles = Path.Combine(staging, "profiles.json");
            if (!File.Exists(stagedSettings) && !File.Exists(stagedProfiles))
            {
                throw new InvalidDataException("备份包内没有设置或订阅索引文件");
            }

            if (File.Exists(stagedSettings))
            {
                File.Copy(stagedSettings, _paths.SettingsFile, overwrite: true);
            }

            if (File.Exists(stagedProfiles))
            {
                File.Copy(stagedProfiles, _paths.ProfilesFile, overwrite: true);
            }

            var stagedProfileDir = Path.Combine(staging, "profiles");
            if (Directory.Exists(stagedProfileDir))
            {
                Directory.CreateDirectory(_paths.ProfilesDir);
                foreach (var file in Directory.EnumerateFiles(stagedProfileDir))
                {
                    File.Copy(file, Path.Combine(_paths.ProfilesDir, Path.GetFileName(file)), overwrite: true);
                }
            }

            _logger.LogInformation("备份已恢复，原配置留存于 {Path}", fallback);
        }
        finally
        {
            try
            {
                Directory.Delete(staging, recursive: true);
            }
            catch (IOException)
            {
                // 临时目录清理失败不影响恢复结果。
            }
        }
    }
}
