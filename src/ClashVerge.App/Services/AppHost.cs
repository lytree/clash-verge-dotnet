using ClashVerge.Core;
using Wails.Net.Application.SystemTray;
using Wails.Net.Application.Windows;
using WailsApp = Wails.Net.Application.Application;

namespace ClashVerge.App.Services;

/// <summary>
/// 宿主上下文：保存 Wails 应用、主窗口与托盘实例的引用，
/// 供绑定服务（退出应用 / 显示窗口 / 刷新托盘）使用。
/// <para>
/// 由于 Wails 的 <c>Application</c> 在 <c>builder.Build()</c> 之后才可用，
/// 绑定服务不能在构造函数里直接持有它，必须通过本上下文间接访问。
/// </para>
/// </summary>
public sealed class AppHost
{
    private readonly VergeStore _store;

    /// <summary>
    /// 构造宿主上下文。
    /// </summary>
    /// <param name="store">状态仓库（用于读取窗口尺寸等设置）。</param>
    public AppHost(VergeStore store)
    {
        _store = store;
    }

    /// <summary>Wails 应用实例。</summary>
    public WailsApp? Application { get; set; }

    /// <summary>主窗口实例。</summary>
    public WebviewWindow? MainWindow { get; set; }

    /// <summary>系统托盘实例。</summary>
    public ISystemTrayImpl? Tray { get; set; }

    /// <summary>
    /// 显示并聚焦主窗口（托盘点击 / 单实例二次启动）。
    /// </summary>
    public void ShowMainWindow()
    {
        var window = MainWindow;
        if (window is null)
        {
            return;
        }

        window.Show();
        if (window.IsMinimised())
        {
            window.UnMinimise();
        }

        window.Focus();
    }

    /// <summary>
    /// 退出应用。
    /// </summary>
    public void Quit() => Application?.Quit();

    /// <summary>当前设置的窗口标题。</summary>
    public string WindowTitle => $"ClashVerge.Net · {_store.CurrentProfile?.Name ?? "未选择订阅"}";
}
