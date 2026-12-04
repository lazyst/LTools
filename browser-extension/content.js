// LTools 网页代理：在页面里执行定位、点击、填写、取值。
// 通过 chrome.runtime.onMessage 接收 background 的命令；每个操作同步返回结果。

(function () {
  if (globalThis.__ltoolsContentInstalled) return;
  globalThis.__ltoolsContentInstalled = true;

  function fail(code, message) {
    const e = new Error(message);
    e.code = code;
    throw e;
  }

  function parseLocator(raw) {
    let text = (raw || "").trim();
    if (!text) fail("precondition", "选择器为空");
    if (text.length > 4096) fail("precondition", "选择器太长（最多 4096 个字符）");

    let index = 1;
    const nth = text.match(/\s*>>\s*nth\s*=\s*(\d+)\s*$/i);
    if (nth) {
      index = Number(nth[1]);
      text = text.slice(0, nth.index).trim();
      if (!Number.isFinite(index) || index < 1) fail("precondition", "nth 必须从 1 开始");
      if (/\s*>>\s*nth\s*=\s*(\d+)\s*$/i.test(text)) fail("precondition", "一个定位器只能有一个 >> nth=N");
    }

    const m = text.match(/^(css|xpath|text~?|role|testid)\s*=\s*([\s\S]*)$/i);
    if (m) {
      return { by: m[1].toLowerCase(), value: m[2], index };
    }
    return { by: "css", value: text, index };
  }

  function parseRole(value) {
    const m = (value || "").match(/^([a-z0-9_-]+)(?:\s*\[\s*name\s*=\s*"((?:[^"\\]|\\.)*)"\s*\])?\s*$/i);
    if (!m) fail("precondition", "role 写法应为 role=button[name=\"保存\"]");
    return {
      role: m[1].toLowerCase(),
      name: m[2] === undefined ? null : m[2].replace(/\\(.)/g, "$1"),
    };
  }

  function isVisible(el) {
    if (!el || !(el instanceof Element)) return false;
    const style = getComputedStyle(el);
    if (style.display === "none" || style.visibility === "hidden" || style.opacity === "0") return false;
    const rect = el.getBoundingClientRect();
    return rect.width > 0 && rect.height > 0;
  }

  function accessibleName(el) {
    const aria = el.getAttribute && el.getAttribute("aria-label");
    if (aria) return aria.trim();

    const labelledBy = el.getAttribute && el.getAttribute("aria-labelledby");
    if (labelledBy) {
      const parts = labelledBy.split(/\s+/)
        .map((id) => document.getElementById(id))
        .filter(Boolean)
        .map((node) => (node.innerText || node.textContent || "").trim())
        .filter(Boolean);
      if (parts.length) return parts.join(" ");
    }

    const text = (el.innerText || el.textContent || "").trim();
    if (text) return text;

    for (const attr of ["title", "alt", "value", "placeholder"]) {
      const v = el.getAttribute && el.getAttribute(attr);
      if (v && v.trim()) return v.trim();
    }
    return "";
  }

  function implicitRole(el) {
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

  function findAll(locator) {
    const { by, value } = locator;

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
        if (!isVisible(el)) continue;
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
      const { role, name } = parseRole(value);
      const candidates = Array.from(document.querySelectorAll("*"))
        .filter((el) => implicitRole(el) === role)
        .filter(isVisible);
      if (name === null) return candidates;
      return candidates.filter((el) => accessibleName(el) === name);
    }

    if (by === "testid") {
      return Array.from(document.querySelectorAll(
        '[data-testid="' + cssEscape(value) + '"], [data-test="' + cssEscape(value) + '"], [data-qa="' + cssEscape(value) + '"]'
      ));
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

    if (named[key]) return { key: key === "Esc" ? "Escape" : key, ...named[key] };
    if (key.length === 1) {
      const upper = key.toUpperCase();
      const code = /^[a-z]$/i.test(key)
        ? "Key" + upper
        : (/^[0-9]$/.test(key) ? "Digit" + key : key);
      return { key, code, keyCode: upper.charCodeAt(0) };
    }
    return { key, code: key, keyCode: 0 };
  }

  function focusableNext(el, backwards) {
    const scope = document;
    const nodes = Array.from(scope.querySelectorAll(
      'a[href], button, input, select, textarea, [tabindex]:not([tabindex="-1"])'
    )).filter((node) => !node.disabled && isVisible(node));
    const index = nodes.indexOf(el);
    if (index < 0 || nodes.length === 0) return null;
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
      value: el.value === undefined ? "" : String(el.value),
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

  function pick(locator, index) {
    const all = findAll(locator);
    if (!all.length) fail("notfound", "没有找到元素：" + locator.by + "=" + locator.value);
    const wanted = index || locator.index || 1;
    if (wanted > all.length) {
      fail("notfound", "只找到 " + all.length + " 个元素，取不到第 " + wanted + " 个");
    }
    return { el: all[wanted - 1], count: all.length, index: wanted };
  }

  function find(params) {
    const locator = parseLocator(params.locator);
    if (params.index) locator.index = Number(params.index);
    const all = findAll(locator);

    if (!all.length) {
      return { found: false, count: 0, index: 0 };
    }

    if (params.strict === true && all.length > 1) {
      fail("precondition", "选择器匹配了 " + all.length + " 个元素，要求唯一");
    }

    const index = Math.min(Math.max(1, locator.index || 1), all.length);
    return describe(all[index - 1], all.length, index);
  }

  function click(params) {
    const locator = parseLocator(params.locator);
    const picked = pick(locator);
    const el = picked.el;
    if (el.disabled || el.getAttribute("aria-disabled") === "true") {
      fail("notfound", "元素被禁用，不能点击");
    }
    el.scrollIntoView({ block: "center", inline: "center" });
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

    const down = new KeyboardEvent("keydown", init);
    el.dispatchEvent(down);

    const printable = info.key.length === 1 && !parsed.ctrl && !parsed.meta && !parsed.alt;
    if (printable) el.dispatchEvent(new KeyboardEvent("keypress", init));

    if (!down.defaultPrevented) {
      const active = el;
      const isField = active instanceof HTMLInputElement || active instanceof HTMLTextAreaElement;
      const lower = info.key.toLowerCase();

      if ((parsed.ctrl || parsed.meta) && lower === "a" && isField) {
        active.select();
      } else if (info.key === "Tab" && active !== document.body) {
        const next = focusableNext(active, parsed.shift);
        if (next) next.focus();
      } else if (info.key === "Escape") {
        if (active.blur) active.blur();
      } else if (info.key === "Enter" && isField && active.form) {
        active.form.requestSubmit();
      }
    }

    el.dispatchEvent(new KeyboardEvent("keyup", init));
    return {
      key: info.key,
      tag: el.tagName ? el.tagName.toLowerCase() : "",
      active: document.activeElement === el,
      defaultPrevented: down.defaultPrevented,
    };
  }

  function hover(params) {
    const picked = pick(parseLocator(params.locator));
    const el = picked.el;
    el.scrollIntoView({ block: "center", inline: "center" });
    const init = { bubbles: false, cancelable: true, view: window };
    el.dispatchEvent(new MouseEvent("mouseover", { ...init, bubbles: true }));
    el.dispatchEvent(new MouseEvent("mouseenter", init));
    el.dispatchEvent(new MouseEvent("mousemove", { ...init, bubbles: true }));
    return describe(el, picked.count, picked.index);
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
    el.value = option.value;
    el.dispatchEvent(new Event("input", { bubbles: true }));
    el.dispatchEvent(new Event("change", { bubbles: true }));

    return {
      found: true,
      count: picked.count,
      value: el.value,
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

  function getText(params) {
    const locator = parseLocator(params.locator);
    if (params.index) locator.index = Number(params.index);
    const all = findAll(locator);
    if (!all.length) fail("notfound", "没有找到元素：" + locator.by + "=" + locator.value);

    const values = all.map((el) => (el.innerText || el.textContent || "").trim());
    const index = Math.min(Math.max(1, locator.index || 1), all.length);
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
    if (el.value !== undefined) value = String(el.value);
    else if (el.checked !== undefined) value = String(Boolean(el.checked));
    else value = (el.innerText || "").trim();
    return { found: true, count: picked.count, value };
  }

  function getCount(params) {
    const locator = parseLocator(params.locator);
    const all = findAll(locator);
    return { count: all.length, found: all.length > 0 };
  }

  const handlers = {
    "element.find": find,
    "element.click": click,
    "element.type": type,
    "element.press": press,
    "element.hover": hover,
    "element.select": select,
    "element.check": check,
    "element.focus": focusElement,
    "element.scroll": scroll,
    "element.getText": getText,
    "element.getHtml": getHtml,
    "element.getAttribute": getAttribute,
    "element.getValue": getValue,
    "element.getCount": getCount,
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
