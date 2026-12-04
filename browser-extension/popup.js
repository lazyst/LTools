const status = document.getElementById("status");
const lastBox = document.getElementById("lastBox");
const lastSelector = document.getElementById("lastSelector");
const copyLast = document.getElementById("copyLast");

let selector = "";

chrome.runtime.sendMessage({ type: "ltools.popup.ping" }, (reply) => {
  if (chrome.runtime.lastError || !reply) {
    status.textContent = "本地桥未运行";
    return;
  }
  status.textContent = "本地桥已连接 · 扩展 v" + (reply.version || "?") +
    (reply.connected ? "" : "（等待重连）");
});

chrome.storage.local.get(["lastSelector"], (value) => {
  selector = value && value.lastSelector ? value.lastSelector : "";
  if (!selector) return;
  lastBox.style.display = "block";
  lastSelector.textContent = selector;
});

copyLast.addEventListener("click", () => {
  if (!selector) return;
  navigator.clipboard.writeText(selector).then(() => {
    copyLast.textContent = "已复制";
    setTimeout(() => { copyLast.textContent = "复制"; }, 1200);
  }).catch(() => {
    copyLast.textContent = "复制失败";
  });
});
