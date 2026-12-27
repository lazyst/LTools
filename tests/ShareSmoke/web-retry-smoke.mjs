// 网页「未完成传输」重试与句柄持久化浏览器冒烟：用本机 Edge / Chrome（headless + CDP，不依赖第三方包）。
// 覆盖：
// - 刷新后从 IndexedDB 取回真实 OPFS FileSystemFileHandle 自动续传（不弹选择器）
// - 句柄权限被拒 / 无句柄时同次点击回退文件选择器；不匹配保留原项；同名同大小校验通过自动续传
// - 手机 390px 视口布局 / 键盘焦点可用
// - 清除未完成、正常完成时同步清理句柄记录
// - 文件选择器捕获句柄、上传开始保存句柄、上传结束清理句柄（不存文件内容）
// 用法：node web-retry-smoke.mjs <页面 URL>
import { spawn, spawnSync } from 'node:child_process';
import { existsSync, mkdtempSync, mkdirSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import os from 'node:os';
import path from 'node:path';

const url = process.argv[2];
if (!url) {
  console.error('需要页面 URL');
  process.exit(2);
}

const CLIENT = 'retry-web-client';
const DEVICE = '重试手机';
const pageUrl = new URL(url);
const origin = pageUrl.origin;
const token = pageUrl.pathname.startsWith('/s/')
  ? decodeURIComponent(pageUrl.pathname.slice(3).replace(/\/+$/, ''))
  : '';
const sleep = (ms) => new Promise((resolve) => setTimeout(resolve, ms));

function pattern(size) {
  const b = Buffer.allocUnsafe(size);
  for (let i = 0; i < size; i++) b[i] = (i * 31 + 7) & 255;
  return b;
}

function apiUrl(pathname) {
  if (!token) return origin + pathname;
  return origin + pathname + (pathname.includes('?') ? '&' : '?') + 'k=' + encodeURIComponent(token);
}

function apiHeaders(clientId = CLIENT, device = DEVICE, extra = {}) {
  return {
    'X-Share-Client': clientId,
    'X-Share-Device': encodeURIComponent(device),
    ...extra,
  };
}

async function postJson(pathname, body, clientId = CLIENT, device = DEVICE) {
  const r = await fetch(apiUrl(pathname), {
    method: 'POST',
    headers: apiHeaders(clientId, device, { 'Content-Type': 'application/json' }),
    body: JSON.stringify(body),
  });
  const text = await r.text();
  let data = {};
  try { data = JSON.parse(text || '{}'); } catch { data = {}; }
  if (!r.ok) throw new Error(`POST ${pathname} -> HTTP ${r.status} ${text}`);
  return data;
}

async function appendBytes(uploadId, sessionId, offset, bytes) {
  const r = await fetch(apiUrl(
    '/api/upload/append?uploadId=' + encodeURIComponent(uploadId) +
    '&sessionId=' + encodeURIComponent(sessionId) + '&offset=' + offset), {
    method: 'POST',
    headers: apiHeaders(CLIENT, DEVICE, { 'Content-Type': 'application/octet-stream' }),
    body: bytes,
  });
  const text = await r.text();
  if (!r.ok) throw new Error(`append ${uploadId} -> HTTP ${r.status} ${text}`);
  return JSON.parse(text || '{}');
}

async function getPending() {
  const r = await fetch(apiUrl('/api/upload/pending'), { headers: apiHeaders() });
  if (!r.ok) throw new Error(`GET pending -> HTTP ${r.status}`);
  const j = await r.json();
  return Array.isArray(j.pending) ? j.pending : [];
}

async function seedPending(uploadId, name, size, firstBytes) {
  const init = await postJson('/api/upload/init', { name, size, uploadId });
  const sessionId = init.sessionId || '';
  if (!sessionId) throw new Error('init 未返回 sessionId：' + uploadId);
  await appendBytes(uploadId, sessionId, 0, firstBytes);
  await postJson('/api/upload/cancel', { uploadId, sessionId });
  const ok = await waitFor(async () => {
    const list = await getPending();
    return list.some((p) => p.uploadId === uploadId);
  }, 5000, 80);
  if (!ok) throw new Error('种子未完成传输未出现在 pending：' + uploadId);
}

async function fetchInbox(name) {
  const r = await fetch(apiUrl('/api/raw/inbox/' + encodeURIComponent(name)));
  if (!r.ok) return null;
  return Buffer.from(await r.arrayBuffer());
}

function findBrowser() {
  const candidates = [
    process.env.LTOOLS_SMOKE_BROWSER,
    'C:\\Program Files (x86)\\Microsoft\\Edge\\Application\\msedge.exe',
    'C:\\Program Files\\Microsoft\\Edge\\Application\\msedge.exe',
    'C:\\Program Files\\Google\\Chrome\\Application\\chrome.exe',
    'C:\\Program Files (x86)\\Google\\Chrome\\Application\\chrome.exe',
  ].filter(Boolean);
  for (const p of candidates) if (existsSync(p)) return p;
  return '';
}

const browser = findBrowser();
if (!browser) {
  console.log('SKIP|未找到 Edge/Chrome');
  process.exit(2);
}

const results = [];
function check(ok, msg, detail) {
  results.push({ ok: !!ok, msg });
  console.log(`ASSERT|${ok ? 1 : 0}|${msg}${ok || !detail ? '' : ' :: ' + detail}`);
}

async function waitFor(fn, timeoutMs = 5000, stepMs = 80) {
  const start = Date.now();
  let last;
  while (Date.now() - start < timeoutMs) {
    try { last = await fn(); if (last) return last; } catch { /* 继续等 */ }
    await sleep(stepMs);
  }
  try { return await fn(); } catch { return last; }
}

async function fetchJson(target) {
  const r = await fetch(target);
  if (!r.ok) throw new Error(`HTTP ${r.status} ${target}`);
  return await r.json();
}

class Cdp {
  constructor(ws) {
    this.ws = ws;
    this.seq = 0;
    this.pending = new Map();
    this.onEvent = null;
    ws.addEventListener('message', (ev) => {
      let msg;
      try { msg = JSON.parse(typeof ev.data === 'string' ? ev.data : String(ev.data)); } catch { return; }
      if (!msg) return;
      if (typeof msg.id !== 'number') {
        if (msg.method && this.onEvent) {
          try { this.onEvent(msg.method, msg.params || {}); } catch { /* 事件回调忽略 */ }
        }
        return;
      }
      const entry = this.pending.get(msg.id);
      if (!entry) return;
      this.pending.delete(msg.id);
      clearTimeout(entry.timer);
      if (msg.error) entry.reject(new Error(`${entry.method}: ${msg.error.message || JSON.stringify(msg.error)}`));
      else entry.resolve(msg.result || {});
    });
    ws.addEventListener('close', () => {
      for (const entry of this.pending.values()) {
        clearTimeout(entry.timer);
        entry.reject(new Error('CDP 连接已关闭'));
      }
      this.pending.clear();
    });
  }

  send(method, params = {}) {
    const id = ++this.seq;
    return new Promise((resolve, reject) => {
      const timer = setTimeout(() => {
        this.pending.delete(id);
        reject(new Error(`${method} 超时`));
      }, 15000);
      this.pending.set(id, { resolve, reject, timer, method });
      this.ws.send(JSON.stringify({ id, method, params }));
    });
  }
}

let child = null;
let profileDir = '';
let tempDir = '';
let socket = null;
let cdpClient = null;

async function cleanup() {
  try {
    if (cdpClient) await Promise.race([cdpClient.send('Browser.close'), sleep(1500)]);
  } catch { /* 已关闭 */ }
  try { socket?.close(); } catch { /* 已关闭 */ }
  if (child && child.exitCode === null && child.signalCode === null) {
    await sleep(300);
  }
  if (child && child.exitCode === null && child.signalCode === null) {
    if (process.platform === 'win32') {
      try { spawnSync('taskkill', ['/PID', String(child.pid), '/T', '/F'], { stdio: 'ignore' }); } catch { /* 忽略 */ }
    } else {
      try { child.kill('SIGKILL'); } catch { /* 忽略 */ }
    }
  }
  for (const dir of [profileDir, tempDir]) {
    if (!dir) continue;
    for (let i = 0; i < 24; i++) {
      try { rmSync(dir, { recursive: true, force: true }); break; } catch { await sleep(150); }
    }
  }
}

try {
  profileDir = mkdtempSync(path.join(os.tmpdir(), 'ltools-share-retry-'));
  tempDir = mkdtempSync(path.join(os.tmpdir(), 'ltools-share-retry-files-'));
  child = spawn(browser, [
    '--headless=new',
    '--disable-gpu',
    '--no-first-run',
    '--no-default-browser-check',
    '--disable-extensions',
    '--disable-background-networking',
    '--remote-debugging-port=0',
    `--user-data-dir=${profileDir}`,
    'about:blank',
  ], { stdio: 'ignore', windowsHide: true });

  const portFile = path.join(profileDir, 'DevToolsActivePort');
  const portText = await waitFor(() => {
    if (!existsSync(portFile)) return '';
    const text = readFileSync(portFile, 'utf8').trim();
    return text.includes('\n') ? text : '';
  }, 12000, 100);
  if (!portText) throw new Error('浏览器未写出 DevToolsActivePort');
  const debugPort = Number(portText.split(/\r?\n/)[0]);
  if (!debugPort) throw new Error('DevToolsActivePort 端口无效');

  let targets = await fetchJson(`http://127.0.0.1:${debugPort}/json/list`);
  let page = targets.find((t) => t.type === 'page');
  if (!page) page = await fetchJson(`http://127.0.0.1:${debugPort}/json/new?about:blank`);
  if (!page?.webSocketDebuggerUrl) throw new Error('找不到页面调试目标');
  socket = new WebSocket(page.webSocketDebuggerUrl);
  await new Promise((resolve, reject) => {
    const timer = setTimeout(() => reject(new Error('连接页面调试目标超时')), 10000);
    socket.addEventListener('open', () => { clearTimeout(timer); resolve(); }, { once: true });
    socket.addEventListener('error', () => { clearTimeout(timer); reject(new Error('连接页面调试目标失败')); }, { once: true });
  });
  const cdp = new Cdp(socket);
  cdpClient = cdp;

  const evaluate = async (expression) => {
    const r = await cdp.send('Runtime.evaluate', {
      expression,
      returnByValue: true,
      awaitPromise: true,
      userGesture: true,
    });
    if (r.exceptionDetails) {
      throw new Error(r.exceptionDetails.exception?.description || r.exceptionDetails.text || '页面脚本异常');
    }
    return r.result ? r.result.value : undefined;
  };

  const setViewport = async (width, height, mobile) => {
    await cdp.send('Emulation.setDeviceMetricsOverride', {
      width, height, deviceScaleFactor: mobile ? 2 : 1, mobile,
      screenWidth: width, screenHeight: height,
    });
    if (mobile) await cdp.send('Emulation.setTouchEmulationEnabled', { enabled: true, maxTouchPoints: 1 });
    else await cdp.send('Emulation.setTouchEmulationEnabled', { enabled: false });
  };

  const waitReady = async () => waitFor(async () => await evaluate(`(() => {
    const b = document.getElementById('device');
    const c = document.getElementById('conn');
    return document.readyState === 'complete' && !!b && b.textContent.startsWith('本端昵称：')
      && !b.textContent.includes('…') && !!c && c.textContent.includes('已连接');
  })()`), 10000, 100);

  await cdp.send('Page.enable');
  await cdp.send('Runtime.enable');
  await cdp.send('DOM.enable');
  await cdp.send('Page.addScriptToEvaluateOnNewDocument', {
    source: `try {
      localStorage.setItem('ltools.share.client', ${JSON.stringify(CLIENT)});
      localStorage.setItem('ltools.share.device', ${JSON.stringify(DEVICE)});
      localStorage.setItem('ltools.share.deviceAuto', '');
    } catch (e) {}`,
  });
  await cdp.send('Page.setInterceptFileChooserDialog', { enabled: true });

  const chooserQueue = [];
  const chooserWaiters = [];
  cdp.onEvent = (method, params) => {
    if (method !== 'Page.fileChooserOpened') return;
    const ev = { backendNodeId: params.backendNodeId };
    if (chooserWaiters.length) chooserWaiters.shift()(ev);
    else chooserQueue.push(ev);
  };
  const nextChooser = (timeoutMs = 8000) => {
    if (chooserQueue.length) return Promise.resolve(chooserQueue.shift());
    return new Promise((resolve, reject) => {
      const waiter = (ev) => { clearTimeout(timer); resolve(ev); };
      const timer = setTimeout(() => {
        const i = chooserWaiters.indexOf(waiter);
        if (i >= 0) chooserWaiters.splice(i, 1);
        reject(new Error('等待文件选择器超时'));
      }, timeoutMs);
      chooserWaiters.push(waiter);
    });
  };

  const clickPoint = async (point) => {
    await cdp.send('Input.dispatchMouseEvent', { type: 'mouseMoved', x: point.x, y: point.y });
    await cdp.send('Input.dispatchMouseEvent', {
      type: 'mousePressed', x: point.x, y: point.y, button: 'left', buttons: 1, clickCount: 1,
    });
    await cdp.send('Input.dispatchMouseEvent', {
      type: 'mouseReleased', x: point.x, y: point.y, button: 'left', buttons: 0, clickCount: 1,
    });
  };

  const clickSelector = async (selector) => {
    const point = await evaluate(`(() => {
      const el = document.querySelector(${JSON.stringify(selector)});
      if (!el) return null;
      el.scrollIntoView({ block: 'center', inline: 'center' });
      const r = el.getBoundingClientRect();
      const x = r.left + r.width / 2;
      const y = r.top + r.height / 2;
      const hit = document.elementFromPoint(x, y);
      return {
        x, y, disabled: !!el.disabled,
        hitOk: !!hit && (hit === el || el.contains(hit)),
      };
    })()`);
    if (!point || point.disabled || !point.hitOk) throw new Error(`无法点击 ${selector}：` + JSON.stringify(point));
    await clickPoint(point);
    await sleep(50);
  };

  const rowVisible = async (name) => await evaluate(`(() => {
    return [...document.querySelectorAll('#resumeList .rrow.unsaved')].some(function (r) {
      const n = r.querySelector('.rname');
      return !!n && n.textContent === ${JSON.stringify(name)};
    });
  })()`);

  const waitResumeRow = async (name, present = true) => waitFor(async () => {
    const has = await rowVisible(name);
    return present ? has : !has;
  }, 10000, 100);

  const clickResumeButton = async (name, label) => {
    let last = null;
    for (let attempt = 0; attempt < 3; attempt++) {
      const point = await evaluate(`(() => {
        const row = [...document.querySelectorAll('#resumeList .rrow.unsaved')].find(function (r) {
          const n = r.querySelector('.rname');
          return !!n && n.textContent === ${JSON.stringify(name)};
        });
        if (!row) return null;
        const b = [...row.querySelectorAll('button')].find(function (x) {
          return (x.textContent || '').trim() === ${JSON.stringify(label)};
        });
        if (!b) return { missing: 'button', buttons: [...row.querySelectorAll('button')].map(function (x) { return x.textContent; }) };
        if (b.disabled) return { disabled: true, text: b.textContent };
        b.scrollIntoView({ block: 'center', inline: 'center' });
        const r = b.getBoundingClientRect();
        const x = r.left + r.width / 2;
        const y = r.top + r.height / 2;
        const hit = document.elementFromPoint(x, y);
        return {
          x, y,
          hitOk: !!hit && (hit === b || b.contains(hit)),
          hit: hit ? (hit.id || hit.className || hit.tagName) : '',
        };
      })()`);
      last = point;
      if (!point || point.x == null || point.disabled) break;
      if (!point.hitOk) {
        await evaluate(`window.scrollTo(0, 0)`);
        await sleep(120);
        continue;
      }
      await clickPoint(point);
      await sleep(160);
      const changed = await evaluate(`(() => {
        const row = [...document.querySelectorAll('#resumeList .rrow.unsaved')].find(function (r) {
          const n = r.querySelector('.rname');
          return !!n && n.textContent === ${JSON.stringify(name)};
        });
        if (!row) return true;
        const b = [...row.querySelectorAll('button')].find(function (x) {
          return (x.textContent || '').trim() === ${JSON.stringify(label)};
        });
        return !b || b.disabled || (b.textContent || '').trim() !== ${JSON.stringify(label)};
      })()`);
      if (changed) return;
      await sleep(120);
    }
    throw new Error(`无法点击 ${name} 的「${label}」：` + JSON.stringify(last));
  };

  const retryWithChooser = async (name, filePath) => {
    const chooserPromise = nextChooser();
    await clickResumeButton(name, '重试');
    const ev = await chooserPromise;
    await cdp.send('DOM.setFileInputFiles', { files: [filePath], backendNodeId: ev.backendNodeId });
  };

  const idbRecords = async () => await evaluate(`(async () => {
    const db = await new Promise(function (resolve, reject) {
      const r = indexedDB.open('ltools-share-files', 1);
      r.onupgradeneeded = function () {
        const d = r.result;
        if (!d.objectStoreNames.contains('uploadHandles')) d.createObjectStore('uploadHandles', { keyPath: 'key' });
      };
      r.onsuccess = function () { resolve(r.result); };
      r.onerror = function () { reject(r.error); };
    });
    const rows = await new Promise(function (resolve, reject) {
      const tx = db.transaction('uploadHandles', 'readonly');
      tx.onerror = function () { reject(tx.error); };
      const q = tx.objectStore('uploadHandles').getAll();
      q.onsuccess = function () { resolve(q.result || []); };
      q.onerror = function () { reject(q.error); };
    });
    try { db.close(); } catch (e) { /* 已关闭 */ }
    return rows.map(function (r) {
      return {
        key: r.key, clientId: r.clientId, uploadId: r.uploadId, name: r.name,
        size: r.size, lastModified: r.lastModified, hasHandle: !!r.handle,
      };
    });
  })()`);

  const seedHandleInPage = async (name, size, uploadId) => await evaluate(`(async () => {
    const name = ${JSON.stringify(name)};
    const size = ${Number(size)};
    const uploadId = ${JSON.stringify(uploadId)};
    const clientId = ${JSON.stringify(CLIENT)};
    const root = await navigator.storage.getDirectory();
    const fh = await root.getFileHandle(name, { create: true });
    const w = await fh.createWritable();
    const buf = new Uint8Array(size);
    for (let i = 0; i < size; i++) buf[i] = (i * 31 + 7) & 255;
    await w.write(buf);
    await w.close();
    const f = await fh.getFile();
    const db = await new Promise(function (resolve, reject) {
      const r = indexedDB.open('ltools-share-files', 1);
      r.onupgradeneeded = function () {
        const d = r.result;
        if (!d.objectStoreNames.contains('uploadHandles')) d.createObjectStore('uploadHandles', { keyPath: 'key' });
      };
      r.onsuccess = function () { resolve(r.result); };
      r.onerror = function () { reject(r.error); };
    });
    await new Promise(function (resolve, reject) {
      const tx = db.transaction('uploadHandles', 'readwrite');
      tx.oncomplete = function () { try { db.close(); } catch (e) {} resolve(); };
      tx.onerror = function () { reject(tx.error); };
      tx.objectStore('uploadHandles').put({
        key: clientId + '|' + uploadId,
        clientId: clientId,
        uploadId: uploadId,
        name: f.name,
        size: f.size,
        lastModified: f.lastModified || 0,
        handle: fh,
        savedAt: Date.now(),
      });
    });
    return { name: f.name, size: f.size, lastModified: f.lastModified || 0 };
  })()`);

  const ts = Date.now().toString().slice(-6);

  const nameA = `retry-handle-${ts}.bin`;
  const idA = `retry-handle-${ts}`;
  const sizeA = 48 * 1024 + 123;
  const dataA = pattern(sizeA);

  const nameB = `retry-fallback-${ts}.bin`;
  const idB = `retry-fallback-${ts}`;
  const sizeB = 12000;
  const dataB = pattern(sizeB);

  const nameC = `retry-deny-${ts}.bin`;
  const idC = `retry-deny-${ts}`;
  const sizeC = 8192;
  const dataC = pattern(sizeC);

  const nameE = `retry-clear-${ts}.bin`;
  const idE = `retry-clear-${ts}`;
  const sizeE = 5000;
  const dataE = pattern(sizeE);

  const nameD = `retry-picker-${ts}.bin`;
  const sizeD = 9000;
  const dataD = pattern(sizeD);

  await cdp.send('Page.navigate', { url });
  if (!(await waitReady())) throw new Error('页面未完成加载或未连接主机');
  const storedClient = await evaluate(`localStorage.getItem('ltools.share.client')`);
  check(storedClient === CLIENT, '页面使用固定连接端 clientId（与种子未完成项一致）', String(storedClient));

  // 先造 4 个真实未完成项（init + 半截 append + 发送端取消 -> pending），其中 A/C/E 另存真实 OPFS 句柄到 IndexedDB。
  await seedPending(idA, nameA, sizeA, dataA.subarray(0, 20000));
  await seedHandleInPage(nameA, sizeA, idA);
  await seedPending(idB, nameB, sizeB, dataB.subarray(0, 3000));
  await seedPending(idC, nameC, sizeC, dataC.subarray(0, 2048));
  await seedHandleInPage(nameC, sizeC, idC);
  await seedPending(idE, nameE, sizeE, dataE.subarray(0, 1000));
  await seedHandleInPage(nameE, sizeE, idE);

  const wrongDir = path.join(tempDir, 'wrong');
  const rightDir = path.join(tempDir, 'right');
  const denyRightDir = path.join(tempDir, 'deny-right');
  mkdirSync(wrongDir, { recursive: true });
  mkdirSync(rightDir, { recursive: true });
  mkdirSync(denyRightDir, { recursive: true });
  const wrongPath = path.join(wrongDir, nameB);
  const rightPathB = path.join(rightDir, nameB);
  const rightPathC = path.join(denyRightDir, nameC);
  writeFileSync(wrongPath, Buffer.alloc(sizeB - 9, 1));
  writeFileSync(rightPathB, dataB);
  writeFileSync(rightPathC, dataC);

  const recordsBefore = await idbRecords();
  check(recordsBefore.some((r) => r.uploadId === idA && r.hasHandle && r.name === nameA && r.size === sizeA)
        && recordsBefore.some((r) => r.uploadId === idC && r.hasHandle && r.name === nameC)
        && recordsBefore.some((r) => r.uploadId === idE && r.hasHandle && r.name === nameE)
        && !recordsBefore.some((r) => r.uploadId === idB),
    'IndexedDB 句柄记录只存句柄与元数据（按 clientId|uploadId 存，未选句柄的项无记录）',
    JSON.stringify(recordsBefore));

  // 刷新页面：句柄和未完成项都在刷新后仍然可用。
  await cdp.send('Page.reload', { ignoreCache: true });
  if (!(await waitReady())) throw new Error('刷新后页面未连接主机');
  for (const name of [nameA, nameB, nameC, nameE]) {
    if (!(await waitResumeRow(name, true))) throw new Error('刷新后未显示未完成项：' + name);
  }
  check(true, '刷新后未完成传输列表恢复（4 项），项相互独立');
  const countText = await evaluate(`document.getElementById('resumeCount').textContent`);
  check(countText === '4', '未完成传输计数为 4 项', countText);

  // 手机 390px 入口与键盘焦点：重试按钮高度 ≥40px、无横向溢出、可聚焦。
  await setViewport(390, 844, true);
  await sleep(160);
  const mobileInfo = await evaluate(`(() => {
    const row = [...document.querySelectorAll('#resumeList .rrow.unsaved')].find(function (r) {
      const n = r.querySelector('.rname');
      return !!n && n.textContent === ${JSON.stringify(nameA)};
    });
    if (!row) return null;
    const retry = [...row.querySelectorAll('button')].find(function (b) { return (b.textContent || '').trim() === '重试'; });
    const clear = [...row.querySelectorAll('button')].find(function (b) { return (b.textContent || '').trim() === '清除未完成'; });
    if (!retry || !clear) return { missing: true };
    retry.focus();
    const rr = retry.getBoundingClientRect();
    const cr = clear.getBoundingClientRect();
    const er = row.getBoundingClientRect();
    return {
      active: document.activeElement === retry,
      retryH: rr.height, clearH: cr.height,
      retryInside: rr.left >= 0 && rr.right <= innerWidth + 0.5,
      clearInside: cr.left >= 0 && cr.right <= innerWidth + 0.5,
      rowInside: er.left >= 0 && er.right <= innerWidth + 0.5,
      aria: retry.getAttribute('aria-label') || '',
      sw: document.documentElement.scrollWidth, vw: innerWidth,
    };
  })()`);
  check(!!mobileInfo && mobileInfo.active && mobileInfo.retryH >= 40 && mobileInfo.clearH >= 40
        && mobileInfo.retryInside && mobileInfo.clearInside && mobileInfo.rowInside
        && mobileInfo.sw <= mobileInfo.vw && mobileInfo.aria.includes('重试未完成传输'),
    '390px 手机视口未完成项按钮 ≥40px、无横向溢出、键盘可聚焦且有 aria-label', JSON.stringify(mobileInfo));
  await setViewport(1280, 900, false);
  await sleep(250);

  // A：有 IndexedDB 句柄 -> 不弹选择器自动续传；完成后清理句柄记录。
  await evaluate(`(() => {
    window.__pickerCalls = 0;
    Object.defineProperty(window, 'showOpenFilePicker', {
      configurable: true, writable: true,
      value: async function () {
        window.__pickerCalls++;
        throw new DOMException('不应弹出选择器', 'AbortError');
      },
    });
  })()`);
  await clickResumeButton(nameA, '重试');
  const doneA = await waitFor(async () => {
    const pending = await getPending();
    return !pending.some((p) => p.uploadId === idA) && !(await rowVisible(nameA));
  }, 12000, 120);
  check(!!doneA, '句柄自动续传：重试后完成传输并从「未完成传输」移除');
  check((await evaluate(`window.__pickerCalls || 0`)) === 0, '句柄自动续传未触发文件选择器');
  const inboxA = await waitFor(async () => {
    const bytes = await fetchInbox(nameA);
    return bytes ? bytes : null;
  }, 5000, 100);
  check(!!inboxA && inboxA.equals(dataA), '句柄自动续传后文件字节与原始文件一致');
  const recordsAfterA = await idbRecords();
  check(!recordsAfterA.some((r) => r.uploadId === idA), '传输完成后 IndexedDB 句柄与元数据同步清理');

  // B：无句柄 + 选择器不支持/失败 -> 回退 input；选错文件不匹配保留原项；再选同名同大小自动续传。
  await evaluate(`(() => {
    window.__pickerCalls = 0;
    Object.defineProperty(window, 'showOpenFilePicker', {
      configurable: true, writable: true,
      value: async function () {
        window.__pickerCalls++;
        throw new DOMException('模拟权限拒绝', 'NotAllowedError');
      },
    });
  })()`);
  await retryWithChooser(nameB, wrongPath);
  const mismatchToast = await waitFor(async () => {
    const t = await evaluate(`document.getElementById('toast').textContent || ''`);
    return t.includes('不匹配') && t.includes('已保留原未完成项') ? t : '';
  }, 4000, 80);
  check(!!mismatchToast, '回退选择器选到不匹配文件：明确提示并保留原未完成项', String(mismatchToast));
  check(await rowVisible(nameB), '不匹配后未完成项仍显示');
  const pendingAfterMismatch = await getPending();
  check(pendingAfterMismatch.some((p) => p.uploadId === idB), '不匹配后服务端未完成分片仍保留');
  check((await fetchInbox(nameB)) == null, '不匹配时不会开始上传 / 不会生成接收文件');
  await waitFor(async () => {
    return await evaluate(`(() => {
      const row = [...document.querySelectorAll('#resumeList .rrow.unsaved')].find(function (r) {
        const n = r.querySelector('.rname');
        return !!n && n.textContent === ${JSON.stringify(nameB)};
      });
      if (!row) return false;
      const b = [...row.querySelectorAll('button')].find(function (x) { return (x.textContent || '').trim() === '重试'; });
      return !!b && !b.disabled;
    })()`);
  }, 3000, 80);
  await retryWithChooser(nameB, rightPathB);
  const doneB = await waitFor(async () => {
    const pending = await getPending();
    return !pending.some((p) => p.uploadId === idB) && !(await rowVisible(nameB));
  }, 12000, 120);
  check(!!doneB, '选择同名同大小文件校验通过后自动续传并完成');
  check((await evaluate(`window.__pickerCalls || 0`)) === 2, '无句柄且选择器拒绝时每次重试均回退 input 选择器');
  const inboxB = await waitFor(async () => {
    const bytes = await fetchInbox(nameB);
    return bytes ? bytes : null;
  }, 5000, 100);
  check(!!inboxB && inboxB.equals(dataB), '回退 input 续传后文件字节与原始文件一致');
  check(!(await idbRecords()).some((r) => r.uploadId === idB), '回退 input 路径不残留句柄记录');

  // C：句柄存在但读取权限被拒 -> 同次点击回退选择器，校验通过后自动续传。
  const permSetup = await evaluate(`(() => {
    const proto = window.FileSystemHandle && window.FileSystemHandle.prototype;
    window.__permOrig = proto ? { q: proto.queryPermission, r: proto.requestPermission } : null;
    if (proto) {
      proto.queryPermission = async function () { return 'denied'; };
      proto.requestPermission = async function () { return 'denied'; };
    }
    window.__pickerCalls = 0;
    Object.defineProperty(window, 'showOpenFilePicker', {
      configurable: true, writable: true,
      value: async function () {
        window.__pickerCalls++;
        throw new DOMException('模拟权限拒绝', 'NotAllowedError');
      },
    });
    return !!proto;
  })()`);
  check(!!permSetup, '浏览器提供 FileSystemHandle 权限接口用于模拟权限被拒');
  await retryWithChooser(nameC, rightPathC);
  const doneC = await waitFor(async () => {
    const pending = await getPending();
    return !pending.some((p) => p.uploadId === idC) && !(await rowVisible(nameC));
  }, 12000, 120);
  check(!!doneC, '句柄权限被拒时回退选择器，校验通过后自动续传完成');
  check((await evaluate(`window.__pickerCalls || 0`)) === 1, '句柄权限被拒时同次点击触发回退选择器');
  const inboxC = await waitFor(async () => {
    const bytes = await fetchInbox(nameC);
    return bytes ? bytes : null;
  }, 5000, 100);
  check(!!inboxC && inboxC.equals(dataC), '权限被拒回退续传后文件字节与原始文件一致');
  check(!(await idbRecords()).some((r) => r.uploadId === idC), '权限被拒回退完成后清理旧句柄记录');
  await evaluate(`(() => {
    const proto = window.FileSystemHandle && window.FileSystemHandle.prototype;
    if (proto && window.__permOrig) {
      proto.queryPermission = window.__permOrig.q;
      proto.requestPermission = window.__permOrig.r;
    }
    window.__permOrig = null;
  })()`);

  // E：清除未完成同步清理 IndexedDB 句柄记录与服务端分片。
  await clickResumeButton(nameE, '清除未完成');
  const clearedE = await waitFor(async () => {
    const pending = await getPending();
    return !pending.some((p) => p.uploadId === idE) && !(await rowVisible(nameE));
  }, 8000, 120);
  check(!!clearedE, '清除未完成后服务端分片与列表项移除');
  const clearedHandleE = await waitFor(async () => {
    return !(await idbRecords()).some((r) => r.uploadId === idE);
  }, 3000, 100);
  check(!!clearedHandleE, '清除未完成同步清理 IndexedDB 句柄与元数据');

  // D：真实文件选择器路径捕获句柄；上传开始即保存句柄；完成时清理。
  const seededD = await evaluate(`(async () => {
    const name = ${JSON.stringify(nameD)};
    const size = ${Number(sizeD)};
    const root = await navigator.storage.getDirectory();
    const fh = await root.getFileHandle(name, { create: true });
    const w = await fh.createWritable();
    const buf = new Uint8Array(size);
    for (let i = 0; i < size; i++) buf[i] = (i * 31 + 7) & 255;
    await w.write(buf);
    await w.close();
    window.__opfsHandleD = fh;
    window.__pickerCalls = 0;
    Object.defineProperty(window, 'showOpenFilePicker', {
      configurable: true, writable: true,
      value: async function () {
        window.__pickerCalls++;
        return [window.__opfsHandleD];
      },
    });
    window.__origFetch = window.fetch;
    window.__finishReached = false;
    window.__finishReleased = false;
    window.fetch = function (input, init) {
      const u = typeof input === 'string' ? input : ((input && input.url) || '');
      if (u.indexOf('/api/upload/finish') >= 0 && !window.__finishReleased) {
        window.__finishReached = true;
        return new Promise(function (resolve, reject) {
          window.__releaseFinish = function () {
            window.__finishReleased = true;
            window.__origFetch(input, init).then(resolve, reject);
          };
        });
      }
      return window.__origFetch(input, init);
    };
    return true;
  })()`);
  check(!!seededD, '准备真实文件选择器句柄上传用例');
  await clickSelector('#pickFile');
  const addedD = await waitFor(async () => await evaluate(`(() => {
    return [...document.querySelectorAll('#pendingList .pitem')].some(function (r) {
      const n = r.querySelector('.pname');
      return !!n && n.textContent === ${JSON.stringify(nameD)};
    });
  })()`), 5000, 80);
  check(!!addedD, '系统文件选择器（File System Access）选中的文件进入待发送列表并携带句柄');
  await waitFor(async () => !(await evaluate(`document.getElementById('send').disabled`)), 3000, 80);
  await clickSelector('#send');
  const finishReached = await waitFor(async () => await evaluate(`!!window.__finishReached`), 12000, 80);
  check(!!finishReached, '正常发送进入 finish 阶段');
  const recordsDuring = await idbRecords();
  check(recordsDuring.some((r) => r.name === nameD && r.size === sizeD && r.hasHandle && r.clientId === CLIENT),
    '上传开始后已把文件句柄与元数据存入 IndexedDB（不存文件内容）', JSON.stringify(recordsDuring));
  await evaluate(`window.__releaseFinish && window.__releaseFinish()`);
  const doneD = await waitFor(async () => {
    const inbox = await fetchInbox(nameD);
    const pendingVisible = await evaluate(`document.getElementById('pending').style.display !== 'none'`);
    return inbox && !pendingVisible;
  }, 8000, 100);
  check(!!doneD, '正常发送完成后写入主机接收目录并清空待发送列表');
  const inboxD = await fetchInbox(nameD);
  check(!!inboxD && inboxD.equals(dataD), '正常发送文件字节与原始文件一致');
  const recordsAfterD = await waitFor(async () => {
    const rows = await idbRecords();
    return rows.some((r) => r.name === nameD) ? null : rows;
  }, 3000, 100);
  check(!!recordsAfterD, '正常发送完成后 IndexedDB 句柄与元数据同步清理');
  await evaluate(`(() => { if (window.__origFetch) window.fetch = window.__origFetch; })()`);

  const pendingEnd = await getPending();
  check(pendingEnd.length === 0, '浏览器冒烟结束时没有遗留未完成传输', JSON.stringify(pendingEnd));
} catch (err) {
  check(false, '网页重试续传浏览器冒烟异常', err && err.stack ? String(err.stack) : String(err));
} finally {
  // 冒烟失败也不要留下未完成传输影响后续共享窗口冒烟。
  try {
    const r = await fetch(apiUrl('/api/upload/pending'), { headers: apiHeaders() });
    if (r.ok) {
      const j = await r.json();
      for (const item of (Array.isArray(j.pending) ? j.pending : [])) {
        if (item && item.uploadId) await postJson('/api/upload/pending/clear', { uploadId: item.uploadId });
      }
    }
  } catch { /* 服务已停或测试环境异常 */ }
  await cleanup();
}

const failed = results.filter((r) => !r.ok).length;
console.log(`WEB_RETRY_SUMMARY|${results.length - failed}|${failed}`);
process.exit(failed === 0 ? 0 : 1);
