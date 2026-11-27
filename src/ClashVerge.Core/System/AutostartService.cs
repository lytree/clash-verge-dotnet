using Microsoft.Extensions.Logging;
using Microsoft.Win32;

namespace ClashVerge.Core.SystemIntegration;

/// <summary>
/// 开机自启服务：按平台写入对应的自启动项。
/// <list type="bullet">
/// <item>Windows：<c>HKCU\Software\Microsoft\Windows\CurrentVersion\Run</c>；</item>
/// <item>Linux：<c>~/.config/autostart/*.desktop</c>；</item>
/// <item>macOS：<c>~/Library/LaunchAgents/*.plist</c>。</item>
/// </list>
/// </summary>
public sealed class AutostartService
{
    private const string WindowsRunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string AppKey = "ClashVergeNet";

    private readonly ILogger<AutostartService> _logger;

    /// <summary>
    /// 构造自启服务。
    /// </summary>
    /// <param name="logger">日志。</param>
    public AutostartService(ILogger<AutostartService> logger)
    {
        _logger = logger;
    }

    /// <summary>
    /// 查询是否已开启开机自启。
    /// </summary>
    /// <returns>已开启返回 <c>true</c>。</returns>
    public bool IsEnabled()
    {
        if (OperatingSystem.IsWindows())
        {
            using var key = Registry.CurrentUser.OpenSubKey(WindowsRunKey);
            return key?.GetValue(AppKey) is string value && !string.IsNullOrWhiteSpace(value);
        }

        var path = GetUnixAutostartPath();
        return path is not null && File.Exists(path);
    }

    /// <summary>
    /// 开启或关闭开机自启。
    /// </summary>
    /// <param name="enable">是否开启。</param>
    /// <returns>操作后是否处于期望状态。</returns>
    public bool Set(bool enable)
    {
        try
        {
            return OperatingSystem.IsWindows() ? SetWindows(enable) : SetUnix(enable);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException
            or System.ComponentModel.Win32Exception or PlatformNotSupportedException)
        {
            _logger.LogError(ex, "设置开机自启失败");
            return false;
        }
    }

    /// <summary>
    /// Windows 注册表自启动项。
    /// </summary>
    /// <param name="enable">是否开启。</param>
    /// <returns>是否成功。</returns>
    private bool SetWindows(bool enable)
    {
        using var key = Registry.CurrentUser.OpenSubKey(WindowsRunKey, writable: true)
            ?? Registry.CurrentUser.CreateSubKey(WindowsRunKey, writable: true);

        if (enable)
        {
            var exe = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exe))
            {
                return false;
            }

            key.SetValue(AppKey, $"\"{exe}\" --silent", RegistryValueKind.String);
        }
        else
        {
            key.DeleteValue(AppKey, throwOnMissingValue: false);
        }

        _logger.LogInformation("开机自启已{State}", enable ? "开启" : "关闭");
        return IsEnabled() == enable;
    }

    /// <summary>
    /// Linux / macOS 自启动文件。
    /// </summary>
    /// <param name="enable">是否开启。</param>
    /// <returns>是否成功。</returns>
    private bool SetUnix(bool enable)
    {
        var path = GetUnixAutostartPath();
        var exe = Environment.ProcessPath;
        if (path is null || string.IsNullOrWhiteSpace(exe))
        {
            return false;
        }

        if (!enable)
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }

            return !File.Exists(path);
        }

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, OperatingSystem.IsMacOS() ? BuildPlist(exe) : BuildDesktopEntry(exe));
        return File.Exists(path);
    }

    /// <summary>
    /// 计算自启动文件路径。
    /// </summary>
    /// <returns>路径；不支持的平台返回 <c>null</c>。</returns>
    private static string? GetUnixAutostartPath()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (string.IsNullOrEmpty(home))
        {
            return null;
        }

        if (OperatingSystem.IsMacOS())
        {
            return Path.Combine(home, "Library", "LaunchAgents", "net.clashverge.desktop.plist");
        }

        if (OperatingSystem.IsLinux())
        {
            return Path.Combine(home, ".config", "autostart", "clash-verge-net.desktop");
        }

        return null;
    }

    /// <summary>
    /// 生成 XDG 桌面入口。
    /// </summary>
    /// <param name="exe">可执行文件路径。</param>
    /// <returns>desktop 文件内容。</returns>
    private static string BuildDesktopEntry(string exe) =>
        $"""
        [Desktop Entry]
        Type=Application
        Name=ClashVerge.Net
        Comment=Clash Meta GUI
        Exec="{exe}"
        Terminal=false
        X-GNOME-Autostart-enabled=true
        """;

    /// <summary>
    /// 生成 LaunchAgent plist。
    /// </summary>
    /// <param name="exe">可执行文件路径。</param>
    /// <returns>plist 内容。</returns>
    private static string BuildPlist(string exe) =>
        $"""
        <?xml version="1.0" encoding="UTF-8"?>
        <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
        <plist version="1.0">
        <dict>
            <key>Label</key>
            <string>net.clashverge.desktop</string>
            <key>ProgramArguments</key>
            <array>
                <string>{exe}</string>
            </array>
            <key>RunAtLoad</key>
            <true/>
        </dict>
        </plist>
        """;
}
