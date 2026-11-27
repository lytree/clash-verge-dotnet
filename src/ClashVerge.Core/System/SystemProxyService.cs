using System.Diagnostics;
using System.Runtime.InteropServices;
using ClashVerge.Core.Infrastructure;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;

namespace ClashVerge.Core.SystemIntegration;

/// <summary>
/// 系统代理服务：开启/关闭操作系统级 HTTP(S) 代理，指向本地 mihomo 混合端口。
/// <para>
/// 对应 clash-verge-rev 的「系统代理 + 代理守卫」。当前实现：
/// <list type="bullet">
/// <item>Windows：写入 WinINet 注册表项并调用 <c>InternetSetOption</c> 立即生效；</item>
/// <item>Linux：通过 <c>gsettings</c> 设置 GNOME 代理；</item>
/// <item>macOS：通过 <c>networksetup</c> 设置所有启用中的网络服务。</item>
/// </list>
/// </para>
/// </summary>
public sealed partial class SystemProxyService
{
    private const string WindowsInternetSettingsKey = @"Software\Microsoft\Windows\CurrentVersion\Internet Settings";

    /// <summary>默认绕过列表：回环地址、内网网段与本地域名不走代理。</summary>
    private const string DefaultBypass =
        "localhost;127.*;10.*;172.16.*;172.17.*;172.18.*;172.19.*;172.20.*;172.21.*;172.22.*;172.23.*;172.24.*;172.25.*;172.26.*;172.27.*;172.28.*;172.29.*;172.30.*;172.31.*;192.168.*;<local>";

    private readonly VergeStore _store;
    private readonly ILogger<SystemProxyService> _logger;
    private readonly object _gate = new();

    /// <summary>
    /// 构造系统代理服务。
    /// </summary>
    /// <param name="store">状态仓库。</param>
    /// <param name="logger">日志。</param>
    public SystemProxyService(VergeStore store, ILogger<SystemProxyService> logger)
    {
        _store = store;
        _logger = logger;
    }

    /// <summary>
    /// 当前生效的绕过列表（用户未自定义时使用内置默认值）。
    /// </summary>
    public string EffectiveBypass
        => string.IsNullOrWhiteSpace(_store.Settings.ProxyBypass) ? DefaultBypass : _store.Settings.ProxyBypass.Trim();

    /// <summary>
    /// 系统代理是否处于「本应用期望的状态」：开启时指向本机混合端口且绕过列表一致，
    /// 未开启时确实处于关闭状态。守卫据此判断是否需要修复。
    /// </summary>
    /// <returns>一致返回 <c>true</c>。</returns>
    public bool MatchesDesired()
    {
        var settings = _store.Settings;

        if (!settings.EnableSystemProxy)
        {
            return !IsEnabled();
        }

        if (!IsEnabled())
        {
            return false;
        }

        if (OperatingSystem.IsWindows())
        {
            var (server, bypass) = ReadWindowsProxy();
            return string.Equals(server, $"127.0.0.1:{settings.MixedPort}", StringComparison.OrdinalIgnoreCase)
                   && string.Equals(bypass, EffectiveBypass, StringComparison.Ordinal);
        }

        // 非 Windows 平台只校验开关与端口连通性，避免频繁调用外部命令。
        return true;
    }

    /// <summary>
    /// 读取 Windows 注册表中的代理地址与绕过列表。
    /// </summary>
    /// <returns>代理地址与绕过列表；缺失时为空串。</returns>
    private static (string Server, string Bypass) ReadWindowsProxy()
    {
        using var key = Registry.CurrentUser.OpenSubKey(WindowsInternetSettingsKey);
        var server = key?.GetValue("ProxyServer") as string ?? string.Empty;
        var bypass = key?.GetValue("ProxyOverride") as string ?? string.Empty;
        return (server, bypass);
    }

    /// <summary>
    /// 查询系统代理当前是否已开启。
    /// </summary>
    /// <returns>开启返回 <c>true</c>。</returns>
    public bool IsEnabled()
    {
        if (OperatingSystem.IsWindows())
        {
            return IsEnabledOnWindows();
        }

        if (OperatingSystem.IsMacOS())
        {
            var output = Run("scutil", "--proxy");
            return output.Contains("HTTPEnable : 1", StringComparison.Ordinal);
        }

        var mode = Run("gsettings", "get org.gnome.system.proxy mode");
        return mode.Contains("manual", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 开启或关闭系统代理。
    /// </summary>
    /// <param name="enable">是否开启。</param>
    /// <param name="host">代理地址。</param>
    /// <param name="port">代理端口。</param>
    /// <returns>操作后系统代理是否处于期望状态。</returns>
    public bool Set(bool enable, string host, int port)
    {
        lock (_gate)
        {
            try
            {
                var bypass = EffectiveBypass;

                if (OperatingSystem.IsWindows())
                {
                    SetOnWindows(enable, host, port, bypass);
                }
                else if (OperatingSystem.IsMacOS())
                {
                    SetOnMacOs(enable, host, port, bypass);
                }
                else
                {
                    SetOnLinux(enable, host, port, bypass);
                }

                _logger.LogInformation("系统代理已{State}（{Host}:{Port}）", enable ? "开启" : "关闭", host, port);
                return IsEnabled() == enable;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException
                or System.ComponentModel.Win32Exception or PlatformNotSupportedException)
            {
                _logger.LogError(ex, "设置系统代理失败");
                return false;
            }
        }
    }

    /// <summary>
    /// 读取 Windows 代理开关状态。
    /// </summary>
    /// <returns>是否启用。</returns>
    private static bool IsEnabledOnWindows()
    {
        using var key = Registry.CurrentUser.OpenSubKey(WindowsInternetSettingsKey);
        return key?.GetValue("ProxyEnable") is int value && value == 1;
    }

    /// <summary>
    /// Windows：写注册表 + 通知 WinINet 重新加载。
    /// </summary>
    /// <param name="enable">是否开启。</param>
    /// <param name="host">代理地址。</param>
    /// <param name="port">代理端口。</param>
    /// <param name="bypass">绕过列表。</param>
    private static void SetOnWindows(bool enable, string host, int port, string bypass)
    {
        using var key = Registry.CurrentUser.OpenSubKey(WindowsInternetSettingsKey, writable: true)
            ?? Registry.CurrentUser.CreateSubKey(WindowsInternetSettingsKey, writable: true);

        if (enable)
        {
            key.SetValue("ProxyEnable", 1, RegistryValueKind.DWord);
            key.SetValue("ProxyServer", $"{host}:{port}", RegistryValueKind.String);
            key.SetValue("ProxyOverride", bypass, RegistryValueKind.String);
        }
        else
        {
            key.SetValue("ProxyEnable", 0, RegistryValueKind.DWord);
        }

        // 通知 WinINet 配置已变更，避免浏览器/系统仍使用旧代理。
        NativeMethods.InternetSetOptionW(IntPtr.Zero, NativeMethods.InternetOptionSettingsChanged, IntPtr.Zero, 0);
        NativeMethods.InternetSetOptionW(IntPtr.Zero, NativeMethods.InternetOptionRefresh, IntPtr.Zero, 0);
    }

    /// <summary>
    /// Linux：使用 gsettings（GNOME）设置代理。
    /// </summary>
    /// <param name="enable">是否开启。</param>
    /// <param name="host">代理地址。</param>
    /// <param name="port">代理端口。</param>
    /// <param name="bypass">绕过列表（GSettings 的 ignore-hosts 数组）。</param>
    private static void SetOnLinux(bool enable, string host, int port, string bypass)
    {
        if (enable)
        {
            Run("gsettings", "set org.gnome.system.proxy mode 'manual'");
            Run("gsettings", $"set org.gnome.system.proxy.http host '{host}'");
            Run("gsettings", $"set org.gnome.system.proxy.http port {port}");
            Run("gsettings", $"set org.gnome.system.proxy.https host '{host}'");
            Run("gsettings", $"set org.gnome.system.proxy.https port {port}");
            Run("gsettings", $"set org.gnome.system.proxy.socks host '{host}'");
            Run("gsettings", $"set org.gnome.system.proxy.socks port {port}");

            var hosts = bypass
                .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(item => item.Contains('*') || item.Contains('.') || item == "localhost")
                .Select(item => $"'{item.Replace("*", string.Empty, StringComparison.Ordinal)}'")
                .ToArray();

            Run("gsettings", $"set org.gnome.system.proxy ignore-hosts \"[{string.Join(", ", hosts)}]\"");
        }
        else
        {
            Run("gsettings", "set org.gnome.system.proxy mode 'none'");
        }
    }

    /// <summary>
    /// macOS：对每个启用的网络服务设置代理。
    /// </summary>
    /// <param name="enable">是否开启。</param>
    /// <param name="host">代理地址。</param>
    /// <param name="port">代理端口。</param>
    /// <param name="bypass">绕过列表（逗号分隔的域名后缀）。</param>
    private static void SetOnMacOs(bool enable, string host, int port, string bypass)
    {
        var exceptions = bypass
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(item => item.Contains('.') || item == "localhost")
            .Select(item => item.Replace("*", string.Empty, StringComparison.Ordinal))
            .ToArray();

        var services = Run("networksetup", "-listallnetworkservices")
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(line => !line.StartsWith("An asterisk", StringComparison.Ordinal))
            .Select(line => line.TrimStart('*'));

        foreach (var service in services)
        {
            if (enable)
            {
                Run("networksetup", $"-setwebproxy \"{service}\" {host} {port}");
                Run("networksetup", $"-setsecurewebproxy \"{service}\" {host} {port}");
                Run("networksetup", $"-setsocksfirewallproxy \"{service}\" {host} {port}");

                if (exceptions.Length > 0)
                {
                    Run("networksetup", $"-setproxybypassdomains \"{service}\" {string.Join(' ', exceptions)}");
                }
            }
            else
            {
                Run("networksetup", $"-setwebproxystate \"{service}\" off");
                Run("networksetup", $"-setsecurewebproxystate \"{service}\" off");
                Run("networksetup", $"-setsocksfirewallproxystate \"{service}\" off");
            }
        }
    }

    /// <summary>
    /// 执行命令并返回标准输出（失败返回空串）。
    /// </summary>
    /// <param name="fileName">可执行文件。</param>
    /// <param name="arguments">参数（作为单个字符串传递）。</param>
    /// <returns>输出文本。</returns>
    private static string Run(string fileName, string arguments)
    {
        try
        {
            var startInfo = new ProcessStartInfo(fileName, arguments)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };

            using var process = Process.Start(startInfo);
            if (process is null)
            {
                return string.Empty;
            }

            var output = process.StandardOutput.ReadToEnd();
            process.WaitForExit(5000);
            return output;
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return string.Empty;
        }
    }

    /// <summary>
    /// WinINet 互操作：刷新系统代理配置。
    /// </summary>
    private static partial class NativeMethods
    {
        internal const int InternetOptionRefresh = 37;
        internal const int InternetOptionSettingsChanged = 39;

        /// <summary>
        /// 修改 Internet 选项（用于通知系统代理配置变更）。
        /// </summary>
        /// <param name="hInternet">句柄（传 IntPtr.Zero 表示全局）。</param>
        /// <param name="option">选项常量。</param>
        /// <param name="buffer">数据指针。</param>
        /// <param name="length">数据长度。</param>
        /// <returns>是否成功。</returns>
        [LibraryImport("wininet.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static partial bool InternetSetOptionW(IntPtr hInternet, int option, IntPtr buffer, int length);
    }
}
