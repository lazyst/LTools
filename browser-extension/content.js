// LTools 网页代理：在页面里执行定位、点击、填写、取值。
// 通过 chrome.runtime.onMessage 接收 background 的命令；每个操作同步返回结果。

(function () {
  if (globalThis.__ltoolsContentInstalled) return;
  globalThis.__ltoolsContentInstalled = true;

  // 真实输入分两步：prepareType 记住元素，insertText 之后 notifyChange 补 change。
  // 不重新跑定位器：text= 这类定位器可能在输入后就不再匹配了。
  const typeTargets = new Map();
  let typeSeq = 0;

  document.addEventListener("contextmenu", (event) => {
    globalThis.__ltoolsContextTarget = event.target;
  }, true);

  function fail(code, message) {
    const e = new Error(message);
    e.code = code;
    throw e;
  }

  function withCode(code, message) {
    const e = new Error(message);
    e.code = code;
    return e;
  }

  function parseLocator(raw) {
    let text = (raw || "").trim();
    if (!text) fail("precondition", "选择器为空");
    if (text.length > 4096) fail("precondition", "选择器太长（最多 4096 个字符）");

    let index = 1;
    let explicitIndex = false;
    const nth = text.match(/\s*>>\s*nth\s*=\s*(\d+)\s*$/i);
    if (nth) {
      index = Number(nth[1]);
      explicitIndex = true;
      text = text.slice(0, nth.index).trim();
      if (!Number.isFinite(index) || index < 1) fail("precondition", "nth 必须从 1 开始");
      if (/\s*>>\s*nth\s*=\s*(\d+)\s*$/i.test(text)) fail("precondition", "一个定位器只能有一个 >> nth=N");
    }

    const m = text.match(/^(css|xpath|text~?|role|testid|label|placeholder)\s*=\s*([\s\S]*)$/i);
    if (m) {
      return { by: m[1].toLowerCase(), value: m[2], index, explicitIndex };
    }
    return { by: "css", value: text, index, explicitIndex };
  }

  function parseRole(value) {
    const m = (value || "").match(
      /^([a-z0-9_-]+)(?:\s*\[\s*name\s*(~?=)\s*"((?:[^"\\]|\\.)*)"\s*\])?\s*$/i);
    if (!m) fail("precondition", "role 写法应为 role=button[name=\"保存\"] 或 role=button[name~=\"保存\"]");
    return {
      role: m[1].toLowerCase(),
      name: m[3] === undefined ? null : normText(m[3].replace(/\\(.)/g, "$1")),
      contains: m[2] === "~=",
    };
  }

  function normText(value) {
    return String(value === undefined || value === null ? "" : value)
      .replace(/\s+/g, " ").trim();
  }

  function isVisible(el) {
    if (!el || !(el instanceof Element)) return false;
    const style = getComputedStyle(el);
    if (style.display === "none" || style.visibility === "hidden" || style.opacity === "0") return false;
    const rect = el.getBoundingClientRect();
    return rect.width > 0 && rect.height > 0;
  }

  function isDisabled(el) {
    return Boolean(el.disabled) || (el.getAttribute && el.getAttribute("aria-disabled") === "true");
  }

  function labelledByText(el) {
    const labelledBy = el.getAttribute && el.getAttribute("aria-labelledby");
    if (!labelledBy) return "";
    const parts = labelledBy.split(/\s+/)
      .map((id) => document.getElementById(id))
      .filter(Boolean)
      .map((node) => normText(node.innerText || node.textContent || ""))
      .filter(Boolean);
    return parts.length ? normText(parts.join(" ")) : "";
  }

  // 标准 <label for> / 包裹 label 关联；label 元素自己不再往上找 label。
  function associatedLabelTexts(el) {
    if (!el || el.tagName === "LABEL") return [];
    const texts = [];
    const add = (label) => {
      if (!label) return;
      const text = normText(label.innerText || label.textContent || "");
      if (text && !texts.includes(text)) texts.push(text);
    };
    if (el.labels && el.labels.length) {
      for (const label of Array.from(el.labels)) add(label);
    } else {
      const id = el.id || "";
      if (id) {
        for (const label of Array.from(document.querySelectorAll("label[for]"))) {
          if (label.getAttribute("for") === id) add(label);
        }
      }
      const wrapper = el.closest ? el.closest("label") : null;
      if (wrapper) add(wrapper);
    }
    return texts;
  }

  function labelTextFor(el) {
    const labels = associatedLabelTexts(el);
    if (labels.length) return normText(labels.join(" "));
    const aria = normText(el.getAttribute && el.getAttribute("aria-label"));
    if (aria) return aria;
    const labelled = labelledByText(el);
    if (labelled) return labelled;
    return "";
  }

  function accessibleName(el) {
    const aria = normText(el.getAttribute && el.getAttribute("aria-label"));
    if (aria) return aria;

    const labelled = labelledByText(el);
    if (labelled) return labelled;

    const label = labelTextFor(el);
    if (label) return label;

    const text = normText(el.innerText || el.textContent || "");
    if (text) return text;

    for (const attr of ["title", "alt", "value", "placeholder"]) {
      const v = el.getAttribute && el.getAttribute(attr);
      if (v && normText(v)) return normText(v);
    }
    return "";
  }

  function implicitRole(el) {
    // 显式 role 优先：组件库常用 <input role="combobox"> / <a role="button">，
    // 先看隐式标签会让 role= 定位不到它们。
    const explicit = el.getAttribute && el.getAttribute("role");
    if (explicit && explicit.trim()) return explicit.trim().toLowerCase();

    const tag = el.tagName ? el.tagName.toLowerCase() : "";
    if (tag === "button") return "button";
    if (tag === "a" && el.hasAttribute("href")) return "link";
    if (tag === "textarea") return "textbox";
    if (tag === "select") return el.multiple ? "listbox" : "combobox";
    if (tag === "img") return "img";
    if (/^h[1-6]$/.test(tag)) return "heading";
    if (tag === "input") {
      const type = (el.getAttribute("type") || "text").toLowerCase();
      if (type === "checkbox") return "checkbox";
      if (type === "radio") return "radio";
      if (type === "button" || type === "submit" || type === "reset") return "button";
      if (type === "search") return "searchbox";
      return "textbox";
    }
    return el.getAttribute("role") || "";
  }

  function findAll(locator, options) {
    const { by, value } = locator;
    const includeHidden = Boolean(options && options.includeHidden);

    if (by === "css") {
      return Array.from(document.querySelectorAll(value));
    }

    if (by === "xpath") {
      const result = document.evaluate(value, document, null,
        XPathResult.ORDERED_NODE_SNAPSHOT_TYPE, null);
      const out = [];
      for (let i = 0; i < result.snapshotLength; i++) {
        const node = result.snapshotItem(i);
        if (node instanceof Element) out.push(node);
      }
      return out;
    }

    if (by === "text" || by === "text~") {
      const contains = by === "text~";
      const wanted = value;
      const all = Array.from(document.querySelectorAll("body *"));
      const matched = [];
      for (let i = all.length - 1; i >= 0; i--) {
        const el = all[i];
        const tag = el.tagName.toLowerCase();
        if (tag === "script" || tag === "style" || tag === "noscript") continue;
        if (!includeHidden && !isVisible(el)) continue;
        const text = (el.innerText || "").trim();
        if (!text) continue;
        if (contains ? text.includes(wanted) : text === wanted) {
          if (!matched.some((child) => el !== child && el.contains(child))) {
            matched.push(el);
          }
        }
      }
      matched.reverse();
      return matched;
    }

    if (by === "role") {
      const { role, name, contains } = parseRole(value);
      let candidates = Array.from(document.querySelectorAll("*"))
        .filter((el) => implicitRole(el) === role);
      if (!includeHidden) candidates = candidates.filter(isVisible);
      if (name === null) return candidates;
      return candidates.filter((el) => {
        const actual = accessibleName(el);
        return contains ? actual.includes(name) : actual === name;
      });
    }

    if (by === "testid") {
      return Array.from(document.querySelectorAll(
        '[data-testid="' + cssEscape(value) + '"], [data-test="' + cssEscape(value) + '"], [data-qa="' + cssEscape(value) + '"]'
      ));
    }

    if (by === "label") {
      const wanted = normText(value);
      return Array.from(document.querySelectorAll(
        "input,select,textarea,button,meter,output,progress,[aria-label],[aria-labelledby],[placeholder]"
      )).filter((el) => {
        const label = labelTextFor(el);
        if (label) return label === wanted;
        return normText(el.getAttribute("placeholder")) === wanted;
      });
    }

    if (by === "placeholder") {
      const wanted = normText(value);
      return Array.from(document.querySelectorAll("[placeholder]"))
        .filter((el) => normText(el.getAttribute("placeholder")) === wanted);
    }

    fail("precondition", "未知定位方式：" + by);
  }

  function cssEscape(value) {
    if (globalThis.CSS && CSS.escape) return CSS.escape(value);
    return String(value).replace(/["\\]/g, "\\$&");
  }

  // "Ctrl+Shift+A" / "Enter" → { key, ctrl, alt, shift, meta }
  function parseKey(raw) {
    const text = String(raw || "").trim();
    if (!text) fail("precondition", "按键为空");

    const parts = text.split("+").map((part) => part.trim()).filter(Boolean);
    if (!parts.length) fail("precondition", "按键为空");
    const key = parts[parts.length - 1];
    const modifiers = parts.slice(0, -1).map((part) => part.toLowerCase());
    const known = new Set(["ctrl", "control", "shift", "alt", "meta", "win"]);
    for (const modifier of modifiers) {
      if (!known.has(modifier)) fail("precondition", "不认识的修饰键：" + modifier);
    }

    return {
      key,
      ctrl: modifiers.includes("ctrl") || modifiers.includes("control"),
      shift: modifiers.includes("shift"),
      alt: modifiers.includes("alt"),
      meta: modifiers.includes("meta") || modifiers.includes("win"),
    };
  }

  function keyInfo(parsed) {
    const key = parsed.key;
    const named = {
      Enter: { code: "Enter", keyCode: 13 },
      Tab: { code: "Tab", keyCode: 9 },
      Escape: { code: "Escape", keyCode: 27 },
      Esc: { code: "Escape", keyCode: 27 },
      Backspace: { code: "Backspace", keyCode: 8 },
      Delete: { code: "Delete", keyCode: 46 },
      Space: { code: "Space", keyCode: 32 },
      ArrowUp: { code: "ArrowUp", keyCode: 38 },
      ArrowDown: { code: "ArrowDown", keyCode: 40 },
      ArrowLeft: { code: "ArrowLeft", keyCode: 37 },
      ArrowRight: { code: "ArrowRight", keyCode: 39 },
      Home: { code: "Home", keyCode: 36 },
      End: { code: "End", keyCode: 35 },
      PageUp: { code: "PageUp", keyCode: 33 },
      PageDown: { code: "PageDown", keyCode: 34 },
    };

    if (named[key]) return { key: key === "Esc" ? "Escape" : (key === "Space" ? " " : key), ...named[key] };
    if (/^F([1-9]|1[0-2])$/i.test(key)) {
      return { key: key.toUpperCase(), code: key.toUpperCase(), keyCode: 111 + Number(key.slice(1)) };
    }
    if (key.length === 1) {
      const upper = key.toUpperCase();
      const code = /^[a-z]$/i.test(key)
        ? "Key" + upper
        : (/^[0-9]$/.test(key) ? "Digit" + key : key);
      return { key, code, keyCode: upper.charCodeAt(0) };
    }
    return fail("precondition", "不认识的按键：" + key);
  }

  // KeyboardEventInit 不认 keyCode / which：老代码靠它们判断 Enter 时会拿到 0。
  function makeKeyEvent(type, init) {
    const event = new KeyboardEvent(type, init);
    for (const prop of ["keyCode", "which"]) {
      try {
        Object.defineProperty(event, prop, { configurable: true, get: () => init[prop] });
      } catch { /* 只读属性 */ }
    }
    return event;
  }

  function focusableNext(el, backwards) {
    const scope = document;
    const nodes = Array.from(scope.querySelectorAll(
      'a[href], button, input, select, textarea, [tabindex]:not([tabindex="-1"])'
    )).filter((node) => !node.disabled && isVisible(node));
    if (!nodes.length) return null;
    // 焦点在 body / documentElement 时 Tab 应该进第一个（Shift+Tab 进最后一个）。
    if (!el || el === document.body || el === document.documentElement) {
      return nodes[backwards ? nodes.length - 1 : 0];
    }
    const index = nodes.indexOf(el);
    if (index < 0) return nodes[backwards ? nodes.length - 1 : 0];
    const next = (index + (backwards ? nodes.length - 1 : 1)) % nodes.length;
    return nodes[next];
  }

  function describe(el, count, index) {
    const rect = el.getBoundingClientRect();
    return {
      found: true,
      count,
      index,
      tag: el.tagName ? el.tagName.toLowerCase() : "",
      id: el.id || "",
      className: typeof el.className === "string" ? el.className : "",
      text: (el.innerText || el.textContent || "").slice(0, 500),
      value: el.value !== undefined ? String(el.value)
        : (el.isContentEditable ? String(el.textContent || "") : ""),
      checked: el.checked === undefined ? null : Boolean(el.checked),
      disabled: Boolean(el.disabled) || el.getAttribute("aria-disabled") === "true",
      visible: isVisible(el),
      rect: {
        x: Math.round(rect.x),
        y: Math.round(rect.y),
        width: Math.round(rect.width),
        height: Math.round(rect.height),
      },
    };
  }

  function wantedIndex(locator, total) {
    const wanted = Number(locator.index || 1);
    if (!Number.isFinite(wanted) || wanted < 1) fail("precondition", "index 必须从 1 开始");
    if (wanted > total) fail("notfound", "只找到 " + total + " 个元素，取不到第 " + wanted + " 个");
    return wanted;
  }

  // 「可操作」= 可见、未禁用、未被遮挡；遮挡检查只在元素中心点在视口内时有效。
  function obstructionOf(el) {
    const rect = el.getBoundingClientRect();
    const x = rect.left + rect.width / 2;
    const y = rect.top + rect.height / 2;
    if (!(x >= 0 && y >= 0 && x <= innerWidth && y <= innerHeight)) {
      return { checked: false, hit: null };
    }
    const hit = document.elementFromPoint(x, y);
    if (hit && hit !== el && !el.contains(hit) && !hit.contains(el)) {
      return { checked: true, hit };
    }
    return { checked: true, hit: null };
  }

  function candidateState(el, options) {
    const visible = isVisible(el);
    const disabled = !(options && options.allowDisabled) && isDisabled(el);
    let obscured = null;
    if (visible) {
      const obs = obstructionOf(el);
      if (obs.hit) obscured = obs.hit;
    }
    return { visible, disabled, obscured, actionable: visible && !disabled && !obscured };
  }

  function describeCandidates(all, options) {
    const parts = all.map((el, i) => {
      const state = candidateState(el, options);
      const reasons = [];
      if (!state.visible) reasons.push("不可见");
      if (state.disabled) reasons.push("被禁用");
      if (state.obscured) {
        reasons.push("被遮挡（" + String(state.obscured.tagName || "").toLowerCase() + "）");
      }
      return "第 " + (i + 1) + " 个：" + (reasons.length ? reasons.join("、") : "可操作");
    });
    return "匹配到 " + all.length + " 个元素，但没有一个可操作：" + parts.join("；");
  }

  function isExplicitIndex(locator, indexOverride) {
    return Boolean((indexOverride !== undefined && indexOverride !== null && Number(indexOverride) > 0) ||
                   locator.explicitIndex);
  }

  function chosenIndex(locator, all, indexOverride, options) {
    const override = indexOverride !== undefined && indexOverride !== null && Number(indexOverride) > 0
      ? Number(indexOverride) : 0;
    const wanted = override > 0 ? override : Number(locator.index || 1);
    if (override > 0 || locator.explicitIndex) {
      if (!Number.isFinite(wanted) || wanted < 1) fail("precondition", "index 必须从 1 开始");
      if (wanted > all.length) fail("notfound", "只找到 " + all.length + " 个元素，取不到第 " + wanted + " 个");
      return wanted;
    }

    // 单个元素保持旧行为（由具体操作报不可见 / 禁用）；多匹配时优先可见可操作候选。
    if (all.length <= 1) return 1;
    for (let i = 0; i < all.length; i++) {
      if (candidateState(all[i], options).actionable) return i + 1;
    }
    fail("notfound", describeCandidates(all, options));
  }

  function pick(locator, index, options) {
    const all = findAll(locator);
    if (!all.length) fail("notfound", "没有找到元素：" + locator.by + "=" + locator.value);
    const chosen = chosenIndex(locator, all, index, options);
    return { el: all[chosen - 1], count: all.length, index: chosen };
  }

  function find(params) {
    const locator = parseLocator(params.locator);
    if (params.index) {
      locator.index = Number(params.index);
      locator.explicitIndex = true;
    }
    const all = findAll(locator);

    if (!all.length) {
      return { found: false, count: 0, index: 0 };
    }

    if (params.strict === true && all.length > 1) {
      fail("precondition", "选择器匹配了 " + all.length + " 个元素，要求唯一");
    }

    let index;
    if (isExplicitIndex(locator, 0)) {
      index = wantedIndex(locator, all.length);
    } else if (all.length > 1) {
      const actionable = all.findIndex((el) => candidateState(el).actionable);
      index = actionable >= 0 ? actionable + 1 : wantedIndex(locator, all.length);
    } else {
      index = wantedIndex(locator, all.length);
    }
    const result = describe(all[index - 1], all.length, index);
    if (all.length > 1 && !candidateState(all[index - 1]).actionable) {
      result.reason = describeCandidates(all);
    }
    return result;
  }

  function click(params) {
    const locator = parseLocator(params.locator);
    const picked = pick(locator);
    const el = picked.el;
    if (el.disabled || el.getAttribute("aria-disabled") === "true") {
      fail("notfound", "元素被禁用，不能点击");
    }
    if (!isVisible(el)) fail("notfound", "元素不可见，不能点击");

    el.scrollIntoView({ block: "center", inline: "center" });
    const rect = el.getBoundingClientRect();
    const x = rect.left + rect.width / 2;
    const y = rect.top + rect.height / 2;
    // 视口内的点做遮挡检查；元素在视口外（滚动失败）时 elementFromPoint 返回 null，不据此误判。
    const hit = x >= 0 && y >= 0 && x <= innerWidth && y <= innerHeight
      ? document.elementFromPoint(x, y)
      : null;
    if (hit && hit !== el && !el.contains(hit) && !hit.contains(el)) {
      fail("notfound", "元素被其他元素遮挡，不能点击：" + (hit.tagName || "").toLowerCase());
    }

    // 只派发 click 会让监听 pointer/mouse down/up 的菜单、画布、拖拽控件无反应。
    // 这里补齐原生点击序列（不重复派发 click，交给 el.click()）。
    const init = {
      bubbles: true,
      cancelable: true,
      composed: true,
      view: window,
      clientX: x,
      clientY: y,
      button: 0,
    };
    const pointer = (type) => {
      try { el.dispatchEvent(new PointerEvent(type, { ...init, pointerId: 1, pointerType: "mouse", isPrimary: true })); }
      catch { /* 老浏览器没有 PointerEvent */ }
    };
    pointer("pointerdown");
    el.dispatchEvent(new MouseEvent("mousedown", init));
    pointer("pointerup");
    el.dispatchEvent(new MouseEvent("mouseup", init));
    el.click();
    return describe(el, picked.count, picked.index);
  }

  function type(params) {
    const locator = parseLocator(params.locator);
    const picked = pick(locator);
    const el = picked.el;
    const text = params.text === undefined || params.text === null ? "" : String(params.text);
    const clearFirst = params.clearFirst !== false;

    el.scrollIntoView({ block: "center", inline: "center" });
    el.focus();

    if (el instanceof HTMLSelectElement) {
      fail("precondition", "下拉框请用 browser 的 select 操作，不要用 type 操作");
    }
    if (el instanceof HTMLInputElement && (el.type || "").toLowerCase() === "file") {
      fail("precondition", "文件输入框请用 browser 的 upload 操作");
    }

    if (el instanceof HTMLInputElement || el instanceof HTMLTextAreaElement) {
      const proto = el instanceof HTMLTextAreaElement
        ? HTMLTextAreaElement.prototype
        : HTMLInputElement.prototype;
      const setter = Object.getOwnPropertyDescriptor(proto, "value")?.set;
      const next = clearFirst ? text : (el.value || "") + text;
      if (setter) setter.call(el, next);
      else el.value = next;
    } else if (el.isContentEditable) {
      if (clearFirst) el.textContent = "";
      document.execCommand("insertText", false, text);
    } else {
      const next = clearFirst ? text : (el.textContent || "") + text;
      el.textContent = next;
    }

    el.dispatchEvent(new Event("input", { bubbles: true }));
    el.dispatchEvent(new Event("change", { bubbles: true }));
    return describe(el, picked.count, picked.index);
  }

  function press(params) {
    const parsed = parseKey(params.key);
    const info = keyInfo(parsed);

    let el;
    if (params.locator) {
      el = pick(parseLocator(params.locator)).el;
      if (el.focus) el.focus();
    } else {
      el = document.activeElement || document.body;
    }

    const init = {
      bubbles: true,
      cancelable: true,
      key: info.key,
      code: info.code,
      keyCode: info.keyCode,
      which: info.keyCode,
      ctrlKey: parsed.ctrl,
      shiftKey: parsed.shift,
      altKey: parsed.alt,
      metaKey: parsed.meta,
    };

    const down = makeKeyEvent("keydown", init);
    el.dispatchEvent(down);

    const printable = info.key.length === 1 && !parsed.ctrl && !parsed.meta && !parsed.alt;
    if (printable) el.dispatchEvent(makeKeyEvent("keypress", init));

    if (!down.defaultPrevented) {
      const active = el;
      const isField = active instanceof HTMLInputElement || active instanceof HTMLTextAreaElement;
      const lower = info.key.toLowerCase();

      if ((parsed.ctrl || parsed.meta) && lower === "a" && isField) {
        active.select();
      } else if (info.key === "Tab") {
        const next = focusableNext(active, parsed.shift);
        if (next) next.focus();
      } else if (info.key === "Escape") {
        if (active.blur) active.blur();
      } else if (info.key === "Enter" && isField && active.form) {
        active.form.requestSubmit();
      }
    }

    el.dispatchEvent(makeKeyEvent("keyup", init));
    return {
      key: info.key,
      tag: el.tagName ? el.tagName.toLowerCase() : "",
      active: document.activeElement === el,
      defaultPrevented: down.defaultPrevented,
    };
  }

  function hover(params) {
    const picked = pick(parseLocator(params.locator), undefined, { allowDisabled: true });
    const el = picked.el;
    el.scrollIntoView({ block: "center", inline: "center" });
    const init = { bubbles: false, cancelable: true, view: window };
    el.dispatchEvent(new MouseEvent("mouseover", { ...init, bubbles: true }));
    el.dispatchEvent(new MouseEvent("mouseenter", init));
    el.dispatchEvent(new MouseEvent("mousemove", { ...init, bubbles: true }));
    return describe(el, picked.count, picked.index);
  }

  // ── 真实输入（CDP）用的页面代理 ────────────────────────────────
  // 只负责「滚动到视口内 + 给出坐标 / 焦点 / 按键描述」；鼠标键盘事件由 background 用调试协议发。

  function rectOf(params) {
    const picked = pick(parseLocator(params.locator), undefined,
      { allowDisabled: params.allowDisabled === true });
    const el = picked.el;
    // 悬停不需要元素可点击：禁用按钮也应该能 hover 出提示。
    if (params.allowDisabled !== true &&
        (el.disabled || el.getAttribute("aria-disabled") === "true")) {
      fail("notfound", "元素被禁用，不能点击");
    }
    if (!isVisible(el)) fail("notfound", "元素不可见，不能点击");

    // instant：CSS 的 scroll-behavior:smooth 会让 getBoundingClientRect 取到滚动中途的位置。
    el.scrollIntoView({ block: "center", inline: "center", behavior: "instant" });
    const rect = el.getBoundingClientRect();
    const x = rect.left + rect.width / 2;
    const y = rect.top + rect.height / 2;

    if (!(rect.width > 0 && rect.height > 0)) fail("notfound", "元素尺寸为 0，不能点击");
    if (x < 0 || y < 0 || x > innerWidth || y > innerHeight) {
      fail("notfound", "元素滚动后仍在视口外，不能发送真实鼠标事件");
    }

    const hit = document.elementFromPoint(x, y);
    // 调试协议把事件发给实际命中的元素；命中祖先前，事件不会向下传到目标。
    if (hit && hit !== el && !el.contains(hit)) {
      fail("notfound", "元素被其他元素遮挡，不能点击：" + (hit.tagName || "").toLowerCase());
    }

    const result = describe(el, picked.count, picked.index);
    result.x = Math.round(x);
    result.y = Math.round(y);
    result.inputType = el instanceof HTMLInputElement ? (el.type || "").toLowerCase() : "";
    result.rect = {
      x: Math.round(rect.left),
      y: Math.round(rect.top),
      width: Math.round(rect.width),
      height: Math.round(rect.height),
    };
    return result;
  }

  function prepareType(params) {
    const picked = pick(parseLocator(params.locator));
    const el = picked.el;
    if (el instanceof HTMLSelectElement) {
      fail("precondition", "下拉框请用 browser 的 select 操作，不要用 type 操作");
    }
    if (el instanceof HTMLInputElement && (el.type || "").toLowerCase() === "file") {
      fail("precondition", "文件输入框请用 browser 的 upload 操作");
    }
    if (!isVisible(el)) fail("notfound", "元素不可见，不能输入");

    el.scrollIntoView({ block: "center", inline: "center", behavior: "instant" });
    if (el.focus) el.focus();

    const clearFirst = params.clearFirst !== false;
    // clearFirst 由 background 发 Ctrl+A 全选（number 等不支持 select 的输入框也成立）；
    // 页面里只负责把光标放到末尾，供「追加」使用。
    if (!clearFirst) {
      if (el instanceof HTMLInputElement || el instanceof HTMLTextAreaElement) {
        const end = (el.value || "").length;
        try { el.setSelectionRange(end, end); } catch { /* 有些 input 类型不支持选区 */ }
      } else {
        const selection = window.getSelection();
        if (selection) {
          const range = document.createRange();
          range.selectNodeContents(el);
          range.collapse(false);
          selection.removeAllRanges();
          selection.addRange(range);
        }
      }
    }

    const inputType = el instanceof HTMLInputElement ? (el.type || "text").toLowerCase() : "";
    const textInput = !(el instanceof HTMLInputElement) ||
      ["text", "search", "email", "url", "tel", "password", "number"].includes(inputType);

    const token = "t" + (++typeSeq);
    // 只留最近几十个，防止步骤失败后 Map 一直涨。
    if (typeTargets.size > 50) typeTargets.delete(typeTargets.keys().next().value);
    typeTargets.set(token, { el, count: picked.count, index: picked.index });

    return {
      found: true,
      count: picked.count,
      index: picked.index,
      tag: el.tagName ? el.tagName.toLowerCase() : "",
      value: el.value !== undefined ? String(el.value) : String(el.textContent || ""),
      editable: el.isContentEditable || el instanceof HTMLInputElement ||
        el instanceof HTMLTextAreaElement,
      textInput,
      token,
    };
  }

  function keyspec(params) {
    const parsed = parseKey(params.key);
    const info = keyInfo(parsed);
    // Shift+字母要按大写上报 / 输入；数字符号（Shift+1 = !）交给页面自己的键盘布局。
    const key = parsed.shift && /^[a-z]$/i.test(info.key) ? info.key.toUpperCase() : info.key;
    return {
      key,
      code: info.code,
      keyCode: info.keyCode,
      ctrl: parsed.ctrl,
      shift: parsed.shift,
      alt: parsed.alt,
      meta: parsed.meta,
      printable: info.key.length === 1 && !parsed.ctrl && !parsed.meta && !parsed.alt,
    };
  }

  // CDP 的 Input.insertText 会派发 input，但不会派发 change；补一个，保持和 browser 的 type 操作一致。
  function notifyChange(params) {
    let target = params.token ? typeTargets.get(params.token) : null;
    if (target) typeTargets.delete(params.token);

    if (!target) {
      const picked = pick(parseLocator(params.locator));
      target = { el: picked.el, count: picked.count, index: picked.index };
    }

    target.el.dispatchEvent(new Event("change", { bubbles: true }));
    return describe(target.el, target.count, target.index);
  }

  function select(params) {
    const picked = pick(parseLocator(params.locator));
    const el = picked.el;
    if (!(el instanceof HTMLSelectElement)) fail("precondition", "元素不是 <select>");

    const wanted = String(params.value === undefined || params.value === null ? "" : params.value);
    if (!wanted) fail("precondition", "要选的值为空");

    const options = Array.from(el.options);
    const option =
      options.find((item) => item.value === wanted) ||
      options.find((item) => (item.text || "").trim() === wanted) ||
      options.find((item) => (item.text || "").trim().includes(wanted));

    if (!option) fail("notfound", "下拉里没有：" + wanted);
    // 多选下拉不能直接写 value：那会清掉其它已选项。
    if (el.multiple) option.selected = true;
    else el.value = option.value;
    el.dispatchEvent(new Event("input", { bubbles: true }));
    el.dispatchEvent(new Event("change", { bubbles: true }));

    return {
      found: true,
      count: picked.count,
      value: option.value,
      text: (option.text || "").trim(),
      index: option.index,
    };
  }

  function check(params) {
    const picked = pick(parseLocator(params.locator));
    const el = picked.el;
    const type = (el.type || "").toLowerCase();
    if (type !== "checkbox" && type !== "radio") fail("precondition", "元素不是复选框 / 单选按钮");

    const wanted = params.checked !== false;
    if (el.checked !== wanted) el.click();
    if (el.checked !== wanted) {
      el.checked = wanted;
      el.dispatchEvent(new Event("input", { bubbles: true }));
      el.dispatchEvent(new Event("change", { bubbles: true }));
    }

    return {
      found: true,
      count: picked.count,
      checked: Boolean(el.checked),
      tag: el.tagName.toLowerCase(),
      text: (el.getAttribute("aria-label") || el.value || "").trim(),
    };
  }

  function focusElement(params) {
    const picked = pick(parseLocator(params.locator));
    const el = picked.el;
    if (el.focus) el.focus();
    return {
      found: true,
      count: picked.count,
      focused: document.activeElement === el,
      tag: el.tagName.toLowerCase(),
    };
  }

  function scroll(params) {
    const to = (params.to || "center").toLowerCase();
    if (params.locator) {
      const picked = pick(parseLocator(params.locator));
      const block = to === "top" ? "start" : (to === "bottom" ? "end" : "center");
      picked.el.scrollIntoView({ block, inline: "nearest" });
      return {
        scrolled: true,
        count: picked.count,
        tag: picked.el.tagName.toLowerCase(),
        x: window.scrollX,
        y: window.scrollY,
      };
    }

    const top = to === "bottom"
      ? Math.max(document.body.scrollHeight, document.documentElement.scrollHeight)
      : 0;
    window.scrollTo({ top, left: 0, behavior: "instant" });
    return { scrolled: true, count: 0, x: window.scrollX, y: window.scrollY };
  }

  function getHtml(params) {
    const limit = Number(params.maxChars) > 0 ? Math.min(Number(params.maxChars), 4 * 1024 * 1024) : 200000;
    let el = document.documentElement;
    let count = 1;
    if (params.locator) {
      const picked = pick(parseLocator(params.locator));
      el = picked.el;
      count = picked.count;
    }

    const raw = params.outer === true ? el.outerHTML : el.innerHTML;
    const html = String(raw || "");
    const truncated = html.length > limit;
    return {
      found: true,
      count,
      tag: el.tagName ? el.tagName.toLowerCase() : "",
      html: truncated ? html.slice(0, limit) : html,
      length: html.length,
      truncated,
    };
  }

  function cssValue(value) {
    return String(value).replace(/["\\]/g, "\\$&");
  }

  function stableText(el) {
    const text = (el.innerText || el.textContent || "").trim().replace(/\s+/g, " ");
    if (text.length < 2 || text.length > 40) return "";
    if (/^\d+$/.test(text)) return "";
    return text;
  }

  // 易变 id 启发式：React useId（:r1:）、MUI（mui-123）、Radix、Headless UI、
  // 长十六进制 / 长数字后缀这些刷新或重渲染就会变的，不生成 id 候选。
  function looksVolatileId(id) {
    const value = String(id || "");
    if (!value || value.length > 80) return true;
    if (/^\d/.test(value)) return true;
    if (/[:«»]/.test(value)) return true;
    if (value.startsWith(":")) return true;
    if (/^radix-/i.test(value) || /^mui[-_]?\d/i.test(value) || /^mui-/i.test(value)) return true;
    if (/^headlessui-/i.test(value) || /^react-select-/i.test(value) || /^downshift-/i.test(value)) return true;
    if (/^(el|rc|ant|j_idt)[-_]?\d+/i.test(value)) return true;
    if (/^(ember|ext-gen)\d+/i.test(value)) return true;
    if (/[0-9a-f]{16,}/i.test(value)) return true;
    if (/[-_]\d{4,}$/.test(value) || /\d{6,}$/.test(value)) return true;
    return false;
  }

  function isStableId(id) {
    return Boolean(id) && !looksVolatileId(id);
  }

  function cssIdSelector(id) {
    return "#" + (globalThis.CSS && CSS.escape ? CSS.escape(id) : cssValue(id));
  }

  function escapeRoleName(value) {
    return String(value).replace(/\\/g, "\\\\").replace(/"/g, '\\"');
  }

  function shortCssFor(el) {
    const tag = el.tagName ? el.tagName.toLowerCase() : "";
    for (const attr of ["name", "aria-label"]) {
      const value = el.getAttribute(attr);
      if (value && value.trim() && value.length <= 80) {
        return "css=" + tag + "[" + attr + '="' + cssValue(value) + '"]';
      }
    }
    return "css=" + cssPath(el);
  }

  // 拾取器与探针共用：同一个元素的多套候选，按稳定程度排序（role / testid / label /
  // placeholder / text / 短 CSS / id），过滤易变 id，每个候选带当前页匹配数。
  function candidateLocators(el, options) {
    const withMatches = !(options && options.matches === false);
    const out = [];
    const seen = new Set();
    const push = (kind, locator) => {
      if (!locator || seen.has(locator)) return;
      seen.add(locator);
      out.push({ kind, locator });
    };

    const tag = el.tagName ? el.tagName.toLowerCase() : "";
    const role = implicitRole(el);
    const name = accessibleName(el);
    if (role && name) {
      push("role", "role=" + role + '[name="' + escapeRoleName(name) + '"]');
    } else if (role && role !== "generic" && role !== "presentation" && role !== "none") {
      push("role", "role=" + role);
    }

    for (const attr of ["data-testid", "data-test", "data-qa"]) {
      const value = el.getAttribute(attr);
      if (value) {
        push("testid", "testid=" + value);
        break;
      }
    }

    const label = labelTextFor(el);
    if (label && label.length <= 120 && !/>>\s*nth\s*=/i.test(label)) {
      push("label", "label=" + label);
    }

    const placeholder = normText(el.getAttribute("placeholder"));
    if (placeholder && !/>>\s*nth\s*=/i.test(placeholder)) {
      push("placeholder", "placeholder=" + placeholder);
    }

    const text = stableText(el);
    if (text && !/>>\s*nth\s*=/i.test(text) && /^(a|button|label|span|li|td|th|div)$/.test(tag)) {
      push("text", "text=" + text);
    }

    push("css", shortCssFor(el));

    const id = el.id || "";
    if (isStableId(id)) push("id", "css=" + cssIdSelector(id));

    if (withMatches) {
      for (const item of out) item.matches = countLocator(item.locator);
    }
    return out;
  }

  function selectorFor(el) {
    const candidates = candidateLocators(el, { matches: false });
    return candidates.length ? candidates[0].locator : "css=" + cssPath(el);
  }

  function cssAttr(value) {
    return String(value).replace(/\\/g, "\\\\").replace(/'/g, "\\'");
  }

  // 纯 CSS 选择器：给 popup 的「复制 CSS」和开发者工具用，不带 LTools 的 css= / text= 前缀。
  function cssSelectorFor(el) {
    const tag = el.tagName ? el.tagName.toLowerCase() : "";
    const id = el.id || "";
    if (isStableId(id)) return cssIdSelector(id);

    for (const attr of ["data-testid", "data-test", "data-qa", "name", "aria-label", "placeholder"]) {
      const value = el.getAttribute(attr);
      if (value && value.length <= 120) {
        return tag + "[" + attr + "='" + cssAttr(value) + "']";
      }
    }

    const parts = [];
    let node = el;
    while (node && node.nodeType === 1 && parts.length < 6) {
      const name = node.tagName.toLowerCase();
      if (isStableId(node.id)) {
        parts.unshift(cssIdSelector(node.id));
        break;
      }
      let part = name;
      const parent = node.parentElement;
      if (parent) {
        const same = Array.from(parent.children).filter((child) => child.tagName === node.tagName);
        if (same.length > 1) part += ":nth-of-type(" + (same.indexOf(node) + 1) + ")";
      }
      parts.unshift(part);
      node = parent;
    }
    return parts.join(" > ");
  }

  function uploadFiles(params) {
    const picked = pick(parseLocator(params.locator));
    const el = picked.el;
    if (!(el instanceof HTMLInputElement) || (el.type || "").toLowerCase() !== "file") {
      fail("precondition", "元素不是文件输入框");
    }

    const files = Array.isArray(params.files) ? params.files : [];
    if (!files.length) fail("precondition", "没有要上传的文件");

    const transfer = new DataTransfer();
    for (const file of files) {
      const binary = atob(file.data || "");
      const bytes = new Uint8Array(binary.length);
      for (let i = 0; i < binary.length; i++) bytes[i] = binary.charCodeAt(i);
      transfer.items.add(new File([bytes], file.name || "file", {
        type: file.type || "application/octet-stream",
      }));
    }

    try {
      el.files = transfer.files;
    } catch (e) {
      fail("precondition", "浏览器拒绝写入文件输入框：" + (e && e.message ? e.message : e));
    }
    el.dispatchEvent(new Event("input", { bubbles: true }));
    el.dispatchEvent(new Event("change", { bubbles: true }));

    return {
      found: true,
      count: files.length,
      names: files.map((file) => file.name || ""),
      totalBytes: files.reduce((sum, file) => sum + (file.size || 0), 0),
    };
  }

  // 分片上传：Native Messaging 的 host→扩展方向单帧只有 1 MB，
  // 大文件必须由 LTools 分片发、这里按 uploadId 攒起来，最后一次性构造 File。
  const uploads = new Map();

  function pruneUploads() {
    const cutoff = Date.now() - 5 * 60 * 1000;
    for (const [id, state] of uploads) {
      if (state.at < cutoff) uploads.delete(id);
    }
  }

  function uploadBegin(params) {
    pruneUploads();
    const uploadId = String(params.uploadId || "").trim();
    if (!uploadId) fail("precondition", "上传会话 id 为空");
    const locator = parseLocator(params.locator);
    const picked = pick(locator);
    if (!(picked.el instanceof HTMLInputElement) || (picked.el.type || "").toLowerCase() !== "file") {
      fail("precondition", "元素不是文件输入框");
    }
    const files = Array.isArray(params.files) ? params.files : [];
    if (!files.length) fail("precondition", "没有要上传的文件");

    uploads.set(uploadId, {
      locator,
      files: files.map((file) => ({
        name: String(file.name || "file"),
        type: String(file.type || "application/octet-stream"),
        size: Number(file.size) || 0,
      })),
      chunks: files.map(() => []),
      received: files.map(() => 0),
      at: Date.now(),
    });
    return { uploadId, count: files.length };
  }

  function uploadChunk(params) {
    const state = uploads.get(String(params.uploadId || ""));
    if (!state) fail("precondition", "上传会话已失效，请重新开始");
    const index = Number(params.index);
    if (!Number.isInteger(index) || index < 0 || index >= state.files.length) {
      fail("precondition", "上传文件序号不合法：" + params.index);
    }
    const binary = atob(String(params.data || ""));
    const bytes = new Uint8Array(binary.length);
    for (let i = 0; i < binary.length; i++) bytes[i] = binary.charCodeAt(i);
    state.chunks[index].push(bytes);
    state.received[index] += bytes.length;
    state.at = Date.now();
    return { index, received: state.received[index] };
  }

  function uploadEnd(params) {
    const uploadId = String(params.uploadId || "");
    const state = uploads.get(uploadId);
    if (!state) fail("precondition", "上传会话已失效，请重新开始");
    uploads.delete(uploadId);

    const picked = pick(state.locator);
    const el = picked.el;
    if (!(el instanceof HTMLInputElement) || (el.type || "").toLowerCase() !== "file") {
      fail("precondition", "元素不是文件输入框");
    }

    const transfer = new DataTransfer();
    state.files.forEach((meta, index) => {
      if (state.received[index] !== meta.size) {
        fail("precondition",
          `文件 ${meta.name} 只收到 ${state.received[index]} / ${meta.size} 字节`);
      }
      const bytes = new Uint8Array(meta.size);
      let offset = 0;
      for (const chunk of state.chunks[index]) {
        bytes.set(chunk, offset);
        offset += chunk.length;
      }
      transfer.items.add(new File([bytes], meta.name, { type: meta.type }));
    });

    try {
      el.files = transfer.files;
    } catch (e) {
      fail("precondition", "浏览器拒绝写入文件输入框：" + (e && e.message ? e.message : e));
    }
    el.dispatchEvent(new Event("input", { bubbles: true }));
    el.dispatchEvent(new Event("change", { bubbles: true }));

    return {
      found: true,
      count: state.files.length,
      names: state.files.map((file) => file.name),
      totalBytes: state.files.reduce((sum, file) => sum + file.size, 0),
    };
  }

  function uploadAbort(params) {
    uploads.delete(String(params.uploadId || ""));
    return { aborted: true };
  }

  function parseFieldSpec(spec) {
    const raw = String(spec === undefined || spec === null ? "" : spec);
    if (raw.startsWith("@")) return { selector: "", attribute: raw.slice(1) };
    const at = raw.lastIndexOf("@");
    if (at > 0) return { selector: raw.slice(0, at), attribute: raw.slice(at + 1) };
    return { selector: raw, attribute: "" };
  }

  function validateFieldSelector(key, selector) {
    if (!selector) return;
    try {
      document.createElement("div").querySelector(selector);
    } catch (e) {
      fail("precondition",
        "字段「" + key + "」的相对选择器不合法：" + selector + "（" + String(e && e.message ? e.message : e) + "）");
    }
  }

  function readField(el, spec, key) {
    const { selector, attribute } = parseFieldSpec(spec);
    let target = el;
    if (selector) {
      try {
        let selfMatch = false;
        try { selfMatch = el.matches(selector); } catch { selfMatch = false; }
        target = selfMatch ? el : el.querySelector(selector);
      } catch (e) {
        fail("precondition",
          "字段「" + (key || "") + "」的相对选择器不合法：" + selector + "（" + String(e && e.message ? e.message : e) + "）");
      }
    }
    if (!target) return "";

    const value = attribute
      ? target.getAttribute(attribute)
      : (target.innerText || target.textContent || "");
    return String(value === null || value === undefined ? "" : value).trim();
  }

  function readFields(el, fields) {
    const row = {};
    for (const key of Object.keys(fields)) row[key] = readField(el, fields[key], key);
    return row;
  }

  function extractList(params) {
    const locator = parseLocator(params.itemLocator);
    const all = findAll(locator);
    const fields = params.fields && typeof params.fields === "object" ? params.fields : {};
    for (const key of Object.keys(fields)) {
      validateFieldSelector(key, parseFieldSpec(fields[key]).selector);
    }
    const limit = Math.max(1, Math.min(Number(params.limit) || 100, 5000));
    const rows = [];

    for (const el of all.slice(0, limit)) rows.push(readFields(el, fields));

    return { items: rows, count: rows.length, total: all.length };
  }

  function fillForm(params) {
    const fields = params.fields && typeof params.fields === "object" ? params.fields : {};
    const filled = [];
    const missing = [];

    for (const locator of Object.keys(fields)) {
      const value = fields[locator];
      try {
        const el = pick(parseLocator(locator)).el;
        const inputType = (el.type || "").toLowerCase();
        if (el instanceof HTMLSelectElement) {
          const result = select({ locator, value: String(value) });
          filled.push({ locator, value: result.value });
        } else if (inputType === "checkbox" || inputType === "radio") {
          const wanted = value === true || value === "true" || value === "1" || value === 1;
          const result = check({ locator, checked: wanted });
          filled.push({ locator, value: String(result.checked) });
        } else {
          const result = type({ locator, text: String(value) });
          filled.push({ locator, value: result.value });
        }
      } catch (e) {
        missing.push({ locator, error: String(e && e.message ? e.message : e) });
      }
    }

    return { filled, missing, count: filled.length };
  }

  let cancelActivePick = null;
  let pickSession = 0;

  // 页面内的拾取覆盖层 + HUD。鼠标 / 滚轮 / 键盘都走 capture，避免页面自己响应。
  function elementPick(params) {
    if (typeof cancelActivePick === "function") {
      const old = cancelActivePick;
      cancelActivePick = null;
      try { old(); } catch { /* 旧会话已经结束 */ }
    }

    const session = ++pickSession;
    return new Promise((resolve, reject) => {
      const overlay = document.createElement("div");
      overlay.setAttribute("data-ltools-pick", "overlay");
      overlay.style.cssText =
        "position:fixed;pointer-events:none;z-index:2147483647;border:2px solid #2d7ff9;" +
        "background:rgba(45,127,249,0.12);display:none;box-sizing:border-box";
      document.documentElement.appendChild(overlay);

      const hud = document.createElement("div");
      hud.setAttribute("data-ltools-pick", "hud");
      hud.style.cssText =
        "position:fixed;pointer-events:none;z-index:2147483647;max-width:460px;padding:8px 10px;" +
        "border-radius:6px;background:rgba(20,24,31,0.92);color:#fff;" +
        "font:12px/1.5 'Segoe UI',system-ui,sans-serif;white-space:pre-wrap;word-break:break-all;" +
        "display:none;box-sizing:border-box;box-shadow:0 6px 24px rgba(0,0,0,.28)";
      document.documentElement.appendChild(hud);

      let current = null;
      let locked = false;
      let candidates = [];
      let activeCandidate = 0;
      let matchedElements = [];
      let matchIndex = 1;
      const started = Date.now();
      const limit = Number(params.timeoutMs) > 0 ? Number(params.timeoutMs) : 0;

      if (params.useLastContext === true && globalThis.__ltoolsContextTarget instanceof Element) {
        current = globalThis.__ltoolsContextTarget;
        locked = true;
      }

      function refreshCandidates(resetMatch) {
        candidates = current ? candidateLocators(current, { matches: true }) : [];
        if (!candidates.length) {
          matchedElements = [];
          activeCandidate = 0;
          matchIndex = 1;
          return;
        }
        activeCandidate = Math.max(0, Math.min(activeCandidate, candidates.length - 1));
        let list = [];
        try { list = findAll(parseLocator(candidates[activeCandidate].locator)); } catch { list = []; }
        matchedElements = list;
        if (resetMatch) {
          const at = list.indexOf(current);
          matchIndex = at >= 0 ? at + 1 : 1;
        }
        if (matchedElements.length) {
          matchIndex = Math.max(1, Math.min(matchIndex, matchedElements.length));
        } else {
          matchIndex = 1;
        }
      }

      function currentTarget() {
        if (!matchedElements.length) return current;
        return matchedElements[Math.max(0, Math.min(matchIndex - 1, matchedElements.length - 1))];
      }

      function currentLocatorText() {
        if (!candidates.length) return current ? selectorFor(current) : "";
        const active = candidates[activeCandidate];
        return active.matches > 1 ? active.locator + " >> nth=" + matchIndex : active.locator;
      }

      function render() {
        if (!current) return;
        const target = currentTarget() || current;
        const rect = target.getBoundingClientRect();
        overlay.style.display = "block";
        overlay.style.left = Math.round(rect.left) + "px";
        overlay.style.top = Math.round(rect.top) + "px";
        overlay.style.width = Math.round(rect.width) + "px";
        overlay.style.height = Math.round(rect.height) + "px";

        const tag = target.tagName ? target.tagName.toLowerCase() : "";
        const text = (target.innerText || target.textContent || "").trim().replace(/\s+/g, " ").slice(0, 60);
        const head = "<" + tag + (target.id ? "#" + target.id : "") + ">" + (text ? " " + text : "");
        let body = "没有候选";
        if (candidates.length) {
          const active = candidates[activeCandidate];
          const matchNote = active.matches > 1 ? " · 第 " + matchIndex + "/" + active.matches + " 个" : "";
          body = "[" + (activeCandidate + 1) + "/" + candidates.length + "] " + currentLocatorText() +
            " · " + active.matches + " 个匹配" + matchNote +
            (active.matches > 1 ? "（可能不唯一）" : "");
        }
        hud.textContent = head + "\n" + body +
          "\n候选 Tab / [ ] · 多匹配 ← → · 父/子 滚轮/↑↓ · 确认 Enter · 取消 Esc";

        hud.style.display = "block";
        const hudHeight = hud.offsetHeight || 64;
        let top = rect.top - hudHeight - 6;
        if (top < 4) top = Math.min(innerHeight - hudHeight - 4, rect.bottom + 6);
        if (top < 4) top = 4;
        const left = Math.max(4, Math.min(innerWidth - 464, rect.left));
        hud.style.left = Math.round(left) + "px";
        hud.style.top = Math.round(top) + "px";
      }

      function update(el) {
        if (!el || el === overlay || el === hud) return;
        current = el;
        refreshCandidates(true);
        render();
      }

      function cleanup() {
        document.removeEventListener("mousemove", onMove, true);
        document.removeEventListener("click", onClick, true);
        document.removeEventListener("keydown", onKey, true);
        document.removeEventListener("wheel", onWheel, { capture: true });
        clearInterval(timer);
        overlay.remove();
        hud.remove();
        if (pickSession === session) cancelActivePick = null;
        if (globalThis.__ltoolsContextTarget) delete globalThis.__ltoolsContextTarget;
      }

      function finish(el) {
        if (!el || el === overlay || el === hud) {
          cleanup();
          reject(withCode("precondition", "没有选中元素"));
          return;
        }
        if (current !== el || !candidates.length) {
          current = el;
          refreshCandidates(true);
        }
        const target = currentTarget() || el;
        const active = candidates[activeCandidate];
        const locator = currentLocatorText() || selectorFor(el);
        const result = describe(target, active ? active.matches : 1, active ? matchIndex : 1);
        result.locator = locator;
        result.css = cssSelectorFor(target);
        result.matches = active ? active.matches : countLocator(locator);
        result.candidates = candidates.map((item) => ({
          kind: item.kind,
          locator: item.locator,
          matches: item.matches,
        }));
        result.attributes = {};
        for (const name of ["id", "name", "type", "data-testid", "data-test", "data-qa",
                             "aria-label", "placeholder", "role"]) {
          const value = target.getAttribute(name);
          if (value) result.attributes[name] = value;
        }
        cleanup();
        resolve(result);
      }

      // 停止热键 / 超时 / 桥断开时由 background 转发 element.cancel：
      // 没有这条通道，覆盖层和 capture 阶段的 click 拦截会继续吞掉用户的点击。
      cancelActivePick = () => {
        cleanup();
        reject(withCode("precondition", "元素拾取已停止"));
      };

      const onMove = (event) => {
        if (locked && current) {
          const rect = current.getBoundingClientRect();
          if (event.clientX >= rect.left && event.clientX <= rect.right &&
              event.clientY >= rect.top && event.clientY <= rect.bottom) return;
          locked = false;
        }
        const el = document.elementFromPoint(event.clientX, event.clientY);
        if (el && el !== overlay && el !== hud) update(el);
      };

      const onWheel = (event) => {
        if (!current) return;
        event.preventDefault();
        event.stopPropagation();
        let next = null;
        if (event.deltaY < 0) next = current.parentElement;
        else if (event.deltaY > 0) next = current.firstElementChild || current.nextElementSibling;
        if (!next || next === document.documentElement || next === document.body) return;
        locked = true;
        update(next);
      };

      const onClick = (event) => {
        event.preventDefault();
        event.stopPropagation();
        // 真实点击用 event.target；没有先移动鼠标的程序化点击也能命中目标。
        const el = locked && current
          ? current
          : (event.target instanceof Element ? event.target : current);
        finish(el);
      };

      const onKey = (event) => {
        if (event.key === "Escape") {
          event.preventDefault();
          event.stopPropagation();
          cleanup();
          reject(withCode("precondition", "已取消元素拾取"));
          return;
        }
        if (event.key === "Enter") {
          event.preventDefault();
          event.stopPropagation();
          if (current) finish(current);
          return;
        }
        if (event.key === "Tab" || event.key === "]" || event.key === "[") {
          event.preventDefault();
          event.stopPropagation();
          if (!candidates.length) return;
          const backwards = event.shiftKey || event.key === "[";
          activeCandidate = (activeCandidate + (backwards ? candidates.length - 1 : 1)) % candidates.length;
          refreshCandidates(true);
          render();
          return;
        }
        if (event.key === "ArrowLeft" || event.key === "ArrowRight") {
          event.preventDefault();
          event.stopPropagation();
          if (!matchedElements.length) return;
          const step = event.key === "ArrowLeft" ? -1 : 1;
          matchIndex += step;
          if (matchIndex < 1) matchIndex = matchedElements.length;
          if (matchIndex > matchedElements.length) matchIndex = 1;
          render();
          return;
        }
        if (event.key === "ArrowUp" && current && current.parentElement) {
          event.preventDefault();
          event.stopPropagation();
          locked = true;
          update(current.parentElement);
        } else if (event.key === "ArrowDown" && current) {
          const next = current.firstElementChild || current.nextElementSibling;
          if (next) {
            event.preventDefault();
            event.stopPropagation();
            locked = true;
            update(next);
          }
        }
      };

      const timer = setInterval(() => {
        if (limit <= 0 || Date.now() - started < limit) return;
        cleanup();
        reject(withCode("timeout", "元素拾取超时"));
      }, 200);

      document.addEventListener("mousemove", onMove, true);
      document.addEventListener("click", onClick, true);
      document.addEventListener("keydown", onKey, true);
      document.addEventListener("wheel", onWheel, { capture: true, passive: false });
      if (current) update(current);
    });
  }

  function toast(params) {
    const text = String(params.text || "").trim();
    if (!text) return { shown: false };
    const box = document.createElement("div");
    box.setAttribute("data-ltools-toast", "1");
    box.style.cssText =
      "position:fixed;left:50%;bottom:24px;transform:translateX(-50%);z-index:2147483647;" +
      "max-width:80vw;padding:10px 14px;border-radius:8px;background:rgba(20,24,31,0.92);" +
      "color:#fff;font:13px/1.5 'Segoe UI',system-ui,sans-serif;" +
      "box-shadow:0 6px 24px rgba(0,0,0,.28);pointer-events:none;white-space:pre-wrap;word-break:break-all";
    box.textContent = text;
    document.documentElement.appendChild(box);
    setTimeout(() => box.remove(), 2200);
    return { shown: true };
  }

  function getText(params) {
    const locator = parseLocator(params.locator);
    if (params.index) {
      locator.index = Number(params.index);
      locator.explicitIndex = true;
    }
    const all = findAll(locator);
    if (!all.length) fail("notfound", "没有找到元素：" + locator.by + "=" + locator.value);

    const values = all.map((el) => (el.innerText || el.textContent || "").trim());
    let index;
    if (isExplicitIndex(locator, 0)) {
      index = wantedIndex(locator, all.length);
    } else if (all.length > 1) {
      const actionable = all.findIndex((el) => candidateState(el).actionable);
      index = actionable >= 0 ? actionable + 1 : wantedIndex(locator, all.length);
    } else {
      index = wantedIndex(locator, all.length);
    }
    return {
      found: true,
      count: all.length,
      text: values[index - 1],
      values,
    };
  }

  function getAttribute(params) {
    const locator = parseLocator(params.locator);
    const picked = pick(locator);
    const attribute = (params.attribute || "").trim();
    if (!attribute) fail("precondition", "属性名为空");

    const read = (el) => {
      if (params.property === true) {
        const v = el[attribute];
        return v === undefined || v === null ? "" : String(v);
      }
      const v = el.getAttribute(attribute);
      return v === null ? "" : v;
    };

    return {
      found: true,
      count: picked.count,
      value: read(picked.el),
      values: findAll(locator).map(read),
    };
  }

  function getValue(params) {
    const locator = parseLocator(params.locator);
    const picked = pick(locator);
    const el = picked.el;
    let value = "";
    // checkbox / radio 的 value 默认是 "on"，必须先看 checked。
    const type = (el.type || "").toLowerCase();
    if (type === "checkbox" || type === "radio") value = String(Boolean(el.checked));
    else if (el.value !== undefined) value = String(el.value);
    else if (el.checked !== undefined) value = String(Boolean(el.checked));
    else value = (el.innerText || "").trim();
    return { found: true, count: picked.count, value };
  }

  function getCount(params) {
    const locator = parseLocator(params.locator);
    const all = findAll(locator);
    return { count: all.length, found: all.length > 0 };
  }

  // 只读探针：agent 写动作前先看清页面上到底有什么。不点击、不滚动、不等待。
  function readAttributes(el, max) {
    const attributes = {};
    let shown = 0;
    for (const attr of Array.from(el.attributes || [])) {
      if (shown >= max) break;
      attributes[attr.name] = String(attr.value).slice(0, 200);
      shown++;
    }
    return attributes;
  }

  // 生成一个尽量短、能在当前页唯一匹配的 CSS 路径；matches 交给调用方判断。
  function cssPath(el) {
    const parts = [];
    let node = el;
    while (node && node.nodeType === 1 && parts.length < 6) {
      const tag = node.tagName.toLowerCase();
      const id = node.id || "";
      if (isStableId(id)) {
        parts.unshift(tag + cssIdSelector(id));
        break;
      }

      let part = tag;
      const cls = typeof node.className === "string"
        ? node.className.trim().split(/\s+/).filter((name) => /^[A-Za-z_][\w-]*$/.test(name)).slice(0, 2)
        : [];
      if (cls.length) part += "." + cls.map(cssEscape).join(".");

      const parent = node.parentElement;
      if (parent) {
        const siblings = Array.from(parent.children).filter((child) => child.tagName === node.tagName);
        if (siblings.length > 1) part += ":nth-of-type(" + (siblings.indexOf(node) + 1) + ")";
      }

      parts.unshift(part);
      if (!parent || parent === document.body) break;
      node = parent;
    }
    return parts.join(" > ") || "body";
  }

  function countLocator(text) {
    try {
      const locator = parseLocator(text);
      if (locator.by === "css") return document.querySelectorAll(locator.value).length;
      return findAll(locator).length;
    } catch {
      return 0;
    }
  }

  function bestLocator(el) {
    const candidates = candidateLocators(el);
    return candidates.length ? candidates[0].locator : "css=" + cssPath(el);
  }

  function probeElement(el) {
    const rect = el.getBoundingClientRect();
    const tag = el.tagName ? el.tagName.toLowerCase() : "";
    const candidates = candidateLocators(el);
    const best = candidates[0];
    const locator = best ? best.locator : bestLocator(el);
    return {
      tag,
      type: (el.getAttribute("type") || "").toLowerCase(),
      role: implicitRole(el),
      name: accessibleName(el).trim().slice(0, 160),
      text: (el.innerText || el.textContent || "").trim().slice(0, 300),
      id: el.id || "",
      className: typeof el.className === "string" ? el.className : "",
      href: tag === "a" ? String(el.href || el.getAttribute("href") || "") : "",
      placeholder: el.getAttribute("placeholder") || "",
      value: el.value !== undefined ? String(el.value).slice(0, 300) : "",
      checked: el.checked === undefined ? null : Boolean(el.checked),
      visible: isVisible(el),
      disabled: Boolean(el.disabled) || el.getAttribute("aria-disabled") === "true",
      rect: {
        x: Math.round(rect.x),
        y: Math.round(rect.y),
        width: Math.round(rect.width),
        height: Math.round(rect.height),
      },
      locator,
      matches: best ? best.matches : countLocator(locator),
      candidates,
      attributes: readAttributes(el, 10),
    };
  }

  function bigramCounts(text) {
    const map = new Map();
    for (let i = 0; i < text.length - 1; i++) {
      const gram = text.slice(i, i + 2);
      map.set(gram, (map.get(gram) || 0) + 1);
    }
    return map;
  }

  function textSimilarity(a, b) {
    a = normText(a);
    b = normText(b);
    if (!a || !b) return 0;
    if (a === b) return 1;
    if (a.length < 2 || b.length < 2) return a.includes(b) || b.includes(a) ? 0.7 : 0;
    if (a.includes(b) || b.includes(a)) {
      return 0.65 + 0.3 * (Math.min(a.length, b.length) / Math.max(a.length, b.length));
    }
    const ga = bigramCounts(a);
    const gb = bigramCounts(b);
    let overlap = 0;
    for (const [gram, count] of ga) overlap += Math.min(count, gb.get(gram) || 0);
    return (2 * overlap) / ((a.length - 1) + (b.length - 1));
  }

  function locatorHints(locator) {
    const hints = { text: "", name: "", role: "", classes: [], id: "", tag: "" };
    const raw = String(locator.value || "");
    if (locator.by === "text" || locator.by === "text~" || locator.by === "label" ||
        locator.by === "placeholder" || locator.by === "testid") {
      hints.text = normText(raw);
    } else if (locator.by === "role") {
      try {
        const parsed = parseRole(raw);
        hints.role = parsed.role;
        if (parsed.name) {
          hints.name = parsed.name;
          hints.text = parsed.name;
        }
      } catch { /* 诊断别抛错，让 probe 原样返回 0 命中 */ }
    } else if (locator.by === "css") {
      hints.classes = (raw.match(/\.[A-Za-z_][\w-]*/g) || []).map((item) => item.slice(1));
      const idMatch = raw.match(/#([A-Za-z_][\w-]*)/);
      if (idMatch) hints.id = idMatch[1];
      const tagMatch = raw.match(/^([a-zA-Z][\w-]*)/);
      if (tagMatch) hints.tag = tagMatch[1].toLowerCase();
      for (const attr of (raw.match(/\[[^\]]+\]/g) || []).slice(0, 3)) {
        const value = attr.match(/=\s*["']?([^\]"']+)["']?/);
        if (value && !hints.text) hints.text = normText(value[1]);
      }
    } else if (locator.by === "xpath") {
      const quoted = raw.match(/["']([^"']+)["']/g) || [];
      if (quoted.length) hints.text = normText(quoted.map((s) => s.slice(1, -1)).join(" "));
    }
    return hints;
  }

  // 0 命中诊断：给最接近的几个候选（相近文本 / aria-label / 相似 class / 同角色），
  // 并说明被可见性过滤掉多少隐藏匹配。
  function diagnoseLocator(locator) {
    let hiddenMatches = 0;
    try {
      const total = findAll(locator, { includeHidden: true }).length;
      const visible = findAll(locator).length;
      hiddenMatches = Math.max(0, total - visible);
    } catch { /* 定位器表达式本身坏时仍返回空诊断 */ }

    const hints = locatorHints(locator);
    const scored = [];
    let order = 0;
    for (const el of Array.from(document.querySelectorAll("body *"))) {
      if (order >= 5000) break;
      const tag = el.tagName ? el.tagName.toLowerCase() : "";
      if (!tag || tag === "script" || tag === "style" || tag === "noscript" || tag === "template") continue;
      order++;

      const aria = normText(el.getAttribute("aria-label"));
      const placeholder = normText(el.getAttribute("placeholder"));
      const label = labelTextFor(el);
      const inner = normText((el.innerText || el.textContent || "").slice(0, 200));
      const visible = isVisible(el);
      const role = implicitRole(el);
      const className = typeof el.className === "string" ? el.className : "";
      let score = 0;
      const why = [];
      const add = (points, reason) => {
        if (points <= 0) return;
        score += points;
        if (reason && !why.includes(reason)) why.push(reason);
      };

      if (hints.text) {
        let best = 0;
        let bestReason = "相近文本";
        const fields = [
          { value: inner, reason: "相近文本" },
          { value: aria, reason: "aria-label 相近" },
          { value: placeholder, reason: "placeholder 相近" },
          { value: label, reason: "label 相近" },
        ];
        for (const item of fields) {
          const sim = textSimilarity(item.value, hints.text);
          if (sim > best) {
            best = sim;
            bestReason = item.reason;
          }
        }
        if (best >= 0.35) add(Math.round(best * 60), bestReason);
      }
      if (hints.role && role === hints.role) add(30, "同角色");
      if (hints.classes.length) {
        const tokens = className.split(/\s+/).filter(Boolean);
        let best = 0;
        for (const query of hints.classes) {
          for (const token of tokens) best = Math.max(best, textSimilarity(query, token));
        }
        if (best >= 0.5) add(Math.round(best * 25), "相似 class");
      }
      if (hints.id) {
        const sim = textSimilarity(el.id || "", hints.id);
        if (sim >= 0.5) add(Math.round(sim * 25), "相似 id");
      }
      if (hints.tag && tag === hints.tag) add(5, "同标签");

      if (score >= 18) {
        scored.push({ el, score, order, why, visible });
      }
    }

    scored.sort((a, b) => b.score - a.score || a.order - b.order);
    const near = scored.slice(0, 5).map((item) => {
      const el = item.el;
      const candidates = candidateLocators(el);
      return {
        tag: el.tagName ? el.tagName.toLowerCase() : "",
        role: implicitRole(el),
        name: accessibleName(el).slice(0, 120),
        text: normText((el.innerText || el.textContent || "").slice(0, 120)),
        id: el.id || "",
        className: typeof el.className === "string" ? el.className : "",
        visible: item.visible,
        locator: candidates[0] ? candidates[0].locator : "css=" + cssPath(el),
        matches: candidates[0] ? candidates[0].matches : 0,
        why: item.why.join(" / ") + (item.visible ? "" : "（不可见）"),
      };
    });
    return { hiddenMatches, near };
  }

  // 无定位器时给一页大纲：可交互元素 + 标题 / 地标 + 高频 class，帮 agent 找到入口。
  function pageOutline(limit) {
    const selector = [
      "a[href]", "button", "input", "select", "textarea", "[contenteditable=true]",
      "[role=button]", "[role=link]", "[role=tab]", "[role=menuitem]", "[role=checkbox]",
      "[role=radio]", "[role=combobox]", "[role=textbox]", "[data-testid]", "[data-test]", "[data-qa]",
    ].join(",");
    const all = Array.from(document.querySelectorAll(selector)).filter(isVisible);
    const elements = all.slice(0, limit).map(probeElement);

    const headings = Array.from(document.querySelectorAll("h1,h2,h3"))
      .filter(isVisible)
      .slice(0, 12)
      .map((el) => {
        const candidates = candidateLocators(el);
        return {
          level: Number(el.tagName.slice(1)),
          text: (el.innerText || el.textContent || "").trim().slice(0, 200),
          locator: candidates[0] ? candidates[0].locator : bestLocator(el),
          matches: candidates[0] ? candidates[0].matches : 0,
          candidates,
        };
      });

    const landmarks = Array.from(document.querySelectorAll(
      "header,nav,main,form,[role=main],[role=navigation],[role=banner]"))
      .filter(isVisible)
      .slice(0, 12)
      .map((el) => {
        const candidates = candidateLocators(el);
        return {
          tag: el.tagName.toLowerCase(),
          role: implicitRole(el),
          name: accessibleName(el).trim().slice(0, 120),
          locator: candidates[0] ? candidates[0].locator : bestLocator(el),
          matches: candidates[0] ? candidates[0].matches : 0,
          candidates,
        };
      });

    const classCounts = new Map();
    for (const el of document.querySelectorAll("body *")) {
      if (!isVisible(el)) continue;
      const raw = typeof el.className === "string" ? el.className : "";
      for (const name of raw.split(/\s+/)) {
        if (!name || name.length > 80) continue;
        classCounts.set(name, (classCounts.get(name) || 0) + 1);
      }
    }
    const classes = Array.from(classCounts, ([name, count]) => ({ name, count }))
      .sort((a, b) => b.count - a.count || a.name.localeCompare(b.name))
      .slice(0, 30);

    return {
      mode: "outline",
      url: location.href,
      title: document.title,
      count: all.length,
      shown: elements.length,
      headings,
      landmarks,
      classes,
      elements,
    };
  }

  function probe(params) {
    const locatorText = String(params.locator || "").trim();
    const limit = Math.max(1, Math.min(Number(params.limit) || 10, 200));
    if (!locatorText) return pageOutline(limit);

    const locator = parseLocator(locatorText);
    const all = findAll(locator);
    const fields = params.fields && typeof params.fields === "object" ? params.fields : null;

    if (fields && Object.keys(fields).length > 0) {
      const items = all.slice(0, limit).map((el) => readFields(el, fields));
      const result = {
        mode: "fields",
        url: location.href,
        title: document.title,
        count: items.length,
        total: all.length,
        items,
      };
      if (!all.length) {
        const diagnosis = diagnoseLocator(locator);
        result.hiddenMatches = diagnosis.hiddenMatches;
        result.near = diagnosis.near;
      }
      return result;
    }

    if (!all.length) {
      const diagnosis = diagnoseLocator(locator);
      return {
        mode: "elements",
        url: location.href,
        title: document.title,
        count: 0,
        shown: 0,
        elements: [],
        hiddenMatches: diagnosis.hiddenMatches,
        near: diagnosis.near,
      };
    }

    const elements = all.slice(0, limit).map(probeElement);
    return {
      mode: "elements",
      url: location.href,
      title: document.title,
      count: all.length,
      shown: elements.length,
      elements,
    };
  }

  function cancelPick() {
    if (!cancelActivePick) return { cancelled: false };
    cancelActivePick();
    return { cancelled: true };
  }

  const handlers = {
    "element.find": find,
    "element.click": click,
    "element.type": type,
    "element.press": press,
    "element.hover": hover,
    "element.rect": rectOf,
    "element.prepareType": prepareType,
    "element.keyspec": keyspec,
    "element.notifyChange": notifyChange,
    "element.select": select,
    "element.check": check,
    "element.focus": focusElement,
    "element.scroll": scroll,
    "element.getText": getText,
    "element.getHtml": getHtml,
    "element.getAttribute": getAttribute,
    "element.getValue": getValue,
    "element.getCount": getCount,
    "element.probe": probe,
    "element.upload": uploadFiles,
    "element.uploadBegin": uploadBegin,
    "element.uploadChunk": uploadChunk,
    "element.uploadEnd": uploadEnd,
    "element.uploadAbort": uploadAbort,
    "element.extractList": extractList,
    "element.fillForm": fillForm,
    "element.pick": elementPick,
    "element.cancel": cancelPick,
    "element.toast": toast,
  };

  chrome.runtime.onMessage.addListener((msg, _sender, sendResponse) => {
    if (!msg || msg.type !== "ltools") {
      if (msg && msg.type === "ltools.ping") sendResponse({ ok: true });
      return false;
    }

    const handler = handlers[msg.method];
    if (!handler) {
      sendResponse({ ok: false, error: { code: "precondition", message: "未知网页操作：" + msg.method } });
      return false;
    }

    if (msg.method === "element.pick") {
      handler(msg.params || {}).then((result) => {
        sendResponse({ ok: true, result });
      }).catch((e) => {
        sendResponse({
          ok: false,
          error: { code: e.code || "error", message: String(e.message || e) },
        });
      });
      return true;
    }

    try {
      sendResponse({ ok: true, result: handler(msg.params || {}) });
    } catch (e) {
      sendResponse({
        ok: false,
        error: { code: e.code || "error", message: String(e.message || e) },
      });
    }
    return false;
  });
})();
