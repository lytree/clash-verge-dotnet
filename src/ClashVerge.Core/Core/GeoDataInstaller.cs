using ClashVerge.Core.Infrastructure;
using Microsoft.Extensions.Logging;

namespace ClashVerge.Core.Core;

/// <summary>
/// 地理数据库安装器：补齐 <c>geoip.dat</c> / <c>geosite.dat</c> / <c>country.mmdb</c>。
/// <para>
/// mihomo 启动时若在 <c>-d</c> 工作目录找不到 GeoIP.dat 会尝试自行在线下载，
/// 一旦网络受限就会 <c>fatal: load GeoIP dns fallback filter error</c> 直接退出。
/// clash-verge-rev 的做法是随应用准备好 geodata；这里同样在启动内核前确保文件存在，
/// 从而把「内核能否启动」与外网可达性解耦。
/// </para>
/// </summary>
public sealed class GeoDataInstaller
{
    private const string ReleaseBase = "https://github.com/MetaCubeX/meta-rules-dat/releases/download/latest/";

    /// <summary>需要的地理数据文件（文件名, 直链）。</summary>
    private static readonly (string Name, string Url)[] Assets =
    [
        ("geoip.dat", ReleaseBase + "geoip.dat"),
        ("geosite.dat", ReleaseBase + "geosite.dat"),
        ("country.mmdb", ReleaseBase + "country.mmdb"),
    ];

    /// <summary>判定文件有效的最小字节数，避免把错误页当作数据文件。</summary>
    private const long MinimumSize = 512 * 1024;

    private readonly AppPaths _paths;
    private readonly ILogger<GeoDataInstaller> _logger;
    private readonly HttpClient _http;

    /// <summary>
    /// 构造安装器。
    /// </summary>
    /// <param name="paths">目录布局。</param>
    /// <param name="logger">日志。</param>
    /// <param name="httpClient">HTTP 客户端（可选）。</param>
    public GeoDataInstaller(AppPaths paths, ILogger<GeoDataInstaller> logger, HttpClient? httpClient = null)
    {
        _paths = paths;
        _logger = logger;
        _http = httpClient ?? new HttpClient(new SocketsHttpHandler { UseProxy = false })
        {
            Timeout = TimeSpan.FromMinutes(5),
        };
    }

    /// <summary>
    /// 判断 geoip.dat 与 geosite.dat 是否都已就绪。
    /// </summary>
    /// <returns>就绪返回 <c>true</c>。</returns>
    public bool IsInstalled()
    {
        return Assets
            .Where(asset => asset.Name != "country.mmdb")
            .All(asset => IsValid(Path.Combine(_paths.CoreDir, asset.Name)));
    }

    /// <summary>
    /// 确保地理数据齐全：缺失或过小的文件按镜像顺序重新下载。
    /// </summary>
    /// <param name="progress">进度回调（0-1，按已完成文件数计）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <param name="force">是否强制重新下载（用于手动更新）。</param>
    /// <returns>geoip.dat 与 geosite.dat 均可用时返回 <c>true</c>。</returns>
    public async Task<bool> EnsureAsync(
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default,
        bool force = false)
    {
        Directory.CreateDirectory(_paths.CoreDir);

        // 注意：force 时不能预先删除旧文件——下载走的是「临时文件 + 原子替换」，
        // 若先删再下，一旦所有镜像都失败就会留下一个没有 GeoIP 的目录，内核将无法启动。
        // 三个文件并发下载：串行时 geoip 16MB + geosite 4MB + mmdb 7MB 会让「更新」按钮等上数分钟。
        var completed = 0;
        var gate = new object();

        void Advance()
        {
            int done;
            lock (gate)
            {
                done = ++completed;
            }

            progress?.Report((double)done / Assets.Length);
        }

        await Task.WhenAll(Assets.Select(async asset =>
        {
            cancellationToken.ThrowIfCancellationRequested();

            var target = Path.Combine(_paths.CoreDir, asset.Name);
            if (!force && IsValid(target))
            {
                Advance();
                return;
            }

            var ok = await DownloadAsync(asset.Url, target, cancellationToken).ConfigureAwait(false);
            if (!ok && asset.Name != "country.mmdb")
            {
                _logger.LogError("地理数据 {Name} 下载失败，内核可能无法启动", asset.Name);
            }

            Advance();
        })).ConfigureAwait(false);

        return IsInstalled();
    }

    /// <summary>
    /// 依次尝试直连与镜像下载单个文件，成功后原子替换目标文件。
    /// </summary>
    /// <param name="url">原始直链。</param>
    /// <param name="target">目标路径。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>下载成功返回 <c>true</c>。</returns>
    private async Task<bool> DownloadAsync(string url, string target, CancellationToken cancellationToken)
    {
        var temp = target + ".download";

        foreach (var candidate in GitHubMirror.Candidates(url))
        {
            try
            {
                _logger.LogInformation("下载地理数据：{Source}", candidate);

                using var response = await _http
                    .GetAsync(candidate, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                    .ConfigureAwait(false);

                if (!response.IsSuccessStatusCode)
                {
                    _logger.LogWarning("下载源返回 {Code}：{Source}", (int)response.StatusCode, candidate);
                    continue;
                }

                await using (var input = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false))
                await using (var output = File.Create(temp))
                {
                    await input.CopyToAsync(output, cancellationToken).ConfigureAwait(false);
                }

                if (!IsValid(temp))
                {
                    _logger.LogWarning("下载内容过小，判定失败：{Source}", candidate);
                    continue;
                }

                File.Move(temp, target, overwrite: true);
                _logger.LogInformation("地理数据就绪：{Path}", target);
                return true;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "下载地理数据失败：{Source}", candidate);
            }
        }

        TryDelete(temp);
        return false;
    }

    private static bool IsValid(string path)
    {
        var info = new FileInfo(path);
        return info.Exists && info.Length >= MinimumSize;
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException)
        {
            // 忽略清理失败。
        }
    }
}
