/**
 * ClashVerge.Net 前端应用（原生 ES Module，无构建步骤）
 *
 * 职责：
 *   - 首屏通过 AppService.GetBootstrapAsync 拉取状态
 *   - 订阅 cv:* 事件流（内核状态 / 流量 / 连接 / 日志 / 订阅 / 设置）
 *   - 各页面渲染与交互（首页 / 代理 / 订阅 / 规则 / 连接 / 日志 / 设置）
 */
import { wails } from "./wails-runtime/index.js";

// =====================================================================
//  状态
// =====================================================================
const state = {
  view: "home",
  bootstrap: null,
  settings: null,
  core: null,
  guard: null,
  proxies: null,
  activeGroup: null,
  rules: null,
  ruleQuery: "",
  ruleType: "all",
  ruleMatchInput: "",
  ruleMatch: null,
  connections: null,
  connectionQuery: "",
  connectionSort: "time",
  logs: [],
  logLevel: "all",
  logPaused: false,
  traffic: { up: 0, down: 0, upHistory: [], downHistory: [], uploadTotal: 0, downloadTotal: 0 },
  downloads: {},
  nodeQuery: "",
  providers: null,
  speed: null,
  serviceProbes: null,
  runtimeStats: null,
  updateInfo: null,
  deepLink: { registered: false, occupiedByOther: false, owner: null },
  busy: new Set(),
};

const PAGE_META = {
  home: ["首页", "内核状态与流量概览"],
  proxies: ["代理", "代理组切换与节点延迟"],
  profiles: ["订阅", "订阅链接、本地配置与自动更新"],
  rules: ["规则", "当前生效的分流规则"],
  connections: ["连接", "实时连接与流量明细"],
  logs: ["日志", "内核与应用的实时日志"],
  settings: ["设置", "网络、内核、DNS 与界面选项"],
};

// =====================================================================
//  工具
// =====================================================================
const $ = (selector, root = document) => root.querySelector(selector);
const $$ = (selector, root = document) => Array.from(root.querySelectorAll(selector));

function esc(value) {
  return String(value ?? "").replace(/[&<>"']/g, (c) => ({
    "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;",
  }[c]));
}

function fmtBytes(bytes, digits = 1) {
  const value = Number(bytes) || 0;
  if (value < 1024) return `${value} B`;
  const units = ["KB", "MB", "GB", "TB", "PB"];
  let size = value / 1024;
  let index = 0;
  while (size >= 1024 && index < units.length - 1) {
    size /= 1024;
    index += 1;
  }
  return `${size.toFixed(digits)} ${units[index]}`;
}

function splitSpeed(bytes) {
  const value = Number(bytes) || 0;
  if (value < 1024) return [String(value), "B/s"];
  const units = ["KB/s", "MB/s", "GB/s"];
  let size = value / 1024;
  let index = 0;
  while (size >= 1024 && index < units.length - 1) {
    size /= 1024;
    index += 1;
  }
  return [size.toFixed(size >= 100 ? 0 : 1), units[index]];
}

function relTime(unixSeconds) {
  if (!unixSeconds) return "从未更新";
  const diff = Date.now() / 1000 - unixSeconds;
  if (diff < 60) return "刚刚";
  if (diff < 3600) return `${Math.floor(diff / 60)} 分钟前`;
  if (diff < 86400) return `${Math.floor(diff / 3600)} 小时前`;
  return `${Math.floor(diff / 86400)} 天前`;
}

function fmtDate(unixSeconds) {
  if (!unixSeconds) return "长期有效";
  return new Date(unixSeconds * 1000).toLocaleDateString("zh-CN");
}

function fmtTime(unixSeconds) {
  if (!unixSeconds) return "-";
  return new Date(unixSeconds * 1000).toLocaleString("zh-CN", { hour12: false });
}

function delayClass(delay) {
  if (delay === undefined || delay === null || delay <= 0) return "none";
  if (delay < 200) return "good";
  if (delay < 500) return "mid";
  return "bad";
}

function delayText(delay) {
  if (delay === undefined || delay === null) return "—";
  if (delay <= 0) return "超时";
  return `${delay} ms`;
}

function latestDelay(node) {
  if (!node || !Array.isArray(node.history) || node.history.length === 0) return null;
  const last = node.history[node.history.length - 1];
  return last ? last.delay : null;
}

async function call(name, ...args) {
  try {
    return await wails.call(name, args);
  } catch (error) {
    toast(`${name} 调用失败：${error?.message || error}`, "err");
    throw error;
  }
}

async function callQuiet(name, ...args) {
  try {
    return await wails.call(name, args);
  } catch {
    return null;
  }
}

function toast(message, kind = "info", timeout = 3200) {
  const stack = $("#toasts");
  if (!stack) return;
  const el = document.createElement("div");
  el.className = `toast ${kind}`;
  el.innerHTML = `<span class="bar"></span><span class="text">${esc(message)}</span>`;
  stack.appendChild(el);
  setTimeout(() => {
    el.classList.add("out");
    setTimeout(() => el.remove(), 220);
  }, timeout);
}

function checkResult(result, okMessage) {
  if (!result) return false;
  if (result.ok) {
    if (okMessage || result.message) toast(okMessage || result.message, "ok");
    return true;
  }
  toast(result.message || "操作失败", "err");
  return false;
}

function withBusy(key, fn) {
  if (state.busy.has(key)) return Promise.resolve();
  state.busy.add(key);
  return Promise.resolve(fn()).finally(() => state.busy.delete(key));
}

// =====================================================================
//  引导
// =====================================================================
async function bootstrap() {
  const data = await call("AppService.GetBootstrapAsync");
  state.bootstrap = data;
  state.settings = data.settings;
  state.core = data.core;
  state.guard = await callQuiet("SystemService.GetGuardState");
  state.deepLink = await callQuiet("SystemService.GetDeepLinkState")
    || { registered: false, occupiedByOther: false, owner: null };
  applyAppearance(data.settings);
  renderTopbar();
  render();
  startTicker();
}

/**
 * 应用外观设置：主题、主色与自定义 CSS。
 * @param {object} settings 应用设置。
 */
function applyAppearance(settings) {
  applyTheme(settings?.theme);

  const accent = /^#[0-9a-f]{6}$/i.test(settings?.accentColor || "") ? settings.accentColor : "#3b82f6";
  const root = document.documentElement.style;
  const dark = document.body.dataset.theme === "dark";
  root.setProperty("--primary", accent);
  root.setProperty("--primary-hover", mixColor(accent, dark ? "#ffffff" : "#000000", dark ? 0.18 : 0.14));
  root.setProperty("--primary-soft", withAlpha(accent, dark ? 0.22 : 0.1));

  let style = document.getElementById("user-css");
  if (!style) {
    style = document.createElement("style");
    style.id = "user-css";
    document.head.appendChild(style);
  }
  style.textContent = settings?.customCss || "";
}

function applyTheme(theme) {
  const resolved = theme === "dark" || (theme === "system" && window.matchMedia("(prefers-color-scheme: dark)").matches)
    ? "dark" : "light";
  document.body.dataset.theme = resolved;
}

/**
 * 十六进制颜色与另一颜色按比例混合。
 * @param {string} hex 基色。
 * @param {string} target 目标色。
 * @param {number} ratio 目标色占比（0-1）。
 * @returns {string} 混合后的 #RRGGBB。
 */
function mixColor(hex, target, ratio) {
  const parse = (value) => [1, 3, 5].map((index) => parseInt(value.slice(index, index + 2), 16));
  const [r1, g1, b1] = parse(hex);
  const [r2, g2, b2] = parse(target);
  const blend = (a, b) => Math.round(a + (b - a) * ratio).toString(16).padStart(2, "0");
  return `#${blend(r1, r2)}${blend(g1, g2)}${blend(b1, b2)}`;
}

/**
 * 把十六进制颜色转成带透明度的 rgba 文本。
 * @param {string} hex 颜色。
 * @param {number} alpha 透明度。
 * @returns {string} rgba(...) 文本。
 */
function withAlpha(hex, alpha) {
  const [r, g, b] = [1, 3, 5].map((index) => parseInt(hex.slice(index, index + 2), 16));
  return `rgba(${r}, ${g}, ${b}, ${alpha})`;
}

function startTicker() {
  // 每 10 秒刷新一次相对时间与内核状态，保证「x 分钟前」不会停滞。
  setInterval(async () => {
    if (state.view === "profiles" || state.view === "home") {
      updateRelativeTimes();
    }
    if (state.core?.status === "running") {
      const core = await callQuiet("AppService.GetCoreStatusAsync");
      if (core && core.status !== state.core.status) {
        state.core = core;
        renderTopbar();
      }
    }
    if (state.view === "home") {
      await refreshRuntimeStats();
    }
  }, 10000);
}

/**
 * 刷新内核内存与连接数指标（只更新数字，避免整页重绘打断流量曲线）。
 */
async function refreshRuntimeStats() {
  const stats = await callQuiet("SystemService.GetRuntimeStatsAsync");
  if (!stats) return;
  state.runtimeStats = stats;

  const memory = $("#stat-memory");
  const connections = $("#stat-connections");
  const limit = $("#stat-memory-limit");
  if (memory) memory.textContent = stats.memoryInUse > 0 ? fmtBytes(stats.memoryInUse) : "—";
  if (connections) connections.textContent = stats.connections > 0 ? `${stats.connections} 条` : "0 条";
  if (limit) limit.textContent = stats.memoryLimit > 0 ? `上限 ${fmtBytes(stats.memoryLimit)}` : "";
}

function updateRelativeTimes() {
  $$("[data-updated-at]").forEach((el) => {
    el.textContent = relTime(Number(el.dataset.updatedAt));
  });
}

// =====================================================================
//  顶栏 / 侧边栏
// =====================================================================
function renderTopbar() {
  const core = state.core || {};
  const settings = state.settings || {};
  const running = core.status === "running";

  const pill = $("#core-pill");
  pill.className = `core-pill is-${core.status || "stopped"}`;
  $("#core-pill-text").textContent = {
    running: "内核运行中",
    starting: "正在启动…",
    error: "内核异常",
    missing: "未安装内核",
    stopped: "内核已停止",
  }[core.status] || "内核已停止";

  $("#core-version").textContent = core.version || core.message || "—";

  $$("#mode-switch button").forEach((button) => {
    button.classList.toggle("active", button.dataset.mode === settings.clashMode);
  });

  $("#btn-sysproxy").classList.toggle("active", !!state.bootstrap?.systemProxyEnabled);
  $("#btn-tun").classList.toggle("active", !!settings.enableTun);

  const coreButton = $("#btn-core");
  coreButton.textContent = running ? "停止内核" : "启动内核";
  coreButton.disabled = core.status === "missing";

  const [title, subtitle] = PAGE_META[state.view] || PAGE_META.home;
  $("#page-title").textContent = title;
  $("#page-subtitle").textContent = subtitle;

  renderBanner();
}

function renderBanner() {
  const banner = $("#banner");
  const text = $("#banner-text");
  const actions = $("#banner-actions");
  const core = state.core || {};
  const profiles = state.bootstrap?.profiles || [];

  let message = "";
  let buttons = "";

  if (core.status === "missing") {
    message = "尚未安装 mihomo 内核，下载后即可启动代理。";
    buttons = `<button class="btn btn-primary btn-sm" data-action="download-core">下载内核</button>
               <button class="btn btn-sm" data-action="pick-core">本地导入</button>`;
  } else if (profiles.length === 0) {
    message = "还没有任何订阅，添加订阅后即可开始使用。";
    buttons = `<button class="btn btn-primary btn-sm" data-action="go-profiles">去添加订阅</button>`;
  } else if (!state.bootstrap?.currentProfileId) {
    message = "尚未选择当前订阅。";
    buttons = `<button class="btn btn-primary btn-sm" data-action="go-profiles">选择订阅</button>`;
  }

  if (!message) {
    banner.hidden = true;
    return;
  }

  banner.hidden = false;
  text.textContent = message;
  actions.innerHTML = buttons;
}

// =====================================================================
//  渲染分发
// =====================================================================
function render() {
  const view = $("#view");
  if (!state.bootstrap) {
    view.innerHTML = `<div class="loading">正在初始化…</div>`;
    return;
  }

  switch (state.view) {
    case "proxies":
      renderProxies(view);
      break;
    case "profiles":
      renderProfiles(view);
      break;
    case "rules":
      renderRules(view);
      break;
    case "connections":
      renderConnections(view);
      break;
    case "logs":
      renderLogs(view);
      break;
    case "settings":
      renderSettings(view);
      break;
    default:
      renderHome(view);
  }
}

// =====================================================================
//  首页
// =====================================================================
function renderHome(view) {
  const core = state.core || {};
  const settings = state.settings || {};
  const profiles = state.bootstrap?.profiles || [];
  const current = profiles.find((p) => p.id === state.bootstrap?.currentProfileId);
  const traffic = state.traffic;
  const [upValue, upUnit] = splitSpeed(traffic.up);
  const [downValue, downUnit] = splitSpeed(traffic.down);

  const usage = current?.usage;
  const usedTotal = usage ? usage.upload + usage.download : 0;
  const percent = usage && usage.total > 0 ? Math.min(100, (usedTotal / usage.total) * 100) : 0;

  // 指标用缓存值渲染：事件触发的整页重绘不会把已取到的数字打回占位符。
  const stats = state.runtimeStats;
  const memText = stats && stats.memoryInUse > 0 ? fmtBytes(stats.memoryInUse) : "—";
  const connText = stats ? `${stats.connections} 条` : "—";

  view.innerHTML = `
    <div class="hero">
      <div class="card speed-card">
        <div class="speed-head">
          <div class="speed-values">
            <div class="speed-item down">
              <div class="label"><i></i>下载</div>
              <div class="value">${downValue}<span class="unit">${downUnit}</span></div>
            </div>
            <div class="speed-item up">
              <div class="label"><i></i>上传</div>
              <div class="value">${upValue}<span class="unit">${upUnit}</span></div>
            </div>
          </div>
          <span class="badge-soft">${core.status === "running" ? "实时" : "已暂停"}</span>
        </div>
        <canvas class="spark" id="spark"></canvas>
      </div>

      <div class="card info-card">
        <div class="profile-line">
          <div class="name" title="${esc(current?.name || "未选择订阅")}">${esc(current?.name || "未选择订阅")}</div>
          <span class="badge ${current ? "current" : ""}">${current ? `${current.nodeCount || 0} 节点` : "无"}</span>
        </div>
        <div class="meta-list">
          <div class="meta-row"><span>累计上传</span><strong>${fmtBytes(core.uploadTotal || traffic.uploadTotal)}</strong></div>
          <div class="meta-row"><span>累计下载</span><strong>${fmtBytes(core.downloadTotal || traffic.downloadTotal)}</strong></div>
          <div class="meta-row"><span>混合端口</span><strong>${settings.mixedPort}</strong></div>
          <div class="meta-row"><span>控制器</span><strong>127.0.0.1:${settings.externalControllerPort}</strong></div>
          <div class="meta-row"><span>内核内存</span><strong id="stat-memory">${memText}</strong></div>
          <div class="meta-row"><span>活动连接</span><strong id="stat-connections">${connText}</strong></div>
        </div>
        ${usage ? `
          <div>
            <div class="meta-row" style="margin-bottom:6px">
              <span>订阅流量</span>
              <strong>${fmtBytes(usedTotal)} / ${usage.total > 0 ? fmtBytes(usage.total) : "不限"}</strong>
            </div>
            <div class="progress"><i style="width:${percent.toFixed(1)}%"></i></div>
            <div class="meta-row" style="margin-top:6px"><span>到期时间</span><strong>${fmtDate(usage.expire)}</strong></div>
          </div>` : ""}
      </div>
    </div>

    <div class="quick-grid">
      <button class="quick ${state.bootstrap?.systemProxyEnabled ? "on" : ""}" data-action="toggle-sysproxy">
        <span class="icon">
          <svg viewBox="0 0 24 24"><circle cx="12" cy="12" r="8"/><path d="M4 12h16M12 4c2.5 2.4 2.5 13.6 0 16M12 4c-2.5 2.4-2.5 13.6 0 16"/></svg>
        </span>
        <span class="text">
          <span class="title">系统代理</span>
          <span class="desc">${state.bootstrap?.systemProxyEnabled ? "已开启" : "点击开启"}</span>
        </span>
      </button>
      <button class="quick ${settings.enableTun ? "on" : ""}" data-action="toggle-tun">
        <span class="icon">
          <svg viewBox="0 0 24 24"><path d="M4 9h16M4 15h16"/><circle cx="9" cy="9" r="2"/><circle cx="15" cy="15" r="2"/></svg>
        </span>
        <span class="text">
          <span class="title">TUN 模式</span>
          <span class="desc">${settings.enableTun ? "已开启（全局接管）" : "需要管理员权限"}</span>
        </span>
      </button>
      <button class="quick ${core.status === "running" ? "on" : ""}" data-action="toggle-core">
        <span class="icon">
          <svg viewBox="0 0 24 24"><path d="M12 3v9"/><path d="M6.5 7a8 8 0 1 0 11 0"/></svg>
        </span>
        <span class="text">
          <span class="title">内核</span>
          <span class="desc">${core.status === "running" ? "运行中 · 点击停止" : "已停止 · 点击启动"}</span>
        </span>
      </button>
    </div>
  `;

  drawSpark();
  void refreshRuntimeStats();
}

function drawSpark() {
  const canvas = $("#spark");
  if (!canvas) return;

  const ratio = window.devicePixelRatio || 1;
  const width = canvas.clientWidth || 400;
  const height = canvas.clientHeight || 96;
  canvas.width = width * ratio;
  canvas.height = height * ratio;

  const ctx = canvas.getContext("2d");
  ctx.setTransform(ratio, 0, 0, ratio, 0, 0);
  ctx.clearRect(0, 0, width, height);

  const up = state.traffic.upHistory;
  const down = state.traffic.downHistory;
  const points = Math.max(up.length, 2);
  const max = Math.max(1024, ...up, ...down);

  const styles = getComputedStyle(document.body);
  const gridColor = styles.getPropertyValue("--border").trim() || "#e4e7ef";

  ctx.strokeStyle = gridColor;
  ctx.lineWidth = 1;
  for (let i = 1; i < 4; i += 1) {
    const y = (height / 4) * i;
    ctx.beginPath();
    ctx.moveTo(0, y);
    ctx.lineTo(width, y);
    ctx.stroke();
  }

  const drawSeries = (series, stroke, fill) => {
    if (series.length === 0) return;
    const stepX = width / Math.max(points - 1, 1);
    ctx.beginPath();
    series.forEach((value, index) => {
      const x = index * stepX;
      const y = height - (value / max) * (height - 8) - 2;
      if (index === 0) ctx.moveTo(x, y);
      else ctx.lineTo(x, y);
    });

    ctx.strokeStyle = stroke;
    ctx.lineWidth = 1.8;
    ctx.lineJoin = "round";
    ctx.stroke();

    ctx.lineTo((series.length - 1) * stepX, height);
    ctx.lineTo(0, height);
    ctx.closePath();
    const gradient = ctx.createLinearGradient(0, 0, 0, height);
    gradient.addColorStop(0, fill);
    gradient.addColorStop(1, "rgba(255,255,255,0)");
    ctx.fillStyle = gradient;
    ctx.fill();
  };

  drawSeries(down, "#3b6ef6", "rgba(59,110,246,.18)");
  drawSeries(up, "#7c5cf6", "rgba(124,92,246,.14)");
}

// =====================================================================
//  代理
// =====================================================================
async function renderProxies(view) {
  if (!state.proxies) {
    view.innerHTML = `<div class="loading"><span class="spinner"></span> 正在读取代理组…</div>`;
    const snapshot = await callQuiet("ProxyService.GetProxiesAsync");
    state.proxies = snapshot || { groups: [], nodes: [] };
  }

  if (!state.providers) {
    state.providers = await callQuiet("ProxyService.GetProvidersAsync") || { proxies: [], rules: [] };
  }

  const { groups, nodes } = state.proxies;
  if (!groups.length && !nodes.length) {
    view.innerHTML = `
      <div class="empty">
        <svg viewBox="0 0 24 24"><circle cx="12" cy="12" r="9"/><path d="M12 8v5M12 16h.01"/></svg>
        <div>暂无代理数据</div>
        <div>请先启动内核并选择包含节点的订阅</div>
      </div>`;
    return;
  }

  if (!state.activeGroup || !groups.some((g) => g.name === state.activeGroup)) {
    state.activeGroup = groups[0]?.name ?? null;
  }

  const group = groups.find((g) => g.name === state.activeGroup);
  const nodeMap = new Map(nodes.map((n) => [n.name, n]));
  const rawGroupNodes = group ? group.nodes.filter((name) => name !== "REJECT") : [];

  // 搜索 + 隐藏不可用 + 排序（纯前端，避免每次切换都打内核）
  const query = (state.nodeQuery || "").trim().toLowerCase();
  let groupNodes = rawGroupNodes.filter((name) => {
    if (query && !name.toLowerCase().includes(query)) return false;
    if (state.settings?.hideUnavailableNodes) {
      const delay = latestDelay(nodeMap.get(name));
      if (delay === 0) return false;
    }
    return true;
  });

  if (state.settings?.nodeSortMode === "name") {
    groupNodes = [...groupNodes].sort((a, b) => a.localeCompare(b, "zh-CN"));
  } else if (state.settings?.nodeSortMode === "delay") {
    groupNodes = [...groupNodes].sort((a, b) => {
      const da = latestDelay(nodeMap.get(a));
      const db = latestDelay(nodeMap.get(b));
      return (da && da > 0 ? da : Number.MAX_SAFE_INTEGER) - (db && db > 0 ? db : Number.MAX_SAFE_INTEGER);
    });
  }

  const providers = state.providers?.proxies || [];

  view.innerHTML = `
    <div class="proxy-layout">
      <div class="card group-list">
        ${groups.map((item) => `
          <button class="group-item ${item.name === state.activeGroup ? "active" : ""}" data-group="${esc(item.name)}">
            <span class="ellipsis" style="max-width:140px">${esc(item.name)}</span>
            <span class="count">${item.nodes.length}</span>
          </button>`).join("")}
      </div>

      <div>
        <div class="toolbar">
          <span class="badge">${esc(group?.type || "-")}</span>
          <span class="hint">${esc(group?.name || "未选择分组")} · 当前：${esc(group?.now || "未选择")}</span>
          <span class="spacer"></span>
          <input class="input" id="node-search" placeholder="搜索节点" style="width:150px" value="${esc(state.nodeQuery || "")}" />
          <select class="select" id="node-sort" style="width:120px">
            <option value="default" ${state.settings?.nodeSortMode === "default" ? "selected" : ""}>默认排序</option>
            <option value="delay" ${state.settings?.nodeSortMode === "delay" ? "selected" : ""}>按延迟</option>
            <option value="name" ${state.settings?.nodeSortMode === "name" ? "selected" : ""}>按名称</option>
          </select>
          <button class="btn btn-sm ${state.settings?.hideUnavailableNodes ? "btn-primary" : ""}" data-action="toggle-hide-nodes">隐藏超时</button>
          <button class="btn btn-sm" data-action="test-group">测试延迟</button>
          <button class="btn btn-sm" data-action="test-speed">链路测速</button>
          <button class="btn btn-sm" data-action="test-services">服务检测</button>
          <button class="btn btn-sm" data-action="refresh-proxies">刷新</button>
        </div>

        ${state.speed ? `
          <div class="card card-pad" style="margin-bottom:12px">
            <div class="kv"><span>链路测速</span><b>${state.speed.ok ? `${fmtBytes(state.speed.bytesPerSecond)}/s` : "失败"}</b></div>
            <div class="kv"><span>耗时 / 流量</span><b>${state.speed.elapsedMs} ms · ${fmtBytes(state.speed.bytesRead)}</b></div>
            ${state.speed.message ? `<div class="field-desc">${esc(state.speed.message)}</div>` : ""}
          </div>` : ""}

        ${state.serviceProbes ? `
          <div class="card card-pad" style="margin-bottom:12px">
            <div class="section-title"><h2>服务可达性</h2><span class="hint">按「${esc(group?.name || "")}」当前节点测试</span></div>
            <div class="probe-grid">
              ${state.serviceProbes.map((probe) => `
                <div class="probe ${probe.delay > 0 ? "ok" : "fail"}">
                  <span class="name">${esc(probe.name)}</span>
                  <span class="value">${probe.delay > 0 ? `${probe.delay} ms` : "不可达"}</span>
                </div>`).join("")}
            </div>
          </div>` : ""}

        <div class="node-grid">
          ${groupNodes.map((name) => {
            const node = nodeMap.get(name);
            const nested = !node && groups.some((g) => g.name === name);
            const delay = latestDelay(node);
            const active = group?.now === name;
            const typeLabel = node?.type
              || (name === "DIRECT" ? "direct" : nested ? "分组" : "node");
            return `
              <button class="node ${active ? "active" : ""}" data-node="${esc(name)}">
                <span class="node-check"><svg viewBox="0 0 24 24"><path d="m5 13 4 4L19 7"/></svg></span>
                <span class="node-name" title="${esc(name)}">${esc(name)}</span>
                <span class="node-meta">
                  <span class="node-type">${esc(typeLabel)}</span>
                  <span class="delay ${delayClass(delay)}">${delayText(delay)}</span>
                </span>
              </button>`;
          }).join("") || `<div class="empty">该代理组没有可选节点</div>`}
        </div>

        ${providers.length ? `
          <div class="card card-pad" style="margin-top:12px">
            <div class="section-title"><h2>Proxy Providers</h2><span class="hint">订阅式节点集合</span></div>
            <table class="table">
              <thead><tr><th>名称</th><th>传输</th><th>类型</th><th>节点数</th><th>更新时间</th></tr></thead>
              <tbody>
                ${providers.map((provider) => `
                  <tr>
                    <td class="ellipsis">${esc(provider.name)}</td>
                    <td><span class="tag">${esc(provider.vehicleType)}</span></td>
                    <td>${esc(provider.type)}</td>
                    <td>${provider.count}</td>
                    <td class="ellipsis">${esc(provider.updatedAt || "-")}</td>
                  </tr>`).join("")}
              </tbody>
            </table>
          </div>` : ""}
      </div>
    </div>
  `;

  $("#node-search")?.addEventListener("input", (event) => {
    state.nodeQuery = event.target.value;
    const caret = event.target.selectionStart;
    renderProxies(view).then(() => {
      const input = $("#node-search");
      if (input) {
        input.focus();
        input.setSelectionRange(caret, caret);
      }
    });
  });

  $("#node-sort")?.addEventListener("change", async (event) => {
    const settings = { ...(state.settings || {}), nodeSortMode: event.target.value };
    state.settings = settings;
    const result = await callQuiet("SystemService.SaveSettingsAsync", settings);
    checkResult(result, "排序方式已保存");
    await renderProxies(view);
  });
}

async function testGroup() {
  const group = state.activeGroup;
  if (!group) return;
  toast(`正在测试「${group}」节点延迟…`, "info");
  const result = await callQuiet("ProxyService.TestGroupDelayAsync", group);
  if (!result) {
    toast("延迟测试失败", "err");
    return;
  }

  const { nodes } = state.proxies;
  nodes.forEach((node) => {
    const delay = result[node.name];
    if (typeof delay === "number") {
      node.history = [{ time: Math.floor(Date.now() / 1000), delay }];
    }
  });
  render();
  toast("延迟测试完成", "ok");
}

// =====================================================================
//  订阅
// =====================================================================
function renderProfiles(view) {
  const profiles = state.bootstrap?.profiles || [];
  const currentId = state.bootstrap?.currentProfileId;

  view.innerHTML = `
    <div class="toolbar">
      <button class="btn btn-primary btn-sm" data-action="add-url">添加订阅链接</button>
      <button class="btn btn-sm" data-action="add-file">导入本地文件</button>
      <button class="btn btn-sm" data-action="add-text">粘贴配置</button>
      <span class="spacer"></span>
      <button class="btn btn-sm" data-action="update-all">全部更新</button>
      <button class="btn btn-sm" data-action="open-profiles-dir">打开目录</button>
    </div>

    ${profiles.length === 0 ? `
      <div class="empty">
        <svg viewBox="0 0 24 24"><path d="M4 5h16v14H4z"/><path d="M4 9h16"/></svg>
        <div>还没有订阅</div>
        <div>通过「添加订阅链接」引入机场订阅，或导入本地 YAML 配置</div>
      </div>` : `
      <div class="profile-list">
        ${profiles.map((profile) => {
          const usage = profile.usage;
          const used = usage ? usage.upload + usage.download : 0;
          const percent = usage && usage.total > 0 ? Math.min(100, (used / usage.total) * 100) : 0;
          const isCurrent = profile.id === currentId;
          return `
            <div class="profile-card ${isCurrent ? "current" : ""}">
              <div class="profile-head">
                <button class="profile-avatar" data-profile-icon="${profile.id}" title="设置订阅图标">
                  ${esc(profile.icon || (profile.name || "?").trim().slice(0, 1))}
                </button>
                <div class="title" title="${esc(profile.name)}">${esc(profile.name)}</div>
                ${isCurrent
                  ? `<span class="badge current">使用中</span>`
                  : `<span class="badge ${profile.kind === "local" ? "local" : ""}">${profile.kind === "local" ? "本地" : "远程"}</span>`}
              </div>

              <div class="profile-stats">
                <span><b>${profile.nodeCount || 0}</b> 节点</span>
                <span>更新于 <b data-updated-at="${profile.updatedAt}">${relTime(profile.updatedAt)}</b></span>
              </div>

              ${usage ? `
                <div>
                  <div class="meta-row" style="margin-bottom:6px">
                    <span>流量</span>
                    <strong>${fmtBytes(used)} / ${usage.total > 0 ? fmtBytes(usage.total) : "不限"}</strong>
                  </div>
                  <div class="progress"><i style="width:${percent.toFixed(1)}%"></i></div>
                </div>` : ""}

              <div class="profile-actions">
                ${isCurrent ? "" : `<button class="btn btn-sm btn-primary" data-profile-use="${profile.id}">启用</button>`}
                ${profile.kind !== "local" ? `<button class="btn btn-sm" data-profile-update="${profile.id}">更新</button>` : ""}
                <button class="btn btn-sm" data-profile-edit="${profile.id}">编辑</button>
                <button class="btn btn-sm" data-profile-merge="${profile.id}">Merge</button>
                <button class="btn btn-sm" data-profile-script="${profile.id}">Script</button>
                <button class="btn btn-sm" data-profile-export="${profile.id}">导出</button>
                <button class="btn btn-sm" data-profile-copy="${profile.id}">复制</button>
                <button class="btn btn-sm" data-profile-rename="${profile.id}">重命名</button>
                <button class="btn btn-sm btn-danger" data-profile-delete="${profile.id}">删除</button>
              </div>
            </div>`;
        }).join("")}
      </div>`}
  `;
}

// =====================================================================
//  规则
// =====================================================================
async function renderRules(view) {
  if (!state.rules) {
    view.innerHTML = `<div class="loading"><span class="spinner"></span> 正在读取规则…</div>`;
    state.rules = (await callQuiet("ProxyService.GetRulesAsync")) || [];
  }

  const types = Array.from(new Set(state.rules.map((r) => r.type))).sort();
  const query = state.ruleQuery.trim().toLowerCase();
  const filtered = state.rules.filter((rule) => {
    if (state.ruleType !== "all" && rule.type !== state.ruleType) return false;
    if (!query) return true;
    return `${rule.payload} ${rule.proxy}`.toLowerCase().includes(query);
  });

  view.innerHTML = `
    <div class="page-fill">
    <div class="card card-pad" style="margin-bottom:12px">
      <div class="section-title"><h2>匹配测试</h2><span class="hint">输入域名或 IP，查看会命中的规则</span></div>
      <div style="display:flex;gap:8px;align-items:center">
        <input class="input" id="rule-match-input" placeholder="例如 www.github.com 或 8.8.8.8" style="flex:1"
               value="${esc(state.ruleMatchInput || "")}" />
        <button class="btn btn-primary" data-action="rule-match">测试</button>
      </div>
      ${renderRuleMatch()}
    </div>

    <div class="toolbar">
      <input class="input search" id="rule-search" placeholder="搜索规则内容或策略" value="${esc(state.ruleQuery)}" />
      <select class="select" id="rule-type" style="width:180px">
        <option value="all">全部类型（${state.rules.length}）</option>
        ${types.map((type) => `<option value="${esc(type)}" ${state.ruleType === type ? "selected" : ""}>${esc(type)}</option>`).join("")}
      </select>
      <span class="spacer"></span>
      <button class="btn btn-sm" data-action="refresh-rules">刷新</button>
    </div>

    <div class="table-wrap">
      <table class="data">
        <thead><tr><th style="width:170px">类型</th><th>内容</th><th style="width:200px">策略</th></tr></thead>
        <tbody>
          ${filtered.slice(0, 800).map((rule) => `
            <tr>
              <td><span class="tag">${esc(rule.type)}</span></td>
              <td class="mono ellipsis" title="${esc(rule.payload)}">${esc(rule.payload)}</td>
              <td class="ellipsis" title="${esc(rule.proxy)}">${esc(rule.proxy)}</td>
            </tr>`).join("") || `<tr><td colspan="3"><div class="empty">没有匹配的规则</div></td></tr>`}
        </tbody>
      </table>
    </div>
    </div>
  `;

  $("#rule-search")?.addEventListener("input", (event) => {
    state.ruleQuery = event.target.value;
    const caret = event.target.selectionStart;
    renderRules(view).then(() => {
      const input = $("#rule-search");
      if (input) {
        input.focus();
        input.setSelectionRange(caret, caret);
      }
    });
  });

  $("#rule-match-input")?.addEventListener("keydown", async (event) => {
    if (event.key !== "Enter") return;
    await runRuleMatch();
  });

  $("#rule-type")?.addEventListener("change", (event) => {
    state.ruleType = event.target.value;
    renderRules(view);
  });
}

/**
 * 渲染规则匹配测试结果。
 */
function renderRuleMatch() {
  const result = state.ruleMatch;
  if (!result) return "";

  if (result.note) {
    return `<div class="match-result warn">
      <span class="tag">${esc(result.type || "-")}</span>
      <b>${esc(result.payload || "")}</b>
      <span class="hint">${esc(result.note)}</span>
    </div>`;
  }

  if (!result.matched) {
    return `<div class="match-result fail">未命中任何规则（内核会使用默认出站 DIRECT）</div>`;
  }

  return `<div class="match-result ok">
    <span class="tag">${esc(result.type)}</span>
    <b class="mono">${esc(result.payload || "")}</b>
    <span>→ 策略 <strong>${esc(result.proxy || "-")}</strong></span>
  </div>`;
}

/**
 * 执行规则匹配测试。
 */
async function runRuleMatch() {
  const input = $("#rule-match-input")?.value?.trim();
  if (!input) {
    toast("请输入域名或 IP", "err");
    return;
  }

  if (!/^[A-Za-z0-9._\-:/]+$/.test(input)) {
    toast("输入包含非法字符", "err");
    return;
  }

  state.ruleMatchInput = input;
  state.ruleMatch = await callQuiet("ProxyService.MatchRuleAsync", input);
  await renderRules($("#view"));
  $("#rule-match-input")?.focus();
}

// =====================================================================
//  连接
// =====================================================================
function renderConnections(view) {
  const snapshot = state.connections || { connections: [], uploadTotal: 0, downloadTotal: 0 };
  const all = snapshot.connections || [];

  // 前端本地筛选 + 排序：连接快照每 2.5s 才更新一次，本地处理不会带来额外请求。
  const query = (state.connectionQuery || "").trim().toLowerCase();
  let rows = all.filter((item) => {
    if (!query) return true;
    const meta = item.metadata || {};
    const haystack = [
      meta.host,
      meta.destinationIP,
      meta.process,
      meta.processPath,
      item.rule,
      item.rulePayload,
      (item.chains || []).join(" "),
    ].filter(Boolean).join(" ").toLowerCase();
    return haystack.includes(query);
  });

  rows = [...rows].sort((a, b) => {
    switch (state.connectionSort) {
      case "download": return (b.download || 0) - (a.download || 0);
      case "upload": return (b.upload || 0) - (a.upload || 0);
      case "host": {
        const ha = (a.metadata?.host || a.metadata?.destinationIP || "").toLowerCase();
        const hb = (b.metadata?.host || b.metadata?.destinationIP || "").toLowerCase();
        return ha.localeCompare(hb);
      }
      default: return (a.start || "").localeCompare(b.start || "");
    }
  });

  view.innerHTML = `
    <div class="page-fill">
    <div class="toolbar">
      <span class="badge">${rows.length} / ${all.length} 条连接</span>
      <span class="badge">↑ ${fmtBytes(snapshot.uploadTotal)}</span>
      <span class="badge">↓ ${fmtBytes(snapshot.downloadTotal)}</span>
      <span class="spacer"></span>
      <input class="input" id="conn-search" placeholder="筛选主机 / 进程 / 规则" style="width:200px"
             value="${esc(state.connectionQuery || "")}" />
      <select class="select" id="conn-sort" style="width:130px">
        <option value="time" ${state.connectionSort === "time" ? "selected" : ""}>按建立时间</option>
        <option value="download" ${state.connectionSort === "download" ? "selected" : ""}>按下载量</option>
        <option value="upload" ${state.connectionSort === "upload" ? "selected" : ""}>按上传量</option>
        <option value="host" ${state.connectionSort === "host" ? "selected" : ""}>按主机名</option>
      </select>
      <button class="btn btn-sm" data-action="refresh-connections">刷新</button>
      <button class="btn btn-sm btn-danger" data-action="close-all-connections">关闭全部</button>
    </div>

    <div class="table-wrap">
      <table class="data">
        <thead>
          <tr>
            <th>主机</th><th style="width:74px">网络</th><th style="width:110px">进程</th><th>代理链</th>
            <th style="width:92px">上传</th><th style="width:92px">下载</th>
            <th style="width:150px">规则</th><th style="width:64px"></th>
          </tr>
        </thead>
        <tbody>
          ${rows.map((item) => {
            const meta = item.metadata || {};
            const host = meta.host || meta.destinationIP || "-";
            const port = meta.destinationPort ? `:${meta.destinationPort}` : "";
            const process = meta.process || (meta.processPath ? meta.processPath.split(/[\\/]/).pop() : "");
            return `
              <tr>
                <td class="ellipsis" title="${esc(host + port)}">${esc(host)}${esc(port)}</td>
                <td><span class="tag">${esc((meta.network || "").toUpperCase() || "-")}</span></td>
                <td class="ellipsis" title="${esc(meta.processPath || process || "")}">${esc(process || "-")}</td>
                <td class="ellipsis" title="${esc((item.chains || []).join(" → "))}">${esc((item.chains || []).join(" → ") || "-")}</td>
                <td>${fmtBytes(item.upload)}</td>
                <td>${fmtBytes(item.download)}</td>
                <td class="ellipsis" title="${esc(item.rule || "")} ${esc(item.rulePayload || "")}">
                  ${esc(item.rule || "-")}${item.rulePayload ? ` <span class="tag">${esc(item.rulePayload)}</span>` : ""}
                </td>
                <td><button class="btn btn-sm btn-ghost" data-connection-close="${esc(item.id)}">关闭</button></td>
              </tr>`;
          }).join("") || `<tr><td colspan="8"><div class="empty">${query ? "没有符合条件的连接" : "当前没有活动连接"}</div></td></tr>`}
        </tbody>
      </table>
    </div>
    </div>
  `;

  $("#conn-search")?.addEventListener("input", (event) => {
    state.connectionQuery = event.target.value;
    const caret = event.target.selectionStart;
    renderConnections(view);
    const input = $("#conn-search");
    if (input) {
      input.focus();
      input.setSelectionRange(caret, caret);
    }
  });

  $("#conn-sort")?.addEventListener("change", (event) => {
    state.connectionSort = event.target.value;
    renderConnections(view);
  });
}

// =====================================================================
//  日志
// =====================================================================
function renderLogs(view) {
  view.innerHTML = `
    <div class="page-fill">
    <div class="toolbar">
      <select class="select" id="log-level" style="width:150px">
        ${["all", "info", "warning", "error", "debug"].map((level) => `
          <option value="${level}" ${state.logLevel === level ? "selected" : ""}>${level === "all" ? "全部级别" : level}</option>`).join("")}
      </select>
      <button class="btn btn-sm" data-action="log-toggle">${state.logPaused ? "继续" : "暂停"}</button>
      <span class="spacer"></span>
      <button class="btn btn-sm" data-action="log-clear">清空</button>
      <button class="btn btn-sm" data-action="log-clear-file">清空日志文件</button>
    </div>
    <div class="log-box" id="log-box"></div>
    </div>
  `;

  $("#log-level")?.addEventListener("change", (event) => {
    state.logLevel = event.target.value;
    paintLogs();
  });

  paintLogs(true);
}

function paintLogs(scrollToEnd = false) {
  const box = $("#log-box");
  if (!box) return;

  const filtered = state.logs.filter((entry) => state.logLevel === "all" || entry.level === state.logLevel);
  box.innerHTML = filtered.slice(-1200).map((entry) => `
    <div class="log-line ${esc(entry.level)}">
      <span class="t">${esc(entry.time)}</span>
      <span class="lv">${esc(entry.level)}</span>
      <span class="msg">${esc(entry.payload)}</span>
    </div>`).join("");

  if (scrollToEnd || !state.logPaused) {
    box.scrollTop = box.scrollHeight;
  }
}

// =====================================================================
//  设置
// =====================================================================
function renderSettings(view) {
  const settings = state.settings || {};
  const core = state.core || {};
  const guard = state.guard || {};
  const info = state.bootstrap?.info || {};
  const paths = state.bootstrap?.paths || {};

  view.innerHTML = `
    <div class="settings-grid">
      <div class="card card-pad">
        <div class="section-title"><h2>网络</h2><span class="hint">修改端口需重启内核</span></div>
        ${numberField("混合代理端口", "mixedPort", settings.mixedPort, 1, 65535)}
        ${numberField("控制器端口", "externalControllerPort", settings.externalControllerPort, 1, 65535)}
        ${textField("延迟测试地址", "delayTestUrl", settings.delayTestUrl, true)}
        ${textField("节点测速地址", "speedTestUrl", settings.speedTestUrl, true)}
        ${selectField("日志级别", "logLevel", settings.logLevel, ["info", "warning", "error", "debug", "silent"])}
        ${selectField("进程查找", "findProcessMode", settings.findProcessMode, ["off", "strict", "always"], ["关闭", "严格", "总是"])}
        ${switchField("允许局域网访问", "allowLan", settings.allowLan)}
        ${switchField("启用 IPv6", "enableIpv6", settings.enableIpv6)}
      </div>

      <div class="card card-pad">
        <div class="section-title"><h2>内核</h2><span class="hint">${esc(core.version || "未安装")}</span></div>
        ${switchField("启动时自动运行内核", "autoStartCore", settings.autoStartCore)}
        ${switchField("关闭窗口时最小化到托盘", "closeToTray", settings.closeToTray)}
        ${switchField("静默启动（不显示窗口）", "silentStart", settings.silentStart)}
        ${selectField("内核更新通道", "coreChannel", settings.coreChannel, ["latest", "alpha"], ["稳定版", "预览版"])}
        ${switchField("启用订阅 Script", "enableScript", settings.enableScript, "执行 profiles/&lt;id&gt;.js 改写配置")}
        ${switchField("Enhanced 模式", "enableEnhancedMode", settings.enableEnhancedMode, "注入局域网直连规则，无分流规则时自动生成节点选择组")}
        <div class="field">
          <div>
            <div class="field-label">内核操作</div>
            <div class="field-desc">下载后自动安装到 core 目录</div>
          </div>
          <div class="field-control" style="display:flex;gap:6px;justify-content:flex-end">
            <button class="btn btn-sm" data-action="download-core">下载</button>
            <button class="btn btn-sm" data-action="pick-core">导入</button>
          </div>
        </div>
        <div class="field">
          <div>
            <div class="field-label">地理数据库</div>
            <div class="field-desc">geoip.dat / geosite.dat / country.mmdb</div>
          </div>
          <div class="field-control" style="display:flex;gap:6px;justify-content:flex-end">
            <button class="btn btn-sm" data-action="update-geodata">更新</button>
          </div>
        </div>
        <div class="field">
          <div>
            <div class="field-label">配置目录</div>
            <div class="field-desc">订阅、运行时配置与日志</div>
          </div>
          <div class="field-control" style="display:flex;gap:6px;justify-content:flex-end">
            <button class="btn btn-sm" data-action="open-data-dir">打开</button>
            <button class="btn btn-sm" data-action="open-logs-dir">日志</button>
          </div>
        </div>
      </div>

      <div class="card card-pad">
        <div class="section-title"><h2>DNS</h2><span class="hint">fake-ip 增强模式</span></div>
        ${switchField("启用 DNS 增强", "enableDns", settings.enableDns)}
        <div class="form-row" style="margin-top:10px">
          <label>主 DNS（每行一个）</label>
          <textarea class="textarea" id="dnsNameserver" style="min-height:80px">${esc((settings.dnsNameserver || []).join("\n"))}</textarea>
        </div>
        <div class="form-row" style="margin-top:10px">
          <label>回落 DNS（每行一个）</label>
          <textarea class="textarea" id="dnsFallback" style="min-height:80px">${esc((settings.dnsFallback || []).join("\n"))}</textarea>
        </div>
      </div>

      <div class="card card-pad">
        <div class="section-title"><h2>系统代理守卫</h2><span class="hint">${guard?.active ? "运行中" : "未生效"}</span></div>
        <div class="field">
          <div>
            <div class="field-label">代理守卫</div>
            <div class="field-desc">每 8 秒校验一次，被其他软件改写后自动恢复</div>
          </div>
          <label class="switch">
            <input type="checkbox" id="proxy-guard" ${settings.enableProxyGuard ? "checked" : ""} />
            <span class="track"></span>
          </label>
        </div>
        <div class="form-row">
          <label>绕过列表（分号分隔）</label>
          <textarea class="textarea" id="proxy-bypass" style="min-height:88px" placeholder="留空使用内置默认：localhost;127.*;10.*;172.16.*;192.168.*;<local>">${esc(settings.proxyBypass || "")}</textarea>
          <div class="field-desc" style="margin-top:6px">当前生效：${esc(guard?.bypass || "内置默认")}</div>
        </div>
        <div class="kv"><span>累计修复</span><b>${guard?.repairCount ?? 0} 次</b></div>
        <div class="kv"><span>最近修复</span><b>${guard?.lastRepair ? fmtTime(guard.lastRepair) : "从未"}</b></div>
        <div class="field" style="margin-top:6px">
          <div class="field-label">手动检查</div>
          <div class="field-control" style="display:flex;gap:6px;justify-content:flex-end">
            <button class="btn btn-sm" data-action="check-guard">立即检查</button>
            <button class="btn btn-sm" data-action="save-bypass">保存绕过</button>
          </div>
        </div>
      </div>

      <div class="card card-pad">
        <div class="section-title"><h2>WebDAV 备份</h2><span class="hint">设置 + 订阅 + Merge</span></div>
        <div class="form-row">
          <label>目录地址</label>
          <input class="input" id="webdav-url" placeholder="https://dav.example.com/remote.php/dav/files/me/verge"
                 value="${esc(settings.webDavUrl || "")}" />
        </div>
        <div class="form-row" style="margin-top:8px">
          <label>用户名</label>
          <input class="input" id="webdav-user" value="${esc(settings.webDavUsername || "")}" />
        </div>
        <div class="form-row" style="margin-top:8px">
          <label>密码 / 应用密码</label>
          <input class="input" id="webdav-pass" type="password" value="${esc(settings.webDavPassword || "")}" />
        </div>
        <div class="field" style="margin-top:10px">
          <div class="field-desc">密码以明文保存在 verge.json，建议使用应用专用密码</div>
          <div class="field-control" style="display:flex;gap:6px;justify-content:flex-end;flex-wrap:wrap">
            <button class="btn btn-sm" data-action="webdav-test">测试</button>
            <button class="btn btn-sm" data-action="webdav-backup">备份</button>
            <button class="btn btn-sm" data-action="webdav-restore">恢复</button>
          </div>
        </div>
      </div>

      <div class="card card-pad">
        <div class="section-title"><h2>界面外观</h2><span class="hint">主色、自定义样式与深链</span></div>
        <div class="field">
          <div>
            <div class="field-label">主题色</div>
            <div class="field-desc">影响按钮、强调色与选中态</div>
          </div>
          <div class="field-control" style="display:flex;gap:6px;justify-content:flex-end;align-items:center">
            <input class="color-input" type="color" data-setting="accentColor" value="${esc(settings.accentColor || "#3b82f6")}" />
            <button class="btn btn-sm" data-action="reset-accent">默认</button>
          </div>
        </div>
        ${switchField("托盘图标随状态变色", "trayIconDynamic", settings.trayIconDynamic, "规则蓝 / 全局紫 / 直连绿 / 异常红")}
        <div class="form-row">
          <label>自定义 CSS</label>
          <textarea class="textarea" data-setting="customCss" style="min-height:96px" spellcheck="false"
                    placeholder=".sidebar { border-right-width: 2px; }">${esc(settings.customCss || "")}</textarea>
        </div>
        <div class="field">
          <div>
            <div class="field-label">clash:// 深链</div>
            <div class="field-desc">${state.deepLink?.registered
              ? "已由本应用注册"
              : state.deepLink?.occupiedByOther
                ? `已被其它程序占用：${esc(state.deepLink.owner || "")}`
                : "未注册"} · 浏览器点击 clash://install-config?url=… 直接导入订阅</div>
          </div>
          <div class="field-control" style="display:flex;gap:6px;justify-content:flex-end">
            ${state.deepLink?.occupiedByOther
              ? `<button class="btn btn-sm btn-danger" data-action="force-deeplink">强制注册</button>`
              : `<button class="btn btn-sm" data-action="register-deeplink">注册</button>`}
            <button class="btn btn-sm" data-action="unregister-deeplink">注销</button>
          </div>
        </div>
      </div>

      <div class="card card-pad">
        <div class="section-title"><h2>系统与订阅</h2><span class="hint">与操作系统集成</span></div>
        ${switchField("开启系统代理", "enableSystemProxy", settings.enableSystemProxy)}
        ${switchField("开启 TUN 模式", "enableTun", settings.enableTun)}
        ${switchField("开机自启", "enableAutoLaunch", settings.enableAutoLaunch)}
        ${switchField("显示托盘图标", "enableTray", settings.enableTray)}
        ${selectField("界面主题", "theme", settings.theme, ["light", "dark", "system"], ["浅色", "深色", "跟随系统"])}
        ${switchField("订阅自动更新", "autoUpdateProfiles", settings.autoUpdateProfiles)}
        ${numberField("更新间隔（小时）", "profileUpdateIntervalHours", settings.profileUpdateIntervalHours, 1, 720)}
        ${textField("订阅 User-Agent", "subscriptionUserAgent", settings.subscriptionUserAgent, true)}

        <div class="section-title" style="margin-top:16px"><h2>关于</h2></div>
        <div class="kv"><span>版本</span><b>${esc(info.version || "-")}</b></div>
        <div class="kv"><span>运行时</span><b>${esc(info.runtime || "-")}</b></div>
        <div class="kv"><span>系统</span><b>${esc(info.os || "-")}</b></div>
        <div class="kv"><span>数据目录</span><b>${esc(paths.data || "-")}</b></div>
        <div class="field" style="margin-top:8px">
          <div>
            <div class="field-label">应用更新</div>
            <div class="field-desc">${esc(state.updateInfo?.message || "检查 GitHub Releases 是否有新版本")}</div>
          </div>
          <div class="field-control" style="display:flex;gap:6px;justify-content:flex-end">
            <button class="btn btn-sm" data-action="check-update">检查更新</button>
            ${state.updateInfo?.releaseUrl
              ? `<button class="btn btn-sm btn-primary" data-action="open-release">下载页</button>`
              : ""}
          </div>
        </div>
        ${state.updateInfo?.notes ? `<div class="field-desc" style="white-space:pre-wrap">${esc(state.updateInfo.notes)}</div>` : ""}
      </div>
    </div>

    <div class="toolbar" style="margin-top:16px">
      <span class="spacer"></span>
      <button class="btn" data-action="reload-settings">重新载入</button>
      <button class="btn btn-primary" data-action="save-settings">保存设置</button>
    </div>
  `;
}

function numberField(label, key, value, min, max) {
  return `
    <div class="field">
      <div class="field-label">${label}</div>
      <div class="field-control"><input class="input" type="number" data-setting="${key}" min="${min}" max="${max}" value="${value ?? ""}" /></div>
    </div>`;
}

function textField(label, key, value, wide = false) {
  return `
    <div class="field">
      <div class="field-label">${label}</div>
      <div class="field-control ${wide ? "wide" : ""}"><input class="input" data-setting="${key}" value="${esc(value ?? "")}" /></div>
    </div>`;
}

function selectField(label, key, value, options, labels = null) {
  return `
    <div class="field">
      <div class="field-label">${label}</div>
      <div class="field-control">
        <select class="select" data-setting="${key}">
          ${options.map((option, index) => `
            <option value="${option}" ${value === option ? "selected" : ""}>${labels ? labels[index] : option}</option>`).join("")}
        </select>
      </div>
    </div>`;
}

function switchField(label, key, checked, desc = "") {
  return `
    <div class="field">
      <div>
        <div class="field-label">${label}</div>
        ${desc ? `<div class="field-desc">${desc}</div>` : ""}
      </div>
      <label class="switch">
        <input type="checkbox" data-setting="${key}" ${checked ? "checked" : ""} />
        <span class="track"></span>
      </label>
    </div>`;
}

function collectSettings() {
  const next = { ...state.settings };
  $$("[data-setting]").forEach((el) => {
    const key = el.dataset.setting;
    if (el.type === "checkbox") {
      next[key] = el.checked;
    } else if (el.type === "number") {
      const parsed = Number(el.value);
      next[key] = Number.isFinite(parsed) ? parsed : next[key];
    } else {
      next[key] = el.value;
    }
  });

  const nameserver = $("#dnsNameserver")?.value ?? "";
  const fallback = $("#dnsFallback")?.value ?? "";
  next.dnsNameserver = nameserver.split("\n").map((s) => s.trim()).filter(Boolean);
  next.dnsFallback = fallback.split("\n").map((s) => s.trim()).filter(Boolean);

  return next;
}

// =====================================================================
//  弹窗
// =====================================================================
function openModal({ title, body, footer, wide = false, onMount }) {
  const root = $("#modal-root");
  root.hidden = false;
  root.innerHTML = `
    <div class="modal ${wide ? "wide" : ""}">
      <div class="modal-head">
        <h3>${esc(title)}</h3>
        <button class="btn btn-sm btn-ghost" data-modal-close>✕</button>
      </div>
      <div class="modal-body">${body}</div>
      <div class="modal-foot">${footer}</div>
    </div>`;

  const close = () => {
    root.hidden = true;
    root.innerHTML = "";
  };

  root.addEventListener("click", (event) => {
    if (event.target === root) close();
  }, { once: true });

  $("[data-modal-close]", root)?.addEventListener("click", close);
  onMount?.({ close, root });
  return { close, root };
}

function confirmDialog(title, message, onConfirm) {
  const { close } = openModal({
    title,
    body: `<p style="margin:0;color:var(--text-secondary)">${esc(message)}</p>`,
    footer: `<button class="btn" data-modal-close>取消</button><button class="btn btn-danger" data-confirm>确定</button>`,
  });

  $("[data-confirm]", $("#modal-root"))?.addEventListener("click", async () => {
    await onConfirm();
    close();
  });
}

const PROFILE_ICONS = ["🇭🇰", "🇯🇵", "🇸🇬", "🇺🇸", "🇬🇧", "🇩🇪", "🇰🇷", "🌐", "🚀", "⚡", "🛡️", "🏠", "💼", "🎬", "🎵", "📦"];

/**
 * 订阅图标选择弹窗（emoji 或自定义短文本）。
 * @param {string} id 订阅 ID。
 */
function openIconDialog(id) {
  const profile = (state.bootstrap?.profiles || []).find((item) => item.id === id);
  openModal({
    title: "设置订阅图标",
    body: `
      <div class="icon-picker">
        ${PROFILE_ICONS.map((icon) => `<button class="icon-choice" data-icon="${icon}">${icon}</button>`).join("")}
      </div>
      <div class="form-row">
        <label>或输入自定义图标 / 文字（最多 4 个字符）</label>
        <input class="input" id="icon-input" maxlength="4" value="${esc(profile?.icon || "")}" placeholder="🇭🇰" />
      </div>
      <div class="field-desc">图标显示在订阅列表左侧，便于区分不同机场。</div>`,
    footer: `<button class="btn" data-modal-close>取消</button><button class="btn btn-primary" data-submit>保存</button>`,
    onMount: ({ close, root }) => {
      const input = $("#icon-input");
      $$("[data-icon]", root).forEach((button) => {
        button.addEventListener("click", () => {
          input.value = button.dataset.icon;
        });
      });

      $("[data-submit]", root)?.addEventListener("click", async () => {
        const result = await callQuiet("ProfileService.SetIcon", id, input.value.trim());
        if (checkResult(result)) {
          close();
          await refreshProfiles();
        }
      });
    },
  });
}

function addUrlDialog() {
  openModal({
    title: "添加订阅链接",
    body: `
      <div class="form-row">
        <label>订阅链接</label>
        <input class="input" id="url-input" placeholder="https://example.com/api/v1/client/subscribe?token=..." />
      </div>
      <div class="form-row">
        <label>名称（可选）</label>
        <input class="input" id="name-input" placeholder="留空则使用域名" />
      </div>`,
    footer: `<button class="btn" data-modal-close>取消</button><button class="btn btn-primary" data-submit>添加</button>`,
    onMount: ({ close }) => {
      const submit = async () => {
        const url = $("#url-input")?.value.trim();
        const name = $("#name-input")?.value.trim() || null;
        if (!url) {
          toast("请填写订阅链接", "warn");
          return;
        }

        await withBusy("add-url", async () => {
          const result = await callQuiet("ProfileService.AddFromUrlAsync", url, name);
          if (checkResult(result)) {
            close();
            await refreshProfiles();
          }
        });
      };

      $("[data-submit]", $("#modal-root"))?.addEventListener("click", submit);
      $("#url-input")?.focus();
    },
  });
}

function addTextDialog() {
  openModal({
    title: "粘贴配置",
    wide: true,
    body: `
      <div class="form-row">
        <label>名称</label>
        <input class="input" id="paste-name" placeholder="我的配置" />
      </div>
      <div class="form-row">
        <label>内容（Clash YAML 或 base64 分享链接列表）</label>
        <textarea class="textarea" id="paste-content" style="min-height:300px" placeholder="proxies:&#10;  - name: node1&#10;    ..."></textarea>
      </div>`,
    footer: `<button class="btn" data-modal-close>取消</button><button class="btn btn-primary" data-submit>导入</button>`,
    onMount: ({ close }) => {
      $("[data-submit]", $("#modal-root"))?.addEventListener("click", async () => {
        const name = $("#paste-name")?.value.trim() || "本地配置";
        const content = $("#paste-content")?.value ?? "";
        if (!content.trim()) {
          toast("内容不能为空", "warn");
          return;
        }

        await withBusy("add-text", async () => {
          const result = await callQuiet("ProfileService.AddFromTextAsync", name, content);
          if (checkResult(result)) {
            close();
            await refreshProfiles();
          }
        });
      });
    },
  });
}

/**
 * 打开配置编辑器（带语法高亮的文本域）。
 * @param {string} id 订阅 ID。
 * @param {string} title 弹窗标题。
 * @param {(id: string) => Promise<string|null>} loader 读取内容。
 * @param {string} saver 保存方法的绑定名。
 * @param {"yaml"|"js"} language 高亮语言。
 * @param {string} hint 顶部说明。
 */
function editContentDialog(id, title, loader, saver, language = "yaml", hint = "") {
  openCodeEditor({
    title,
    language,
    hint,
    load: () => loader(id),
    save: (value) => callQuiet(saver, id, value),
  });
}

/**
 * 通用代码编辑器：textarea 负责输入，底层 pre 负责着色，滚动位置保持同步。
 * @param {{title: string, language: string, hint?: string, load: () => Promise<string|null>, save: (value: string) => Promise<any>}} options 配置。
 */
function openCodeEditor({ title, language = "yaml", hint = "", load, save }) {
  openModal({
    title,
    wide: true,
    body: `
      ${hint ? `<div class="field-desc">${esc(hint)}</div>` : ""}
      <div class="code-wrap">
        <pre class="code-highlight" id="code-hl" aria-hidden="true"></pre>
        <textarea class="code-input" id="editor" spellcheck="false" wrap="off"></textarea>
      </div>`,
    footer: `<button class="btn" data-modal-close>取消</button><button class="btn btn-primary" data-submit>保存</button>`,
    onMount: async ({ close }) => {
      const editor = $("#editor");
      const hl = $("#code-hl");
      if (!editor || !hl) return;

      const paint = () => {
        hl.innerHTML = highlight(editor.value, language) + "\n";
      };
      const sync = () => {
        hl.scrollTop = editor.scrollTop;
        hl.scrollLeft = editor.scrollLeft;
      };

      const content = await load();
      editor.value = content ?? (language === "js" ? SCRIPT_TEMPLATE : "");

      paint();
      sync();

      editor.addEventListener("input", paint);
      editor.addEventListener("scroll", sync);
      editor.addEventListener("keydown", (event) => {
        if (event.key !== "Tab") return;
        event.preventDefault();
        const start = editor.selectionStart;
        const end = editor.selectionEnd;
        editor.value = `${editor.value.slice(0, start)}  ${editor.value.slice(end)}`;
        editor.selectionStart = start + 2;
        editor.selectionEnd = start + 2;
        paint();
      });

      $("[data-submit]", $("#modal-root"))?.addEventListener("click", async () => {
        const result = await save(editor.value);
        if (checkResult(result)) {
          close();
          await refreshProfiles();
        }
      });
    },
  });
}

const SCRIPT_TEMPLATE = `/**
 * 订阅 Script：在 Merge 之后、应用设置覆盖之前执行。
 * 可用 API：console.log(...) / print(...)
 * 返回 undefined 时使用就地修改的 config。
 */
function main(config, profileName) {
  // 示例：删除名称包含「过期」的节点
  // config.proxies = (config.proxies || []).filter(p => !p.name.includes("过期"));

  console.log("订阅", profileName, "共", (config.proxies || []).length, "个节点");
  return config;
}
`;

/**
 * 轻量语法高亮：单遍扫描 + sticky 正则，避免多次 replace 破坏已生成的标签。
 * @param {string} code 源码。
 * @param {"yaml"|"js"} language 语言。
 * @returns {string} 带 span 的 HTML。
 */
function highlight(code, language) {
  const jsRules = [
    { kind: "comment", re: /\/\/[^\n]*/y },
    { kind: "string", re: /"(?:\\.|[^"\\])*"|'(?:\\.|[^'\\])*'|`(?:\\.|[^`\\])*`/y },
    { kind: "keyword", re: /\b(?:function|return|var|let|const|if|else|for|while|new|typeof|this|true|false|null|undefined)\b/y },
    { kind: "number", re: /\b\d+(?:\.\d+)?\b/y },
  ];
  const yamlRules = [
    { kind: "comment", re: /#[^\n]*/y },
    { kind: "string", re: /"[^"\n]*"|'[^'\n]*'/y },
    { kind: "key", re: /[^\s:#-][^:#\n]*/y, keyPosition: true },
    { kind: "bool", re: /\b(?:true|false|null|yes|no|on|off)\b/y },
    { kind: "number", re: /-?\b\d+(?:\.\d+)?\b/y },
  ];
  const rules = language === "js" ? jsRules : yamlRules;

  let out = "";
  let index = 0;
  while (index < code.length) {
    let matched = false;
    for (const rule of rules) {
      if (rule.keyPosition && !isKeyPosition(code, index)) continue;
      rule.re.lastIndex = index;
      const match = rule.re.exec(code);
      if (!match || match.index !== index) continue;

      // YAML 的键只在后面紧跟冒号时才着色。
      if (rule.keyPosition && !/^[ \t]*:/.test(code.slice(index + match[0].length))) continue;

      out += `<span class="tok-${rule.kind}">${esc(match[0])}</span>`;
      index += match[0].length;
      matched = true;
      break;
    }

    if (!matched) {
      out += esc(code[index]);
      index += 1;
    }
  }

  return out;
}

/**
 * 判断当前位置是否位于 YAML 键的起点（行首只允许缩进与列表符号）。
 * @param {string} code 源码。
 * @param {number} index 位置。
 * @returns {boolean} 可以按「键」着色时返回 true。
 */
function isKeyPosition(code, index) {
  const start = code.lastIndexOf("\n", index - 1) + 1;
  return /^[ \t-]*$/.test(code.slice(start, index));
}

// =====================================================================
//  操作
// =====================================================================
async function refreshProfiles() {
  const profiles = await callQuiet("ProfileService.List");
  if (profiles) {
    state.bootstrap.profiles = profiles;
  }

  const core = await callQuiet("AppService.GetCoreStatusAsync");
  if (core) {
    state.core = core;
  }

  renderTopbar();
  render();
}

async function downloadCore() {
  await withBusy("download-core", async () => {
    toast("开始下载内核…", "info");
    const result = await callQuiet("AppService.DownloadCoreAsync", state.settings?.coreChannel || "latest");
    if (checkResult(result)) {
      state.core = await callQuiet("AppService.GetCoreStatusAsync");
      renderTopbar();
      render();
    }
  });
}

async function pickCore() {
  const path = await callQuiet("AppService.PickFile", "内核压缩包|*.zip;*.gz|可执行文件|*.exe");
  if (!path) return;
  const result = await callQuiet("AppService.ImportCoreAsync", path);
  if (checkResult(result)) {
    state.core = await callQuiet("AppService.GetCoreStatusAsync");
    renderTopbar();
    render();
  }
}

async function toggleSystemProxy() {
  const enable = !state.bootstrap?.systemProxyEnabled;
  const result = await callQuiet("SystemService.SetSystemProxy", enable);
  if (checkResult(result)) {
    state.bootstrap.systemProxyEnabled = enable;
    state.settings.enableSystemProxy = enable;
    renderTopbar();
    render();
  }
}

async function toggleTun() {
  const enable = !state.settings.enableTun;
  toast(enable ? "正在开启 TUN（需要管理员权限）…" : "正在关闭 TUN…", "info");
  const result = await callQuiet("SystemService.SetTunAsync", enable);
  if (checkResult(result)) {
    state.settings.enableTun = enable;
    renderTopbar();
    render();
  }
}

async function toggleCore() {
  const running = state.core?.status === "running";
  const result = await callQuiet(running ? "AppService.StopCoreAsync" : "AppService.StartCoreAsync");
  if (checkResult(result)) {
    state.core = await callQuiet("AppService.GetCoreStatusAsync");
    renderTopbar();
    render();
  }
}

async function setMode(mode) {
  if (state.settings?.clashMode === mode) return;
  const result = await callQuiet("ProxyService.SetModeAsync", mode);
  if (checkResult(result)) {
    state.settings.clashMode = mode;
    renderTopbar();
  }
}

// =====================================================================
//  事件绑定
// =====================================================================
document.addEventListener("click", async (event) => {
  const navItem = event.target.closest("[data-view]");
  if (navItem) {
    state.view = navItem.dataset.view;
    $$("#nav .nav-item").forEach((item) => item.classList.toggle("active", item === navItem));
    if (state.view === "rules") state.rules = null;
    if (state.view === "proxies") state.proxies = null;
    if (state.view === "connections") {
      state.connections = await callQuiet("ProxyService.GetConnectionsAsync");
    }
    renderTopbar();
    render();
    return;
  }

  const actionEl = event.target.closest("[data-action]");
  if (actionEl) {
    const action = actionEl.dataset.action;
    switch (action) {
      case "download-core": await downloadCore(); return;
      case "pick-core": await pickCore(); return;
      case "go-profiles":
        state.view = "profiles";
        $$("#nav .nav-item").forEach((item) => item.classList.toggle("active", item.dataset.view === "profiles"));
        renderTopbar();
        render();
        return;
      case "toggle-sysproxy": await toggleSystemProxy(); return;
      case "toggle-tun": await toggleTun(); return;
      case "toggle-core": await toggleCore(); return;
      case "test-group": await testGroup(); return;
      case "toggle-hide-nodes": {
        const settings = { ...(state.settings || {}), hideUnavailableNodes: !state.settings?.hideUnavailableNodes };
        state.settings = settings;
        const result = await callQuiet("SystemService.SaveSettingsAsync", settings);
        if (checkResult(result)) await renderProxies($("#view"));
        return;
      }
      case "test-speed":
        await withBusy("speed", async () => {
          toast("正在通过本地混合端口测速…", "info");
          state.speed = await callQuiet("ProxyService.TestSpeedAsync");
          if (state.speed?.ok) {
            toast(`链路速度 ${fmtBytes(state.speed.bytesPerSecond)}/s`, "ok");
          } else {
            toast(state.speed?.message || "测速失败", "err");
          }
          await renderProxies($("#view"));
        });
        return;
      case "test-services":
        await withBusy("services", async () => {
          toast(`正在检测「${state.activeGroup || ""}」当前节点的服务可达性…`, "info");
          state.serviceProbes = await callQuiet("ProxyService.TestServicesAsync", state.activeGroup);
          await renderProxies($("#view"));
        });
        return;
      case "refresh-proxies":
        state.proxies = null;
        state.providers = null;
        state.speed = null;
        state.serviceProbes = null;
        await renderProxies($("#view"));
        return;
      case "refresh-rules":
        state.rules = null;
        state.ruleMatch = null;
        await renderRules($("#view"));
        return;
      case "rule-match": await runRuleMatch(); return;
      case "refresh-connections":
        state.connections = await callQuiet("ProxyService.GetConnectionsAsync");
        render();
        return;
      case "close-all-connections":
        confirmDialog("关闭全部连接", "将断开当前所有活动连接，确定继续？", async () => {
          checkResult(await callQuiet("ProxyService.CloseAllConnectionsAsync"));
        });
        return;
      case "add-url": addUrlDialog(); return;
      case "add-text": addTextDialog(); return;
      case "add-file": await addFromFile(); return;
      case "update-all":
        await withBusy("update-all", async () => {
          const result = await callQuiet("ProfileService.UpdateAllAsync");
          if (checkResult(result)) await refreshProfiles();
        });
        return;
      case "open-profiles-dir":
        await callQuiet("SystemService.OpenPath", "profiles");
        return;
      case "open-data-dir":
        await callQuiet("SystemService.OpenPath", "data");
        return;
      case "open-logs-dir":
        await callQuiet("SystemService.OpenPath", "logs");
        return;
      case "log-toggle":
        state.logPaused = !state.logPaused;
        renderLogs($("#view"));
        return;
      case "log-clear":
        state.logs = [];
        paintLogs(true);
        return;
      case "log-clear-file":
        checkResult(await callQuiet("SystemService.ClearLogs"));
        return;
      case "update-geodata":
        await withBusy("geodata", async () => {
          toast("正在更新地理数据库…", "info");
          checkResult(await callQuiet("AppService.UpdateGeoDataAsync"));
        });
        return;
      case "webdav-test":
        await withBusy("webdav", async () => {
          const result = await callQuiet(
            "BackupService.TestWebDavAsync",
            $("#webdav-url")?.value ?? "",
            $("#webdav-user")?.value ?? "",
            $("#webdav-pass")?.value ?? "");
          checkResult(result);
          state.settings = await callQuiet("SystemService.GetSettings");
        });
        return;
      case "webdav-backup":
        await withBusy("webdav", async () => {
          checkResult(await callQuiet("BackupService.BackupNowAsync"));
        });
        return;
      case "webdav-restore":
        confirmDialog("从云端恢复", "将用云端备份覆盖本地设置与订阅，并重启内核。当前配置会另存到 recovery-* 目录。确定继续？", async () => {
          await withBusy("webdav", async () => {
            const result = await callQuiet("BackupService.RestoreAsync");
            if (checkResult(result)) {
              await bootstrap();
            }
          });
        });
        return;
      case "save-settings": await saveSettings(); return;
      case "reset-accent": {
        const color = $(".color-input");
        if (color) color.value = "#3b82f6";
        return;
      }
      case "check-update":
        await withBusy("update", async () => {
          toast("正在检查更新…", "info");
          state.updateInfo = await callQuiet("SystemService.CheckUpdateAsync");
          if (state.updateInfo?.available) {
            toast(`发现新版本 ${state.updateInfo.latestVersion}`, "ok");
          } else {
            toast(state.updateInfo?.message || "检查完成", "info");
          }
          if (state.view === "settings") render();
        });
        return;
      case "open-release": {
        const url = state.updateInfo?.releaseUrl;
        if (url) checkResult(await callQuiet("SystemService.OpenUrl", url));
        return;
      }
      case "register-deeplink": {
        const result = await callQuiet("SystemService.SetDeepLink", true);
        if (checkResult(result)) {
          state.deepLink = await callQuiet("SystemService.GetDeepLinkState");
          state.settings = await callQuiet("SystemService.GetSettings");
          render();
        }
        return;
      }
      case "force-deeplink": {
        const result = await callQuiet("SystemService.SetDeepLinkForce");
        if (checkResult(result)) {
          state.deepLink = await callQuiet("SystemService.GetDeepLinkState");
          state.settings = await callQuiet("SystemService.GetSettings");
          render();
        }
        return;
      }
      case "unregister-deeplink": {
        const result = await callQuiet("SystemService.SetDeepLink", false);
        if (checkResult(result)) {
          state.deepLink = await callQuiet("SystemService.GetDeepLinkState");
          state.settings = await callQuiet("SystemService.GetSettings");
          render();
        }
        return;
      }
      case "reload-settings":
        state.settings = await callQuiet("SystemService.GetSettings");
        state.guard = await callQuiet("SystemService.GetGuardState");
        render();
        return;
      case "check-guard": {
        const result = await callQuiet("SystemService.CheckProxyGuard");
        checkResult(result);
        state.guard = await callQuiet("SystemService.GetGuardState");
        render();
        return;
      }
      case "save-bypass": {
        const bypass = $("#proxy-bypass")?.value ?? "";
        const result = await callQuiet("SystemService.SetProxyBypass", bypass);
        checkResult(result);
        state.settings = await callQuiet("SystemService.GetSettings");
        state.guard = await callQuiet("SystemService.GetGuardState");
        render();
        return;
      }
      default:
        break;
    }
  }

  const groupEl = event.target.closest("[data-group]");
  if (groupEl) {
    state.activeGroup = groupEl.dataset.group;
    render();
    return;
  }

  const nodeEl = event.target.closest("[data-node]");
  if (nodeEl) {
    const name = nodeEl.dataset.node;
    await withBusy(`select-${name}`, async () => {
      const result = await callQuiet("ProxyService.SelectAsync", state.activeGroup, name);
      if (checkResult(result, `已切换到 ${name}`)) {
        state.proxies = null;
        await renderProxies($("#view"));
      }
    });
    return;
  }

  const useEl = event.target.closest("[data-profile-use]");
  if (useEl) {
    const result = await callQuiet("ProfileService.SetCurrentAsync", useEl.dataset.profileUse);
    if (checkResult(result)) await refreshProfiles();
    return;
  }

  const updateEl = event.target.closest("[data-profile-update]");
  if (updateEl) {
    const id = updateEl.dataset.profileUpdate;
    updateEl.disabled = true;
    updateEl.innerHTML = `<span class="spinner"></span>`;
    const result = await callQuiet("ProfileService.UpdateAsync", id);
    checkResult(result);
    await refreshProfiles();
    return;
  }

  const editEl = event.target.closest("[data-profile-edit]");
  if (editEl) {
    const id = editEl.dataset.profileEdit;
    editContentDialog(id, "编辑订阅配置",
      (target) => callQuiet("ProfileService.GetContent", target),
      "ProfileService.SaveContentAsync");
    return;
  }

  const mergeEl = event.target.closest("[data-profile-merge]");
  if (mergeEl) {
    const id = mergeEl.dataset.profileMerge;
    editContentDialog(id, "编辑 Merge 补丁（深度合并到订阅配置）",
      (target) => callQuiet("ProfileService.GetMerge", target),
      "ProfileService.SaveMergeAsync", "yaml",
      "Merge 补丁在订阅内容之后合并：映射递归覆盖，序列整体替换。");
    return;
  }

  const scriptEl = event.target.closest("[data-profile-script]");
  if (scriptEl) {
    const id = scriptEl.dataset.profileScript;
    editContentDialog(id, "订阅 Script（JS 改写配置）",
      (target) => callQuiet("ProfileService.GetScript", target),
      "ProfileService.SaveScriptAsync", "js",
      "约定 main(config, profileName) 返回配置对象；console.log 输出写入应用日志。保存后立即重新合成配置。");
    return;
  }

  const exportEl = event.target.closest("[data-profile-export]");
  if (exportEl) {
    const result = await callQuiet("ProfileService.Export", exportEl.dataset.profileExport);
    if (result?.ok) {
      toast(`已导出：${result.message}`, "ok", 5000);
    } else {
      checkResult(result);
    }
    return;
  }

  const copyEl = event.target.closest("[data-profile-copy]");
  if (copyEl) {
    const content = await callQuiet("ProfileService.GetContent", copyEl.dataset.profileCopy);
    if (!content) {
      toast("订阅内容为空", "err");
      return;
    }
    checkResult(await callQuiet("AppService.CopyToClipboard", content));
    return;
  }

  const iconEl = event.target.closest("[data-profile-icon]");
  if (iconEl) {
    openIconDialog(iconEl.dataset.profileIcon);
    return;
  }

  const renameEl = event.target.closest("[data-profile-rename]");
  if (renameEl) {
    const id = renameEl.dataset.profileRename;
    const profile = (state.bootstrap.profiles || []).find((p) => p.id === id);
    openModal({
      title: "重命名订阅",
      body: `<div class="form-row"><label>名称</label><input class="input" id="rename-input" value="${esc(profile?.name || "")}" /></div>`,
      footer: `<button class="btn" data-modal-close>取消</button><button class="btn btn-primary" data-submit>保存</button>`,
      onMount: ({ close }) => {
        const input = $("#rename-input");
        input?.focus();
        input?.select();
        $("[data-submit]", $("#modal-root"))?.addEventListener("click", async () => {
          const result = await callQuiet("ProfileService.Rename", id, input.value.trim());
          if (checkResult(result)) {
            close();
            await refreshProfiles();
          }
        });
      },
    });
    return;
  }

  const deleteEl = event.target.closest("[data-profile-delete]");
  if (deleteEl) {
    const id = deleteEl.dataset.profileDelete;
    const profile = (state.bootstrap.profiles || []).find((p) => p.id === id);
    confirmDialog("删除订阅", `确定删除「${profile?.name || id}」？配置文件会一并删除。`, async () => {
      const result = await callQuiet("ProfileService.DeleteAsync", id);
      if (checkResult(result)) await refreshProfiles();
    });
    return;
  }

  const closeConnEl = event.target.closest("[data-connection-close]");
  if (closeConnEl) {
    await callQuiet("ProxyService.CloseConnectionAsync", closeConnEl.dataset.connectionClose);
    state.connections = await callQuiet("ProxyService.GetConnectionsAsync");
    if (state.view === "connections") render();
    return;
  }

  const modeEl = event.target.closest("#mode-switch button");
  if (modeEl) {
    await setMode(modeEl.dataset.mode);
    return;
  }
});

$("#btn-core").addEventListener("click", toggleCore);
$("#btn-sysproxy").addEventListener("click", toggleSystemProxy);
$("#btn-tun").addEventListener("click", toggleTun);

// 代理守卫开关：切换后立即持久化并刷新统计。
document.addEventListener("change", async (event) => {
  const guardSwitch = event.target.closest("#proxy-guard");
  if (!guardSwitch) return;

  const result = await callQuiet("SystemService.SetProxyGuard", guardSwitch.checked);
  checkResult(result);
  state.settings = await callQuiet("SystemService.GetSettings");
  state.guard = await callQuiet("SystemService.GetGuardState");
  render();
});

async function addFromFile() {
  const path = await callQuiet("AppService.PickFile", "配置文件|*.yaml;*.yml;*.txt|所有文件|*.*");
  if (!path) return;
  await withBusy("add-file", async () => {
    const result = await callQuiet("ProfileService.AddFromFileAsync", path, null);
    if (checkResult(result)) await refreshProfiles();
  });
}

async function saveSettings() {
  const next = collectSettings();
  const deepLinkChanged = !!state.settings?.enableDeepLink !== !!next.enableDeepLink;
  await withBusy("save-settings", async () => {
    const result = await callQuiet("SystemService.SaveSettingsAsync", next);
    if (checkResult(result)) {
      state.settings = next;
      applyAppearance(next);

      // 深链开关需要真正写入注册表，单独调用一次。
      if (deepLinkChanged) {
        const linkResult = await callQuiet("SystemService.SetDeepLink", !!next.enableDeepLink);
        if (linkResult?.ok) {
          state.deepLink = await callQuiet("SystemService.GetDeepLinkState");
        }
      }

      renderTopbar();
      render();
    }
  });
}

// =====================================================================
//  事件订阅
// =====================================================================
function subscribe() {
  wails.events.on("cv:core", (event) => {
    state.core = event?.data ?? event;
    renderTopbar();
    if (state.view === "home" || state.view === "settings") render();
  });

  wails.events.on("cv:traffic", (event) => {
    const data = event?.data ?? event;
    if (!data) return;
    state.traffic.up = data.up || 0;
    state.traffic.down = data.down || 0;
    state.traffic.upHistory.push(state.traffic.up);
    state.traffic.downHistory.push(state.traffic.down);
    if (state.traffic.upHistory.length > 90) state.traffic.upHistory.shift();
    if (state.traffic.downHistory.length > 90) state.traffic.downHistory.shift();

    if (state.view === "home") {
      const values = $$(".speed-item .value");
      if (values.length === 2) {
        const [downValue, downUnit] = splitSpeed(state.traffic.down);
        const [upValue, upUnit] = splitSpeed(state.traffic.up);
        values[0].innerHTML = `${downValue}<span class="unit">${downUnit}</span>`;
        values[1].innerHTML = `${upValue}<span class="unit">${upUnit}</span>`;
      }
      drawSpark();
    }
  });

  wails.events.on("cv:connections", (event) => {
    const data = event?.data ?? event;
    if (!data) return;
    state.connections = data;
    // 累计流量由连接快照提供，需同步回 state.core，否则首页数字只在状态事件时刷新。
    if (state.core) {
      state.core.uploadTotal = data.uploadTotal ?? state.core.uploadTotal ?? 0;
      state.core.downloadTotal = data.downloadTotal ?? state.core.downloadTotal ?? 0;
    }

    if (state.view === "connections") {
      render();
    } else if (state.view === "home") {
      // 只改两个数字，避免整页重绘打断流量曲线动画。
      const cells = $$(".meta-list .meta-row strong");
      if (cells.length >= 2) {
        cells[0].textContent = fmtBytes(state.core?.uploadTotal || 0);
        cells[1].textContent = fmtBytes(state.core?.downloadTotal || 0);
      }
    }
  });

  wails.events.on("cv:log", (event) => {
    const data = event?.data ?? event;
    if (!data) return;
    state.logs.push(data);
    if (state.logs.length > 2000) state.logs.splice(0, state.logs.length - 2000);
    if (state.view === "logs" && !state.logPaused) paintLogs(true);
  });

  wails.events.on("cv:profiles", (event) => {
    const data = event?.data ?? event;
    if (Array.isArray(data)) state.bootstrap.profiles = data;
    if (state.view === "profiles" || state.view === "home") render();
  });

  wails.events.on("cv:settings", (event) => {
    const data = event?.data ?? event;
    if (data) {
      state.settings = data;
      applyAppearance(data);
    }
    renderTopbar();
    if (state.view === "settings") render();
  });

  wails.events.on("cv:core-download", (event) => {
    const data = event?.data ?? event;
    if (!data) return;
    const percent = Math.round((data.progress || 0) * 100);
    toast(`内核下载中 ${percent}%`, "info", 1200);
  });

  wails.events.on("cv:notify", (event) => {
    const data = event?.data ?? event;
    if (data?.message) toast(`${data.title ? data.title + "：" : ""}${data.message}`, "ok");
  });
}

// =====================================================================
//  启动
// =====================================================================
subscribe();
bootstrap().catch((error) => {
  $("#view").innerHTML = `<div class="empty">
    <svg viewBox="0 0 24 24"><circle cx="12" cy="12" r="9"/><path d="M12 8v5M12 16h.01"/></svg>
    <div>初始化失败</div>
    <div>${esc(error?.message || error)}</div>
  </div>`;
});
