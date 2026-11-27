using ClashVerge.App.Services;
using ClashVerge.Core;
using ClashVerge.Core.Configuration;
using ClashVerge.Core.Core;
using ClashVerge.Core.Infrastructure;
using ClashVerge.Core.Profiles;
using ClashVerge.Core.Services;
using ClashVerge.Core.SystemIntegration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Wails.Net.Application;
using Wails.Net.Application.Hosting;
using Wails.Net.Application.Options;
using Wails.Net.Application.Plugins;
using Wails.Net.Plugins.Application;
using Wails.Net.Plugins.Window;

// =====================================================================
//  ClashVerge.Net — 基于 Wails.Net（.NET 10）的 Clash/Mihomo 图形客户端
// ---------------------------------------------------------------------
//  架构分层：
//    ClashVerge.Core   —— 配置生成、订阅、内核进程、REST/WS 客户端、系统代理
//    ClashVerge.App    —— Wails.Net 宿主、绑定服务（AppService/ProfileService/…）、托盘
//    frontend/         —— 原生 HTML/CSS/JS 单页应用（无需构建步骤）
//
//  运行：dotnet run --project src/ClashVerge.App
//  调试：wails dev（等价于设置 WAILS_DEBUG=true 后 dotnet run）
// =====================================================================

var isDebugMode = DebugMode.IsEnabled(args);
var silentArg = args.Any(a => string.Equals(a, "--silent", StringComparison.OrdinalIgnoreCase));

var builder = DesktopApplicationBuilder.CreateBuilder(args);

// ---------- 数据目录 ----------
// Debug 模式使用独立的 -dev 目录，避免开发调试污染正式配置（对齐 clash-verge 的 .dev 目录约定）。
var dataRoot = isDebugMode && string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(AppPaths.HomeOverrideVariable))
    ? Path.Combine(AppPaths.DefaultRoot(), "dev")
    : null;
var paths = new AppPaths(dataRoot);

// ---------- 应用选项 ----------
builder.Configure(options =>
{
    options.ApplicationName = "ClashVerge.Net";
    options.SingleInstance = true;

    // 静态资源经内置 AssetServer 提供（http://wails.localhost/），避免 file:// 的权限限制。
    options.Assets.RootPath = "frontend";
    options.Assets.DefaultDocument = "index.html";
    options.Assets.EnableSpaFallback = true;

    if (isDebugMode && !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("WAILS_DEV_SERVER_URL")))
    {
        options.DevServerUrl = Environment.GetEnvironmentVariable("WAILS_DEV_SERVER_URL");
    }
});

builder.Logging.SetMinimumLevel(isDebugMode ? LogLevel.Debug : LogLevel.Information);
builder.Logging.AddFilter("Microsoft", isDebugMode ? LogLevel.Information : LogLevel.Warning);
builder.Logging.AddFilter("Microsoft.Hosting.Lifetime", LogLevel.Information);

// ---------- 依赖注入 ----------
builder.Services.AddSingleton(paths);
builder.Services.AddSingleton<VergeStore>();

// 内核与配置
builder.Services.AddSingleton<ConfigBuilder>();
builder.Services.AddSingleton<MihomoProcess>();
builder.Services.AddSingleton<MihomoDownloader>();
builder.Services.AddSingleton<GeoDataInstaller>();
builder.Services.AddSingleton<ClashApiClient>();
builder.Services.AddSingleton<ProfileManager>();
builder.Services.AddSingleton<MihomoService>();

// 系统集成
builder.Services.AddSingleton<SystemProxyService>();
builder.Services.AddSingleton<AutostartService>();
builder.Services.AddSingleton<ProxyGuardService>();
builder.Services.AddSingleton<WebDavClient>();

// 应用级能力（更新检查 / 深链协议）
builder.Services.AddSingleton<AppUpdateChecker>();
builder.Services.AddSingleton<DeepLinkService>();

// 宿主与界面侧服务
builder.Services.AddSingleton<AppHost>();
builder.Services.AddSingleton<TrayService>();

// 绑定服务（[Binding] 方法由源生成器编译期生成调用器）
builder.Services.AddSingleton<AppService>();
builder.Services.AddSingleton<ProfileService>();
builder.Services.AddSingleton<ProxyService>();
builder.Services.AddSingleton<SystemService>();
builder.Services.AddSingleton<BackupService>();

// 后台监控（流量 / 日志 / 连接 / 订阅自动更新）
builder.Services.AddHostedService<MihomoMonitor>();

// 系统代理守卫（复用同一单例，界面可查询修复统计）
builder.Services.AddHostedService(sp => sp.GetRequiredService<ProxyGuardService>());

// ---------- 内置插件 ----------
builder.UsePlugin<WindowPlugin>();
builder.UsePlugin<ApplicationPlugin>();

// ---------- 平台实现 ----------
builder.UseWailsPlatform();

// ---------- 构建 ----------
var desktopApp = builder.Build();
var app = desktopApp.Application;
var provider = desktopApp.Services;

// ---------- 平台管理器（托盘 / 快捷键等） ----------
// UseWailsPlatform() 只负责把 IPlatformApp 注册进 DI；系统托盘管理器由平台扩展
// 显式装配（WindowsApplicationExtensions.UseWindows）。未装配时托盘不可用，
// 因此在此补齐（幂等：已装配则跳过）。
if (app.SystemTrayManager is null && OperatingSystem.IsWindows())
{
    app.UseWindows();
}

// 状态变化 → 前端事件广播
var store = provider.GetRequiredService<VergeStore>();
var mihomo = provider.GetRequiredService<MihomoService>();
var tray = provider.GetRequiredService<TrayService>();
var systemProxy = provider.GetRequiredService<SystemProxyService>();
var appHost = provider.GetRequiredService<AppHost>();
var deepLink = provider.GetRequiredService<DeepLinkService>();

appHost.Application = app;
store.Published += (name, payload) => app.BroadcastEvent(name, payload);

// 注册绑定服务（返回 DI 中的同一实例）
app.RegisterBindings<AppService>();
app.RegisterBindings<ProfileService>();
app.RegisterBindings<ProxyService>();
app.RegisterBindings<SystemService>();
app.RegisterBindings<BackupService>();
app.RegisterBindings<DeepLinkService>();

// 第二实例转发的命令行：clash:// 深链直接走导入流程（单实例模式下由平台转发参数）。
app.OnSecondInstanceLaunch(args =>
{
    if (!DeepLinkParser.TryParseArgs(args, out var request))
    {
        return;
    }

    _ = Task.Run(async () =>
    {
        try
        {
            var result = await deepLink.HandleAsync(request.Url).ConfigureAwait(false);
            store.Publish("cv:notify", new
            {
                title = "深链导入",
                message = result.Message ?? (result.Ok ? "订阅已导入" : "导入失败"),
            });
            appHost.ShowMainWindow();
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidOperationException or TaskCanceledException)
        {
            store.Publish("cv:notify", new { title = "深链导入失败", message = ex.Message });
        }
    });
});

// ---------- 启动后：创建窗口 + 托盘 + 自动启动内核 ----------
app.Options.OnAfterStart = () =>
{
    var settings = store.Settings;
    var icon = IconFactory.Create();

    var hidden = (settings.SilentStart || silentArg) && settings.EnableTray;
    var window = app.CreateWebviewWindow(new WebviewWindowOptions
    {
        Name = "main",
        Title = "ClashVerge.Net",
        Width = Math.Max(960, settings.WindowWidth),
        Height = Math.Max(640, settings.WindowHeight),
        MinWidth = 960,
        MinHeight = 640,
        Resizable = true,
        Maximisable = true,
        Minimisable = true,
        Centered = true,
        Icon = icon,
        Hidden = hidden,
        HideWindowOnClose = settings.CloseToTray && settings.EnableTray,
    });

    appHost.MainWindow = window;

    if (isDebugMode)
    {
        _ = Task.Run(async () =>
        {
            await Task.Delay(600).ConfigureAwait(false);
            try
            {
                window.OpenDevTools();
            }
            catch (InvalidOperationException)
            {
                // DevTools 打开失败不影响使用。
            }
        });
    }

    if (settings.EnableTray)
    {
        tray.Initialize(icon);
    }

    // 深链协议：注册 clash:// 并处理本次启动携带的链接（首实例路径）。
    // 若该协议已被其它客户端占用则保持原状，由用户在设置页显式选择是否接管。
    if (settings.EnableDeepLink)
    {
        var link = deepLink.GetState();
        if (!link.Registered && !link.OccupiedByOther)
        {
            deepLink.Register();
        }
    }

    if (deepLink.GetStartupRequest() is { } startup)
    {
        _ = Task.Run(async () =>
        {
            try
            {
                var result = await deepLink.HandleAsync(startup.Url).ConfigureAwait(false);
                store.Publish("cv:notify", new
                {
                    title = "深链导入",
                    message = result.Message ?? (result.Ok ? "订阅已导入" : "导入失败"),
                });
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidOperationException or TaskCanceledException)
            {
                store.Publish("cv:notify", new { title = "深链导入失败", message = ex.Message });
            }
        });
    }

    // 自动启动内核（有当前订阅时才启动，避免生成空配置）。
    if (settings.AutoStartCore && store.CurrentProfile is not null)
    {
        _ = Task.Run(async () =>
        {
            try
            {
                await mihomo.StartAsync().ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is InvalidOperationException or IOException)
            {
                store.SetCoreStatus("error", ex.Message);
            }
        });
    }
};

// ---------- 退出前：关闭系统代理并终止内核，避免残留代理导致断网 ----------
app.Options.ShutdownTasks.Add(() =>
{
    try
    {
        if (systemProxy.IsEnabled())
        {
            systemProxy.Set(false, "127.0.0.1", store.Settings.MixedPort);
        }

        mihomo.StopAsync().Wait(TimeSpan.FromSeconds(4));
    }
    catch (AggregateException)
    {
        // 退出路径上的异常不再抛出。
    }
});

app.Options.OnShutdown = () => Console.WriteLine("[ClashVerge.Net] 正在退出…");

await desktopApp.RunAsync();
