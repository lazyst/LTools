// LTools 浏览器扩展的 service worker。
// 职责：与 Native Host 保持长连接，把 LTools 的命令翻译成 chrome.* / content script 调用。
// 协议：{ id, method, params } -> { id, ok, result } / { id, ok:false, error:{code,message} }

const NATIVE_HOST = "com.lazyst.ltools.browser";
const VERSION = "1.2.0";

let port = null;
let reconnectTimer = null;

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
    handleCommand(msg).then((reply) => {
      // 用闭包里的 port：断线重连后旧命令的回包不能发到新 Host（id 会从 1 重新计数）。
      if (port === myPort) {
        try { myPort.postMessage(reply); } catch { /* port 已断开 */ }
      }
    });
  });

  myPort.onDisconnect.addListener(() => {
    if (port === myPort) port = null;
    // 读掉 lastError：Host 未注册时避免控制台刷「Unchecked runtime.lastError」。
    try { void chrome.runtime.lastError; } catch { /* 没有错误 */ }
    scheduleReconnect();
  });

  const profile = await profileName();
  try {
    if (port === myPort) myPort.postMessage({
      method: "hello",
      params: {
        version: VERSION,
        browser: await detectBrowser(),
        profile,
      },
    });
  } catch { /* 下一条命令会重连 */ }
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

// 右键菜单：把选中元素的定位器复制到剪贴板（同时存一份到 storage 供 popup 查看）。
function ensureContextMenu() {
  try {
    chrome.contextMenus.removeAll(() => {
      chrome.contextMenus.create({
        id: "ltools-copy-selector",
        title: "LTools：复制元素定位器",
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
    if (info.menuItemId !== "ltools-copy-selector" || !tab || !tab.id) return;
    try {
      // 扩展安装 / 重载前就打开的页面没有内容脚本，先补注入再问右键元素。
      await ensureContent(tab.id);
      const reply = await chrome.tabs.sendMessage(tab.id, {
        type: "ltools",
        method: "element.selector",
        params: { useLastContext: true },
      });
      if (!reply || !reply.ok || !reply.result) return;
      const locator = reply.result.locator || "";
      if (!locator) return;

      await chrome.storage.local.set({ lastSelector: locator, lastSelectorAt: Date.now() });
      let copied = false;
      try {
        const results = await chrome.scripting.executeScript({
          target: { tabId: tab.id },
          func: async (text) => {
            try { await navigator.clipboard.writeText(text); return true; }
            catch { return false; }
          },
          args: [locator],
        });
        copied = results && results[0] ? results[0].result === true : false;
      } catch { /* 剪贴板被拒绝：保留在 popup */ }

      // 只有真的写进剪贴板才显示 ✓；否则提示用户去 popup 手动复制。
      chrome.action.setBadgeText({ text: copied ? "✓" : "!" });
      setTimeout(() => chrome.action.setBadgeText({ text: "" }), 1500);
    } catch { /* 页面没有内容脚本 / 标签已关 */ }
  });
} catch { /* 不支持 contextMenus 的环境 */ }

// popup 用来显示连接状态。
chrome.runtime.onMessage.addListener((msg, _sender, sendResponse) => {
  if (msg && msg.type === "ltools.popup.ping") {
    sendResponse({ version: VERSION, connected: Boolean(port) });
  }
  return false;
});

// 正在执行的命令（id → {method, params}）。取消时用来找到目标标签页。
const running = new Map();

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
  "page.capture", "page.metrics", "page.scrollTo",
  "script.execute", "downloads.click",
  "element.find", "element.click", "element.type", "element.press", "element.hover",
  "element.select", "element.check", "element.focus", "element.scroll",
  "element.getText", "element.getHtml", "element.getAttribute", "element.getValue",
  "element.getCount", "element.upload", "element.uploadBegin", "element.uploadChunk",
  "element.uploadEnd", "element.uploadAbort", "element.extractList", "element.fillForm",
  "element.pick", "element.selector",
]);

async function dispatch(method, params) {
  // element.cancel / cancel 必须绕过队列：否则停止拾取还要排在拾取自己后面。
  if (!TabScopedMethods.has(method)) return dispatchInner(method, params);

  let tabId = params.tab;
  if (tabId === undefined || tabId === null || tabId === "") {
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

    case "element.find":
    case "element.click":
    case "element.type":
    case "element.press":
    case "element.hover":
    case "element.select":
    case "element.check":
    case "element.focus":
    case "element.scroll":
    case "element.getText":
    case "element.getHtml":
    case "element.getAttribute":
    case "element.getValue":
    case "element.getCount":
    case "element.upload":
    case "element.uploadBegin":
    case "element.uploadChunk":
    case "element.uploadEnd":
    case "element.uploadAbort":
    case "element.extractList":
    case "element.fillForm":
    case "element.pick":
    case "element.selector":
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
    [tab] = await chrome.tabs.query({ active: true, lastFocusedWindow: true });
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
  const tab = await chrome.tabs.create({
    url,
    active: params.active !== false,
  });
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
  if (tab.windowId) {
    try { await chrome.windows.update(tab.windowId, { focused: true }); } catch { /* 窗口可能已关 */ }
  }
  const fresh = await chrome.tabs.get(tab.id);
  return { tab: summarize(fresh) };
}

async function tabsClose(params) {
  const tab = await resolveTab(params);
  await chrome.tabs.remove(tab.id);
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

async function pageCapture(params) {
  const tab = await resolveTab(params);
  const format = params.format === "jpeg" ? "jpeg" : "png";
  const quality = Number.isFinite(Number(params.quality)) ? Number(params.quality) : 90;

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
