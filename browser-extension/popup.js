const $ = (id) => document.getElementById(id);

let last = null;

function setText(id, text) {
  $(id).textContent = text;
}

chrome.runtime.sendMessage({ type: "ltools.popup.ping" }, (reply) => {
  if (chrome.runtime.lastError || !reply) {
    setText("browser", "—");
    setText("bridge", "未连接");
    setText("ltools", "—");
    return;
  }
  setText("browser", reply.browser || "—");
  setText("bridge", reply.connected ? "已连接 · v" + (reply.version || "?") : "未连接");
  setText("ltools", reply.ltools ? "已连接" : (reply.connected ? "等待动作连接" : "—"));
});

chrome.storage.local.get(["lastPick"], (value) => {
  last = value && value.lastPick ? value.lastPick : null;
  render();
});

function render() {
  const box = $("last");
  if (!last || !last.locator) {
    box.hidden = true;
    return;
  }
  box.hidden = false;
  const tag = last.tag ? "<" + last.tag + ">" : "";
  const text = last.text ? " " + last.text.slice(0, 40) : "";
  const matches = Number(last.matches) > 0 ? " · 匹配 " + last.matches + " 个" : "";
  $("lastTitle").textContent = tag + text + matches;
  $("lastLocator").textContent = last.locator;
  $("copyCss").disabled = !last.css;
}

$("pick").addEventListener("click", () => {
  const button = $("pick");
  button.disabled = true;
  $("error").hidden = true;

  chrome.runtime.sendMessage({ type: "ltools.popup.pick" }, (reply) => {
    void chrome.runtime.lastError;
    if (reply && reply.ok) {
      window.close();
      return;
    }

    button.disabled = false;
    $("error").textContent = (reply && reply.error) || "没能开始拾取";
    $("error").hidden = false;
  });
});

$("copyLocator").addEventListener("click", () => copy(last && last.locator, $("copyLocator")));
$("copyCss").addEventListener("click", () => copy(last && last.css, $("copyCss")));

function copy(text, button) {
  if (!text) return;
  const original = button.textContent;
  navigator.clipboard.writeText(text).then(() => {
    button.textContent = "已复制";
    setTimeout(() => { button.textContent = original; }, 1200);
  }).catch(() => {
    button.textContent = "复制失败";
    setTimeout(() => { button.textContent = original; }, 1200);
  });
}
