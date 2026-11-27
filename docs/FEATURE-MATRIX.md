# 功能对照矩阵：clash-verge-rev ↔ ClashVerge.Net

本文件逐项对照 [clash-verge-rev](https://github.com/clash-verge-rev/clash-verge-rev)（Tauri 2 + Rust + React）与本项目（Wails.Net + .NET 10 + 原生 ES Module 前端）的能力覆盖情况。

- 上游代码基线：`clash-verge-rev` v2.x（含其内置 mihomo 与 Service Mode 体系）
- 本项目基线：`src/ClashVerge.Core` + `src/ClashVerge.App`，内核为外部 mihomo 进程

**图例**：`✅ 已实现` / `🟡 部分实现` / `❌ 未实现`

---

## 1. 内核生命周期

| 能力 | clash-verge-rev | 本项目 | 说明 |
|------|:---:|:---:|------|
| 内核内置/外置 | 内置 sidecar 二进制 | ✅ 外置 + 自动下载 | 首次使用从 GitHub Release 拉取，或本地导入 |
| 稳定版 / 预览版通道 | ✅ | ✅ | `latest` / `alpha`（Prerelease-Alpha tag） |
| 版本读取与展示 | ✅ | ✅ | `mihomo -v` + `/version` |
| 启停 / 重启 | ✅ | ✅ | `MihomoService.StartAsync/StopAsync/RestartAsync` |
| 配置热重载 | ✅ | ✅ | `PUT /configs?force=true`；端口/TUN/DNS 变更走重启 |
| 进程崩溃巡检 | ✅ | ✅ | `MihomoMonitor` 每 3s 巡检状态并回写 |
| GeoData 自动准备 | ✅ | ✅ | 启动前检查 `geoip.dat`/`geosite.dat`/`country.mmdb`，缺失按镜像回退下载 |
| GeoData 手动更新 | ✅ | ✅ | 设置页「更新」按钮，三文件并发下载、镜像回退、临时文件原子替换（失败保留旧文件） |
| 端口占用预检 | 隐式（启动失败报错） | ✅ | 启动前检测混合端口，直接给出「端口被占用」而不是内核静默退出 |
| 服务模式（Service Mode） | ✅ | ❌ | 上游用独立 Windows 服务 + 双通道 IPC 提权；本项目 TUN 需以管理员启动 |
| Sidecar 提权启动内核 | ✅ | ❌ | 同上，属于服务模式的一部分 |

## 2. 配置合成

| 能力 | clash-verge-rev | 本项目 | 说明 |
|------|:---:|:---:|------|
| 默认值注入 | ✅ | ✅ | `ConfigBuilder.ApplyDefaults` |
| 订阅 YAML 主体 | ✅ | ✅ | |
| Merge 补丁（映射合并） | ✅ | ✅ | 映射递归合并、序列整体替换，与上游语义一致 |
| 应用设置覆盖 | ✅ | ✅ | 端口 / 控制器 / 密钥 / 模式 / TUN / DNS / IPv6 |
| Script 增强（JS 改写配置） | ✅ | ✅ | `ScriptRunner`（Jint 4.18）执行 `main(config, profileName)`，配置以 JSON 进出；5 秒 / 20 万语句上限，出错跳过并写入注释 |
| Enhanced 模式（合并内置规则集） | ✅ | ✅ | 前置局域网直连规则；订阅只有 `MATCH,DIRECT` 时创建「🚀 节点选择」组并把 MATCH 指向它（不等价于上游内置规则集订阅） |
| 必需段落兜底 | ✅ | ✅ | `proxies` / `proxy-groups` / `rules` 缺失时补空 |
| YAML 校验与报错 | ✅ | ✅ | `YamlConfigDocument.TryParse`，保存前校验 |
| 配置字段可视化编辑器 | ✅ | 🟡 | 关键字段已在设置页可视化（端口/模式/DNS/进程查找等），其余仍为 YAML 文本 |
| 语法高亮编辑器 | ✅ | ✅ | 自研轻量高亮（YAML/JS 词法着色 + 滚动同步 + Tab 缩进），非 CodeMirror |

## 3. 订阅 / 配置档案

| 能力 | clash-verge-rev | 本项目 | 说明 |
|------|:---:|:---:|------|
| 链接导入 | ✅ | ✅ | UA 可配置，解析 `subscription-userinfo` 与 `profile-web-page-url` |
| 本地文件导入 | ✅ | ✅ | |
| 粘贴内容 | ✅ | ✅ | |
| 分享链接列表转换 | ✅ | ✅ | ss / vmess / trojan / vless → Clash YAML，自动生成选择组与 `MATCH` |
| 单条更新 | ✅ | ✅ | |
| 批量更新 | ✅ | ✅ | |
| 定时自动更新 | ✅ | 🟡 | 后台每 5 分钟巡检、按「更新间隔小时数」判定；无逐条独立间隔 |
| 重命名 / 删除 / 排序 / 切换 | ✅ | ✅ | |
| 内容编辑 | ✅ | ✅ | 保存后按需热重载或重启 |
| Merge 编辑 | ✅ | ✅ | |
| Script 编辑 | ✅ | ✅ | 订阅卡片「Script」入口，保存前做语法检查；留空即删除脚本 |
| 档案图标 | ✅ | ✅ | 订阅 `icon` 字段（emoji/短文本），内置图标选择器，列表左侧展示 |
| 订阅流量与到期 | ✅ | ✅ | 首页展示已用/总量/到期 |
| 导入到剪贴板 / 导出 | ✅ | ✅ | 「导出」写入 `exports/<名称>-<时间>.yaml`；「复制」写入系统剪贴板（Windows 走 STA 线程兜底） |
| 远程 profile 链式引用 | ✅ | ❌ | |
| 订阅节点数统计 | ✅ | ✅ | `ProfileManager.CountNodes` |

## 4. 代理

| 能力 | clash-verge-rev | 本项目 | 说明 |
|------|:---:|:---:|------|
| 分组 + 节点树展示 | ✅ | ✅ | 隐藏 `GLOBAL`、过滤 `DIRECT`/`REJECT`/`PASS-RULE` 等内置出站 |
| 节点切换 | ✅ | ✅ | `PUT /proxies/{group}` |
| 单节点延迟 | ✅ | ✅ | |
| 整组延迟 | ✅ | ✅ | `GET /group/{name}/delay` |
| 延迟着色 / 超时标记 | ✅ | ✅ | 前端按阈值配色，`-1` 显示超时 |
| 节点排序（手动/按延迟） | ✅ | ✅ | 默认 / 按延迟 / 按名称，设置持久化 |
| 节点搜索 / 过滤不可用 | ✅ | ✅ | 节点名搜索 + 「隐藏超时」开关 |
| `proxy-providers` 展示与切换 | ✅ | ✅ | 代理页展示 provider 名称/传输/类型/节点数/更新时间（已过滤内核自动注入的 Compatible 分组） |
| 流媒体解锁检测 | ✅ | 🟡 | 提供「服务可达性检测」：按分组当前节点探测 YouTube / Netflix / Disney+ / ChatGPT / Spotify / Telegram；不等价于解锁地区判定 |
| 节点下载测速 | ✅ | 🟡 | 提供「链路测速」：经混合端口实测整条链路吞吐（多测速源回退）；mihomo 无按节点测速接口，单节点吞吐仍缺 |

## 5. 规则与连接

| 能力 | clash-verge-rev | 本项目 | 说明 |
|------|:---:|:---:|------|
| 规则列表 | ✅ | ✅ | `GET /rules` |
| 关键字搜索 / 类型过滤 | ✅ | ✅ | 前端本地过滤 |
| 规则匹配测试（输入域名查命中） | ✅ | ✅ | 本地模拟 DOMAIN*/IP-CIDR/MATCH；GEOIP/GEOSITE/RULE-SET/进程类规则明确提示「需内核判定」 |
| `rule-providers` 展示 | ✅ | ✅ | 与代理 provider 同源接口，已解析 behavior / 规则条数 / 更新时间 |
| 活动连接列表 | ✅ | ✅ | 2.5s 轮询 `GET /connections` |
| 单条 / 全部关闭 | ✅ | ✅ | |
| 按进程 / 规则筛选连接 | ✅ | ✅ | 前端按主机/进程/规则/代理链统一筛选；进程名需在设置中开启「进程查找」 |
| 连接排序 | ✅ | ✅ | 按建立时间 / 下载量 / 上传量 / 主机名 |
| 累计上下行 | ✅ | ✅ | 首页与连接页同步 |

## 6. 流量与日志

| 能力 | clash-verge-rev | 本项目 | 说明 |
|------|:---:|:---:|------|
| 实时速率 | ✅ | ✅ | `/traffic` WebSocket |
| 速率曲线 | ✅ | ✅ | 首页 canvas 折线（90 点窗口） |
| 实时日志 | ✅ | ✅ | `/logs` WebSocket + 内核 stdout |
| 级别过滤 / 暂停 / 清空 | ✅ | ✅ | |
| 日志写入文件 | ✅ | ✅ | `logs/core.log` |
| 内存/连接数监控面板 | ✅ | ✅ | 首页展示内核进程工作集与活动连接数（连接数由监控快照更新；未使用 mihomo `/memory`——实测该端点会先触发 GC 导致响应超时） |

## 7. 系统集成

| 能力 | clash-verge-rev | 本项目 | 说明 |
|------|:---:|:---:|------|
| 系统代理开关 | ✅ | ✅ | Windows：WinINet 注册表 + `InternetSetOption` 即时生效；Linux：gsettings；macOS：networksetup |
| 系统代理守卫 | ✅ | ✅ | `ProxyGuardService` 每 8s 校验注册表并在被改写后恢复，界面显示修复次数与最近修复时间（已实测篡改后自动回滚） |
| 系统代理绕过列表 | ✅ | ✅ | 可自定义，Windows 写 `ProxyOverride`、Linux 写 GSettings `ignore-hosts`、macOS 写 bypass domains；留空用内置默认 |
| TUN 模式 | ✅ | 🟡 | 生成 `tun` 段并重启内核；需管理员权限，界面提示「需要管理员权限」 |
| 开机自启 | ✅ | ✅ | Windows `Run` / XDG autostart / LaunchAgent |
| 静默启动 / 关闭到托盘 | ✅ | ✅ | `--silent` 参数控制首窗隐藏 |
| 系统托盘菜单 | ✅ | ✅ | 打开面板 / 系统代理 / TUN / 模式 / 重启内核 / 配置目录 / 退出 |
| 单实例 | ✅ | ✅ | `SingleInstance` |
| 深链协议（`clash://`） | ✅ | ✅ | `clash://install-config?url=…`；启动参数 + 第二实例转发；Windows 写 `HKCU\Software\Classes\clash`；检测协议是否被其它客户端占用，需显式「强制注册」才接管 |
| 托盘图标动态换色（模式/状态） | ✅ | ✅ | 规则蓝 / 全局紫 / 直连绿 / 启动中橙 / 异常红 / 停止灰，可在设置中关闭 |
| WebDAV 备份/同步 | ✅ | ✅ | 设置 + 订阅索引 + 订阅内容 + Script 打包上传；恢复前自动留存 `recovery-*` 目录（已用本地 WebDAV 桩完成端到端验证） |
| 应用自更新 | ✅ | 🟡 | 检查 GitHub Releases 并与当前版本比较、跳转下载页；不在运行时替换自身可执行文件 |

## 8. 界面与平台

| 能力 | clash-verge-rev | 本项目 | 说明 |
|------|:---:|:---:|------|
| 首页概览（速率 / 订阅 / 开关） | ✅ | ✅ | |
| 七个功能页 | ✅ | ✅ | 首页 / 代理 / 订阅 / 规则 / 连接 / 日志 / 设置 |
| 浅色 / 深色 / 跟随系统 | ✅ | ✅ | `data-theme` 变量切换 |
| 多语言 | ✅ | 🟡 | 仅中文（界面文案内联） |
| 主题色定制 / CSS 注入 | ✅ | ✅ | 设置页取色器写 `--primary` / `--primary-hover` / `--primary-soft`，自定义 CSS 注入 `<style id="user-css">`，改动即时生效 |
| 事件驱动刷新 | ✅ | ✅ | `cv:core` / `cv:traffic` / `cv:connections` / `cv:log` / `cv:profiles` / `cv:settings` |
| 跨平台 | win/mac/linux | 🟡 | Windows 已实机验证；Linux/macOS 分支已实现但未回归 |
| 自动检查订阅/内核更新提示 | ✅ | 🟡 | 订阅有定时巡检；应用在「关于」手动检查 GitHub Releases；内核更新仍需手动切换通道重装 |

---

## 差异总结

**已对齐的核心链路**：内核下载与启停 → 配置四级合成（含 Script / Enhanced）→ 订阅导入/更新/切换 → 代理切换与延迟测试 → 规则/连接/日志/流量观测 → 系统代理（含守卫与绕过）→ WebDAV 备份 → 深链导入 → 主题定制。这条链路上的用户操作与上游行为基本一致。

**仍然缺失或只能部分对齐的项（按对日常使用的影响排序）**：

1. **服务模式 / 提权内核**：上游用 Windows 服务承载内核，TUN 与系统代理无需用户以管理员身份启动 GUI；本项目仍需管理员启动，是体验差距最大的一项。
2. **单节点测速与解锁判定**：mihomo 没有「按节点发起请求」的接口，本项目只能做链路测速与服务可达性探测；严格的逐节点吞吐/解锁地区判定仍缺。
3. **编辑体验**：脚本与 YAML 已有语法高亮（单遍词法着色），但仍无节点拖拽排序，也没有把全部配置字段表单化。
4. **自更新落地**：只能检查 Releases 并跳转下载页，不在运行时替换自身可执行文件。
5. **多语言**：仅中文，界面文案内联。

**建议补齐顺序**：服务模式（含 Sidecar 提权） → 单节点测速（需自建 dialer） → 节点拖拽与配置全量表单 → 运行时自更新 → 多语言。

---

## 验证状态

| 验证项 | 结果 |
|------|------|
| `dotnet build ClashVergeDotNet.slnx` | 0 错误 |
| 单元测试（TUnit） | 39 / 39 通过（含 YAML↔JSON 往返、脚本运行时、Enhanced 注入、深链解析 15 例） |
| 内核下载安装（稳定版通道） | 通过（v1.19.34） |
| 内核启动 + API 就绪 | 通过（`/version`、`/proxies`、`/rules`、`/connections`、`/providers/*`） |
| 真实流量穿透（HTTP 经混合端口） | 通过（GEOIP,CN → DIRECT，连接/流量/日志同步） |
| 代理组切换与延迟测试 | 通过（切换生效；伪节点超时返回 `-1`） |
| 代理提供者 / 规则提供者查询 | 通过（已过滤内核注入的 Compatible 分组） |
| 规则匹配测试 | 通过（`api.github.com` → DomainSuffix github.com；IP 命中 GeoIP 时提示需内核判定） |
| 链路测速 | 通过（Cloudflare 源不可达时自动回退到镜像源，44 MB/s） |
| 服务可达性检测 | 通过（伪节点返回不可达，路径与渲染正常） |
| 代理守卫 | 通过（人为把 `ProxyEnable` 改为 0，8 秒内自动恢复，修复计数 +1） |
| 系统代理绕过列表 | 通过（写入 `ProxyOverride` 并在守卫校验中比对） |
| WebDAV 备份 / 恢复 | 通过（本地 WebDAV 桩：PROPFIND 探测 → PUT 上传 4 条目 zip → GET 恢复并重启内核） |
| 七个页面渲染 | 通过，控制台无异常 |
| 托盘创建与菜单重建 | 通过（模式切换触发重建，无异常） |
| GeoData 强制更新 | 通过（geoip 16.6 MB / geosite 4.3 MB 更新成功） |
| 订阅 Script | 通过（脚本落盘 `profiles/<id>.js`，改写 `unified-delay` 后重启内核生效；日志回显正确） |
| Enhanced 模式 | 通过（`rules` 头部注入 6 条内置规则、`proxy-groups` 新增 `🚀 节点选择`、`MATCH` 改写指向该组） |
| 配置导出 | 通过（生成 `exports/<名称>-<时间戳>.yaml`，Merge 一并展开） |
| 订阅图标 | 通过（选择 emoji 后卡片立即生效） |
| 深链 `clash://` | 通过（`GetState` 识别被官方 Clash Verge 占用并可强制接管；测试后已还原注册表） |
| 应用更新检查 | 通过（请求 GitHub Releases，无发布版本时返回明确提示） |
| 剪贴板复制 | 通过（Windows 走 STA 线程 + WinForms 兜底） |
| 内核内存 / 活动连接面板 | 通过（`Process.WorkingSet64` 31.3 MB；连接数随监控缓存刷新） |
| 脚本编辑器高亮 | 通过（叠层渲染、滚动同步、Tab 缩进正常） |
| TUN 接管 | 未验证（需管理员权限的干净网络环境） |
| Linux / macOS | 未实机验证 |
