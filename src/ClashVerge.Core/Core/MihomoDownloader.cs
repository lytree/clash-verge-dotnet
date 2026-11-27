using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Text.Json;
using ClashVerge.Core.Infrastructure;
using Microsoft.Extensions.Logging;

namespace ClashVerge.Core.Core;

/// <summary>内核发布包信息。</summary>
public sealed class CoreReleaseInfo
{
    /// <summary>发布标签，如 <c>v1.19.14</c>。</summary>
    public string Tag { get; set; } = string.Empty;

    /// <summary>选中的资产文件名。</summary>
    public string AssetName { get; set; } = string.Empty;

    /// <summary>资产下载地址。</summary>
    public string DownloadUrl { get; set; } = string.Empty;

    /// <summary>资产大小（字节）。</summary>
    public long Size { get; set; }
}

/// <summary>
/// mihomo 内核下载器：从 GitHub Releases 获取最新稳定版 / 预览版内核，
/// 按当前操作系统与架构挑选资产，解压后安装到 <c>core/</c> 目录。
/// <para>
/// 对应 clash-verge-rev 的「内核升级 / 切换 Alpha 内核」能力。
/// </para>
/// </summary>
public sealed class MihomoDownloader
{
    private const string StableApi = "https://api.github.com/repos/MetaCubeX/mihomo/releases/latest";
    private const string AlphaApi = "https://api.github.com/repos/MetaCubeX/mihomo/releases/tags/Prerelease-Alpha";

    /// <summary>
    /// 下载镜像（GitHub 直连不可用时按顺序回退）。
    /// 与 clash-verge-rev 的镜像加速策略一致：仅对 release 下载地址做前缀代理。
    /// </summary>
    private static IReadOnlyList<string> DownloadMirrors => GitHubMirror.Prefixes;

    private readonly AppPaths _paths;
    private readonly ILogger<MihomoDownloader> _logger;
    private readonly HttpClient _http;

    /// <summary>
    /// 构造下载器。
    /// </summary>
    /// <param name="paths">目录布局。</param>
    /// <param name="logger">日志。</param>
    /// <param name="httpClient">HTTP 客户端（可选，默认新建）。</param>
    public MihomoDownloader(AppPaths paths, ILogger<MihomoDownloader> logger, HttpClient? httpClient = null)
    {
        _paths = paths;
        _logger = logger;

        // 内核下载必须直连：系统代理常常指向尚未启动（或已失效）的本地端口，
        // 走系统代理会导致「内核没装好 → 代理起不来 → 更装不上内核」的死循环。
        _http = httpClient ?? new HttpClient(new SocketsHttpHandler
        {
            UseProxy = false,
            AutomaticDecompression = DecompressionMethods.All,
        });
        _http.Timeout = TimeSpan.FromMinutes(10);
        if (_http.DefaultRequestHeaders.UserAgent.Count == 0)
        {
            // GitHub API 强制要求 User-Agent。
            _http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("ClashVergeNet", "1.0"));
        }
    }

    /// <summary>
    /// 查询指定通道的最新内核版本。
    /// </summary>
    /// <param name="channel">通道：<c>latest</c> 或 <c>alpha</c>。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>发布信息；查询失败返回 <c>null</c>。</returns>
    public async Task<CoreReleaseInfo?> GetLatestAsync(string channel, CancellationToken cancellationToken = default)
    {
        var url = string.Equals(channel, "alpha", StringComparison.OrdinalIgnoreCase) ? AlphaApi : StableApi;
        try
        {
            using var response = await _http.GetAsync(url, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning("查询内核版本失败：HTTP {Code}", (int)response.StatusCode);
                return null;
            }

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            using var json = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);

            var tag = json.RootElement.TryGetProperty("tag_name", out var tagElement)
                ? tagElement.GetString() ?? string.Empty
                : string.Empty;

            var asset = PickAsset(json.RootElement);
            if (asset is null)
            {
                _logger.LogWarning("发布 {Tag} 中没有适配当前平台的内核资产", tag);
                return null;
            }

            return new CoreReleaseInfo
            {
                Tag = tag,
                AssetName = asset.Value.Name,
                DownloadUrl = asset.Value.Url,
                Size = asset.Value.Size,
            };
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            _logger.LogWarning(ex, "查询内核版本失败");
            return null;
        }
    }

    /// <summary>
    /// 下载并安装内核。
    /// </summary>
    /// <param name="release">发布信息。</param>
    /// <param name="progress">进度回调（0–1）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>安装后的内核路径；失败返回 <c>null</c>。</returns>
    public async Task<string?> DownloadAndInstallAsync(
        CoreReleaseInfo release,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(release);

        var tempFile = Path.Combine(Path.GetTempPath(), $"mihomo-{Guid.NewGuid():N}{Path.GetExtension(release.AssetName)}");
        try
        {
            if (!await TryDownloadAsync(release, tempFile, progress, cancellationToken).ConfigureAwait(false))
            {
                return null;
            }

            var installed = Extract(tempFile, release.AssetName);
            progress?.Report(1);
            return installed;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            _logger.LogError(ex, "安装内核失败");
            return null;
        }
        finally
        {
            try
            {
                if (File.Exists(tempFile))
                {
                    File.Delete(tempFile);
                }
            }
            catch (IOException)
            {
                // 临时文件清理失败可忽略。
            }
        }
    }

    /// <summary>
    /// 依次尝试直连与镜像下载资产。
    /// </summary>
    /// <param name="release">发布信息。</param>
    /// <param name="targetPath">保存路径。</param>
    /// <param name="progress">进度回调。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>任一下载源成功返回 <c>true</c>。</returns>
    private async Task<bool> TryDownloadAsync(
        CoreReleaseInfo release,
        string targetPath,
        IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        var sources = new List<string> { release.DownloadUrl };
        sources.AddRange(DownloadMirrors.Select(mirror => mirror + release.DownloadUrl));

        foreach (var source in sources)
        {
            try
            {
                _logger.LogInformation("下载内核：{Source}", source);
                using var response = await _http.GetAsync(
                    source,
                    HttpCompletionOption.ResponseHeadersRead,
                    cancellationToken).ConfigureAwait(false);

                if (!response.IsSuccessStatusCode)
                {
                    _logger.LogWarning("下载源返回 {Code}：{Source}", (int)response.StatusCode, source);
                    continue;
                }

                var total = response.Content.Headers.ContentLength ?? release.Size;
                await using (var input = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false))
                await using (var output = File.Create(targetPath))
                {
                    var buffer = new byte[81920];
                    long copied = 0;
                    int read;
                    while ((read = await input.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                    {
                        await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                        copied += read;
                        if (total > 0)
                        {
                            progress?.Report(Math.Clamp((double)copied / total, 0, 1));
                        }
                    }
                }

                return true;
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or TaskCanceledException)
            {
                _logger.LogWarning(ex, "下载源失败：{Source}", source);
            }
        }

        _logger.LogError("所有下载源均失败，请检查网络或在「设置 → 内核」中本地导入内核");
        return false;
    }

    /// <summary>
    /// 从本地文件安装内核（用户手动导入）。
    /// </summary>
    /// <param name="sourcePath">用户选择的内核文件（zip 或可执行文件）。</param>
    /// <returns>安装后的路径。</returns>
    public string InstallFromFile(string sourcePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        var extension = Path.GetExtension(sourcePath).ToLowerInvariant();
        if (extension is ".zip" or ".gz")
        {
            return Extract(sourcePath, Path.GetFileName(sourcePath));
        }

        var target = _paths.CoreExecutable;
        File.Copy(sourcePath, target, overwrite: true);
        EnsureExecutable(target);
        return target;
    }

    /// <summary>
    /// 选择适配当前平台的发布资产。
    /// </summary>
    /// <param name="root">GitHub Release JSON 根节点。</param>
    /// <returns>资产信息；无匹配返回 <c>null</c>。</returns>
    private static (string Name, string Url, long Size)? PickAsset(JsonElement root)
    {
        if (!root.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var os = OperatingSystem.IsWindows() ? "windows" : OperatingSystem.IsMacOS() ? "darwin" : "linux";
        var arch = RuntimeInformation.ProcessArchitecture switch
        {
            Architecture.Arm64 => "arm64",
            Architecture.X86 => "386",
            Architecture.Arm => "armv7",
            _ => "amd64",
        };
        var extension = OperatingSystem.IsWindows() ? ".zip" : ".gz";

        var candidates = new List<(string Name, string Url, long Size, int Rank)>();
        foreach (var asset in assets.EnumerateArray())
        {
            var name = asset.TryGetProperty("name", out var n) ? n.GetString() ?? string.Empty : string.Empty;
            var url = asset.TryGetProperty("browser_download_url", out var u) ? u.GetString() ?? string.Empty : string.Empty;
            var size = asset.TryGetProperty("size", out var s) && s.TryGetInt64(out var sizeValue) ? sizeValue : 0;

            if (!name.StartsWith($"mihomo-{os}-", StringComparison.OrdinalIgnoreCase)
                || !name.Contains(arch, StringComparison.OrdinalIgnoreCase)
                || !name.EndsWith(extension, StringComparison.OrdinalIgnoreCase)
                || name.Contains("go1", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            // 优先级：通用版本 > CPU 微架构优化版（-v1-/-v2-/-v3-）> 老 CPU 兼容版（compatible）。
            var rank = name.Contains("compatible", StringComparison.OrdinalIgnoreCase) ? 2
                : name.Contains("-v1-", StringComparison.OrdinalIgnoreCase)
                  || name.Contains("-v2-", StringComparison.OrdinalIgnoreCase)
                  || name.Contains("-v3-", StringComparison.OrdinalIgnoreCase) ? 1
                : 0;
            candidates.Add((name, url, size, rank));
        }

        if (candidates.Count == 0)
        {
            return null;
        }

        var best = candidates.OrderBy(c => c.Rank).First();
        return (best.Name, best.Url, best.Size);
    }

    /// <summary>
    /// 解压 zip / gz 到内核目录。
    /// </summary>
    /// <param name="archivePath">压缩包路径。</param>
    /// <param name="assetName">原始资产名（用于判定格式）。</param>
    /// <returns>内核可执行文件路径。</returns>
    private string Extract(string archivePath, string assetName)
    {
        var target = _paths.CoreExecutable;
        var isZip = assetName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);

        if (isZip)
        {
            using var archive = ZipFile.OpenRead(archivePath);
            var entry = archive.Entries.FirstOrDefault(e =>
                    e.Name.Contains("mihomo", StringComparison.OrdinalIgnoreCase)
                    && !e.Name.Contains("compatible", StringComparison.OrdinalIgnoreCase)
                    && !e.Name.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)
                    && !e.Name.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
                ?? archive.Entries.FirstOrDefault(e => e.Name.Length > 0);

            if (entry is null)
            {
                throw new InvalidDataException("内核压缩包中没有可执行文件");
            }

            entry.ExtractToFile(target, overwrite: true);
        }
        else
        {
            using var compressed = File.OpenRead(archivePath);
            using var gzip = new GZipStream(compressed, CompressionMode.Decompress);
            using var output = File.Create(target);
            gzip.CopyTo(output);
        }

        EnsureExecutable(target);
        _logger.LogInformation("内核已安装：{Path}", target);
        return target;
    }

    /// <summary>
    /// 在类 Unix 平台设置可执行权限。
    /// </summary>
    /// <param name="path">文件路径。</param>
    private static void EnsureExecutable(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        try
        {
            var mode = File.GetUnixFileMode(path);
            File.SetUnixFileMode(path, mode | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute);
        }
        catch (IOException)
        {
            // 权限设置失败时忽略，由启动阶段给出可执行性错误。
        }
    }
}
