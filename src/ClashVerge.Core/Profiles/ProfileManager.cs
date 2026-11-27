using System.Net.Http.Headers;
using System.Text;
using ClashVerge.Core.Configuration;
using ClashVerge.Core.Infrastructure;
using ClashVerge.Core.Models;
using Microsoft.Extensions.Logging;

namespace ClashVerge.Core.Profiles;

/// <summary>
/// 订阅（Profile）管理器：下载、导入、更新、排序、内容读写与订阅用量解析。
/// <para>
/// 订阅内容统一落盘为 <c>profiles/&lt;id&gt;.yaml</c>；<c>profiles.json</c> 只保存元数据，
/// 便于用户直接编辑配置而不影响列表结构。
/// </para>
/// </summary>
public sealed class ProfileManager
{
    private readonly AppPaths _paths;
    private readonly VergeStore _store;
    private readonly ILogger<ProfileManager> _logger;
    private readonly HttpClient _http;

    /// <summary>
    /// 构造订阅管理器。
    /// </summary>
    /// <param name="paths">目录布局。</param>
    /// <param name="store">状态仓库。</param>
    /// <param name="logger">日志。</param>
    public ProfileManager(AppPaths paths, VergeStore store, ILogger<ProfileManager> logger)
    {
        _paths = paths;
        _store = store;
        _logger = logger;
        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
    }

    /// <summary>
    /// 列出全部订阅（快照）。
    /// </summary>
    /// <returns>订阅列表。</returns>
    public List<ProfileItem> List() => _store.SnapshotProfiles();

    /// <summary>
    /// 按 ID 查找订阅。
    /// </summary>
    /// <param name="id">订阅 ID。</param>
    /// <returns>订阅；不存在返回 <c>null</c>。</returns>
    public ProfileItem? Find(string id)
        => _store.SnapshotProfiles().FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.Ordinal));

    /// <summary>
    /// 读取订阅配置内容。
    /// </summary>
    /// <param name="id">订阅 ID。</param>
    /// <returns>YAML 文本；不存在返回 <c>null</c>。</returns>
    public string? ReadContent(string id)
    {
        var item = Find(id);
        var path = _paths.ResolveProfileFile(item?.FileName);
        if (path is null || !File.Exists(path))
        {
            return null;
        }

        try
        {
            return File.ReadAllText(path);
        }
        catch (IOException ex)
        {
            _logger.LogWarning(ex, "读取订阅内容失败：{Path}", path);
            return null;
        }
    }

    /// <summary>
    /// 读取订阅的 Merge 补丁。
    /// </summary>
    /// <param name="id">订阅 ID。</param>
    /// <returns>Merge YAML 文本；不存在返回 <c>null</c>。</returns>
    public string? ReadMerge(string id)
    {
        var path = Path.Combine(_paths.ProfilesDir, $"{id}.merge.yaml");
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            return File.ReadAllText(path);
        }
        catch (IOException)
        {
            return null;
        }
    }

    /// <summary>
    /// 保存订阅配置内容（用户在编辑器里修改后保存）。
    /// </summary>
    /// <param name="id">订阅 ID。</param>
    /// <param name="content">YAML 文本。</param>
    public void SaveContent(string id, string content)
    {
        var item = Find(id) ?? throw new InvalidOperationException("订阅不存在");
        var path = _paths.ResolveProfileFile(item.FileName) ?? throw new InvalidOperationException("订阅文件路径非法");
        File.WriteAllText(path, content, new UTF8Encoding(false));

        var nodeCount = CountNodes(content);
        _store.UpdateProfiles(list =>
        {
            var target = list.FirstOrDefault(p => p.Id == id);
            if (target is null)
            {
                return;
            }

            target.UpdatedAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            target.NodeCount = nodeCount;
        });
    }

    /// <summary>
    /// 保存 Merge 补丁。
    /// </summary>
    /// <param name="id">订阅 ID。</param>
    /// <param name="content">Merge YAML 文本；空字符串表示删除。</param>
    public void SaveMerge(string id, string content)
    {
        if (Find(id) is null)
        {
            throw new InvalidOperationException("订阅不存在");
        }

        var path = Path.Combine(_paths.ProfilesDir, $"{id}.merge.yaml");
        if (string.IsNullOrWhiteSpace(content))
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }

            return;
        }

        if (!YamlConfigDocument.TryParse(content, out _))
        {
            throw new InvalidOperationException("Merge 配置不是合法的 YAML 映射");
        }

        File.WriteAllText(path, content, new UTF8Encoding(false));
    }

    /// <summary>
    /// 读取订阅 Script（<c>profiles/&lt;id&gt;.js</c>）。
    /// </summary>
    /// <param name="id">订阅 ID。</param>
    /// <returns>脚本内容；不存在返回 <c>null</c>。</returns>
    public string? ReadScript(string id)
    {
        var path = Path.Combine(_paths.ProfilesDir, $"{id}.js");
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            return File.ReadAllText(path);
        }
        catch (IOException ex)
        {
            _logger.LogWarning(ex, "读取订阅脚本失败：{Path}", path);
            return null;
        }
    }

    /// <summary>
    /// 保存订阅 Script；内容为空时删除脚本文件（即关闭该订阅的脚本改写）。
    /// </summary>
    /// <param name="id">订阅 ID。</param>
    /// <param name="content">JS 文本。</param>
    public void SaveScript(string id, string content)
    {
        if (Find(id) is null)
        {
            throw new InvalidOperationException("订阅不存在");
        }

        var path = Path.Combine(_paths.ProfilesDir, $"{id}.js");
        if (string.IsNullOrWhiteSpace(content))
        {
            TryDelete(path);
            return;
        }

        // 先做一次语法检查（不执行），避免把明显写错的脚本落盘后每次启动都失败。
        if (!ScriptRunner.CanCompile(content, out var error))
        {
            throw new InvalidOperationException($"脚本语法错误：{error}");
        }

        File.WriteAllText(path, content, new UTF8Encoding(false));
    }

    /// <summary>
    /// 设置订阅图标（emoji 或短文本）。
    /// </summary>
    /// <param name="id">订阅 ID。</param>
    /// <param name="icon">图标文本；空字符串表示清除。</param>
    public void SetIcon(string id, string icon)
    {
        var normalized = (icon ?? string.Empty).Trim();
        if (normalized.Length > 4)
        {
            // 单个 emoji 通常是 1–2 个 UTF-16 码元（旗帜等为 4），限制长度避免塞入大段文本。
            normalized = normalized[..4];
        }

        _store.UpdateProfiles(list =>
        {
            var target = list.FirstOrDefault(p => p.Id == id);
            if (target is not null)
            {
                target.Icon = string.IsNullOrEmpty(normalized) ? null : normalized;
            }
        });

        _store.Publish("cv:profiles", List());
    }

    /// <summary>
    /// 导出订阅配置到 <c>exports/</c> 目录。
    /// </summary>
    /// <param name="id">订阅 ID。</param>
    /// <returns>导出文件路径。</returns>
    public string Export(string id)
    {
        var item = Find(id) ?? throw new InvalidOperationException("订阅不存在");
        var content = ReadContent(id) ?? throw new InvalidOperationException("订阅内容为空");
        var merge = ReadMerge(id);

        var directory = Path.Combine(_paths.Root, "exports");
        Directory.CreateDirectory(directory);

        var name = Sanitize(item.Name);
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture);
        var path = Path.Combine(directory, $"{name}-{stamp}.yaml");

        var text = string.IsNullOrWhiteSpace(merge)
            ? content
            : content + Environment.NewLine + "# ---- Merge 补丁 ----" + Environment.NewLine + merge;
        File.WriteAllText(path, text, new UTF8Encoding(false));
        return path;
    }

    /// <summary>
    /// 通过订阅链接添加配置。
    /// </summary>
    /// <param name="url">订阅链接。</param>
    /// <param name="name">显示名称（为空时自动推导）。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>新订阅。</returns>
    public async Task<ProfileItem> AddFromUrlAsync(string url, string? name, CancellationToken cancellationToken = default)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)
            || (uri.Scheme != "http" && uri.Scheme != "https"))
        {
            throw new InvalidOperationException("订阅链接必须是 http/https 地址");
        }

        var download = await DownloadAsync(uri, cancellationToken).ConfigureAwait(false);
        var displayName = string.IsNullOrWhiteSpace(name) ? uri.Host : name.Trim();
        var item = CreateEntry(displayName, "remote", uri.ToString(), download.Content, download.Usage, download.HomePage);
        return item;
    }

    /// <summary>
    /// 通过文本添加配置（粘贴 YAML / 链接列表）。
    /// </summary>
    /// <param name="text">配置文本。</param>
    /// <param name="name">显示名称。</param>
    /// <returns>新订阅。</returns>
    public ProfileItem AddFromText(string text, string name)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            throw new InvalidOperationException("配置内容不能为空");
        }

        return CreateEntry(string.IsNullOrWhiteSpace(name) ? "本地配置" : name.Trim(), "local", null, text, null, null);
    }

    /// <summary>
    /// 通过本地文件添加配置。
    /// </summary>
    /// <param name="filePath">文件路径。</param>
    /// <param name="name">显示名称。</param>
    /// <returns>新订阅。</returns>
    public ProfileItem AddFromFile(string filePath, string? name)
    {
        if (!File.Exists(filePath))
        {
            throw new InvalidOperationException("文件不存在");
        }

        var text = File.ReadAllText(filePath);
        var displayName = string.IsNullOrWhiteSpace(name) ? Path.GetFileNameWithoutExtension(filePath) : name.Trim();
        return CreateEntry(displayName, "local", null, text, null, null);
    }

    /// <summary>
    /// 更新指定订阅（重新下载并覆盖内容）。
    /// </summary>
    /// <param name="id">订阅 ID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>是否成功。</returns>
    public async Task<bool> UpdateAsync(string id, CancellationToken cancellationToken = default)
    {
        var item = Find(id);
        if (item is null || string.IsNullOrWhiteSpace(item.Url))
        {
            return false;
        }

        var uri = new Uri(item.Url);
        var download = await DownloadAsync(uri, cancellationToken).ConfigureAwait(false);
        var normalized = NormalizeContent(download.Content);

        var path = _paths.ResolveProfileFile(item.FileName)
            ?? throw new InvalidOperationException("订阅文件路径非法");
        File.WriteAllText(path, normalized, new UTF8Encoding(false));

        _store.UpdateProfiles(list =>
        {
            var target = list.FirstOrDefault(p => p.Id == id);
            if (target is null)
            {
                return;
            }

            target.UpdatedAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            target.NodeCount = CountNodes(normalized);
            target.Usage = download.Usage ?? target.Usage;
            target.HomePage = download.HomePage ?? target.HomePage;
        });

        _logger.LogInformation("订阅 {Name} 已更新", item.Name);
        return true;
    }

    /// <summary>
    /// 更新所有开启自动更新的订阅。
    /// </summary>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>成功更新的数量。</returns>
    public async Task<int> UpdateAllAsync(CancellationToken cancellationToken = default)
    {
        var targets = List().Where(p => p.AutoUpdate && !string.IsNullOrWhiteSpace(p.Url)).ToList();
        var updated = 0;
        foreach (var item in targets)
        {
            try
            {
                if (await UpdateAsync(item.Id, cancellationToken).ConfigureAwait(false))
                {
                    updated++;
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidOperationException or TaskCanceledException)
            {
                _logger.LogWarning(ex, "更新订阅 {Name} 失败", item.Name);
            }
        }

        if (updated > 0)
        {
            _store.Publish("cv:profiles", List());
        }

        return updated;
    }

    /// <summary>
    /// 删除订阅（同时删除其内容与 Merge 文件）。
    /// </summary>
    /// <param name="id">订阅 ID。</param>
    public void Remove(string id)
    {
        var item = Find(id);
        if (item is null)
        {
            return;
        }

        TryDelete(_paths.ResolveProfileFile(item.FileName));
        TryDelete(Path.Combine(_paths.ProfilesDir, $"{id}.merge.yaml"));
        TryDelete(Path.Combine(_paths.ProfilesDir, $"{id}.js"));

        _store.UpdateProfiles(list => list.RemoveAll(p => p.Id == id));
        if (_store.Settings.CurrentProfileId == id)
        {
            _store.Settings.CurrentProfileId = null;
            _store.SaveSettings();
        }
    }

    /// <summary>
    /// 重命名订阅。
    /// </summary>
    /// <param name="id">订阅 ID。</param>
    /// <param name="name">新名称。</param>
    public void Rename(string id, string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new InvalidOperationException("名称不能为空");
        }

        _store.UpdateProfiles(list =>
        {
            var target = list.FirstOrDefault(p => p.Id == id);
            if (target is not null)
            {
                target.Name = name.Trim();
            }
        });
    }

    /// <summary>
    /// 按给定 ID 顺序重排订阅。
    /// </summary>
    /// <param name="orderedIds">新的顺序。</param>
    public void Reorder(IReadOnlyList<string> orderedIds)
    {
        _store.UpdateProfiles(list =>
        {
            list.Sort((a, b) =>
            {
                var indexA = IndexOf(orderedIds, a.Id);
                var indexB = IndexOf(orderedIds, b.Id);
                if (indexA < 0 && indexB < 0)
                {
                    return 0;
                }

                if (indexA < 0)
                {
                    return 1;
                }

                if (indexB < 0)
                {
                    return -1;
                }

                return indexA.CompareTo(indexB);
            });
        });
    }

    /// <summary>
    /// 设置当前生效订阅。
    /// </summary>
    /// <param name="id">订阅 ID；<c>null</c> 表示取消选择。</param>
    public void SetCurrent(string? id)
    {
        if (id is not null && Find(id) is null)
        {
            throw new InvalidOperationException("订阅不存在");
        }

        _store.Settings.CurrentProfileId = id;
        _store.SaveSettings();
    }

    /// <summary>
    /// 统计配置中的节点数量。
    /// </summary>
    /// <param name="text">配置文本。</param>
    /// <returns>节点数量。</returns>
    public static int CountNodes(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return 0;
        }

        try
        {
            var document = YamlConfigDocument.Parse(text);
            return document.CountSequence("proxies");
        }
        catch (Exception ex) when (ex is YamlDotNet.Core.YamlException or IOException)
        {
            return 0;
        }
    }

    /// <summary>
    /// 创建订阅条目并落盘。
    /// </summary>
    /// <param name="name">名称。</param>
    /// <param name="kind">来源类型。</param>
    /// <param name="url">订阅链接。</param>
    /// <param name="rawContent">原始内容。</param>
    /// <param name="usage">用量信息。</param>
    /// <param name="homePage">机场首页。</param>
    /// <returns>新订阅。</returns>
    private ProfileItem CreateEntry(
        string name,
        string kind,
        string? url,
        string rawContent,
        SubscriptionUsage? usage,
        string? homePage)
    {
        var content = NormalizeContent(rawContent);
        var id = GenerateId();
        var fileName = $"{id}.yaml";
        var path = _paths.ResolveProfileFile(fileName) ?? throw new InvalidOperationException("订阅文件路径非法");
        File.WriteAllText(path, content, new UTF8Encoding(false));

        var item = new ProfileItem
        {
            Id = id,
            Name = name,
            Kind = kind,
            Url = url,
            FileName = fileName,
            UpdatedAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            NodeCount = CountNodes(content),
            Usage = usage,
            HomePage = homePage,
            AutoUpdate = kind == "remote",
        };

        _store.UpdateProfiles(list => list.Add(item));
        if (string.IsNullOrEmpty(_store.Settings.CurrentProfileId))
        {
            _store.Settings.CurrentProfileId = id;
            _store.SaveSettings();
        }

        _store.Publish("cv:profiles", List());
        return item;
    }

    /// <summary>
    /// 规范化订阅内容：Clash YAML 直接使用，分享链接列表转换为配置。
    /// </summary>
    /// <param name="rawContent">原始内容。</param>
    /// <returns>Clash YAML 配置。</returns>
    private static string NormalizeContent(string rawContent)
    {
        var text = rawContent.TrimStart('\uFEFF', ' ', '\r', '\n', '\t');
        if (NodeLinkParser.LooksLikeLinkList(text))
        {
            var converted = NodeLinkParser.ConvertToClashConfig(text);
            if (converted is null)
            {
                throw new InvalidOperationException("分享链接列表中没有可解析的节点");
            }

            return converted;
        }

        if (!YamlConfigDocument.TryParse(text, out _))
        {
            throw new InvalidOperationException("订阅内容不是合法的 YAML 配置");
        }

        return text;
    }

    /// <summary>
    /// 下载订阅内容并解析用量响应头。
    /// </summary>
    /// <param name="uri">订阅地址。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>内容与元信息。</returns>
    private async Task<(string Content, SubscriptionUsage? Usage, string? HomePage)> DownloadAsync(
        Uri uri,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        var userAgent = _store.Settings.SubscriptionUserAgent;
        if (!string.IsNullOrWhiteSpace(userAgent))
        {
            request.Headers.TryAddWithoutValidation("User-Agent", userAgent);
        }

        using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"订阅下载失败：HTTP {(int)response.StatusCode}");
        }

        var content = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        var usage = ParseUsage(response.Headers);
        string? homePage = null;
        if (response.Headers.TryGetValues("profile-web-page-url", out var values))
        {
            homePage = values.FirstOrDefault();
        }

        if (string.IsNullOrWhiteSpace(content))
        {
            throw new InvalidOperationException("订阅返回内容为空");
        }

        return (content, usage, homePage);
    }

    /// <summary>
    /// 解析 <c>subscription-userinfo</c> 响应头。
    /// </summary>
    /// <param name="headers">响应头。</param>
    /// <returns>用量信息；无该头时返回 <c>null</c>。</returns>
    private static SubscriptionUsage? ParseUsage(HttpResponseHeaders headers)
    {
        if (!headers.TryGetValues("subscription-userinfo", out var values))
        {
            return null;
        }

        var usage = new SubscriptionUsage();
        foreach (var part in (values.FirstOrDefault() ?? string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var pair = part.Split('=', 2);
            if (pair.Length != 2 || !long.TryParse(pair[1].Trim(), out var value))
            {
                continue;
            }

            switch (pair[0].Trim())
            {
                case "upload":
                    usage.Upload = value;
                    break;
                case "download":
                    usage.Download = value;
                    break;
                case "total":
                    usage.Total = value;
                    break;
                case "expire":
                    usage.Expire = value;
                    break;
            }
        }

        return usage;
    }

    /// <summary>
    /// 生成订阅 ID（时间戳 + 短随机串，便于排序且可读）。
    /// </summary>
    /// <returns>ID 字符串。</returns>
    private static string GenerateId()
        => $"{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}{Random.Shared.Next(100, 999)}";

    /// <summary>
    /// 在 ID 列表中查找索引。
    /// </summary>
    /// <param name="ids">ID 列表。</param>
    /// <param name="id">目标 ID。</param>
    /// <returns>索引；未找到返回 -1。</returns>
    private static int IndexOf(IReadOnlyList<string> ids, string id)
    {
        for (var i = 0; i < ids.Count; i++)
        {
            if (string.Equals(ids[i], id, StringComparison.Ordinal))
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>
    /// 把订阅名转换为安全的文件名片段。
    /// </summary>
    /// <param name="name">订阅名。</param>
    /// <returns>可用于文件名的文本。</returns>
    private static string Sanitize(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var builder = new StringBuilder(name.Length);
        foreach (var ch in name)
        {
            builder.Append(invalid.Contains(ch) ? '_' : ch);
        }

        var text = builder.ToString().Trim();
        return string.IsNullOrEmpty(text) ? "profile" : text;
    }

    /// <summary>
    /// 静默删除文件。
    /// </summary>
    /// <param name="path">文件路径（可为空）。</param>
    private static void TryDelete(string? path)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
        {
            return;
        }

        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
            // 删除失败不阻塞列表更新。
        }
    }
}
