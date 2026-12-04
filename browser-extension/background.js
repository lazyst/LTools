// LTools 浏览器扩展的 service worker。
// 职责：与 Native Host 保持长连接，把 LTools 的命令翻译成 chrome.* / content script 调用。
// 协议：{ id, method, params } -> { id, ok, result } / { id, ok:false, error:{code,message} }

const NATIVE_HOST = "com.lazyst.ltools.browser";
const VERSION = "1.0.0";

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

function detectBrowser() {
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
  try {
    port = chrome.runtime.connectNative(NATIVE_HOST);
  } catch (e) {
    port = null;
    scheduleReconnect();
    return;
  }

  port.onMessage.addListener((msg) => {
    handleCommand(msg).then((reply) => {
      try { port?.postMessage(reply); } catch { /* port 已断开 */ }
    });
  });

  port.onDisconnect.addListener(() => {
    port = null;
    scheduleReconnect();
  });

  const profile = await profileName();
  try {
    port?.postMessage({
      method: "hello",
      params: {
        version: VERSION,
        browser: detectBrowser(),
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
  ensureContextMenu();
} catch { /* 不支持 contextMenus 的环境 */ }

try {
  chrome.contextMenus.onClicked.addListener(async (info, tab) => {
    if (info.menuItemId !== "ltools-copy-selector" || !tab || !tab.id) return;
    try {
      const reply = await chrome.tabs.sendMessage(tab.id, {
        type: "ltools",
        method: "element.selector",
        params: { useLastContext: true },
      });
      if (!reply || !reply.ok || !reply.result) return;
      const locator = reply.result.locator || "";
      if (!locator) return;

      await chrome.storage.local.set({ lastSelector: locator, lastSelectorAt: Date.now() });
      try {
        await chrome.scripting.executeScript({
          target: { tabId: tab.id },
          func: (text) => { navigator.clipboard.writeText(text).catch(() => {}); },
          args: [locator],
        });
      } catch { /* 剪贴板被拒绝：保留在 popup */ }

      chrome.action.setBadgeText({ text: "✓" });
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

async function handleCommand(msg) {
  if (!msg || typeof msg.method !== "string") {
    return errorReply(msg?.id, "precondition", "无效命令");
  }

  try {
    const result = await dispatch(msg.method, msg.params || {});
    return { id: msg.id, ok: true, result: result ?? null };
  } catch (e) {
    const code = e && e.code ? e.code : "error";
    const message = e && e.message ? e.message : String(e);
    return errorReply(msg.id, code, message);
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

async function dispatch(method, params) {
  switch (method) {
    case "ping":
      return { version: VERSION, browser: detectBrowser() };

    case "tabs.list":
      return tabsList();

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
    case "element.extractList":
    case "element.fillForm":
    case "element.pick":
    case "element.selector":
      return elementCommand(method, params);

    default:
      fail("precondition", "未知命令：" + method);
  }
}

async function resolveTab(params) {
  const id = params.tab ?? params.tabId;
  if (id !== undefined && id !== null && id !== "") {
    const tabId = Number(id);
    if (!Number.isFinite(tabId)) fail("precondition", "标签页 id 无效：" + id);
    try {
      return await chrome.tabs.get(tabId);
    } catch {
      fail("precondition", "标签页不存在或已关闭：" + tabId);
    }
  }

  const [tab] = await chrome.tabs.query({ active: true, lastFocusedWindow: true });
  if (!tab) fail("precondition", "没有活动标签页");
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

async function tabsList() {
  const tabs = await chrome.tabs.query({});
  return { tabs: tabs.map(summarize), count: tabs.length };
}

async function tabsCreate(params) {
  const url = (params.url || "about:blank").trim();
  if (!url) fail("precondition", "网址为空");
  const tab = await chrome.tabs.create({
    url,
    active: params.active !== false,
  });
  if (params.waitLoad !== false) {
    await waitComplete(tab.id, params.timeoutMs, {});
  }
  const fresh = await chrome.tabs.get(tab.id);
  return { tab: summarize(fresh) };
}

async function tabsNewWindow(params) {
  const url = (params.url || "about:blank").trim();
  if (!url) fail("precondition", "网址为空");
  const win = await chrome.windows.create({ url, focused: true });
  const tab = win.tabs && win.tabs[0];
  if (!tab) fail("precondition", "新窗口没有标签页");
  if (params.waitLoad !== false) {
    await waitComplete(tab.id, params.timeoutMs, {});
  }
  const fresh = await chrome.tabs.get(tab.id);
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
  const tab = await resolveTab(params);
  await chrome.tabs.update(tab.id, { url });
  if (params.waitLoad !== false) {
    await waitComplete(tab.id, params.timeoutMs, { fromUrl: tab.url || "" });
  }
  const fresh = await chrome.tabs.get(tab.id);
  return { tab: summarize(fresh) };
}

async function pageReload(params) {
  const tab = await resolveTab(params);
  await chrome.tabs.reload(tab.id, { bypassCache: params.bypassCache === true });
  if (params.waitLoad !== false) {
    await waitComplete(tab.id, params.timeoutMs, { reload: true });
  }
  const fresh = await chrome.tabs.get(tab.id);
  return { tab: summarize(fresh) };
}

async function historyStep(params, direction) {
  const tab = await resolveTab(params);
  const call = direction === "back" ? () => history.back() : () => history.forward();
  try {
    await chrome.scripting.executeScript({ target: { tabId: tab.id }, func: call });
  } catch (e) {
    fail("precondition", "无法后退 / 前进：" + (e?.message || e));
  }
  if (params.waitLoad !== false) {
    await waitComplete(tab.id, params.timeoutMs, { fromUrl: tab.url || "" });
  }
  const fresh = await chrome.tabs.get(tab.id);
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

  while (Date.now() - started < limit) {
    let tab;
    try {
      tab = await chrome.tabs.get(tabId);
    } catch {
      fail("precondition", "标签页在加载期间被关闭");
    }

    if (tab.status === "complete") {
      const changed = fromUrl !== undefined && tab.url !== fromUrl;
      const settle = Date.now() - started > 300;
      if ((fromUrl !== undefined && changed) || (reload && settle) ||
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
  if (params.url) return String(params.url);
  const tab = await resolveTab(params);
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
  const dataUrl = await chrome.tabs.captureVisibleTab(tab.windowId, {
    format,
    quality: format === "jpeg" ? Math.min(100, Math.max(1, quality)) : undefined,
  });
  const comma = dataUrl.indexOf(",");
  if (comma < 0) fail("precondition", "截图没有返回数据");
  return { tab: summarize(tab), format, data: dataUrl.slice(comma + 1) };
}

async function waitDownload(id, timeoutMs) {
  const limit = Number(timeoutMs) > 0 ? Number(timeoutMs) : 30000;
  const started = Date.now();
  while (Date.now() - started < limit) {
    const [item] = await chrome.downloads.search({ id });
    if (!item) fail("notfound", "下载项不存在：" + id);
    if (item.state === "complete") return item;
    if (item.state === "interrupted") {
      fail("precondition", "下载中断：" + (item.error || "未知原因"));
    }
    await sleep(100);
  }
  fail("timeout", "等待下载完成超时（" + limit + "ms）");
}

async function downloadsClick(params) {
  const tab = await resolveTab(params);
  const limit = Number(params.timeoutMs) > 0 ? Number(params.timeoutMs) : 30000;

  const created = new Promise((resolve, reject) => {
    const timer = setTimeout(() => {
      chrome.downloads.onCreated.removeListener(listener);
      reject(Object.assign(new Error("点击后没有开始下载"), { code: "timeout" }));
    }, limit);

    const listener = (item) => {
      clearTimeout(timer);
      chrome.downloads.onCreated.removeListener(listener);
      resolve(item.id);
    };

    chrome.downloads.onCreated.addListener(listener);
  });

  try {
    await sendToContent(tab.id, "element.click", params);
  } catch (e) {
    // 点击失败就不用再等了。
    created.catch(() => {});
    throw e;
  }

  const id = await created;
  const item = await waitDownload(id, limit);
  return {
    id,
    path: item.filename || "",
    bytes: item.fileSize || item.bytesReceived || 0,
    state: item.state,
    url: item.url || "",
  };
}

function networkList(params) {
  const tab = params.tab !== undefined && params.tab !== null && params.tab !== ""
    ? Number(params.tab)
    : undefined;
  const urlContains = (params.urlContains || "").trim();
  const items = recentResponses.filter((item) =>
    (tab === undefined || item.tabId === tab) &&
    (!urlContains || item.url.includes(urlContains))
  );
  return { items, count: items.length };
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
      (!status || item.status === status)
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
          const value = new Function("return (" + source + ")")();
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
