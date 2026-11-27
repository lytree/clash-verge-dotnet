# ClashVerge.Net

基于 **Wails.Net（.NET 10 + WebView2）** 实现的 Clash / Mihomo 图形客户端，功能对齐
[clash-verge-rev](https://github.com/clash-verge-rev/clash-verge-rev)：订阅管理、代理组切换、
规则与连接查看、实时流量、系统代理与 TUN、系统托盘。

> 本项目是 clash-verge-rev 的 .NET 移植版本：后端从 Rust/Tauri 迁移到 C#/Wails.Net，
> 前端从 React 迁移到零构建的原生 HTML/CSS/JS SPA。

![技术栈](https://img.shields.io/badge/.NET-10-512BD4) ![框架](https://img.shields.io/badge/Wails.Net-1.0.1--alpha.6-3b82f6) ![内核](https://img.shields.io/badge/mihomo-v1.19.x-7c5cf6)

---

## 功能

### 已实现

| 模块 | 能力 |
|------|------|
| 内核管理 | 自动下载 mihomo（GitHub Release API，稳定版/预览版通道，直连失败自动切换镜像）、本地导入 zip/gz/可执行文件、启动/停止/重启、版本读取、崩溃巡检、stdout 日志采集、混合端口占用预检、GeoData（`geoip.dat`/`geosite.dat`/`country.mmdb`）启动前自动补齐 |
| 配置生成 | 内置默认值 → 订阅内容 → Merge 补丁 → **Script 改写** → **Enhanced 注入** → 应用设置 六段合成，写入 `runtime/config.yaml`；端口、控制器、密钥、模式、TUN、DNS（fake-ip）、IPv6 全覆盖 |
| 订阅 | 订阅链接添加、本地文件导入、粘贴配置、base64 分享链接自动转换（ss / vmess / trojan / vless）、更新、批量更新、定时自动更新、重命名、删除、切换、排序、内容编辑、Merge 编辑、**JS Script 编辑（Jint 运行时）**、**订阅图标（emoji）**、**导出为文件 / 复制到剪贴板**、订阅流量与到期解析 |
| 代理 | 代理组/节点树、节点切换、单节点延迟、整组批量延迟测试、按延迟/名称排序、节点搜索、隐藏超时节点、链路测速（多测速源回退）、服务可达性检测（YouTube/Netflix/Disney+/ChatGPT/Spotify/Telegram）、proxy-providers 与 rule-providers 列表 |
| 规则 | 规则列表、关键字搜索、按类型过滤、域名/IP 匹配测试（本地模拟域名与 CIDR 规则，GEOIP 等提示需内核判定） |
| 连接 | 实时连接列表（2.5s 轮询）、单条关闭、全部关闭、累计上下行流量、按主机/进程/规则筛选、按时间/流量/主机名排序 |
| 流量 | `/traffic` WebSocket 实时速率 + 首页折线图；首页展示**内核内存占用与活动连接数** |
| 日志 | `/logs` WebSocket + 内核 stdout，级别过滤、暂停、清空 |
| 系统代理 | Windows（WinINet 注册表 + `InternetSetOption` 即时生效）、Linux（gsettings）、macOS（networksetup）；可配置绕过列表；代理守卫每 8 秒校验并在被改写后自动恢复 |
| TUN | `tun` 配置段生成 + 内核重启（需管理员权限） |
| 托盘 | 打开面板、系统代理开关、TUN 开关、规则/全局/直连切换、重启内核、打开数据目录、退出（退出前自动关闭系统代理）；**图标随模式/状态换色** |
| 深链 | `clash://install-config?url=…` 导入订阅（启动参数 + 第二实例转发），Windows 写 `HKCU\Software\Classes\clash`，识别协议是否被其它客户端占用 |
| 开机自启 | Windows `Run` 注册表项 / Linux XDG autostart / macOS LaunchAgent |
| 设置 | 端口、局域网、IPv6、日志级别、进程查找模式、DNS、主题（浅色/深色/跟随系统）、**主题色**、**自定义 CSS**、静默启动、关闭到托盘、订阅 UA 与更新间隔、测速地址、Script/Enhanced 开关 |
| 地理数据 | 启动前自动补齐 `geoip.dat`/`geosite.dat`/`country.mmdb`，设置页可强制更新（三文件并发、镜像回退、原子替换） |
| 备份 | WebDAV 上传/恢复（设置 + 订阅索引 + 订阅内容 + Script），恢复前自动留存 `recovery-*` 快照 |
| 应用更新 | 检查 GitHub Releases 最新版本并与当前版本比较，提供「下载页」跳转 |

### 尚未实现（路线图）

- 服务模式（提权 helper / Service & Sidecar 双通道；TUN 目前仍需管理员启动）
- 单节点下载测速与流媒体解锁地区判定（mihomo 无按节点发请求的接口，现为链路测速 + 服务可达性探测）
- 节点/规则可视化拖拽编辑；配置字段全量表单化
- `proxy-providers` 的启用/切换（当前仅展示，实际节点仍由配置决定）
- 应用自更新的自动替换安装（当前为检查 + 跳转下载页）；多语言（当前仅中文）

> 完整对照表见 [`docs/FEATURE-MATRIX.md`](docs/FEATURE-MATRIX.md)。

---

## 架构

```
clash-verge-dotnet/
├─ src/
│  ├─ ClashVerge.Core/                 # 与界面无关的能力库
│  │  ├─ Configuration/                # YamlConfigDocument（深度合并 / JSON 互转）、
│  │  │                                # ConfigBuilder、ScriptRunner（Jint）
│  │  ├─ Core/                         # MihomoProcess / MihomoService / MihomoMonitor /
│  │  │                                # MihomoDownloader / ClashApiClient（REST + WS）
│  │  ├─ Profiles/                     # ProfileManager、NodeLinkParser（分享链接转换）
│  │  ├─ System/                       # SystemProxyService、AutostartService、ProxyGuardService
│  │  ├─ Services/                     # WebDavClient、RuleMatcher、AppUpdateChecker
│  │  ├─ Models/                       # 设置、订阅、Clash API 数据模型
│  │  ├─ Infrastructure/               # AppPaths、JsonStore、DeepLinkParser、GitHubMirror
│  │  └─ VergeStore.cs                 # 状态仓库 + 事件广播
│  └─ ClashVerge.App/                  # Wails.Net 桌面宿主
│     ├─ Program.cs                    # DI、插件、窗口、托盘、深链、生命周期
│     ├─ Services/                     # 绑定服务（AppService / ProfileService /
│     │                                # ProxyService / SystemService / DeepLinkService）+
│     │                                # TrayService、IconFactory
│     └─ frontend/                     # 原生 SPA（index.html / styles.css / app.js）
├─ tests/ClashVerge.Core.Tests/        # TUnit 单元测试
└─ docs/FEATURE-MATRIX.md
```

### 数据流

```
前端 wails.call('ProfileService.SetCurrentAsync', [id])
        │  (强类型绑定，源生成器编译期生成调用器，无反射)
        ▼
ProfileService ──► ProfileManager（落盘 profiles/<id>.yaml）
        │
        ▼
MihomoService ──► ConfigBuilder（默认值 + 订阅 + Merge + Script + Enhanced + 设置）
        │                    └──► runtime/config.yaml
        ├──► MihomoProcess（启动 mihomo -d runtime -f config.yaml）
        └──► ClashApiClient（等待 /version 就绪 → PATCH /configs 应用模式）

MihomoMonitor（IHostedService）
    ├── WS /traffic     ──► 事件 cv:traffic
    ├── WS /logs        ──► 事件 cv:log
    ├── GET /connections──► 事件 cv:connections（2.5s）
    ├── 5 min 巡检       ──► 订阅自动更新
    └── 3 s 巡检         ──► 内核崩溃检测（cv:core）
        │
        ▼
app.BroadcastEvent → 前端 wails.events.on('cv:*')
```

### 配置合成顺序

`ConfigBuilder.Build(settings, profileYaml, mergeYaml, scriptText, profileName)`：

1. 内置默认值：`mixed-port`、`mode`、`log-level`、`profile.store-selected`、`geox-url` …
2. 订阅原始内容：`proxies` / `proxy-groups` / `rules` / `rule-providers` …
3. Merge 补丁（`profiles/<id>.merge.yaml`）：映射递归合并、序列整体替换
4. Script（`profiles/<id>.js`）：配置转成 JSON 交给 Jint 执行 `main(config, profileName)`，结果回写 YAML（出错则跳过并写入注释提示）
5. Enhanced 模式：前置局域网直连规则；订阅只有 `MATCH,DIRECT` 时创建「🚀 节点选择」组并把 MATCH 指向它
6. 应用设置强制覆盖：端口、控制器、密钥、模式、TUN、DNS

缺少 `proxies` / `proxy-groups` / `rules` 时自动补齐，避免 mihomo 因配置缺失拒绝启动。

---

## 构建与运行

前置：.NET 10 SDK（10.0.403+）、WebView2 Runtime（Win10/11 自带）。

本仓库通过 `ProjectReference` 引用同级目录的 Wails.Net 源码，请保持如下布局：

```
F:\Code\github\
├─ Wails.Net\              # 框架源码（被引用）
└─ clash-verge-dotnet\     # 本项目
```

```bash
# 编译
dotnet build ClashVergeDotNet.slnx

# 运行（首次启动需在界面中下载内核，或「设置 → 内核 → 导入」本地 mihomo）
dotnet run --project src/ClashVerge.App

# 单元测试
dotnet run --project tests/ClashVerge.Core.Tests

# 调试（Wails CLI，开启 DevTools 与 -dev 数据目录）
wails dev
```

### 数据目录

| 平台 | 路径 |
|------|------|
| Windows | `%APPDATA%\clash-verge-net\` |
| Linux | `~/.config/clash-verge-net/` |
| macOS | `~/Library/Application Support/clash-verge-net/` |

```
clash-verge-net/
├─ verge.json            # 应用设置
├─ profiles.json         # 订阅列表
├─ profiles/<id>.yaml    # 订阅内容（可直接编辑）
├─ profiles/<id>.merge.yaml
├─ profiles/<id>.js      # 订阅 Script（存在即参与配置合成）
├─ exports/              # 「导出」生成的配置副本
├─ runtime/config.yaml   # 生成的 mihomo 配置
├─ runtime/*.db          # mihomo 缓存（selected / fake-ip）
├─ core/mihomo(.exe)     # 内核
└─ logs/core.log
```

可用环境变量 `CLASH_VERGE_NET_HOME` 覆盖根目录（便携模式 / 自动化测试）；
Debug 模式默认使用 `%APPDATA%\clash-verge-net\dev\`，与正式数据隔离。

---

## 实现说明

### 前后端绑定（禁用反射）

所有前端可调用方法标注 `[Binding]`，由 `Wails.Net.SourceGenerators` 在编译期生成强类型调用器，
运行时不使用反射发现或调用方法（遵循 Wails.Net 的 AGENTS.md 约定）。

前端调用：`wails.call("ProxyService.SetModeAsync", ["rule"])`。

### 事件通道

| 事件 | 载荷 | 触发时机 |
|------|------|----------|
| `cv:core` | 内核状态快照 | 启停、崩溃、版本更新 |
| `cv:traffic` | `{ up, down }` | 每秒（WS） |
| `cv:connections` | 连接快照 | 每 2.5s |
| `cv:log` | `{ level, payload, time }` | 内核日志 |
| `cv:profiles` | 订阅列表 | 订阅增删改 |
| `cv:settings` | 设置对象 | 设置保存 / 开关切换 |
| `cv:core-download` | `{ progress }` | 内核下载进度 |
| `cv:notify` | `{ title, message }` | 需要提示用户的后台事件 |

### 内核下载

优先直连 GitHub Release；失败后依次回退镜像（`gh-proxy.com` / `ghproxy.net` / `ghfast.top`）。
下载请求显式 `UseProxy = false`——避免「系统代理指向尚未启动的本地端口」导致内核永远装不上。

### 系统代理

Windows 写入 `HKCU\Software\Microsoft\Windows\CurrentVersion\Internet Settings` 的
`ProxyEnable` / `ProxyServer` / `ProxyOverride`，再调用 `InternetSetOptionW`
（`INTERNET_OPTION_SETTINGS_CHANGED` + `INTERNET_OPTION_REFRESH`）让浏览器立即生效。

退出应用时（托盘退出 / 绑定退出）自动关闭系统代理，避免内核停止后系统断网。

---

## 已知限制

- **TUN 需要管理员权限**：以普通用户启动时 mihomo 无法创建虚拟网卡，界面会回滚开关并提示。
- **Linux / macOS 未实机验证**：GSettings 与 networksetup 分支已实现但未在真机回归。
- **GitHub 下载速度**：部分网络环境直连 release 资产会 502，镜像速度可能较慢；可「本地导入」内核。GeoData 同样走镜像，若全部不可达则内核会因缺少 GeoIP 无法启动。
- **混合端口冲突**：启动前会检测端口占用并给出可读提示（如宿主已有其他代理占用 7897），改端口即可。
- **深链冲突**：若系统里已安装 Clash Verge 等客户端，`clash://` 会归其所有；设置页会提示占用方，需手动「强制注册」才会接管。
- **应用更新不自动替换**：只检查版本并跳转下载页，避免在缺少签名校验时进程内替换自身。
- **Script 受资源限制**：单次执行 5 秒超时 / 20 万语句上限，出错时跳过脚本并继续用未改写配置启动。
- 前端仅中文（界面文案内联）。

---

## 许可

MIT，见 [LICENSE](LICENSE)。mihomo、clash-verge-rev 分别遵循其自身许可。
