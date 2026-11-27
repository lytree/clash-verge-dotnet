namespace ClashVerge.Core.Infrastructure;

/// <summary>
/// 应用数据目录布局。
/// <para>
/// 对齐 clash-verge-rev 的目录约定（设置 / 订阅 / 运行配置 / 内核 / 日志分目录存放），
/// 便于用户迁移与手动排查：
/// <code>
/// &lt;Root&gt;/
///   verge.json            # 应用设置
///   profiles.json         # 订阅（Profile）列表
///   profiles/&lt;id&gt;.yaml     # 订阅原始内容
///   profiles/&lt;id&gt;.merge.yaml # 订阅的 Merge 补丁
///   runtime/config.yaml   # 生成的 mihomo 运行时配置
///   runtime/*.db          # mihomo 的 cache.db 等
///   core/mihomo(.exe)     # 内核可执行文件
///   logs/                 # 内核与应用日志
/// </code>
/// </para>
/// </summary>
public sealed class AppPaths
{
    /// <summary>环境变量：覆盖应用数据根目录（用于便携模式 / 自动化测试）。</summary>
    public const string HomeOverrideVariable = "CLASH_VERGE_NET_HOME";

    /// <summary>
    /// 创建目录布局实例并确保目录存在。
    /// </summary>
    /// <param name="rootOverride">显式指定的根目录；为空时按平台约定推导。</param>
    public AppPaths(string? rootOverride = null)
    {
        Root = ResolveRoot(rootOverride);
        EnsureCreated();
    }

    /// <summary>应用数据根目录。</summary>
    public string Root { get; }

    /// <summary>订阅内容目录。</summary>
    public string ProfilesDir => Path.Combine(Root, "profiles");

    /// <summary>运行时配置目录（mihomo 的工作目录）。</summary>
    public string RuntimeDir => Path.Combine(Root, "runtime");

    /// <summary>内核目录。</summary>
    public string CoreDir => Path.Combine(Root, "core");

    /// <summary>日志目录。</summary>
    public string LogsDir => Path.Combine(Root, "logs");

    /// <summary>设置文件路径。</summary>
    public string SettingsFile => Path.Combine(Root, "verge.json");

    /// <summary>订阅列表文件路径。</summary>
    public string ProfilesFile => Path.Combine(Root, "profiles.json");

    /// <summary>内核日志文件路径。</summary>
    public string CoreLogFile => Path.Combine(LogsDir, "core.log");

    /// <summary>应用日志文件路径。</summary>
    public string AppLogFile => Path.Combine(LogsDir, "app.log");

    /// <summary>生成的 mihomo 运行时配置文件路径。</summary>
    public string RuntimeConfigFile => Path.Combine(RuntimeDir, "config.yaml");

    /// <summary>内核可执行文件名（按平台区分后缀）。</summary>
    public static string CoreExecutableName => OperatingSystem.IsWindows() ? "mihomo.exe" : "mihomo";

    /// <summary>内核可执行文件路径。</summary>
    public string CoreExecutable => Path.Combine(CoreDir, CoreExecutableName);

    /// <summary>
    /// 将相对于订阅目录的文件名解析为绝对路径；越界路径（含 .. 或绝对路径）返回空。
    /// </summary>
    /// <param name="fileName">订阅文件名。</param>
    /// <returns>绝对路径；非法时返回 <c>null</c>。</returns>
    public string? ResolveProfileFile(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return null;
        }

        // 只允许纯文件名，避免订阅列表被篡改后读写任意路径。
        var safeName = Path.GetFileName(fileName);
        if (!string.Equals(safeName, fileName, StringComparison.Ordinal))
        {
            return null;
        }

        return Path.Combine(ProfilesDir, safeName);
    }

    /// <summary>
    /// 解析应用数据根目录。
    /// </summary>
    /// <param name="rootOverride">显式覆盖值。</param>
    /// <returns>绝对路径。</returns>
    private static string ResolveRoot(string? rootOverride)
    {
        if (!string.IsNullOrWhiteSpace(rootOverride))
        {
            return Path.GetFullPath(rootOverride);
        }

        var fromEnv = Environment.GetEnvironmentVariable(HomeOverrideVariable);
        if (!string.IsNullOrWhiteSpace(fromEnv))
        {
            return Path.GetFullPath(fromEnv);
        }

        return DefaultRoot();
    }

    /// <summary>
    /// 计算平台默认的数据根目录（不含环境变量覆盖）。
    /// </summary>
    /// <returns>绝对路径。</returns>
    public static string DefaultRoot()
    {
        const string appFolder = "clash-verge-net";
        if (OperatingSystem.IsWindows())
        {
            var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            return Path.Combine(appData, appFolder);
        }

        if (OperatingSystem.IsMacOS())
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            return Path.Combine(home, "Library", "Application Support", appFolder);
        }

        var xdg = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
        var baseDir = string.IsNullOrWhiteSpace(xdg)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config")
            : xdg;
        return Path.Combine(baseDir, appFolder);
    }

    /// <summary>
    /// 确保所有子目录存在。
    /// </summary>
    private void EnsureCreated()
    {
        Directory.CreateDirectory(Root);
        Directory.CreateDirectory(ProfilesDir);
        Directory.CreateDirectory(RuntimeDir);
        Directory.CreateDirectory(CoreDir);
        Directory.CreateDirectory(LogsDir);
    }
}
