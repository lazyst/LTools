// LTools 浏览器扩展的 service worker。
// 职责：与 Native Host 保持长连接，把 LTools 的命令翻译成 chrome.* / content script 调用。
// 协议：{ id, method, params } -> { id, ok, result } / { id, ok:false, error:{code,message} }

const NATIVE_HOST = "com.lazyst.ltools.browser";
const VERSION = "1.0.0";

let port = null;
let reconnectTimer = null;

function detectBrowser() {
  const ua = navigator.userAgent;
  if (ua.includes("Edg/")) return "edge";
  if (ua.includes("Brave")) return "brave";
  if (ua.includes("Vivaldi")) return "vivaldi";
  if (ua.includes("OPR/")) return "opera";
  return "chrome";
}

function connect() {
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

  try {
    port.postMessage({
      method: "hello",
      params: {
        version: VERSION,
        browser: detectBrowser(),
        profile: "default",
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

async function scriptExecute(params) {
  const code = (params.code || "").trim();
  if (!code) fail("precondition", "脚本为空");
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
