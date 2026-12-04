const status = document.getElementById("status");

chrome.runtime.sendMessage({ type: "ltools.popup.ping" }, (reply) => {
  if (chrome.runtime.lastError || !reply) {
    status.textContent = "本地桥未运行";
    return;
  }
  status.textContent = "本地桥已连接 · 扩展 v" + (reply.version || "?") +
    (reply.connected ? "" : "（等待重连）");
});
