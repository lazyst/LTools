// LTools 浏览器扩展的 service worker。
// 职责：与 Native Host 保持长连接，把 LTools 的命令翻译成 chrome.* / content script 调用。
// 协议：{ id, method, params } -> { id, ok, result } / { id, ok:false, error:{code,message} }

const NATIVE_HOST = "com.lazyst.ltools.browser";
const VERSION = "1.7.1";

let port = null;
let reconnectTimer = null;
// Host 主动推的连接状态：hello.ack 带 host / browser / profile，bridge.status 带 LTools 是否连上。
let hostStatus = { host: "", browser: "", profile: "", ltools: false };

// 「当前标签」= 最近由 LTools 打开 / 切换的标签，按「运行」分开记（runScope = 根运行 id）：
// 命令里 tab 留空时只用同一次运行打开过的标签，避免下一条动作打到上一次运行留下的页面上；
// 同一次运行里都没有，才用窗口的活动标签（老行为）。
// 存在 storage.session 里：service worker 被回收后还在，浏览器重启就清掉（那时标签也没了）。
let currentTab = { scope: "", tabId: 0 };
const currentTabReady = (async () => {
  try {
    const saved = await chrome.storage.session.get("currentTab");
    const value = saved && saved.currentTab;
    if (value && Number.isInteger(value.tabId) && typeof value.scope === "string") {
      currentTab = { scope: value.scope, tabId: value.tabId };
    }
  } catch { /* 没有 storage.session（老浏览器）：只用内存 */ }
})();

async function rememberTab(scope, tabId) {
  if (!Number.isInteger(tabId)) return;
  await currentTabReady;
  currentTab = { scope: String(scope || ""), tabId };
  try { await chrome.storage.session.set({ currentTab }); } catch { /* 内存里已经记下 */ }
}

async function forgetTab(tabId) {
  await currentTabReady;
  if (tabId !== undefined && currentTab.tabId !== tabId) return;
  currentTab = { scope: "", tabId: 0 };
  try { await chrome.storage.session.remove("currentTab"); } catch { /* 内存里已经清掉 */ }
}

async function rememberedTab(scope) {
  await currentTabReady;
  if (!Number.isInteger(currentTab.tabId)) return null;
  if (currentTab.scope !== String(scope || "")) return null;
  try {
    return await chrome.tabs.get(currentTab.tabId);
  } catch {
    await forgetTab(currentTab.tabId);
    return null;
  }
}

// —— 页面自己开的新标签（target=_blank / window.open）——
// 默认：把活动标签还给你（弹窗压回后台），窗口也不抬。只有开它的那一步勾了「跟随新标签页」，
// 才把它记成本次运行的当前标签；如果你正看着被点的那个页面，跟随还会让新标签接上，
// 让你一直看到过程（动作在后台标签上跑时，新标签也留在后台）。
// 用 webNavigation.onCreatedNavigationTarget（不用 openerTabId：那个指窗口的活动标签，不是点链接的那个）。
const activeTabs = new Map(); // windowId -> { current, previous }
const focusedWindow = { current: undefined, at: 0 };
const adoptedPopups = new Map(); // tabId -> { previous, until }：刚收养的弹窗再被激活就还原
let pendingPopup = null; // { sourceTabId, scope, follow, at, done, claimed, settle }
const PopupWindowMs = 2500;
// 自己开新标签的命令：别的命令执行前要等它们的「跟随」落地，这几类不给自己等。
const PopupSourceMethods = new Set(["element.click", "element.press", "script.execute"]);

try {
  chrome.tabs.onActivated.addListener(({ tabId, windowId }) => {
    const entry = activeTabs.get(windowId);
    if (entry && entry.current === tabId) return;
    activeTabs.set(windowId, { current: tabId, previous: entry ? entry.current : undefined });
    // Chrome 的激活可能晚于 onCreatedNavigationTarget：收养过的弹窗抢到活动标签就再还回去。
    const adopted = adoptedPopups.get(tabId);
    if (adopted && Date.now() < adopted.until && adopted.previous !== tabId) {
      adoptedPopups.delete(tabId);
      void chrome.tabs.update(adopted.previous, { active: true }).catch(() => {});
    } else if (adopted) {
      adoptedPopups.delete(tabId);
    }
  });
  chrome.windows.onRemoved.addListener((windowId) => activeTabs.delete(windowId));
  chrome.windows.onFocusChanged.addListener((windowId) => {
    if (windowId === chrome.windows.WINDOW_ID_NONE) return;
    focusedWindow.current = windowId;
    focusedWindow.at = Date.now();
  });
  void chrome.tabs.query({ active: true }).then((tabs) => {
    for (const tab of tabs) {
      if (tab.id !== undefined && !activeTabs.has(tab.windowId))
        activeTabs.set(tab.windowId, { current: tab.id });
    }
  }).catch(() => {});
} catch { /* 老浏览器没有这些事件：收养逻辑自然失效 */ }

function markPopupSource(tabId, params) {
  if (pendingPopup) pendingPopup.settle();
  let release = () => {};
  const done = new Promise((resolve) => { release = resolve; });
  const pending = {
    sourceTabId: tabId,
    scope: String((params && params.runScope) || ""),
    follow: params && params.follow === true,
    at: Date.now(),
    done,
    claimed: false,
    settle: () => {
      if (pendingPopup === pending) pendingPopup = null;
      release();
    },
  };
  pendingPopup = pending;
  // 没人认领（广告脚本延迟开页 / 根本不弹）时也要放行后面的命令。
  setTimeout(() => {
    if (pendingPopup === pending) pending.settle();
  }, PopupWindowMs);
  return pending;
}

/** 勾了「跟随」的那一步开出的新标签：后面的命令等它落地再解析目标标签。 */
async function awaitPendingFollow(params) {
  const pending = pendingPopup;
  if (!pending || !pending.follow) return;
  if (pending.scope !== String((params && params.runScope) || "")) return;
  if (Date.now() - pending.at > PopupWindowMs) return;
  await pending.done;
}

/** 把弹窗抢走的这个窗口的活动标签还给你。 */
async function restoreUserTab(tab) {
  const entry = activeTabs.get(tab.windowId);
  const previous = entry ? (entry.current === tab.id ? entry.previous : entry.current) : undefined;
  if (previous === undefined || previous === tab.id) return;
  // 激活可能晚于本事件，所以再记一笔：onActivated 里见到它就再还一次。
  adoptedPopups.set(tab.id, { previous, until: Date.now() + 3000 });
  await chrome.tabs.update(previous, { active: true }).catch(() => {});
  setTimeout(async () => {
    const adopted = adoptedPopups.get(tab.id);
    if (!adopted) return;
    if (Date.now() >= adopted.until) {
      adoptedPopups.delete(tab.id);
      return;
    }
    const now = await chrome.tabs.get(tab.id).catch(() => null);
    if (now && now.active) {
      adoptedPopups.delete(tab.id);
      await chrome.tabs.update(adopted.previous, { active: true }).catch(() => {});
    }
  }, 150);
}

/** popup 窗口被顶到前台时压回去：我们的动作永远不抢你正在用的程序。 */
async function pushBackPopupWindow(tab) {
  try {
    const win = await chrome.windows.get(tab.windowId);
    if (win && win.type !== "normal" && win.focused && Date.now() - focusedWindow.at < 2000) {
      await chrome.windows.update(tab.windowId, { focused: false });
    }
  } catch { /* 窗口已关 */ }
}

async function adoptPopup(tabId, sourceTabId) {
  const pending = pendingPopup;
  if (!pending || pending.sourceTabId !== sourceTabId) return;
  if (Date.now() - pending.at > PopupWindowMs) {
    pending.settle();
    return;
  }

  // 一次点击连开几个标签时，第一个跟着走；后面的只还焦点，不改当前标签。
  if (pending.claimed) {
    const extra = await chrome.tabs.get(tabId).catch(() => null);
    if (extra) {
      await restoreUserTab(extra);
      await pushBackPopupWindow(extra);
    }
    return;
  }
  // 认领但先别清空：后面的命令要靠它等「跟随」落地（settle 时才清）。
  pending.claimed = true;

  try {
    const tab = await chrome.tabs.get(tabId).catch(() => null);
    if (!tab) return;

    // 「你在看被点的这个页面」——只有这时跟随才把新标签接上，让你一直看到过程；
    // 动作在后台标签上跑时，新标签也留在后台。两种情况都不抬窗口。
    const entry = activeTabs.get(tab.windowId);
    const userTab = entry ? (entry.current === tab.id ? entry.previous : entry.current) : undefined;
    if (pending.follow && userTab === sourceTabId) {
      await chrome.tabs.update(tab.id, { active: true }).catch(() => {});
    } else {
      await restoreUserTab(tab);
    }
    await pushBackPopupWindow(tab);

    // 勾了「跟随」才把新标签记成当前标签（先记住再放行后续命令）。
    if (pending.follow) await rememberTab(pending.scope, tabId);
  } finally {
    pending.settle();
  }
}

try {
  chrome.webNavigation.onCreatedNavigationTarget.addListener(({ sourceTabId, tabId }) => {
    void adoptPopup(tabId, sourceTabId).catch(() => {});
  });
} catch { /* Firefox 老版本 / 权限没给：不收养，行为同旧版 */ }


// 最近完成的网络响应（webRequest 只做观察，不改请求）。waitResponse 从这里按序号等。
const recentResponses = [];
let responseSeq = 0;

try {
  chrome.webRequest.onCompleted.addListener((details) => {
    recentResponses.push({
      seq: ++responseSeq,
      url: details.url || "",
      status: details.statusCode || 0,
      method: details.method || "",
      type: details.type || "",
      tabId: details.tabId,
      time: Date.now(),
    });
    if (recentResponses.length > 300) recentResponses.shift();
  }, { urls: ["<all_urls>"] });
} catch { /* 老版本 / 权限被拒：waitResponse 会明确超时 */ }

async function detectBrowser() {
  // Brave 的 UA 与 Chrome 一样，不含 "Brave"；navigator.brave 才是可靠标志。
  try {
    if (navigator.brave && typeof navigator.brave.isBrave === "function" &&
        await navigator.brave.isBrave()) {
      return "brave";
    }
  } catch { /* 旧版本 */ }

  const ua = navigator.userAgent;
  if (ua.includes("Edg/")) return "edge";
  if (ua.includes("Brave")) return "brave";
  if (ua.includes("Vivaldi")) return "vivaldi";
  if (ua.includes("Firefox/")) return "firefox";
  if (ua.includes("OPR/")) return "opera";
  return "chrome";
}

function profileName() {
  return new Promise((resolve) => {
    try {
      chrome.identity.getProfileUserInfo({}, (info) => {
        const email = info && info.email ? info.email : "";
        if (!email) {
          resolve("default");
          return;
        }
        // 不落邮箱本身：只留一个稳定短哈希，用来区分多 Profile。
        let hash = 0;
        for (let i = 0; i < email.length; i++) {
          hash = (hash * 31 + email.charCodeAt(i)) >>> 0;
        }
        resolve("p" + hash.toString(16));
      });
    } catch {
      resolve("default");
    }
  });
}

async function connect() {
  if (port) return;
  let myPort;
  try {
    myPort = chrome.runtime.connectNative(NATIVE_HOST);
  } catch (e) {
    port = null;
    scheduleReconnect();
    return;
  }
  port = myPort;

  myPort.onMessage.addListener((msg) => {
    if (handleHostStatus(msg)) return;
    handleCommand(msg).then((reply) => {
      // 用闭包里的 port：断线重连后旧命令的回包不能发到新 Host（id 会从 1 重新计数）。
      if (port === myPort) {
        try { myPort.postMessage(reply); } catch { /* port 已断开 */ }
      }
    });
  });

  myPort.onDisconnect.addListener(() => {
    if (port === myPort) port = null;
    hostStatus = { ...hostStatus, ltools: false };
    // 读掉 lastError：Host 未注册时避免控制台刷「Unchecked runtime.lastError」。
    try { void chrome.runtime.lastError; } catch { /* 没有错误 */ }
    scheduleReconnect();
  });

  const profile = await profileName();
  const browser = await detectBrowser();
  hostStatus = { ...hostStatus, browser, profile };
  try {
    if (port === myPort) myPort.postMessage({
      method: "hello",
      params: {
        version: VERSION,
        browser,
        profile,
      },
    });
  } catch { /* 下一条命令会重连 */ }
}

function handleHostStatus(msg) {
  if (!msg || (msg.method !== "hello.ack" && msg.method !== "bridge.status")) return false;
  const params = msg.params || {};
  if (msg.method === "hello.ack") {
    hostStatus.host = params.host || "";
    hostStatus.browser = params.browser || hostStatus.browser;
    hostStatus.profile = params.profile || hostStatus.profile;
  }
  if (params.ltools !== undefined) hostStatus.ltools = Boolean(params.ltools);
  return true;
}

function scheduleReconnect() {
  if (reconnectTimer) return;
  reconnectTimer = setTimeout(() => {
    reconnectTimer = null;
    connect();
  }, 2000);
}

connect();

// service worker 被唤醒时确保连接还在。
chrome.runtime.onStartup.addListener(connect);
chrome.runtime.onInstalled.addListener(connect);

// ── 拾取结果：复制、存储、角标、页面 toast ─────────────────────
async function copyText(tabId, text) {
  try {
    const results = await chrome.scripting.executeScript({
      target: { tabId },
      func: async (value) => {
        try { await navigator.clipboard.writeText(value); return true; }
        catch { return false; }
      },
      args: [text],
    });
    return results && results[0] ? results[0].result === true : false;
  } catch {
    return false;
  }
}

async function savePick(tabId, result, source) {
  const locator = result && result.locator ? String(result.locator) : "";
  if (!locator) return { ok: false, error: "没有生成定位器" };

  const pick = {
    locator,
    css: result.css || "",
    tag: result.tag || "",
    text: result.text || "",
    matches: Number(result.matches) || 0,
    candidates: Array.isArray(result.candidates) ? result.candidates : [],
    attributes: result.attributes || {},
    source: source || "",
    at: Date.now(),
  };
  await chrome.storage.local.set({ lastPick: pick, lastPickAt: pick.at });

  const copied = await copyText(tabId, locator);
  chrome.action.setBadgeText({ text: copied ? "✓" : "!" });
  try {
    const pending = chrome.action.setBadgeBackgroundColor({
      color: copied ? "#1677ff" : "#d4380d",
    });
    if (pending && typeof pending.catch === "function") pending.catch(() => {});
  } catch { /* 旧版本没有这个 API */ }
  setTimeout(() => chrome.action.setBadgeText({ text: "" }), 1800);

  try {
    await chrome.tabs.sendMessage(tabId, {
      type: "ltools",
      method: "element.toast",
      params: {
        text: copied
          ? "已复制定位器：" + locator
          : "已拾取；复制失败，打开扩展面板可手动复制",
      },
    });
  } catch { /* 页面已关 / 内容脚本已卸载 */ }

  return { ok: true, copied, pick };
}

async function pickInTab(tabId, params) {
  try {
    await ensureContent(tabId);
    const reply = await chrome.tabs.sendMessage(tabId, {
      type: "ltools",
      method: "element.pick",
      params,
    });
    if (!reply || !reply.ok || !reply.result) {
      return { ok: false, error: (reply && reply.error && reply.error.message) || "拾取失败" };
    }
    return { ok: true, result: reply.result };
  } catch (e) {
    return { ok: false, error: e?.message || String(e) };
  }
}

// popup 的「拾取网页元素」：先确认能注入（受限页面当场回报），再把拾取留在页面里继续。
// popup 会关，结果统一走 storage + 角标 + 页面 toast。
async function startPopupPick() {
  const [tab] = await chrome.tabs.query({ active: true, lastFocusedWindow: true });
  if (!tab || !tab.id) return { ok: false, error: "没有活动标签页" };

  try {
    await ensureContent(tab.id);
  } catch {
    return { ok: false, error: "此页面不允许拾取元素（chrome:// / 扩展页 / Web Store）" };
  }

  pickInTab(tab.id, { source: "popup" })
    .then((picked) => (picked.ok ? savePick(tab.id, picked.result, "popup") : showPickFailure()))
    .catch(() => showPickFailure());
  return { ok: true };
}

function showPickFailure() {
  chrome.action.setBadgeText({ text: "!" });
  setTimeout(() => chrome.action.setBadgeText({ text: "" }), 1800);
}

// 右键菜单：进入同一套拾取器，预选右键元素。
async function pickFromContext(tab) {
  const picked = await pickInTab(tab.id, {
    useLastContext: true,
    source: "context",
  });
  if (!picked.ok) {
    showPickFailure();
    return picked;
  }
  return savePick(tab.id, picked.result, "context");
}

// 右键菜单只保留拾取入口：直接复制没有交互和视觉反馈，已移除。
function ensureContextMenu() {
  try {
    chrome.contextMenus.removeAll(() => {
      chrome.contextMenus.create({
        id: "ltools-pick-element",
        title: "LTools：拾取网页元素…",
        contexts: ["all"],
      });
    });
  } catch { /* 老版本 / 权限被拒 */ }
}

try {
  chrome.runtime.onInstalled.addListener(ensureContextMenu);
  chrome.runtime.onStartup.addListener(ensureContextMenu);
  // 菜单是持久化的，只在安装 / 启动时重建；service worker 每次唤醒都 removeAll+create
  // 会在回调前被回收时把菜单弄丢。
} catch { /* 不支持 contextMenus 的环境 */ }

try {
  chrome.contextMenus.onClicked.addListener(async (info, tab) => {
    if (info.menuItemId !== "ltools-pick-element" || !tab || !tab.id) return;
    await pickFromContext(tab);
  });
} catch { /* 不支持 contextMenus 的环境 */ }

// popup：状态 + 拾取。
chrome.runtime.onMessage.addListener((msg, _sender, sendResponse) => {
  if (!msg) return false;
  if (msg.type === "ltools.popup.ping") {
    sendResponse({
      version: VERSION,
      connected: Boolean(port),
      browser: hostStatus.browser || "",
      host: hostStatus.host || "",
      profile: hostStatus.profile || "",
      ltools: Boolean(hostStatus.ltools),
    });
    return false;
  }
  if (msg.type === "ltools.popup.pick") {
    // 异步答复：popup 等到「已开始」才关，受限页面能在面板里直接显示原因。
    startPopupPick()
      .then((result) => sendResponse(result))
      .catch(() => sendResponse({ ok: false, error: "没能开始拾取" }));
    return true;
  }
  return false;
});

// 正在执行的命令（id → {method, params}）。取消时用来找到目标标签页。
const running = new Map();
// 正在拾取的标签页：tabs.focus 中途切回浏览器时用它，别被用户当前所在的别的标签带偏。
let activePickTabId = 0;

async function handleCommand(msg) {
  if (!msg || typeof msg.method !== "string") {
    return errorReply(msg?.id, "precondition", "无效命令");
  }

  const params = msg.params || {};
  if (msg.method === "element.pick" && params.tab === undefined) {
    // 把拾取钉在开始时的活动标签：用户中途切标签时，取消命令仍能找到覆盖层。
    try {
      const tab = await resolveTab(params);
      params.tab = tab.id;
    } catch { /* dispatch 会给出明确错误 */ }
  }
  const pickTabId = msg.method === "element.pick" ? Number(params.tab) || 0 : 0;
  if (pickTabId) activePickTabId = pickTabId;
  if (msg.method !== "cancel") running.set(msg.id, { method: msg.method, params });
  try {
    const result = await dispatch(msg.method, params);
    return { id: msg.id, ok: true, result: result ?? null };
  } catch (e) {
    const code = e && e.code ? e.code : "error";
    const message = e && e.message ? e.message : String(e);
    return errorReply(msg.id, code, message);
  } finally {
    running.delete(msg.id);
    if (pickTabId && activePickTabId === pickTabId) activePickTabId = 0;
  }
}

function errorReply(id, code, message) {
  return { id, ok: false, error: { code, message } };
}

function fail(code, message) {
  const e = new Error(message);
  e.code = code;
  throw e;
}

// 站点白名单：按域名匹配；*.example.com 含本身与所有子域；file: 需要显式写 file:。
function normalizeHostPattern(raw) {
  let value = String(raw || "").trim().toLowerCase();
  if (!value) return "";
  if (value === "file:") return value;
  if (value.includes("://")) {
    try { value = new URL(value).hostname; } catch { /* 保留原文 */ }
  }
  value = value.replace(/\/.*$/, "").replace(/:\d+$/, "");
  return value;
}

function hostAllowed(url, raw) {
  const patterns = String(raw || "")
    .split(/[\r\n,;]+/)
    .map(normalizeHostPattern)
    .filter(Boolean);
  if (!patterns.length || patterns.includes("*")) return true;

  let parsed;
  try { parsed = new URL(String(url || "")); } catch { return true; }
  if (parsed.protocol === "file:") return patterns.includes("file:");
  if (parsed.protocol !== "http:" && parsed.protocol !== "https:") return true;

  const host = parsed.hostname.toLowerCase();
  for (const pattern of patterns) {
    if (pattern === "*") return true;
    if (pattern.startsWith("*.")) {
      const suffix = pattern.slice(2);
      if (host === suffix || host.endsWith("." + suffix)) return true;
    } else if (host === pattern) {
      return true;
    }
  }
  return false;
}

function assertHostAllowed(url, raw) {
  if (hostAllowed(url, raw)) return;
  let host = "";
  try { host = new URL(String(url || "")).hostname; } catch { /* 用原文 */ }
  fail("precondition", "站点不在白名单：" + (host || url));
}

// ── 调试协议（CDP）：真实鼠标 / 键盘 ──────────────────────────────
// 只有 Chromium 系有 chrome.debugger；Firefox 没有，auto 模式会自动退回合成事件。
// 连接按标签页缓存：连续动作共用；空闲 10 秒、标签页关闭或 service worker 休眠时释放。
const cdpTabs = new Set();
const cdpIdleTimers = new Map();
const cdpSeq = new Map();
// 动作结束后释放调试连接，浏览器顶部的「正在调试」提示也跟着消失；
// 连续动作（间隔小于 10 秒）共用同一条连接，不会反复闪烁。
const CDP_IDLE_MS = 10000;

function touchCdp(tabId) {
  const token = (cdpSeq.get(tabId) || 0) + 1;
  cdpSeq.set(tabId, token);

  const existing = cdpIdleTimers.get(tabId);
  if (existing) clearTimeout(existing);

  const timer = setTimeout(() => {
    cdpIdleTimers.delete(tabId);
    // 期间又有新命令用过这条连接：让新定时器负责释放。
    if (cdpSeq.get(tabId) !== token || !cdpTabs.has(tabId)) return;
    cdpTabs.delete(tabId);
    try {
      const pending = chrome.debugger.detach({ tabId });
      if (pending && typeof pending.catch === "function") pending.catch(() => {});
    } catch { /* 标签页已关 / 已经断开 */ }
  }, CDP_IDLE_MS);
  cdpIdleTimers.set(tabId, timer);
}

function inputModeOf(params) {
  const mode = String(params && params.inputMode || "auto").toLowerCase();
  return mode === "synthetic" || mode === "cdp" ? mode : "auto";
}

async function cdpAttach(tabId) {
  if (cdpTabs.has(tabId)) return;
  if (!chrome.debugger || typeof chrome.debugger.attach !== "function") {
    fail("precondition", "当前浏览器不支持调试协议输入");
  }
  try {
    await chrome.debugger.attach({ tabId }, "1.3");
  } catch (e) {
    const message = e?.message || String(e);
    // service worker 重启后旧的 attach 可能还在；先发一条无害命令探测，
    // 能通就继续用，避免把「自己的旧连接」当成开发者工具占用。
    try {
      await chrome.debugger.sendCommand({ tabId }, "Runtime.evaluate",
        { expression: "1", returnByValue: true });
      cdpTabs.add(tabId);
      touchCdp(tabId);
      return;
    } catch { /* 确实被别的调试器占用 */ }
    fail("precondition", "无法连接调试协议（标签页可能开着开发者工具）：" + message);
  }
  cdpTabs.add(tabId);
  touchCdp(tabId);
}

async function cdpSend(tabId, method, params) {
  try {
    const result = await chrome.debugger.sendCommand({ tabId }, method, params || {});
    touchCdp(tabId);
    return result;
  } catch (e) {
    fail("precondition", "调试协议命令失败（" + method + "）：" + (e?.message || e));
  }
}

try {
  chrome.debugger.onDetach.addListener((source) => {
    if (source && source.tabId !== undefined) {
      cdpTabs.delete(source.tabId);
      const timer = cdpIdleTimers.get(source.tabId);
      if (timer) clearTimeout(timer);
      cdpIdleTimers.delete(source.tabId);
    }
  });
} catch { /* Firefox 没有 debugger API */ }

try {
  chrome.tabs.onRemoved.addListener((tabId) => {
    cdpTabs.delete(tabId);
    const timer = cdpIdleTimers.get(tabId);
    if (timer) clearTimeout(timer);
    cdpIdleTimers.delete(tabId);
  });
} catch { /* 权限不足时不影响主流程 */ }

function cdpModifiers(spec) {
  return (spec.alt ? 1 : 0) | (spec.ctrl ? 2 : 0) | (spec.meta ? 4 : 0) | (spec.shift ? 8 : 0);
}

async function cdpMouse(tabId, type, x, y, extra) {
  return cdpSend(tabId, "Input.dispatchMouseEvent", { type, x, y, ...extra });
}

async function cdpKey(tabId, spec) {
  const modifiers = cdpModifiers(spec);
  const text = spec.printable ? spec.key : undefined;
  const common = {
    key: spec.key,
    code: spec.code,
    modifiers,
    windowsVirtualKeyCode: spec.keyCode,
    nativeVirtualKeyCode: spec.keyCode,
  };
  await cdpSend(tabId, "Input.dispatchKeyEvent", {
    type: text ? "keyDown" : "rawKeyDown",
    ...common,
    text: text || undefined,
    unmodifiedText: text || undefined,
  });
  await cdpSend(tabId, "Input.dispatchKeyEvent", { type: "keyUp", ...common });
}

// 后台标签：悬停 / 输入都正常，但 Chrome 不给隐藏的页送「按下 / 抬起」。
// 让页面按「已聚焦、已激活」跑（不切标签、不抬窗口），鼠标点击才落得下去。
async function emulateForeground(tab) {
  if (!tab || tab.active) return;
  try {
    await cdpSend(tab.id, "Emulation.setFocusEmulationEnabled", { enabled: true });
  } catch { /* 老浏览器没有这条命令：照常点，失败就失败 */ }
  try {
    await cdpSend(tab.id, "Page.setWebLifecycleState", { state: "active" });
  } catch { /* 同上 */ }
}

// 真实输入：先在页面里滚动 / 聚焦 / 校验，再用调试协议发事件。
// auto 模式只在「还没发出任何事件」前回退，避免失败重试把点击 / 按键做两遍。
async function elementClickReal(params) {
  const tab = await resolveTab(params);
  markPopupSource(tab.id, params);
  const mode = inputModeOf(params);
  if (mode === "synthetic") return sendToContent(tab.id, "element.click", params);

  let rect;
  try {
    rect = await sendToContent(tab.id, "element.rect", params);
  } catch (e) {
    // 覆盖层 / pointer-events:none 这类元素真实鼠标点不到，但合成点击仍能命中。
    if (mode === "cdp" || e.code !== "notfound") throw e;
    return sendToContent(tab.id, "element.click", params);
  }

  // 真实点击 <select> / 文件输入框会弹系统下拉 / 文件选择框，挡住后续步骤；
  // 这两类保持合成点击（下拉用 browser.select，上传用 browser.upload）。
  if (rect.tag === "select" || (rect.tag === "input" && rect.inputType === "file")) {
    return sendToContent(tab.id, "element.click", params);
  }

  try {
    await cdpAttach(tab.id);
  } catch (e) {
    if (mode === "cdp") throw e;
    return sendToContent(tab.id, "element.click", params);
  }

  await emulateForeground(tab);

  await cdpMouse(tab.id, "mouseMoved", rect.x, rect.y, { button: "none", buttons: 0 });
  await cdpMouse(tab.id, "mousePressed", rect.x, rect.y,
    { button: "left", buttons: 1, clickCount: 1 });
  await cdpMouse(tab.id, "mouseReleased", rect.x, rect.y,
    { button: "left", buttons: 0, clickCount: 1 });
  return rect;
}

async function elementHoverReal(params) {
  const tab = await resolveTab(params);
  const mode = inputModeOf(params);
  if (mode === "synthetic") return sendToContent(tab.id, "element.hover", params);

  let rect;
  try {
    rect = await sendToContent(tab.id, "element.rect", { ...params, allowDisabled: true });
  } catch (e) {
    if (mode === "cdp" || e.code !== "notfound") throw e;
    return sendToContent(tab.id, "element.hover", params);
  }

  try {
    await cdpAttach(tab.id);
  } catch (e) {
    if (mode === "cdp") throw e;
    return sendToContent(tab.id, "element.hover", params);
  }

  await cdpMouse(tab.id, "mouseMoved", rect.x, rect.y, { button: "none", buttons: 0 });
  return rect;
}

async function elementPressReal(params) {
  const tab = await resolveTab(params);
  markPopupSource(tab.id, params);
  const mode = inputModeOf(params);
  if (mode === "synthetic") return sendToContent(tab.id, "element.press", params);

  const spec = await sendToContent(tab.id, "element.keyspec", { key: params.key });
  let target = null;
  if (params.locator) {
    try {
      target = await sendToContent(tab.id, "element.rect", params);
      await sendToContent(tab.id, "element.focus", params);
    } catch (e) {
      if (mode === "cdp" || e.code !== "notfound") throw e;
      return sendToContent(tab.id, "element.press", params);
    }
  }

  try {
    await cdpAttach(tab.id);
  } catch (e) {
    if (mode === "cdp") throw e;
    return sendToContent(tab.id, "element.press", params);
  }

  await cdpKey(tab.id, spec);
  return {
    key: spec.key,
    tag: target ? target.tag : "",
    // 调试协议不回传页面是否 preventDefault；这个输出只对合成事件有意义。
    defaultPrevented: false,
  };
}

async function elementTypeReal(params) {
  const tab = await resolveTab(params);
  const mode = inputModeOf(params);
  if (mode === "synthetic") return sendToContent(tab.id, "element.type", params);

  const text = params.text === undefined || params.text === null ? "" : String(params.text);
  const clearFirst = params.clearFirst !== false;
  let prepared;
  try {
    prepared = await sendToContent(tab.id, "element.prepareType", params);
  } catch (e) {
    // 真实输入要求元素可见；合成填写不要求，auto 模式保留旧行为。
    if (mode === "cdp" || e.code !== "notfound") throw e;
    return sendToContent(tab.id, "element.type", params);
  }

  // 非可编辑元素 / 日期、颜色、range 等非文本输入，调试协议打不进文字。
  // auto 退回合成的原生 setter 保持旧行为；cdp 模式明确失败，不悄悄换实现。
  if (prepared && (prepared.editable === false || prepared.textInput === false)) {
    if (mode === "cdp") {
      fail("precondition", prepared.editable === false
        ? "元素不可编辑，不能输入文字"
        : "该输入类型不支持真实键盘输入，请把输入方式改成 auto 或 synthetic");
    }
    return sendToContent(tab.id, "element.type", params);
  }

  try {
    await cdpAttach(tab.id);
  } catch (e) {
    if (mode === "cdp") throw e;
    return sendToContent(tab.id, "element.type", params);
  }

  if (clearFirst) {
    // Ctrl+A 对 input / textarea / contenteditable 都成立，比页面里的 select() 可靠。
    await cdpKey(tab.id,
      { key: "a", code: "KeyA", keyCode: 65, ctrl: true, printable: false });
  }

  if (!text) {
    // 空文本 = 只清空：删掉刚选中的内容。
    if (clearFirst) {
      await cdpKey(tab.id,
        { key: "Backspace", code: "Backspace", keyCode: 8, printable: false });
    }
  } else {
    // insertText 产生受信任的 input 事件，且能一次写入中文 / emoji，不必逐字往返。
    await cdpSend(tab.id, "Input.insertText", { text });
  }

  return sendToContent(tab.id, "element.notifyChange",
    { locator: params.locator, token: prepared ? prepared.token : "" });
}

// 停止热键 / 超时：让网页里的长操作（目前是元素拾取）立刻收尾。
async function cancelCommand(params) {
  const entry = running.get(params.id);
  if (!entry) return { cancelled: false };
  if (entry.method === "element.pick") {
    try {
      const tab = await resolveTab(entry.params || {});
      await chrome.tabs.sendMessage(tab.id, {
        type: "ltools",
        method: "element.cancel",
        params: {},
      });
    } catch {
      // 标签页已关 / 内容脚本还没注入：没有可清理的覆盖层。
    }
  }
  return { cancelled: true };
}

const tabQueues = new Map();

// 同一标签页的命令串行：两个并发动作共用标签页时，点击 / 输入不会交错。
function withTabQueue(tabId, task) {
  const key = String(tabId);
  const previous = tabQueues.get(key) || Promise.resolve();
  const run = previous.then(task, task);
  const cleanup = () => {
    if (tabQueues.get(key) === run) tabQueues.delete(key);
  };
  run.then(cleanup, cleanup);
  tabQueues.set(key, run);
  return run;
}

const TabScopedMethods = new Set([
  "tabs.activate", "tabs.close", "tabs.info",
  "page.navigate", "page.reload", "page.back", "page.forward", "page.info",
  "page.capture", "page.captureRegion", "page.metrics", "page.scrollTo",
  "script.execute", "downloads.click",
  "element.find", "element.click", "element.type", "element.press", "element.hover",
  "element.select", "element.check", "element.focus", "element.scroll",
  "element.getText", "element.getHtml", "element.getAttribute", "element.getValue",
  "element.getCount", "element.probe", "element.upload", "element.uploadBegin", "element.uploadChunk",
  "element.uploadEnd", "element.uploadAbort", "element.extractList", "element.fillForm",
  "element.pick",
]);

async function dispatch(method, params) {
  // element.cancel / cancel 必须绕过队列：否则停止拾取还要排在拾取自己后面。
  if (!TabScopedMethods.has(method)) return dispatchInner(method, params);

  let tabId = params.tab;
  if (tabId === undefined || tabId === null || tabId === "") {
    // 第一步勾了「跟随新标签页」：等扩展把新标签记成当前标签再解析，别抢在收养之前。
    if (!PopupSourceMethods.has(method)) await awaitPendingFollow(params);
    // 导航只检查目标地址：当前页可能不在白名单，但允许把它导航到白名单内的站点。
    const tab = await resolveTab(params, method !== "page.navigate");
    tabId = tab.id;
    params.tab = tabId;   // 钉住标签页，排队期间用户切标签也不会打错页面
  }

  return withTabQueue(tabId, () => dispatchInner(method, params));
}

async function dispatchInner(method, params) {
  switch (method) {
    case "ping":
      return { version: VERSION, browser: await detectBrowser() };

    case "cancel":
      return cancelCommand(params);

    case "tabs.list":
      return tabsList(params);

    case "tabs.create":
      return tabsCreate(params);

    case "tabs.newWindow":
      return tabsNewWindow(params);

    case "tabs.activate":
      return tabsActivate(params);

    case "tabs.focus":
      return tabsFocus(params);

    case "tabs.close":
      return tabsClose(params);

    case "tabs.info":
      return tabsInfo(params);

    case "page.navigate":
      return pageNavigate(params);

    case "page.reload":
      return pageReload(params);

    case "page.back":
      return historyStep(params, "back");

    case "page.forward":
      return historyStep(params, "forward");

    case "page.info":
      return pageInfo(params);

    case "script.execute":
      return scriptExecute(params);

    case "cookies.get":
      return cookiesGet(params);

    case "cookies.set":
      return cookiesSet(params);

    case "cookies.delete":
      return cookiesDelete(params);

    case "page.capture":
      return pageCapture(params);

    case "page.captureRegion":
      return pageCaptureRegion(params);

    case "page.metrics":
      return pageMetrics(params);

    case "page.scrollTo":
      return pageScrollTo(params);

    case "downloads.click":
      return downloadsClick(params);

    case "downloads.get":
      return downloadsGet(params);

    case "network.list":
      return networkList(params);

    case "network.wait":
      return networkWait(params);

    case "element.click":
      return elementClickReal(params);

    case "element.hover":
      return elementHoverReal(params);

    case "element.press":
      return elementPressReal(params);

    case "element.type":
      return elementTypeReal(params);

    case "element.find":
    case "element.select":
    case "element.check":
    case "element.focus":
    case "element.scroll":
    case "element.getText":
    case "element.getHtml":
    case "element.getAttribute":
    case "element.getValue":
    case "element.getCount":
    case "element.probe":
    case "element.upload":
    case "element.uploadBegin":
    case "element.uploadChunk":
    case "element.uploadEnd":
    case "element.uploadAbort":
    case "element.extractList":
    case "element.fillForm":
    case "element.pick":
      return elementCommand(method, params);

    default:
      fail("precondition", "未知命令：" + method);
  }
}

async function resolveTab(params, checkHost = true) {
  const id = params.tab ?? params.tabId;
  let tab;
  if (id !== undefined && id !== null && id !== "") {
    const tabId = Number(id);
    if (!Number.isFinite(tabId)) fail("precondition", "标签页 id 无效：" + id);
    try {
      tab = await chrome.tabs.get(tabId);
    } catch {
      fail("precondition", "标签页不存在或已关闭：" + tabId);
    }
  } else {
    // 留空 = 最近由 LTools 打开 / 切换的标签；没有才用窗口的活动标签（老行为）。
    tab = await rememberedTab(params.runScope);
    if (!tab) [tab] = await chrome.tabs.query({ active: true, lastFocusedWindow: true });
    if (!tab) fail("precondition", "没有活动标签页");
  }

  if (checkHost) assertHostAllowed(tab.url, params.allowedHosts);
  return tab;
}

function summarize(tab) {
  return {
    id: tab.id,
    windowId: tab.windowId,
    active: tab.active,
    url: tab.url || "",
    title: tab.title || "",
    status: tab.status || "",
  };
}

async function tabsList(params) {
  const tabs = await chrome.tabs.query({});
  const visible = tabs.filter((tab) => hostAllowed(tab.url, params.allowedHosts));
  return { tabs: visible.map(summarize), count: visible.length };
}

async function tabsCreate(params) {
  const url = (params.url || "about:blank").trim();
  if (!url) fail("precondition", "网址为空");
  assertHostAllowed(url, params.allowedHosts);

  let tab;
  try {
    tab = await chrome.tabs.create({
      url,
      active: params.active !== false,
    });
  } catch (e) {
    // 浏览器只剩后台进程、一个窗口都没有时 chrome.tabs.create 会失败（Chrome：No current window）。
    // 「新标签页」在没有窗口时开一个窗口才是它该有的语义；先确认窗口数真的是 0，别把别的失败吞掉。
    const windows = await chrome.windows.getAll({});
    if (windows.length === 0) return tabsNewWindow(params);
    throw e;
  }
  await rememberTab(params.runScope, tab.id);
  if (params.waitLoad !== false) {
    await waitComplete(tab.id, params.timeoutMs, {});
  }
  const fresh = await chrome.tabs.get(tab.id);
  assertHostAllowed(fresh.url, params.allowedHosts);
  return { tab: summarize(fresh) };
}

async function tabsNewWindow(params) {
  const url = (params.url || "about:blank").trim();
  if (!url) fail("precondition", "网址为空");
  assertHostAllowed(url, params.allowedHosts);
  const win = await chrome.windows.create({ url, focused: true });
  const tab = win.tabs && win.tabs[0];
  if (!tab) fail("precondition", "新窗口没有标签页");
  await rememberTab(params.runScope, tab.id);
  if (params.waitLoad !== false) {
    await waitComplete(tab.id, params.timeoutMs, {});
  }
  const fresh = await chrome.tabs.get(tab.id);
  assertHostAllowed(fresh.url, params.allowedHosts);
  return { tab: summarize(fresh), windowId: win.id };
}

async function tabsActivate(params) {
  const tab = await resolveTab(params);
  await chrome.tabs.update(tab.id, { active: true });
  await rememberTab(params.runScope, tab.id);
  if (tab.windowId) {
    try { await chrome.windows.update(tab.windowId, { focused: true }); } catch { /* 窗口可能已关 */ }
  }
  const fresh = await chrome.tabs.get(tab.id);
  return { tab: summarize(fresh) };
}

// 自动跳转：把目标标签 / 窗口切到前台，最小化的窗口先还原。不进 TabScopedMethods 队列，
// 否则拾取本身占着同一标签页的队列，中途打开开关就切不过去。
async function tabsFocus(params) {
  let tab = null;
  if (params.pick === true && activePickTabId) {
    tab = await chrome.tabs.get(activePickTabId).catch(() => null);
  }
  if (!tab) tab = await resolveTab(params, false);
  if (!tab.active) {
    try { await chrome.tabs.update(tab.id, { active: true }); } catch { /* 标签可能已关 */ }
  }
  try {
    const win = await chrome.windows.get(tab.windowId);
    if (win && win.state === "minimized") {
      await chrome.windows.update(tab.windowId, { state: "normal" });
    }
  } catch { /* 窗口可能已关 */ }
  try { await chrome.windows.update(tab.windowId, { focused: true }); } catch { /* 窗口可能已关 */ }
  const fresh = await chrome.tabs.get(tab.id).catch(() => tab);
  return { tab: summarize(fresh), windowId: tab.windowId };
}

async function tabsClose(params) {
  const tab = await resolveTab(params);
  await chrome.tabs.remove(tab.id);
  await forgetTab(tab.id);
  return { closed: true, id: tab.id };
}

async function tabsInfo(params) {
  const tab = await resolveTab(params);
  return { tab: summarize(tab) };
}

async function pageNavigate(params) {
  const url = (params.url || "").trim();
  if (!url) fail("precondition", "网址为空");
  assertHostAllowed(url, params.allowedHosts);
  const tab = await resolveTab(params, false);
  // 导航到当前地址等价于刷新：waitComplete 不能靠「URL 变了」判断完成。
  const sameUrl = (tab.url || "") === url;
  await chrome.tabs.update(tab.id, { url });
  if (params.waitLoad !== false) {
    await waitComplete(tab.id, params.timeoutMs,
      sameUrl ? { reload: true } : { fromUrl: tab.url || "" });
  }
  const fresh = await chrome.tabs.get(tab.id);
  assertHostAllowed(fresh.url, params.allowedHosts);
  return { tab: summarize(fresh) };
}

async function pageReload(params) {
  const tab = await resolveTab(params);
  await chrome.tabs.reload(tab.id, { bypassCache: params.bypassCache === true });
  if (params.waitLoad !== false) {
    await waitComplete(tab.id, params.timeoutMs, { reload: true });
  }
  const fresh = await chrome.tabs.get(tab.id);
  assertHostAllowed(fresh.url, params.allowedHosts);
  return { tab: summarize(fresh) };
}

async function historyStep(params, direction) {
  const tab = await resolveTab(params);
  const before = tab.url || "";
  let historyLength = 0;
  try {
    // 在页面里调 history.back/forward：Edge 的 tabs.goBack 对 tabs.update 产生的历史
    // 有时直接报「Cannot find a next page in history」，页面上下文更可靠。
    const results = await chrome.scripting.executeScript({
      target: { tabId: tab.id },
      func: (dir) => {
        const length = history.length;
        if (dir === "back") history.back();
        else history.forward();
        return length;
      },
      args: [direction],
    });
    historyLength = results && results[0] ? results[0].result || 0 : 0;
  } catch (e) {
    fail("precondition", "无法后退 / 前进：" + (e?.message || e));
  }

  if (historyLength <= 1) {
    fail("precondition",
      direction === "back" ? "没有可后退的历史" : "没有可前进的历史");
  }

  if (params.waitLoad !== false) {
    await waitComplete(tab.id, params.timeoutMs, { fromUrl: before, reload: true });
  }
  const fresh = await chrome.tabs.get(tab.id);
  assertHostAllowed(fresh.url, params.allowedHosts);
  return { tab: summarize(fresh) };
}

async function pageInfo(params) {
  const tab = await resolveTab(params);
  return { tab: summarize(tab) };
}

async function waitComplete(tabId, timeoutMs, options) {
  const limit = Number.isFinite(Number(timeoutMs)) && Number(timeoutMs) > 0
    ? Number(timeoutMs)
    : 15000;
  const started = Date.now();
  const fromUrl = options && options.fromUrl !== undefined ? options.fromUrl : undefined;
  const reload = Boolean(options && options.reload);
  let sawLoading = false;

  while (Date.now() - started < limit) {
    let tab;
    try {
      tab = await chrome.tabs.get(tabId);
    } catch {
      fail("precondition", "标签页在加载期间被关闭");
    }

    if (tab.status === "loading") sawLoading = true;
    if (tab.status === "complete") {
      const changed = fromUrl !== undefined && tab.url !== fromUrl;
      const settle = Date.now() - started > 300;
      // sawLoading 覆盖「导航到同一 URL」：URL 不会变，但确实经历了一次 loading → complete。
      if ((fromUrl !== undefined && changed) || (reload && settle) ||
          (sawLoading && settle) ||
          (fromUrl === undefined && !reload && settle)) {
        return;
      }
    }
    await sleep(60);
  }
  fail("timeout", "等待页面加载超时（" + limit + "ms）");
}

function sleep(ms) {
  return new Promise((resolve) => setTimeout(resolve, ms));
}

async function ensureContent(tabId) {
  try {
    const pong = await chrome.tabs.sendMessage(tabId, { type: "ltools.ping" });
    if (pong && pong.ok) return;
  } catch { /* 页面还没注入，下面补 */ }

  try {
    await chrome.scripting.executeScript({
      target: { tabId },
      files: ["content.js"],
    });
  } catch (e) {
    fail("precondition", "无法注入网页代理：" + (e?.message || e));
  }
}

async function sendToContent(tabId, method, params) {
  await ensureContent(tabId);
  let reply;
  try {
    reply = await chrome.tabs.sendMessage(tabId, {
      type: "ltools",
      method,
      params: params || {},
    });
  } catch (e) {
    fail("precondition", "网页代理无响应：" + (e?.message || e));
  }

  if (!reply) fail("precondition", "网页代理没有返回结果");
  if (!reply.ok) fail(reply.error?.code || "error", reply.error?.message || "网页操作失败");
  return reply.result;
}

async function elementCommand(method, params) {
  const tab = await resolveTab(params);
  // 拾取要人看着页面点：目标标签不在前台就直接说清，别让人对着看不见的页面等超时。
  if (method === "element.pick" && !tab.active) {
    fail("precondition",
      "拾取元素需要目标标签在前台：先切过去（「切换标签页」），或在「打开网页」里关掉后台打开");
  }
  return sendToContent(tab.id, method, params);
}

function cookieSummary(cookie) {
  return {
    name: cookie.name,
    value: cookie.value,
    domain: cookie.domain,
    path: cookie.path,
    secure: Boolean(cookie.secure),
    httpOnly: Boolean(cookie.httpOnly),
    sameSite: cookie.sameSite || "unspecified",
    session: Boolean(cookie.session),
    expirationDate: cookie.expirationDate || 0,
  };
}

async function cookieUrl(params) {
  const url = params.url ? String(params.url) : "";
  if (url) assertHostAllowed(url, params.allowedHosts);
  if (url) return url;
  const tab = await resolveTab(params);
  assertHostAllowed(tab.url, params.allowedHosts);
  return tab.url || "";
}

async function cookiesGet(params) {
  const url = await cookieUrl(params);
  if (!url) fail("precondition", "没有可用的网址");
  const cookies = await chrome.cookies.getAll({ url });
  return { url, cookies: cookies.map(cookieSummary), count: cookies.length };
}

async function cookiesSet(params) {
  const url = await cookieUrl(params);
  if (!url) fail("precondition", "没有可用的网址");
  const name = (params.name || "").trim();
  if (!name) fail("precondition", "Cookie 名为空");

  const details = {
    url,
    name,
    value: params.value === undefined || params.value === null ? "" : String(params.value),
  };
  if (params.path) details.path = String(params.path);
  if (params.domain) details.domain = String(params.domain);
  if (params.secure === true) details.secure = true;
  if (params.httpOnly === true) details.httpOnly = true;
  if (params.sameSite) details.sameSite = String(params.sameSite);
  if (Number(params.expirationDays) > 0) {
    details.expirationDate = Date.now() / 1000 + Number(params.expirationDays) * 86400;
  }

  const cookie = await chrome.cookies.set(details);
  if (!cookie) fail("precondition", "设置 Cookie 失败（可能被浏览器或页面拒绝）");
  return { cookie: cookieSummary(cookie) };
}

async function cookiesDelete(params) {
  const url = await cookieUrl(params);
  if (!url) fail("precondition", "没有可用的网址");
  const name = (params.name || "").trim();
  if (!name) fail("precondition", "Cookie 名为空");
  const removed = await chrome.cookies.remove({ url, name });
  return { removed: Boolean(removed), name };
}

async function pageMetrics(params) {
  const tab = await resolveTab(params);
  const results = await chrome.scripting.executeScript({
    target: { tabId: tab.id },
    func: () => ({
      scrollY: window.scrollY,
      scrollX: window.scrollX,
      innerHeight: window.innerHeight,
      innerWidth: window.innerWidth,
      scrollHeight: Math.max(document.body.scrollHeight, document.documentElement.scrollHeight),
      scrollWidth: Math.max(document.body.scrollWidth, document.documentElement.scrollWidth),
      dpr: window.devicePixelRatio || 1,
    }),
  });
  const metrics = results && results[0] ? results[0].result : null;
  if (!metrics) fail("precondition", "读不到页面尺寸");
  return { tab: summarize(tab), ...metrics };
}

async function pageScrollTo(params) {
  const tab = await resolveTab(params);
  const y = Number(params.y) || 0;
  const results = await chrome.scripting.executeScript({
    target: { tabId: tab.id },
    func: (top) => {
      window.scrollTo(0, top);
      return { x: window.scrollX, y: window.scrollY };
    },
    args: [y],
  });
  const position = results && results[0] ? results[0].result : null;
  return { tab: summarize(tab), x: position?.x || 0, y: position?.y || 0 };
}

/** 目标标签是不是「已经在前台」（标签活动、窗口聚焦）。 */
async function tabIsInFront(tab) {
  if (!tab.active) return false;
  try {
    const win = await chrome.windows.get(tab.windowId);
    return Boolean(win && win.focused === true);
  } catch {
    return false;
  }
}

/**
 * 用调试协议截当前视口，返回 base64（不带 data: 前缀）。
 * 只在目标标签不在前台时用：captureVisibleTab 必须先把标签 / 窗口拉到前台，那会抢焦点。
 * clip 是页面坐标，scale 按 DPR 放大，像素尺寸和 captureVisibleTab 一致。
 */
async function captureViewportCdp(tab, params, format, quality) {
  try {
    await cdpAttach(tab.id);
    const results = await chrome.scripting.executeScript({
      target: { tabId: tab.id },
      func: () => ({
        x: window.scrollX,
        y: window.scrollY,
        width: window.innerWidth,
        height: window.innerHeight,
        scale: window.devicePixelRatio || 1,
      }),
    });
    const view = results && results[0] ? results[0].result : null;
    if (!view || view.width <= 0 || view.height <= 0) {
      fail("precondition", "读不到页面视口尺寸");
    }

    const shot = await chrome.debugger.sendCommand({ tabId: tab.id }, "Page.captureScreenshot", {
      format,
      quality: format === "jpeg" ? quality : undefined,
      fromSurface: true,
      captureBeyondViewport: true,
      clip: { x: view.x, y: view.y, width: view.width, height: view.height, scale: view.scale },
    });
    if (!shot || !shot.data) fail("precondition", "调试协议截图没有返回数据");
    return shot.data;
  } catch (e) {
    if (e && e.code) throw e;
    fail("precondition", "后台标签截图需要调试协议：" + (e?.message || e));
  }
}

async function pageCapture(params) {
  const tab = await resolveTab(params);
  const format = params.format === "jpeg" ? "jpeg" : "png";
  const quality = Number.isFinite(Number(params.quality)) ? Number(params.quality) : 90;

  // 目标标签不在前台（后台打开 / 在别的窗口）：不要为了截图把用户切走，改走调试协议。
  if (!(await tabIsInFront(tab))) {
    const data = await captureViewportCdp(tab, params, format, quality);
    const freshTab = await chrome.tabs.get(tab.id).catch(() => tab);
    assertHostAllowed(freshTab.url, params.allowedHosts);
    return { tab: summarize(freshTab), format, data };
  }

  // captureVisibleTab 抓的是窗口的「活动标签」：后台标签 / 多窗口时会截错页面。
  // 先把目标标签和窗口拉到前台，再等一帧让浏览器画出新画面。
  try {
    if (!tab.active) await chrome.tabs.update(tab.id, { active: true });
    await chrome.windows.update(tab.windowId, { focused: true });
  } catch { /* 窗口已关 / 权限不足：仍然尝试截当前活动标签 */ }
  await sleep(80);

  let dataUrl = null;
  for (let attempt = 0; attempt < 3; attempt++) {
    try {
      dataUrl = await chrome.tabs.captureVisibleTab(tab.windowId, {
        format,
        quality: format === "jpeg" ? Math.min(100, Math.max(1, quality)) : undefined,
      });
      break;
    } catch (e) {
      // captureVisibleTab 限 2 次/秒：连续截图时退避重试，而不是直接把 quota 错误抛给用户。
      if (attempt >= 2) fail("precondition", "网页截图失败：" + (e?.message || e));
      await sleep(650);
    }
  }

  const comma = (dataUrl || "").indexOf(",");
  if (comma < 0) fail("precondition", "截图没有返回数据");
  const fresh = await chrome.tabs.get(tab.id).catch(() => tab);
  assertHostAllowed(fresh.url, params.allowedHosts);
  return { tab: summarize(fresh), format, data: dataUrl.slice(comma + 1) };
}

// 用调试协议截页面的一块区域：captureBeyondViewport 可以截到滚动条之外，
// 大图由 LTools 侧分块请求后拼起来，避免单帧过大。不可用时 available=false，让调用方回退。
async function pageCaptureRegion(params) {
  const tab = await resolveTab(params);
  const mode = inputModeOf(params);
  const format = params.format === "jpeg" ? "jpeg" : "png";
  const quality = Number.isFinite(Number(params.quality))
    ? Math.min(100, Math.max(1, Number(params.quality)))
    : 90;
  const x = Math.max(0, Math.round(Number(params.x) || 0));
  const y = Math.max(0, Math.round(Number(params.y) || 0));
  const width = Math.max(1, Math.round(Number(params.width) || 1));
  const height = Math.max(1, Math.round(Number(params.height) || 1));

  if (mode === "synthetic") return { available: false };

  try {
    await cdpAttach(tab.id);
  } catch (e) {
    if (mode === "cdp") throw e;
    return { available: false };
  }

  let shot;
  try {
    shot = await chrome.debugger.sendCommand({ tabId: tab.id }, "Page.captureScreenshot", {
      format,
      quality: format === "jpeg" ? quality : undefined,
      fromSurface: true,
      captureBeyondViewport: true,
      clip: { x, y, width, height, scale: 1 },
    });
  } catch (e) {
    if (mode === "cdp") fail("precondition", "调试协议截图失败：" + (e?.message || e));
    return { available: false };
  }

  if (!shot || !shot.data) {
    if (mode === "cdp") fail("precondition", "调试协议截图没有返回数据");
    return { available: false };
  }

  const fresh = await chrome.tabs.get(tab.id).catch(() => tab);
  assertHostAllowed(fresh.url, params.allowedHosts);
  return { available: true, tab: summarize(fresh), format, data: shot.data };
}

async function waitDownloadStart(tab, timeoutMs) {
  const limit = Number(timeoutMs) > 0 ? Number(timeoutMs) : 30000;
  return new Promise((resolve, reject) => {
    const timer = setTimeout(() => {
      chrome.downloads.onCreated.removeListener(listener);
      reject(Object.assign(new Error("点击后没有开始下载"), { code: "timeout" }));
    }, limit);

    const listener = (item) => {
      // 并发动作时别把别人的下载当成本次结果；tabId 不可用时退回第一个。
      if (item && typeof item.tabId === "number" && item.tabId >= 0 &&
          tab && tab.id !== item.tabId) {
        return;
      }
      clearTimeout(timer);
      chrome.downloads.onCreated.removeListener(listener);
      resolve(item);
    };

    chrome.downloads.onCreated.addListener(listener);
  });
}

async function downloadsClick(params) {
  const tab = await resolveTab(params);
  const limit = Number(params.timeoutMs) > 0 ? Number(params.timeoutMs) : 30000;
  const started = waitDownloadStart(tab, limit);
  started.catch(() => {});

  try {
    await sendToContent(tab.id, "element.click", params);
  } catch (e) {
    throw e;
  }

  const item = await started;
  return {
    id: item.id,
    path: item.filename || "",
    bytes: item.fileSize || item.bytesReceived || 0,
    state: item.state,
    url: item.url || "",
  };
}

async function downloadsGet(params) {
  const id = Number(params.id);
  if (!Number.isFinite(id)) fail("precondition", "下载 id 无效：" + params.id);
  const [item] = await chrome.downloads.search({ id });
  if (!item) fail("notfound", "下载项不存在：" + id);
  assertHostAllowed(item.url, params.allowedHosts);
  return {
    id: item.id,
    path: item.filename || "",
    bytes: item.fileSize || item.bytesReceived || 0,
    state: item.state,
    url: item.url || "",
    error: item.error || "",
  };
}

function networkList(params) {
  const tab = params.tab !== undefined && params.tab !== null && params.tab !== ""
    ? Number(params.tab)
    : undefined;
  const urlContains = (params.urlContains || "").trim();
  const items = recentResponses.filter((item) =>
    (tab === undefined || item.tabId === tab) &&
    (!urlContains || item.url.includes(urlContains)) &&
    hostAllowed(item.url, params.allowedHosts)
  );
  return { items, count: items.length, seq: responseSeq };
}

async function networkWait(params) {
  const limit = Number(params.timeoutMs) > 0 ? Number(params.timeoutMs) : 15000;
  const started = Date.now();
  const startSeq = responseSeq;
  const tab = params.tab !== undefined && params.tab !== null && params.tab !== ""
    ? Number(params.tab)
    : undefined;
  const urlContains = (params.urlContains || "").trim();
  const status = Number(params.status) || 0;

  while (Date.now() - started < limit) {
    const hit = recentResponses.find((item) =>
      item.seq > startSeq &&
      (tab === undefined || item.tabId === tab) &&
      (!urlContains || item.url.includes(urlContains)) &&
      (!status || item.status === status) &&
      hostAllowed(item.url, params.allowedHosts)
    );
    if (hit) return { response: hit, elapsedMs: Date.now() - started };
    await sleep(100);
  }
  fail("timeout", "等待网络响应超时（" + limit + "ms）");
}

async function scriptExecute(params) {
  const code = (params.code || "").trim();
  const tab = await resolveTab(params);
  markPopupSource(tab.id, params);

  const world = (params.world || "MAIN").toUpperCase() === "ISOLATED" ? "ISOLATED" : "MAIN";
  const awaitPromise = params.awaitPromise !== false;

  let results;
  try {
    results = await chrome.scripting.executeScript({
      target: { tabId: tab.id },
      world,
      func: (source, waitPromise) => {
        try {
          let value;
          try {
            // 先按单表达式求值：`document.title` / `({a:1})` 这种最常见。
            value = new Function("return (" + source + ")")();
          } catch (e) {
            // 只有解析失败才退回函数体；运行期异常不重跑，避免副作用执行两次。
            if (!(e instanceof SyntaxError)) throw e;
            value = new Function(source)();
          }
          if (waitPromise && value && typeof value.then === "function") {
            return value.then((resolved) => ({ ok: true, value: resolved ?? null }));
          }
          return { ok: true, value: value ?? null };
        } catch (e) {
          return { ok: false, error: String(e && e.message ? e.message : e) };
        }
      },
      args: [code, awaitPromise],
    });
  } catch (e) {
    fail("precondition", "执行网页脚本失败：" + (e?.message || e));
  }

  const first = results && results[0];
  const value = first ? first.result : null;
  if (!value || value.ok !== true) {
    fail("error", value?.error || "脚本没有返回结果");
  }

  let json = null;
  try { json = JSON.stringify(value.value); } catch { /* 不可序列化就不给 json */ }
  return { value: value.value, json };
}
