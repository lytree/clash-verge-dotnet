using ClashVerge.Core;
using ClashVerge.Core.Infrastructure;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;
using Wails.Net.Application.Bindings;

namespace ClashVerge.App.Services;

/// <summary>
/// <c>clash://</c> 深链服务：把订阅链接注册为系统协议，并处理启动参数与第二实例转发的链接。
/// <para>
/// Windows 写入 <c>HKCU\Software\Classes\clash</c>（当前用户，不需要管理员权限）；
/// Linux 写入 <c>~/.local/share/applications/clash-handler.desktop</c>。
/// </para>
/// </summary>
public sealed class DeepLinkService
{
    private const string Scheme = DeepLinkParser.Scheme;

    private readonly VergeStore _store;
    private readonly ProfileService _profiles;
    private readonly ILogger<DeepLinkService> _logger;

    /// <summary>
    /// 构造深链服务。
    /// </summary>
    /// <param name="store">状态仓库。</param>
    /// <param name="profiles">订阅服务（导入链接时复用其完整流程）。</param>
    /// <param name="logger">日志。</param>
    public DeepLinkService(VergeStore store, ProfileService profiles, ILogger<DeepLinkService> logger)
    {
        _store = store;
        _profiles = profiles;
        _logger = logger;
    }

    /// <summary>
    /// 协议是否已由本应用注册。
    /// </summary>
    /// <returns>已注册返回 <c>true</c>。</returns>
    [Binding]
    public bool IsRegistered() => IsOurs(ReadOwner());

    /// <summary>
    /// 读取协议注册状态（区分「本应用已注册」「被其它程序占用」「未注册」）。
    /// </summary>
    /// <returns>状态快照。</returns>
    [Binding]
    public DeepLinkStateDto GetState()
    {
        var owner = ReadOwner();
        return new DeepLinkStateDto(IsOurs(owner), owner is not null && !IsOurs(owner), owner);
    }

    /// <summary>
    /// 注册协议处理器。
    /// </summary>
    /// <returns>操作结果。</returns>
    [Binding]
    public OperationResult Register() => Register(force: false);

    /// <summary>
    /// 强制注册协议处理器（覆盖其它程序已占用的 <c>clash://</c>）。
    /// </summary>
    /// <returns>操作结果。</returns>
    [Binding]
    public OperationResult RegisterForce() => Register(force: true);

    /// <summary>
    /// 注册协议处理器。
    /// </summary>
    /// <param name="force">是否覆盖其它程序的注册。</param>
    /// <returns>操作结果。</returns>
    public OperationResult Register(bool force)
    {
        try
        {
            var owner = ReadOwner();
            if (owner is not null && !IsOurs(owner) && !force)
            {
                // 不静默抢占别的客户端（例如已安装的 Clash Verge）。
                return OperationResult.Fail($"clash:// 已被其它程序占用：{owner}");
            }

            if (OperatingSystem.IsWindows())
            {
                RegisterWindows();
            }
            else if (OperatingSystem.IsLinux())
            {
                RegisterLinux();
            }
            else
            {
                return OperationResult.Fail("当前平台暂不支持注册 clash:// 协议");
            }

            return OperationResult.Success("clash:// 协议已注册");
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
            _logger.LogWarning(ex, "注册深链协议失败");
            return OperationResult.Fail($"注册失败：{ex.Message}");
        }
    }

    /// <summary>
    /// 注销协议处理器。
    /// </summary>
    /// <returns>操作结果。</returns>
    [Binding]
    public OperationResult Unregister()
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                Registry.CurrentUser.DeleteSubKeyTree($@"Software\Classes\{Scheme}", throwOnMissingSubKey: false);
            }
            else if (OperatingSystem.IsLinux())
            {
                var path = LinuxDesktopFile();
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }

            return OperationResult.Success("clash:// 协议已注销");
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
            return OperationResult.Fail($"注销失败：{ex.Message}");
        }
    }

    /// <summary>
    /// 读取启动命令行中的深链目标。
    /// </summary>
    /// <returns>解析结果；没有则返回 <c>null</c>。</returns>
    public DeepLinkRequest? GetStartupRequest()
        => DeepLinkParser.TryParseArgs(Environment.GetCommandLineArgs().Skip(1), out var request) ? request : null;

    /// <summary>
    /// 处理深链：导入订阅并切换为当前配置。
    /// </summary>
    /// <param name="text">深链或订阅地址。</param>
    /// <returns>操作结果。</returns>
    public async Task<OperationResult> HandleAsync(string? text)
    {
        if (!DeepLinkParser.TryParse(text, out var request))
        {
            return OperationResult.Fail("无法识别的 clash:// 链接");
        }

        _logger.LogInformation("处理深链导入：{Url}", request.Url);
        var result = await _profiles.AddFromUrlAsync(request.Url, request.Name).ConfigureAwait(false);
        if (result.Ok)
        {
            _store.Publish("cv:notify", new { title = "深链导入", message = result.Message });
        }

        return result;
    }

    /// <summary>
    /// 读取当前注册的命令行（用于判断协议归属）。
    /// </summary>
    /// <returns>命令行文本；未注册返回 <c>null</c>。</returns>
    private static string? ReadOwner()
    {
        if (OperatingSystem.IsWindows())
        {
            using var key = Registry.CurrentUser.OpenSubKey($@"Software\Classes\{Scheme}\shell\open\command");
            return key?.GetValue(string.Empty) as string;
        }

        var path = LinuxDesktopFile();
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            return File.ReadLines(path).FirstOrDefault(line => line.StartsWith("Exec=", StringComparison.Ordinal));
        }
        catch (IOException)
        {
            return null;
        }
    }

    /// <summary>
    /// 判断命令行是否指向当前进程。
    /// </summary>
    /// <param name="command">命令行文本。</param>
    /// <returns>指向本应用返回 <c>true</c>。</returns>
    private static bool IsOurs(string? command)
    {
        if (string.IsNullOrWhiteSpace(command))
        {
            return false;
        }

        var exe = Environment.ProcessPath;
        if (!string.IsNullOrWhiteSpace(exe))
        {
            return command.Contains(exe, StringComparison.OrdinalIgnoreCase);
        }

        var name = Path.GetFileNameWithoutExtension(exe ?? "ClashVerge.Net");
        return command.Contains(name, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 注册 Windows 协议处理器（当前用户）。
    /// </summary>
    private void RegisterWindows()
    {
        var exe = Environment.ProcessPath ?? throw new InvalidOperationException("无法获取应用路径");

        using var key = Registry.CurrentUser.CreateSubKey($@"Software\Classes\{Scheme}")
            ?? throw new InvalidOperationException("无法写入注册表");
        key.SetValue(string.Empty, $"URL:{Scheme} Protocol");
        key.SetValue("URL Protocol", string.Empty);

        using (var iconKey = key.CreateSubKey("DefaultIcon"))
        {
            iconKey?.SetValue(string.Empty, $"\"{exe}\",0");
        }

        using var commandKey = key.CreateSubKey(@"shell\open\command");
        commandKey?.SetValue(string.Empty, $"\"{exe}\" \"%1\"");
    }

    /// <summary>
    /// 注册 Linux 协议处理器。
    /// </summary>
    private void RegisterLinux()
    {
        var exe = Environment.ProcessPath ?? throw new InvalidOperationException("无法获取应用路径");
        var path = LinuxDesktopFile();
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(path, $"""
            [Desktop Entry]
            Type=Application
            Name=ClashVerge.Net
            Exec="{exe}" %u
            Terminal=false
            MimeType=x-scheme-handler/{Scheme};
            NoDisplay=true
            """);
    }

    /// <summary>
    /// Linux 协议桌面文件路径。
    /// </summary>
    /// <returns>绝对路径。</returns>
    private static string LinuxDesktopFile()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return Path.Combine(home, ".local", "share", "applications", $"{Scheme}-handler.desktop");
    }
}
