// 手机视口触摸冒烟：用本机 Edge / Chrome（headless + CDP，不依赖第三方包）打开真实共享页面，
// 模拟移动视口与触摸点击，验证「本端昵称」入口能打开弹层、换一个、保存并再次打开。
// 用法：node mobile-web-smoke.mjs <页面 URL>
import { spawn, spawnSync } from 'node:child_process';
import { existsSync, mkdtempSync, readFileSync, rmSync } from 'node:fs';
import os from 'node:os';
import path from 'node:path';

const url = process.argv[2];
if (!url) {
  console.error('需要页面 URL');
  process.exit(2);
}

const sleep = (ms) => new Promise((resolve) => setTimeout(resolve, ms));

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
    ws.addEventListener('message', (ev) => {
      let msg;
      try { msg = JSON.parse(typeof ev.data === 'string' ? ev.data : String(ev.data)); } catch { return; }
      if (!msg || typeof msg.id !== 'number') return;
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
  if (profileDir) {
    for (let i = 0; i < 24; i++) {
      try { rmSync(profileDir, { recursive: true, force: true }); break; } catch { await sleep(150); }
    }
  }
}

try {
  profileDir = mkdtempSync(path.join(os.tmpdir(), 'ltools-share-mobile-'));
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
  if (!page) {
    page = await fetchJson(`http://127.0.0.1:${debugPort}/json/new?about:blank`);
  }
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

  const tap = async (selector) => {
    const point = await evaluate(`(() => {
      const el = document.querySelector(${JSON.stringify(selector)});
      if (!el) return null;
      const r = el.getBoundingClientRect();
      const x = r.left + r.width / 2;
      const y = r.top + r.height / 2;
      const hit = document.elementFromPoint(x, y);
      return {
        x, y, w: r.width, h: r.height,
        hitOk: !!hit && (hit === el || el.contains(hit) || hit.contains(el)),
        hit: hit ? (hit.id || hit.className || hit.tagName) : '',
        vw: innerWidth, vh: innerHeight,
        left: r.left, top: r.top, right: r.right, bottom: r.bottom,
      };
    })()`);
    check(!!point && point.hitOk && point.w > 0 && point.h > 0,
      `移动端可命中点击目标 ${selector}`,
      JSON.stringify(point));
    if (!point) return null;
    await cdp.send('Input.dispatchTouchEvent', {
      type: 'touchStart',
      touchPoints: [{ x: point.x, y: point.y, id: 1, radiusX: 4, radiusY: 4, force: 1 }],
    });
    await sleep(35);
    await cdp.send('Input.dispatchTouchEvent', { type: 'touchEnd', touchPoints: [] });
    await sleep(140);
    return point;
  };

  const touchAt = async (x, y) => {
    await cdp.send('Input.dispatchTouchEvent', {
      type: 'touchStart',
      touchPoints: [{ x, y, id: 1, radiusX: 4, radiusY: 4, force: 1 }],
    });
    await sleep(35);
    await cdp.send('Input.dispatchTouchEvent', { type: 'touchEnd', touchPoints: [] });
    await sleep(140);
  };

  const mouseClickAt = async (x, y) => {
    await cdp.send('Input.dispatchMouseEvent', { type: 'mouseMoved', x, y });
    await cdp.send('Input.dispatchMouseEvent', {
      type: 'mousePressed', x, y, button: 'left', buttons: 1, clickCount: 1,
    });
    await cdp.send('Input.dispatchMouseEvent', {
      type: 'mouseReleased', x, y, button: 'left', buttons: 0, clickCount: 1,
    });
    await sleep(50);
  };

  const pressKey = async (key, code, vk, text) => {
    const params = {
      key, code, windowsVirtualKeyCode: vk, nativeVirtualKeyCode: vk,
    };
    if (text) await cdp.send('Input.dispatchKeyEvent', { type: 'keyDown', text, ...params });
    else await cdp.send('Input.dispatchKeyEvent', { type: 'rawKeyDown', ...params });
    await cdp.send('Input.dispatchKeyEvent', { type: 'keyUp', ...params });
    await sleep(80);
  };

  const setViewport = async (width, height) => {
    await cdp.send('Emulation.setDeviceMetricsOverride', {
      width, height, deviceScaleFactor: 2, mobile: true,
      screenWidth: width, screenHeight: height,
    });
    await cdp.send('Emulation.setTouchEmulationEnabled', { enabled: true, maxTouchPoints: 1 });
  };

  await cdp.send('Page.enable');
  await cdp.send('Runtime.enable');
  await setViewport(390, 844);
  await cdp.send('Page.navigate', { url });

  const ready = await waitFor(async () => {
    return await evaluate(`(() => {
      const b = document.getElementById('device');
      return document.readyState === 'complete' && !!b && b.textContent.startsWith('本端昵称：')
        && !b.textContent.includes('…') && b.getBoundingClientRect().width > 0;
    })()`);
  }, 8000, 100);
  if (!ready) throw new Error('页面未完成加载或昵称入口未渲染');

  const initial = await evaluate(`(() => {
    const b = document.getElementById('device');
    const r = b.getBoundingClientRect();
    const cs = getComputedStyle(b);
    const hit = document.elementFromPoint(r.left + r.width / 2, r.top + r.height / 2);
    return {
      text: b.textContent,
      aria: b.getAttribute('aria-label') || '',
      rect: [r.left, r.top, r.width, r.height],
      touchAction: cs.touchAction,
      hitOk: !!hit && (hit === b || b.contains(hit)),
      vw: innerWidth, vh: innerHeight,
      sw: document.documentElement.scrollWidth,
      modalHidden: document.getElementById('nickModal').hidden,
      zDevice: getComputedStyle(document.querySelector('.topbar')).zIndex,
      zModal: getComputedStyle(document.getElementById('nickModal')).zIndex,
    };
  })()`);
  check(initial.vw === 390 && initial.sw <= initial.vw,
    '390px 手机视口加载无横向溢出', JSON.stringify(initial));
  check(initial.rect[1] >= 0 && initial.rect[0] >= 0
      && initial.rect[0] + initial.rect[2] <= initial.vw
      && initial.rect[3] >= 40 && initial.hitOk && initial.touchAction === 'manipulation'
      && initial.aria.includes('修改本端昵称'),
    '「本端昵称」按钮在手机视口完整可见、可点击且 touch-action=manipulation', JSON.stringify(initial));
  check(initial.modalHidden && Number(initial.zModal) > Number(initial.zDevice),
    '昵称弹层初始隐藏且层级高于顶栏', JSON.stringify(initial));

  const oldNick = initial.text.replace(/^本端昵称：/, '').trim();
  check(oldNick.length > 0, '初始昵称非空', oldNick);

  // 触摸点击「本端昵称」：touchend 直接打开弹层，不等合成 click。
  const deviceCenter = {
    x: initial.rect[0] + initial.rect[2] / 2,
    y: initial.rect[1] + initial.rect[3] / 2,
  };
  const deviceTapStartedAt = Date.now();
  await tap('#device');
  const opened = await waitFor(() => evaluate(`!document.getElementById('nickModal').hidden`), 1200, 40);
  check(!!opened, '触摸点击「本端昵称」打开更换昵称弹层');

  // 真实手机常见问题：touchend 打开弹层后，浏览器补发的兼容鼠标 / click 按当前 DOM 命中刚出现的遮罩，
  // 会立刻执行 backdrop 的 click 关闭。这里显式在原点派发 mousePressed/Released（click 命中遮罩）和
  // 直接 target=遮罩的 click，确认同手势补发事件被全局吞掉、弹层保持打开。
  const ghostPoint = await evaluate(`(() => {
    const m = document.getElementById('nickModal');
    const hit = document.elementFromPoint(${deviceCenter.x}, ${deviceCenter.y});
    return { modalHidden: m.hidden, hitId: hit && hit.id, hitClass: hit && hit.className };
  })()`);
  check(ghostPoint.modalHidden === false && ghostPoint.hitId === 'nickModal',
    '触摸打开后原昵称坐标已被全屏遮罩覆盖（触发幽灵 click 关闭的根因）', JSON.stringify(ghostPoint));
  await mouseClickAt(deviceCenter.x, deviceCenter.y);
  await sleep(100);
  check((await evaluate(`document.getElementById('nickModal').hidden`)) === false,
    'touchend 后补发命中遮罩的兼容鼠标 / click 被吞掉，昵称弹层保持打开');
  await evaluate(`(() => {
    const hit = document.elementFromPoint(${deviceCenter.x}, ${deviceCenter.y});
    if (hit) hit.dispatchEvent(new MouseEvent('click', {
      bubbles: true, cancelable: true, detail: 1,
      clientX: ${deviceCenter.x}, clientY: ${deviceCenter.y},
    }));
  })()`);
  await sleep(80);
  check((await evaluate(`document.getElementById('nickModal').hidden`)) === false,
    '同手势补发 target=遮罩的 click 同样不会立即关闭弹层');
  const stayRemaining = Math.max(0, 1050 - (Date.now() - deviceTapStartedAt));
  if (stayRemaining > 0) await sleep(stayRemaining);
  check((await evaluate(`document.getElementById('nickModal').hidden`)) === false,
    '触摸打开后跨过兼容点击时间窗仍保持打开');
  const openState = await evaluate(`(() => {
    const modal = document.getElementById('nickModal');
    const m = document.querySelector('#nickModal .modal').getBoundingClientRect();
    const input = document.getElementById('nickInput');
    const ir = input.getBoundingClientRect();
    const vw = innerWidth, vh = innerHeight;
    const buttons = ['nickSwap', 'nickCancel', 'nickSave'].map((id) => {
      const b = document.getElementById(id);
      const r = b.getBoundingClientRect();
      const hit = document.elementFromPoint(r.left + r.width / 2, r.top + r.height / 2);
      return {
        id, w: r.width, h: r.height,
        inside: r.left >= 0 && r.top >= 0 && r.right <= vw + 0.5 && r.bottom <= vh + 0.5,
        hitOk: !!hit && (hit === b || b.contains(hit)),
      };
    });
    return {
      hidden: modal.hidden,
      display: getComputedStyle(modal).display,
      activeId: document.activeElement && document.activeElement.id,
      inputValue: input.value,
      inputRect: [ir.left, ir.top, ir.width, ir.height],
      inputFont: parseFloat(getComputedStyle(input).fontSize),
      modalRect: [m.left, m.top, m.width, m.height],
      vw, vh,
      buttons,
      modalHit: (() => {
        const hit = document.elementFromPoint(ir.left + ir.width / 2, ir.top + 10);
        return !!hit && (hit === input || input.contains(hit) || modal.contains(hit));
      })(),
    };
  })()`);
  check(openState.hidden === false && openState.display === 'flex'
      && openState.activeId === 'nickInput' && openState.inputValue === oldNick,
    '弹层打开后输入框自动聚焦并回填当前昵称', JSON.stringify(openState));
  check(openState.modalRect[0] >= 0 && openState.modalRect[1] >= 0
      && openState.modalRect[0] + openState.modalRect[2] <= openState.vw + 0.5
      && openState.modalRect[1] + openState.modalRect[3] <= openState.vh + 0.5
      && openState.inputRect[2] > 0 && openState.inputRect[3] >= 40
      && openState.inputFont >= 16 && openState.modalHit,
    '手机视口下弹层与输入框完整在视口内、输入字号 ≥16px 防缩放且不被遮挡', JSON.stringify(openState));
  check(openState.buttons.every((b) => b.inside && b.hitOk && b.h >= 40),
    '手机视口下「换一个 / 取消 / 保存」按钮均 ≥40px 且完整可点', JSON.stringify(openState.buttons));

  // 换一个：随机昵称只改输入框，不落盘。
  const beforeSwap = await evaluate(`localStorage.getItem('ltools.share.device') || ''`);
  await tap('#nickSwap');
  const swapped = await evaluate(`document.getElementById('nickInput').value`);
  check(!!swapped && swapped !== oldNick && swapped !== beforeSwap
      && (await evaluate(`!document.getElementById('nickModal').hidden`)),
    '触摸点击「换一个」输入框随机换成新昵称并保持弹层', `old=${oldNick} swapped=${swapped}`);

  // 输入新昵称并触摸保存：必须同步到主机、更新顶栏并关闭弹层。
  const newNick = '手机测试昵称' + Date.now().toString().slice(-5);
  await evaluate(`(() => { const i = document.getElementById('nickInput'); i.focus(); i.select(); })()`);
  await cdp.send('Input.insertText', { text: newNick });
  const typed = await evaluate(`document.getElementById('nickInput').value`);
  check(typed === newNick, '手机输入新昵称写入输入框', typed);
  await tap('#nickSave');
  const saved = await waitFor(async () => {
    const state = await evaluate(`(() => ({
      hidden: document.getElementById('nickModal').hidden,
      device: document.getElementById('device').textContent,
      stored: localStorage.getItem('ltools.share.device') || '',
      err: document.getElementById('nickErr').textContent,
      toast: document.getElementById('toast').textContent,
    }))()`);
    return state.hidden && state.device.includes(newNick) && state.stored === newNick ? state : null;
  }, 6000, 100);
  check(!!saved, '触摸点击「保存」成功同步并更新顶栏昵称', JSON.stringify(await evaluate(`({hidden:document.getElementById('nickModal').hidden,device:document.getElementById('device').textContent,stored:localStorage.getItem('ltools.share.device'),err:document.getElementById('nickErr').textContent})`)));

  // 关闭后再次触摸打开：回填新昵称；换一个后取消不落盘。
  await tap('#device');
  const reopened = await waitFor(() => evaluate(`!document.getElementById('nickModal').hidden`), 1200, 40);
  const reopenedValue = await evaluate(`document.getElementById('nickInput').value`);
  check(!!reopened && reopenedValue === newNick, '再次触摸打开弹层回填已保存的新昵称', reopenedValue);
  await tap('#nickSwap');
  const draft = await evaluate(`document.getElementById('nickInput').value`);
  check(!!draft && draft !== newNick, '再次打开后「换一个」仍可用', draft);
  await tap('#nickCancel');
  const cancelled = await waitFor(() => evaluate(`document.getElementById('nickModal').hidden`), 1200, 40);
  const afterCancel = await evaluate(`({stored:localStorage.getItem('ltools.share.device')||'', toast:document.getElementById('toast').textContent, device:document.getElementById('device').textContent})`);
  check(!!cancelled && afterCancel.stored === newNick && afterCancel.device.includes(newNick)
      && !afterCancel.device.includes(draft),
    '触摸「取消」关闭弹层并丢弃草稿、不改已保存昵称', JSON.stringify(afterCancel));

  // 320px 窄屏：弹层、输入框与按钮仍完整可点，无横向溢出。
  await setViewport(320, 640);
  await sleep(150);
  const narrow = await evaluate(`({vw:innerWidth, sw:document.documentElement.scrollWidth})`);
  check(narrow.vw === 320 && narrow.sw <= narrow.vw, '320px 窄屏无横向溢出', JSON.stringify(narrow));
  await tap('#device');
  const narrowOpen = await waitFor(() => evaluate(`!document.getElementById('nickModal').hidden`), 1200, 40);
  const narrowLayout = await evaluate(`(() => {
    const vw = innerWidth, vh = innerHeight;
    const modal = document.querySelector('#nickModal .modal').getBoundingClientRect();
    const input = document.getElementById('nickInput').getBoundingClientRect();
    const btns = ['nickSwap','nickCancel','nickSave'].map((id) => {
      const b = document.getElementById(id);
      const r = b.getBoundingClientRect();
      const hit = document.elementFromPoint(r.left + r.width / 2, r.top + r.height / 2);
      return { id, h: r.height, inside: r.left >= 0 && r.right <= vw + 0.5 && r.top >= 0 && r.bottom <= vh + 0.5,
        hitOk: !!hit && (hit === b || b.contains(hit)) };
    });
    return {
      modal: [modal.left, modal.top, modal.width, modal.height],
      input: [input.left, input.top, input.width, input.height],
      btns, vw, vh,
      font: parseFloat(getComputedStyle(document.getElementById('nickInput')).fontSize),
    };
  })()`);
  check(!!narrowOpen && narrowLayout.modal[0] >= 0 && narrowLayout.modal[1] >= 0
      && narrowLayout.modal[0] + narrowLayout.modal[2] <= narrowLayout.vw + 0.5
      && narrowLayout.modal[1] + narrowLayout.modal[3] <= narrowLayout.vh + 0.5
      && narrowLayout.input[2] > 0 && narrowLayout.font >= 16
      && narrowLayout.btns.every((b) => b.inside && b.hitOk && b.h >= 40),
    '320px 窄屏触摸打开弹层：输入框与按钮均完整可点、字号 ≥16px', JSON.stringify(narrowLayout));
  await tap('#nickCancel');
  await waitFor(() => evaluate(`document.getElementById('nickModal').hidden`), 1200, 40);

  // 触摸取消（系统手势 / 来电等）：touchcancel 不得误打开弹层。
  const cancelPoint = await evaluate(`(() => {
    const b = document.getElementById('device');
    const r = b.getBoundingClientRect();
    return { x: r.left + r.width / 2, y: r.top + r.height / 2 };
  })()`);
  await cdp.send('Input.dispatchTouchEvent', {
    type: 'touchStart',
    touchPoints: [{ x: cancelPoint.x, y: cancelPoint.y, id: 1, radiusX: 4, radiusY: 4, force: 1 }],
  });
  await sleep(35);
  await cdp.send('Input.dispatchTouchEvent', { type: 'touchCancel', touchPoints: [] });
  await sleep(220);
  check((await evaluate(`document.getElementById('nickModal').hidden`)) === true,
    'touchcancel 不打开昵称弹层');

  // 弹层内容上的真实触摸不误关闭；真实触摸遮罩（按下与抬起均在遮罩上）才关闭。
  await tap('#device');
  const openedForBackdrop = await waitFor(() => evaluate(`!document.getElementById('nickModal').hidden`), 1200, 40);
  const titlePoint = await evaluate(`(() => {
    const r = document.getElementById('nickTitle').getBoundingClientRect();
    return { x: r.left + r.width / 2, y: r.top + r.height / 2 };
  })()`);
  await touchAt(titlePoint.x, titlePoint.y);
  await sleep(120);
  check(!!openedForBackdrop && (await evaluate(`document.getElementById('nickModal').hidden`)) === false,
    '触摸弹层内部文字不会误关闭昵称弹层');
  const backdropPoint = await evaluate(`(() => {
    const m = document.getElementById('nickModal');
    const hit = document.elementFromPoint(4, 4);
    return { x: 4, y: 4, isBackdrop: hit === m };
  })()`);
  check(backdropPoint.isBackdrop, '320px 视口左上角命中昵称遮罩本身');
  await touchAt(backdropPoint.x, backdropPoint.y);
  const backdropClosed = await waitFor(() => evaluate(`document.getElementById('nickModal').hidden`), 1200, 40);
  const backdropToast = await evaluate(`document.getElementById('toast').textContent || ''`);
  check(!!backdropClosed && backdropToast.includes('已取消修改本端昵称'),
    '真实触摸遮罩按下并抬起可关闭昵称弹层并提示已取消', backdropToast);

  // 纯键盘：焦点在 #device 时 Enter 打开并聚焦输入框；Tab 移到「换一个」，Enter 触发，Esc 关闭。
  await evaluate(`document.getElementById('device').focus()`);
  await pressKey('Enter', 'Enter', 13, '\r');
  const kbOpened = await waitFor(() => evaluate(`!document.getElementById('nickModal').hidden`), 1000, 40);
  const kbOpenState = await evaluate(`({
    hidden: document.getElementById('nickModal').hidden,
    activeId: document.activeElement && document.activeElement.id,
  })`);
  check(!!kbOpened && kbOpenState.activeId === 'nickInput',
    '无触摸的键盘 Enter 可打开昵称弹层并聚焦输入框', JSON.stringify(kbOpenState));
  await pressKey('Tab', 'Tab', 9);
  const tabActive = await evaluate(`document.activeElement && document.activeElement.id`);
  check(tabActive === 'nickSwap', '昵称弹层内 Tab 可把焦点移到「换一个」', String(tabActive));
  const beforeKbSwap = await evaluate(`document.getElementById('nickInput').value`);
  await pressKey('Enter', 'Enter', 13, '\r');
  await sleep(100);
  const afterKbSwap = await evaluate(`({
    value: document.getElementById('nickInput').value,
    hidden: document.getElementById('nickModal').hidden,
  })`);
  check(afterKbSwap.value !== beforeKbSwap && afterKbSwap.hidden === false,
    '键盘 Enter 触发「换一个」且弹层保持打开', JSON.stringify(afterKbSwap));
  await pressKey('Escape', 'Escape', 27);
  const kbClosed = await waitFor(() => evaluate(`document.getElementById('nickModal').hidden`), 1000, 40);
  check(!!kbClosed, '键盘 Escape 关闭昵称弹层');

  // 无 touch 事件，仅鼠标 click：打开、弹层内不关闭、按下/抬起不同源不关闭、真实遮罩点击关闭。
  const mouseDevicePoint = await evaluate(`(() => {
    const b = document.getElementById('device');
    const r = b.getBoundingClientRect();
    return { x: r.left + r.width / 2, y: r.top + r.height / 2 };
  })()`);
  await mouseClickAt(mouseDevicePoint.x, mouseDevicePoint.y);
  const mouseOpened = await waitFor(() => evaluate(`!document.getElementById('nickModal').hidden`), 1000, 40);
  check(!!mouseOpened, '无 touch 事件、仅鼠标 click 可打开昵称弹层');
  await sleep(120);
  check((await evaluate(`document.getElementById('nickModal').hidden`)) === false,
    '鼠标 click 打开后弹层保持打开');
  const mouseTitlePoint = await evaluate(`(() => {
    const r = document.getElementById('nickTitle').getBoundingClientRect();
    return { x: r.left + r.width / 2, y: r.top + r.height / 2 };
  })()`);
  await mouseClickAt(mouseTitlePoint.x, mouseTitlePoint.y);
  check((await evaluate(`document.getElementById('nickModal').hidden`)) === false,
    '鼠标点击弹层内容不关闭昵称弹层');
  // 在弹层内容按下、移到遮罩抬起：按下与抬起不同源，不关闭。
  await cdp.send('Input.dispatchMouseEvent', {
    type: 'mouseMoved', x: mouseTitlePoint.x, y: mouseTitlePoint.y,
  });
  await cdp.send('Input.dispatchMouseEvent', {
    type: 'mousePressed', x: mouseTitlePoint.x, y: mouseTitlePoint.y,
    button: 'left', buttons: 1, clickCount: 1,
  });
  await cdp.send('Input.dispatchMouseEvent', {
    type: 'mouseReleased', x: 4, y: 4, button: 'left', buttons: 0, clickCount: 1,
  });
  await sleep(120);
  check((await evaluate(`document.getElementById('nickModal').hidden`)) === false,
    '遮罩关闭要求按下与抬起都在遮罩上：内容按下 / 遮罩抬起不关闭');
  const mouseBackdropPoint = await evaluate(`(() => {
    const m = document.getElementById('nickModal');
    const hit = document.elementFromPoint(4, 4);
    return { x: 4, y: 4, isBackdrop: hit === m };
  })()`);
  await mouseClickAt(mouseBackdropPoint.x, mouseBackdropPoint.y);
  const mouseClosed = await waitFor(() => evaluate(`document.getElementById('nickModal').hidden`), 1000, 40);
  check(!!mouseClosed && mouseBackdropPoint.isBackdrop,
    '真实鼠标在遮罩上按下并抬起可关闭昵称弹层');
} catch (err) {
  check(false, '移动端浏览器冒烟异常', err && err.stack ? String(err.stack) : String(err));
} finally {
  await cleanup();
}

const failed = results.filter((r) => !r.ok).length;
console.log(`MOBILE_SUMMARY|${results.length - failed}|${failed}`);
process.exit(failed === 0 ? 0 : 1);
