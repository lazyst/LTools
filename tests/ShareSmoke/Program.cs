using System.Diagnostics;
using System.IO;
using System.Linq.Expressions;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using LTools.Core.Share;
using ShareSmoke;

// 局域网共享冒烟：真起 Kestrel + 真 HttpClient。
// 断言的是「页面能拿到什么、下载字节是否一致、分片能不能续、令牌拦不拦得住」。

// --log：把输出写进文件（用 explorer.exe 以普通权限跑时看不到控制台）。
if (args.Contains("--log"))
{
    string logDir = Path.Combine(Path.GetTempPath(), "opencode", "share-smoke");
    Directory.CreateDirectory(logDir);
    Console.SetOut(new StreamWriter(Path.Combine(logDir, "report.txt"), append: false, Encoding.UTF8)
    {
        AutoFlush = true,
    });
}

int failed = 0;
int passed = 0;

void Check(bool condition, string message)
{
    if (condition) { passed++; Console.WriteLine("  ✓ " + message); }
    else { failed++; Console.WriteLine("  ✗ " + message); }
}

static List<string> JsArray(string page, string name)
{
    Match match = Regex.Match(page, @"const\s+" + Regex.Escape(name) + @"\s*=\s*\[(.*?)\];", RegexOptions.Singleline);
    return match.Success
        ? Regex.Matches(match.Groups[1].Value, @"'([^']*)'").Select(m => m.Groups[1].Value).ToList()
        : new List<string>();
}

string repo = FindRepoRoot();
string bin = Path.Combine(repo, "bin", "Debug", "net10.0-windows10.0.19041.0");

// Kestrel / ModelContextProtocol 的依赖不在冒烟输出目录：缺什么就从产品的 bin 里补。
AssemblyLoadContext.Default.Resolving += (load, name) =>
{
    string candidate = Path.Combine(bin, name.Name + ".dll");
    return File.Exists(candidate) ? load.LoadFromAssemblyPath(candidate) : null;
};

Assembly asm = typeof(ShareOptions).Assembly;
Type storeType = asm.GetType("LTools.Core.Share.ShareStore", throwOnError: true)!;
Type serverType = asm.GetType("LTools.Core.Share.ShareServer", throwOnError: true)!;

string tempRoot = Path.Combine(Path.GetTempPath(), "ltools-share-smoke-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(tempRoot);

object store = Activator.CreateInstance(storeType, tempRoot)!;
storeType.GetField("_default", BindingFlags.NonPublic | BindingFlags.Static)!.SetValue(null, store);

MethodInfo apply = serverType.GetMethod("Apply", BindingFlags.Public | BindingFlags.Static)!;
MethodInfo stop = serverType.GetMethod("Stop", BindingFlags.Public | BindingFlags.Static)!;
MethodInfo addPath = storeType.GetMethod("AddPath")!;

int port = 18790 + Random.Shared.Next(60);
var options = new ShareOptions
{
    Port = port,
    Running = true,
    Inbound = ShareInbound.allow,
    MaxUploadBytes = 64L * 1024 * 1024,
};

using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}/"), Timeout = TimeSpan.FromSeconds(20) };

try
{
    Console.WriteLine("== 启动 ==");
    apply.Invoke(null, new object[] { options });
    Check(await WaitReady(http), $"服务在 127.0.0.1:{port} 起来");

    Console.WriteLine("== 只读浏览 ==");
    using (var state = await GetJson(http, "/api/state"))
    {
        Check(state.RootElement.GetProperty("ok").GetBoolean(), "/api/state 回 ok");
        Check(state.RootElement.GetProperty("items").GetArrayLength() == 0, "初始清单为空");
        Check(state.RootElement.GetProperty("inbound").GetString() == "allow", "状态里报「自动接收」");
        Check(state.RootElement.GetProperty("maxUploadBytes").GetInt64() == 64L * 1024 * 1024,
            "状态里报单文件字节上限");
        Check(state.RootElement.GetProperty("deviceName").GetString() is { Length: > 0 },
            "状态里报主机端临时昵称");
        Check(state.RootElement.TryGetProperty("uploadLimitText", out _), "状态里带上限文案");
        Check(state.RootElement.TryGetProperty("freeBytes", out var freeBytesEl)
              && freeBytesEl.ValueKind == JsonValueKind.Number
              && freeBytesEl.GetInt64() >= 0
              && state.RootElement.TryGetProperty("freeText", out var freeTextEl)
              && (freeTextEl.GetString() ?? "").Length > 0,
            "状态里带主机接收目录所在磁盘剩余空间（freeBytes / freeText）");
    }

    string page = await http.GetStringAsync("/");
    Check(page.Contains("LTools", StringComparison.Ordinal), "/ 返回页面");
    Check(page.Contains("待发送", StringComparison.Ordinal) && page.Contains("id=\"pending\"", StringComparison.Ordinal),
        "页面保留先加入待发送列表的规则（有「待发送」列表）");
    Check(page.Contains("data.inbound", StringComparison.Ordinal) && !page.Contains("allowInbound", StringComparison.Ordinal),
        "页面读接收三档 inbound（旧的 allowInbound 已经不在）");
    Check(page.Contains("X-Share-Client", StringComparison.Ordinal)
          && page.Contains("X-Share-Device", StringComparison.Ordinal)
          && page.Contains("encodeURIComponent(device())", StringComparison.Ordinal),
        "浏览器端每次请求带持久 clientId 与 URL 编码的临时昵称头");
    Check(page.Contains("主机共享", StringComparison.Ordinal)
          && page.Contains("主机接收", StringComparison.Ordinal)
          && page.Contains("发送给主机", StringComparison.Ordinal)
          && page.Contains("来自", StringComparison.Ordinal),
        "浏览器端使用「主机共享」「主机接收」「发送给主机」「来自」口径");
    Check(!page.Contains("电脑", StringComparison.Ordinal)
          && !page.Contains("上传", StringComparison.Ordinal)
          && !page.Contains("设备", StringComparison.Ordinal)
          && !page.Contains("主机发来的", StringComparison.Ordinal)
          && !page.Contains("主机收到的", StringComparison.Ordinal)
          && !page.Contains("主机共享的", StringComparison.Ordinal)
          && !page.Contains("主机接收的", StringComparison.Ordinal)
          && !page.Contains(">收到的<", StringComparison.Ordinal)
          && !page.Contains("对方发来的", StringComparison.Ordinal)
          && !page.Contains("你叫「", StringComparison.Ordinal)
          && !page.Contains("副本", StringComparison.Ordinal)
          && !page.Contains("原地", StringComparison.Ordinal),
        "浏览器端不再出现「电脑」「上传」「设备」或旧视角文案");
    Check(page.Contains("too_large", StringComparison.Ordinal)
          && page.Contains("storage", StringComparison.Ordinal)
          && page.Contains("cancelled", StringComparison.Ordinal)
          && !page.Contains("rate_limited", StringComparison.Ordinal),
        "浏览器端把 413 / 507 / 取消等错误码映射为可读说明（不再有 rate_limited）");
    Check(page.Contains("maxUploadBytes", StringComparison.Ordinal)
          && page.Contains("单文件上限", StringComparison.Ordinal),
        "浏览器端显示主机单文件上限并预检超限");
    Check(page.Contains("id=\"oversizeModal\"", StringComparison.Ordinal)
          && page.Contains("role=\"alertdialog\"", StringComparison.Ordinal)
          && page.Contains("aria-modal=\"true\"", StringComparison.Ordinal)
          && page.Contains("aria-labelledby=\"oversizeTitle\"", StringComparison.Ordinal)
          && page.Contains("aria-describedby=\"oversizeDesc oversizeLimit\"", StringComparison.Ordinal)
          && page.Contains("文件超过主机单文件上限", StringComparison.Ordinal)
          && page.Contains("id=\"oversizeOk\"", StringComparison.Ordinal)
          && page.Contains("知道了", StringComparison.Ordinal)
          && page.Contains("function openOversizeModal(entries, limit)", StringComparison.Ordinal)
          && page.Contains("shown = list.slice(0, 5)", StringComparison.Ordinal)
          && page.Contains("还有 ' + rest + ' 个超限文件未列出", StringComparison.Ordinal)
          && page.Contains("'主机单文件上限：' + limitLabel", StringComparison.Ordinal)
          && page.Contains("'请选择不超过 ' + limitLabel + ' 的文件；未加入待发送列表。'", StringComparison.Ordinal)
          && page.Contains("if (!$('oversizeModal').hidden) { closeOversizeModal(); return; }", StringComparison.Ordinal),
        "浏览器超限改为 alertdialog 弹窗（前 5 项 + 其余数量、主机上限与建议、知道了 / Esc / 遮罩关闭）");
    Check(page.Contains("function oversizeFilesOf(list)", StringComparison.Ordinal)
          && page.Contains("const oversizedFiles = [];", StringComparison.Ordinal)
          && page.Contains("if (max > 0 && f.size > max) { oversizedFiles.push({ name: f.name, size: f.size }); return; }", StringComparison.Ordinal)
          && page.Contains("if (oversizedFiles.length) openOversizeModal(oversizedFiles, limitText());", StringComparison.Ordinal)
          && page.Contains("if (oversizedPending.length) {", StringComparison.Ordinal)
          && page.Contains("if (e && (e.code === 'too_large' || e.status === 413))", StringComparison.Ordinal)
          && page.Contains("oversizeLimit = e.limit || limitText();", StringComparison.Ordinal)
          && page.Contains("if (oversizeFails.length) openOversizeModal(oversizeFails, oversizeLimit || limitText());", StringComparison.Ordinal),
        "超限弹窗覆盖选文件 / 发送前预检 / 服务端 413 too_large（limitText 带回，保留失败项与批量结果）");
    Check(page.Contains("progHead", StringComparison.Ordinal)
          && page.Contains("progSpeed", StringComparison.Ordinal)
          && page.Contains("progEta", StringComparison.Ordinal)
          && page.Contains("XMLHttpRequest", StringComparison.Ordinal)
          && page.Contains("xhr.upload.onprogress", StringComparison.Ordinal),
        "浏览器端发送进度区含队列位置 / 速度 / 剩余时间，分片发送用 XHR 进度");
    Check(page.Contains("perr", StringComparison.Ordinal)
          && page.Contains("重试", StringComparison.Ordinal)
          && page.Contains("主机已取消本次接收", StringComparison.Ordinal)
          && page.Contains("主机已停止接收", StringComparison.Ordinal),
        "浏览器端支持逐项失败原因 / 重试 / 取消与停止接收提示");
    Check(page.Contains("xhr.upload.onprogress", StringComparison.Ordinal)
          && page.Contains("if (e.loaded < e.total && now - paintAt < 80) return;", StringComparison.Ordinal)
          && !page.Contains("parseRetryAfter", StringComparison.Ordinal)
          && !page.Contains("appendWithRetry", StringComparison.Ordinal),
        "浏览器端分片发送用 XHR 进度并节流，不再有已移除的 429 自动重试");
    Check(page.Contains("function rawUrl(", StringComparison.Ordinal)
          && page.Contains("'?client=' + encodeURIComponent(clientId())", StringComparison.Ordinal)
          && page.Contains("'&device=' + encodeURIComponent(device())", StringComparison.Ordinal)
          && page.Contains("rawUrl('/api/raw/item/' + encodeURIComponent(it.id))", StringComparison.Ordinal)
          && page.Contains("rawUrl('/api/raw/item/' + encodeURIComponent(it.id), true)", StringComparison.Ordinal)
          && page.Contains("rawUrl('/api/raw/inbox/' + encodeURIComponent(f.name))", StringComparison.Ordinal),
        "下载 / 缩略图链接带本端身份参数（client / device），缩略图带 preview=1");
    Check(page.Contains("'&preview=1'", StringComparison.Ordinal)
          && page.Contains("let listSig = null;", StringComparison.Ordinal)
          && page.Contains("const sig = JSON.stringify([pc, items, inbox]);", StringComparison.Ordinal)
          && page.Contains("if (sig !== listSig)", StringComparison.Ordinal)
          && page.Contains("if (sig !== listSig) {", StringComparison.Ordinal),
        "列表签名未变时不重建 DOM（轮询不重载缩略图）");
    Check(page.Contains("role=\"tablist\"", StringComparison.Ordinal)
          && page.Contains("id=\"tabSend\"", StringComparison.Ordinal)
          && page.Contains("id=\"tabShared\"", StringComparison.Ordinal)
          && page.Contains("id=\"tabInbox\"", StringComparison.Ordinal)
          && page.Contains("aria-selected=\"true\"", StringComparison.Ordinal)
          && page.Contains("data-tab=\"send\"", StringComparison.Ordinal)
          && page.Contains("role=\"tabpanel\"", StringComparison.Ordinal)
          && page.Contains("aria-controls=\"panelSend\"", StringComparison.Ordinal),
        "页面保留三页签（窄屏：发送 / 主机共享 / 主机接收）的 tab 语义与 aria-selected，静态默认发送");
    Check(page.Contains("function visibleTabs()", StringComparison.Ordinal)
          && page.Contains("return wideScreen() ? ['shared', 'inbox'] : ['send', 'shared', 'inbox'];",
              StringComparison.Ordinal)
          && page.Contains("if (wide && tab === 'send') tab = 'shared';", StringComparison.Ordinal)
          && page.Contains("sendTab.hidden = wide;", StringComparison.Ordinal)
          && page.Contains("const order = visibleTabs();", StringComparison.Ordinal)
          && page.Contains("applyTab('send');", StringComparison.Ordinal)
          && page.Contains("setAttribute('role', 'region')", StringComparison.Ordinal),
        "桌面宽屏只有「主机共享 / 主机接收」两个页签（activeTab=send 回落 host shared，键盘跳过隐藏页签），窄屏恢复三页签默认发送");
    Check(page.Contains("#tabSend{display:none}", StringComparison.Ordinal)
          && page.Contains("grid-template-columns:minmax(0,1fr) 360px", StringComparison.Ordinal)
          && page.Contains("#panelSend{display:block;position:sticky;top:78px}", StringComparison.Ordinal)
          && page.Contains(".stream{display:block}", StringComparison.Ordinal),
        "桌面宽屏发送区作为右侧粘性常驻栏始终可见，不再有居中的空发送页");
    Check(page.Contains("id=\"nickModal\"", StringComparison.Ordinal)
          && page.Contains("role=\"dialog\"", StringComparison.Ordinal)
          && page.Contains("aria-modal=\"true\"", StringComparison.Ordinal)
          && !page.Contains("prompt(", StringComparison.Ordinal)
          && page.Contains("e.key !== 'Escape'", StringComparison.Ordinal)
          && page.Contains("本端昵称不能为空", StringComparison.Ordinal)
          && page.Contains("本端昵称已保存", StringComparison.Ordinal)
          && page.Contains("已取消修改本端昵称", StringComparison.Ordinal)
          && page.Contains("保存失败", StringComparison.Ordinal),
        "本端昵称改为页面内弹层（保存 / 取消 / 失败 / Esc / 遮罩），不再使用原生 prompt");
    List<string> adjectives = JsArray(page, "ALIAS_ADJECTIVES");
    List<string> nouns = JsArray(page, "ALIAS_NOUNS");
    Check(adjectives.Count == 48 && adjectives.Distinct().Count() == 48
          && nouns.Count == 40 && nouns.Distinct().Count() == 40
          && adjectives.Concat(nouns).All(w => w.Length >= 1 && w.Length <= 4 && !w.Contains('的')),
        "随机昵称词表为 48 个形容词 × 40 个名词，全部去重且不含「的」字符");
    Check(!page.Contains("guessDevice", StringComparison.Ordinal)
          && page.Contains("function randomIndex(n)", StringComparison.Ordinal)
          && page.Contains("c.getRandomValues(buf);", StringComparison.Ordinal)
          && page.Contains("Math.floor(Math.random() * n)", StringComparison.Ordinal)
          && page.Contains("function randomAlias()", StringComparison.Ordinal)
          && page.Contains("+ '的'", StringComparison.Ordinal)
          && page.Contains("let nickCache = '';", StringComparison.Ordinal)
          && page.Contains("nickCache || cleanNick(storageGet('ltools.share.device'))", StringComparison.Ordinal)
          && page.Contains("storageGet('ltools.share.deviceAuto') === '1'", StringComparison.Ordinal)
          && page.Contains("storageSet('ltools.share.deviceAuto', '1')", StringComparison.Ordinal)
          && page.Contains("storageRemove('ltools.share.deviceAuto')", StringComparison.Ordinal),
        "连接端默认昵称改为随机「形容词 + 的 + 名词」，带内存与 localStorage 兜底及自动标记，不再按 UA 猜测、不迁移旧昵称");
    Check(page.Contains("id=\"nickSwap\"", StringComparison.Ordinal)
          && page.Contains("aria-label=\"随机换一个新昵称\"", StringComparison.Ordinal)
          && page.Contains(">换一个</button>", StringComparison.Ordinal)
          && page.Contains("function swapNickname()", StringComparison.Ordinal)
          && page.Contains("$('nickInput').value = randomAliasDraft($('nickInput').value);", StringComparison.Ordinal)
          && page.Contains("bindTap($('nickSwap'), swapNickname);", StringComparison.Ordinal)
          && page.Contains("首次打开会自动生成「形容词 + 的 + 名词」", StringComparison.Ordinal)
          && page.Contains("输入本端昵称，或点「换一个」", StringComparison.Ordinal)
          && page.Contains(".modal-actions{display:flex;justify-content:flex-end;gap:8px;margin-top:10px;flex-wrap:wrap}", StringComparison.Ordinal)
          && page.Contains(".modal-actions .btn{min-height:42px;min-width:88px}", StringComparison.Ordinal),
        "昵称弹层新增「换一个」草稿按钮与书面说明，按钮触控 ≥40px 且窄屏可换行");
    Check(page.Contains("function bindTap(el, handler)", StringComparison.Ordinal)
          && page.Contains("bindTap($('device'), openNickModal);", StringComparison.Ordinal)
          && page.Contains("bindTap($('nickSwap'), swapNickname);", StringComparison.Ordinal)
          && page.Contains("bindTap($('nickCancel'), function () { closeNickModal(true); });", StringComparison.Ordinal)
          && page.Contains("bindTap($('nickSave'), saveNickname);", StringComparison.Ordinal)
          && page.Contains("el.addEventListener('touchend'", StringComparison.Ordinal)
          && page.Contains("if (e.cancelable) e.preventDefault();", StringComparison.Ordinal)
          && page.Contains("if (e.detail !== 0 && isGhostPointerEvent())", StringComparison.Ordinal)
          && page.Contains("function swallowGhostPointer(e)", StringComparison.Ordinal)
          && page.Contains("if (e.type === 'click' && e.detail === 0) return false;", StringComparison.Ordinal)
          && page.Contains("['mousedown', 'mouseup', 'click'].forEach(function (type)", StringComparison.Ordinal)
          && page.Contains("document.addEventListener(type, swallowGhostPointer, true)", StringComparison.Ordinal)
          && page.Contains("function bindBackdropDismiss(backdrop, onDismiss)", StringComparison.Ordinal)
          && page.Contains("bindBackdropDismiss($('nickModal'), function () { closeNickModal(true); });", StringComparison.Ordinal)
          && page.Contains("markTouchTapHandled();", StringComparison.Ordinal)
          && page.Contains("if (e.detail === 0 || pressed) onDismiss();", StringComparison.Ordinal)
          && page.Contains("if (btn.textContent !== label) btn.textContent = label;", StringComparison.Ordinal)
          && page.Contains(".modal-backdrop{", StringComparison.Ordinal)
          && page.Contains("overflow-y:auto", StringComparison.Ordinal)
          && page.Contains(".modal input[type=\"text\"]{font-size:16px}", StringComparison.Ordinal)
          && page.Contains("env(safe-area-inset-top)", StringComparison.Ordinal),
        "手机触屏点击本端昵称：touchend 直接打开（阻止 300ms 延迟）、同手势补发 mouse/click 全局吞掉、遮罩按下抬起同源才关闭、轮询不重写未变文本、弹层可滚动且输入框 16px 防缩放、安全区不遮挡");
    Check(page.Contains("function reconcileAutoNick()", StringComparison.Ordinal)
          && page.Contains("const renamed = reconcileAutoNick();", StringComparison.Ordinal)
          && page.Contains("p.clientId === selfId", StringComparison.Ordinal)
          && page.Contains("for (let i = 0; i < 8; i++) {", StringComparison.Ordinal)
          && page.Contains("if (renamed) setTimeout(function () { if (!authLost) poll(); }, 0);", StringComparison.Ordinal)
          && page.Contains("applyDevice(next, false);", StringComparison.Ordinal)
          && page.Contains("setNickAuto(false);", StringComparison.Ordinal),
        "首次同步用现有 peers 对自动昵称避重（其它 clientId、最多 8 次），改名后再 poll，手动保存清除自动标记");
    Check(page.Contains("id=\"batchResult\"", StringComparison.Ordinal)
          && page.Contains("本次发送结果", StringComparison.Ordinal)
          && page.Contains("已保存为 ", StringComparison.Ordinal)
          && page.Contains("fin.name", StringComparison.Ordinal)
          && page.Contains("actualName", StringComparison.Ordinal)
          && page.Contains("id=\"batchClose\"", StringComparison.Ordinal)
          && page.Contains("发送失败：", StringComparison.Ordinal)
          && page.Contains("已向主机「", StringComparison.Ordinal)
          && page.Contains("function batchSizeLabel(it)", StringComparison.Ordinal)
          && page.Contains("size: item.file.size", StringComparison.Ordinal)
          && page.Contains("chars: item.text.length", StringComparison.Ordinal)
          && page.Contains("const suffix = size ? ' · ' + size : '';", StringComparison.Ordinal)
          && page.Contains("'已发送文本' + suffix", StringComparison.Ordinal)
          && page.Contains("'已保存为 ' + it.actualName + suffix", StringComparison.Ordinal)
          && page.Contains("'已发送：' + it.name + suffix", StringComparison.Ordinal)
          && page.Contains("'发送失败：' + it.name + suffix", StringComparison.Ordinal),
        "批量结果持久区列出成功项（含重命名实际保存名）与失败项，每项文件显示大小、文本显示字数，可重试 / 关闭");
    Check(page.Contains("freeBytes", StringComparison.Ordinal)
          && page.Contains("freeText", StringComparison.Ordinal)
          && page.Contains("diskReason", StringComparison.Ordinal)
          && page.Contains("sendSpaceReason", StringComparison.Ordinal)
          && page.Contains("主机磁盘剩余空间不足", StringComparison.Ordinal)
          && page.Contains("主机磁盘空间不足", StringComparison.Ordinal),
        "浏览器读取主机磁盘剩余空间并预检文件上限 / 空间不足，保留 507 映射");
    Check(page.Contains("速度计算中", StringComparison.Ordinal)
          && page.Contains("id=\"resumeBox\"", StringComparison.Ordinal)
          && page.Contains("未完成传输", StringComparison.Ordinal)
          && page.Contains("点击「重试」可直接续传", StringComparison.Ordinal)
          && page.Contains("文件句柄", StringComparison.Ordinal)
          && page.Contains("清除未完成", StringComparison.Ordinal)
          && page.Contains("全部清除", StringComparison.Ordinal)
          && page.Contains("/api/upload/pending/clear", StringComparison.Ordinal)
          && page.Contains("该传输仍在进行中，请等待结束或先取消后再清除", StringComparison.Ordinal),
        "未完成传输区说明续传并支持清除（含活跃接收保护），速度不可测显示「速度计算中」");
    Check(page.Contains("function retryPendingItem(p)", StringComparison.Ordinal)
          && page.Contains("id=\"retryFile\"", StringComparison.Ordinal)
          && page.Contains("pendingRetryBusy", StringComparison.Ordinal)
          && page.Contains("function readStoredRetryFile(p)", StringComparison.Ordinal)
          && page.Contains("function saveUploadHandle(uploadId, file, handle)", StringComparison.Ordinal)
          && page.Contains("function deleteUploadHandle(uploadId)", StringComparison.Ordinal)
          && page.Contains("window.indexedDB.open(HANDLE_DB, 1)", StringComparison.Ordinal)
          && page.Contains("h.queryPermission({ mode: 'read' })", StringComparison.Ordinal)
          && page.Contains("h.requestPermission({ mode: 'read' })", StringComparison.Ordinal)
          && page.Contains("window.showOpenFilePicker", StringComparison.Ordinal)
          && page.Contains("所选文件与未完成传输不匹配", StringComparison.Ordinal)
          && page.Contains("已保留原未完成项", StringComparison.Ordinal)
          && page.Contains("forgetPendingBinding(p.uploadId)", StringComparison.Ordinal),
        "未完成传输每项提供「重试」：优先 IndexedDB 文件句柄自动续传，无句柄/拒绝时回退文件选择器并校验同名同大小，不匹配保留原项");
    Check(page.Contains("async function pickUserFiles()", StringComparison.Ordinal)
          && page.Contains("addFileEntries(entries)", StringComparison.Ordinal)
          && page.Contains("await saveUploadHandle(realId, file, item.handle)", StringComparison.Ordinal)
          && page.Contains("await deleteUploadHandle(realId)", StringComparison.Ordinal)
          && page.Contains("q.uploadIdOverride", StringComparison.Ordinal)
          && page.Contains("existing.uploadIdOverride = p.uploadId", StringComparison.Ordinal),
        "文件选择器捕获并持久化句柄（不存文件内容），完成 / 清除未完成 / 移除时同步清理句柄和绑定");
    Check(page.Contains("/api/upload/cancel", StringComparison.Ordinal)
          && page.Contains("sessionId", StringComparison.Ordinal)
          && page.Contains("pagehide", StringComparison.Ordinal)
          && page.Contains("sendBeacon", StringComparison.Ordinal)
          && page.Contains("keepalive", StringComparison.Ordinal)
          && page.Contains("retryingUploadIds", StringComparison.Ordinal)
          && page.Contains("fetchWithTimeout", StringComparison.Ordinal)
          && page.Contains("AbortController", StringComparison.Ordinal)
          && page.Contains("wasRecentlyCancelled", StringComparison.Ordinal)
          && page.Contains("residual", StringComparison.Ordinal),
        "浏览器端显式取消带会话与 keepalive/离页通知，重试隐藏未完成项，清除带超时与残留/取消竞态处理");
    Check(page.Contains("role=\"status\"", StringComparison.Ordinal)
          && page.Contains("aria-live=\"polite\"", StringComparison.Ordinal)
          && page.Contains("aria-label=", StringComparison.Ordinal)
          && page.Contains("alt=\"\"", StringComparison.Ordinal)
          && page.Contains("@media (min-width:900px)", StringComparison.Ordinal)
          && page.Contains("position:sticky", StringComparison.Ordinal)
          && page.Contains("连接中断，正在重试…", StringComparison.Ordinal)
          && page.Contains("令牌已更新，需重新扫码", StringComparison.Ordinal)
          && page.Contains("主机已设为「不接受」", StringComparison.Ordinal),
        "具备 aria-live / aria-label / alt、移动端单列与桌面两栏粘性发送区及断线 / 令牌 / 不接受提示");

    string source = Path.Combine(tempRoot, "src.txt");
    File.WriteAllText(source, "hello-share", new UTF8Encoding(false));
    object item = addPath.Invoke(store, new object[] { source, false })!;
    string id = (string)item.GetType().GetProperty("Id")!.GetValue(item)!;

    using (var state = await GetJson(http, "/api/state"))
    {
        Check(state.RootElement.GetProperty("items").GetArrayLength() == 1, "清单里有 1 项");
        var first = state.RootElement.GetProperty("items")[0];
        Check(first.GetProperty("id").GetString() == id, "id 对得上");
        Check(first.GetProperty("text").GetString() == "hello-share", "小文本内容随状态返回");
        Check(!first.GetProperty("stale").GetBoolean(), "原文件在，不标失效");
    }

    using (var raw = await http.GetAsync($"/api/raw/item/{id}"))
    {
        Check(raw.StatusCode == HttpStatusCode.OK, "下载 200");
        Check(await raw.Content.ReadAsStringAsync() == "hello-share", "下载字节一致");
        Check(raw.Headers.AcceptRanges.Contains("bytes"), "声明 Accept-Ranges（断点下载）");
    }

    Console.WriteLine("== 路径与错误 ==");
    Check((await http.GetAsync("/api/raw/inbox/..%2Fsecret.txt")).StatusCode == HttpStatusCode.NotFound,
        "inbox 里的 ../ 被拒");
    Check((await http.GetAsync("/api/raw/item/nope")).StatusCode == HttpStatusCode.NotFound,
        "不存在的 id 404");
    Check((await http.GetAsync("/nowhere")).StatusCode == HttpStatusCode.NotFound,
        "未知路径 404");

    Console.WriteLine("== 分片接收（含断点续传）==");
    byte[] payload = RandomNumberGenerator.GetBytes(40_000);
    string sha = Convert.ToHexString(SHA256.HashData(payload));

    string smokeSession = "";
    using (var init = await PostJsonAsDoc(http, "/api/upload/init",
               new { name = "接收.bin", size = payload.Length, uploadId = "smoke-upload" },
               "upload-client", "拍照手机"))
    {
        Check(init.RootElement.GetProperty("ok").GetBoolean(), "init ok");
        Check(init.RootElement.GetProperty("offset").GetInt64() == 0, "首次 offset = 0");
        smokeSession = init.RootElement.GetProperty("sessionId").GetString() ?? "";
        Check(smokeSession.Length >= 8, "init 返回会话 sessionId");
    }

    int half = payload.Length / 2;
    Check(await Append(http, "smoke-upload", smokeSession, 0, payload[..half]), "第一段写入");
    Check(await Append(http, "smoke-upload", smokeSession, half, payload[half..]), "第二段从断点追加");

    using (var pending = await GetJson(http, "/api/upload/pending"))
    {
        Check(pending.RootElement.GetProperty("pending").GetArrayLength() == 0
              || pending.RootElement.GetProperty("pending")[0].GetProperty("received").GetInt64() == payload.Length,
            "pending 报告已收全");
    }

    using (var finish = await PostJsonDoc(http,
               $"/api/upload/finish?uploadId=smoke-upload&sessionId={smokeSession}&name={Uri.EscapeDataString("接收.bin")}&size={payload.Length}&sha256={sha}",
               new { }))
    {
        Check(finish.RootElement.GetProperty("ok").GetBoolean(), "finish ok");
        Check(finish.RootElement.GetProperty("name").GetString() == "接收.bin", "收件名对得上");
    }

    string inboxPath = Path.Combine(tempRoot, "inbox", "接收.bin");
    Check(File.Exists(inboxPath), "文件落进 inbox/");
    Check(File.ReadAllBytes(inboxPath).SequenceEqual(payload), "收件字节一致");

    using (var state = await GetJson(http, "/api/state"))
    {
        var got = state.RootElement.GetProperty("inbox").EnumerateArray()
            .FirstOrDefault(e => e.GetProperty("name").GetString() == "接收.bin");
        Check(got.ValueKind != JsonValueKind.Undefined, "状态清单列出接收的文件");
        Check(got.GetProperty("from").GetString() == "拍照手机", "收件记录记下来源临时昵称");
        Check(got.GetProperty("fromClientId").GetString() == "upload-client", "收件记录记下来源 clientId");
        Check(state.RootElement.GetProperty("peers").EnumerateArray()
                .Any(p => p.GetProperty("clientId").GetString() == "upload-client"
                          && p.GetProperty("name").GetString() == "拍照手机"),
            "服务端内存注册表保存连接端临时昵称");
    }

    Check((await PostJson(http,
              $"/api/upload/finish?uploadId=smoke-upload&sessionId={smokeSession}&name=x.bin&size={payload.Length}",
              new { })).StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Conflict, "重复 finish 找不到临时文件/会话已失效");

    Console.WriteLine("== 未完成传输隔离与清除 ==");
    string partialDir = Path.Combine(tempRoot, "inbox", ".partial");
    Directory.CreateDirectory(partialDir);
    void SeedPartial(string id, string name, long size, long received, string? clientId)
    {
        File.WriteAllBytes(Path.Combine(partialDir, id + ".part"), new byte[received]);
        if (clientId != null)
        {
            File.WriteAllText(Path.Combine(partialDir, id + ".json"),
                JsonSerializer.Serialize(new { name, size, clientId, fromName = "种子连接端" }), new UTF8Encoding(false));
        }
    }

    // 活跃接收：init 建任务后不允许清除同一 uploadId（pending 列表也不列活跃项）。
    string activeSession = "";
    using (var activeInit = await PostJsonAsDoc(http, "/api/upload/init",
               new { name = "正在接收.bin", size = 8, uploadId = "pending-active" },
               "pending-a", "甲方手机"))
    {
        Check(activeInit.RootElement.GetProperty("ok").GetBoolean(), "活跃接收 init 成功");
        activeSession = activeInit.RootElement.GetProperty("sessionId").GetString() ?? "";
    }
    using (var activePending = await GetJsonAs(http, "/api/upload/pending", "pending-a", "甲方手机"))
        Check(!activePending.RootElement.GetProperty("pending").EnumerateArray()
                .Any(e => e.GetProperty("uploadId").GetString() == "pending-active"),
            "活跃接收不作为未完成传输列出");
    using (var activeClear = await PostJsonAs(http, "/api/upload/pending/clear",
               new { uploadId = "pending-active" }, "pending-a", "甲方手机"))
    {
        Check(activeClear.StatusCode == HttpStatusCode.Conflict, "正在接收中的 uploadId 不允许清除（409）");
        using var doc = JsonDocument.Parse(await activeClear.Content.ReadAsStringAsync());
        Check(doc.RootElement.GetProperty("error").GetString() == "active", "活跃接收清除返回 active 错误码");
    }
    Check(await Append(http, "pending-active", activeSession, 0, new byte[8]), "活跃接收仍可正常追加分片");
    using (var activeFinish = await PostJson(http,
               $"/api/upload/finish?uploadId=pending-active&sessionId={activeSession}&name={Uri.EscapeDataString("正在接收.bin")}&size=8", new { }))
        Check(activeFinish.IsSuccessStatusCode, "活跃接收 finish 正常收尾");
    Check(!Directory.Exists(partialDir), "完成收尾后空 .partial 目录被清理");
    Directory.CreateDirectory(partialDir);

    SeedPartial("pending-a-file", "甲方未完成.bin", 3000, 1200, "pending-a");
    SeedPartial("pending-b-file", "乙方未完成.bin", 5000, 800, "pending-b");
    SeedPartial("pending-legacy", "旧无主.bin", 100, 10, null);                 // 无 meta 的旧分片
    SeedPartial("pending-oldmeta", "旧元数据.bin", 200, 20, null);
    File.WriteAllText(Path.Combine(partialDir, "pending-oldmeta.json"),
        "{\"name\":\"旧元数据.bin\",\"size\":200}", new UTF8Encoding(false));   // 无 ClientId 的旧 meta

    string[] PendingIdsOf(JsonDocument doc) => doc.RootElement.GetProperty("pending").EnumerateArray()
        .Select(e => e.GetProperty("uploadId").GetString() ?? "").ToArray();

    using (var pa = await GetJsonAs(http, "/api/upload/pending", "pending-a", "甲方手机"))
    {
        string[] ids = PendingIdsOf(pa);
        Check(ids.SequenceEqual(new[] { "pending-a-file" }),
            "未完成列表只返回当前连接端自己的条目：" + string.Join(",", ids));
    }
    using (var pb = await GetJsonAs(http, "/api/upload/pending", "pending-b", "乙方手机"))
    {
        string[] ids = PendingIdsOf(pb);
        Check(ids.SequenceEqual(new[] { "pending-b-file" }),
            "另一连接端只看到自己的未完成项：" + string.Join(",", ids));
    }
    using (var anon = await GetJson(http, "/api/upload/pending"))
        Check(anon.RootElement.GetProperty("pending").GetArrayLength() == 0, "无 clientId 不暴露任何未完成项");

    string partA = Path.Combine(partialDir, "pending-a-file.part");
    string metaA = Path.Combine(partialDir, "pending-a-file.json");
    string partB = Path.Combine(partialDir, "pending-b-file.part");
    string metaB = Path.Combine(partialDir, "pending-b-file.json");
    string partLegacy = Path.Combine(partialDir, "pending-legacy.part");
    string partOldMeta = Path.Combine(partialDir, "pending-oldmeta.part");
    string metaOldMeta = Path.Combine(partialDir, "pending-oldmeta.json");

    using (var clearOther = await PostJsonAs(http, "/api/upload/pending/clear",
               new { uploadId = "pending-b-file" }, "pending-a", "甲方手机"))
    {
        Check(clearOther.StatusCode == HttpStatusCode.NotFound, "A 不能清除 B 的未完成项");
        Check((await clearOther.Content.ReadAsStringAsync()).Contains("not_found", StringComparison.Ordinal),
            "越权清除返回 not_found");
    }
    Check(File.Exists(partB) && File.Exists(metaB), "越权清除后 B 的未完成文件原样保留");

    using (var clearLegacy = await PostJsonAs(http, "/api/upload/pending/clear",
               new { uploadId = "pending-legacy" }, "pending-a", "甲方手机"))
        Check(clearLegacy.StatusCode == HttpStatusCode.NotFound, "旧无主分片不可经接口清除");
    using (var clearOldMeta = await PostJsonAs(http, "/api/upload/pending/clear",
               new { uploadId = "pending-oldmeta" }, "pending-a", "甲方手机"))
        Check(clearOldMeta.StatusCode == HttpStatusCode.NotFound, "无 ClientId 的旧 meta 不可经接口清除");
    using (var badUploadId = await PostJsonAs(http, "/api/upload/pending/clear",
               new { uploadId = "../evil" }, "pending-a", "甲方手机"))
        Check(badUploadId.StatusCode == HttpStatusCode.NotFound, "非纯 uploadId 被拒绝（不可穿越路径）");
    Check(File.Exists(partLegacy) && File.Exists(partOldMeta), "旧无主分片与 meta 未被清除");

    using (var clearA = await PostJsonAs(http, "/api/upload/pending/clear",
               new { uploadId = "pending-a-file" }, "pending-a", "甲方手机"))
    {
        Check(clearA.StatusCode == HttpStatusCode.OK, "A 可清除自己名下的未完成项");
        using var doc = JsonDocument.Parse(await clearA.Content.ReadAsStringAsync());
        Check(doc.RootElement.GetProperty("cleared").GetInt32() == 1, "清除返回 cleared = 1");
    }
    Check(!File.Exists(partA) && !File.Exists(metaA), "清除自己的未完成项会删除 .part 与 .json");
    using (var clearARepeat = await PostJsonAs(http, "/api/upload/pending/clear",
               new { uploadId = "pending-a-file" }, "pending-a", "甲方手机"))
    {
        Check(clearARepeat.StatusCode == HttpStatusCode.OK, "重复清除同一已删除项幂等成功");
        using var doc = JsonDocument.Parse(await clearARepeat.Content.ReadAsStringAsync());
        Check(doc.RootElement.GetProperty("ok").GetBoolean()
              && doc.RootElement.GetProperty("cleared").GetInt32() == 0,
            "重复清除返回 cleared=0 而非 not_found/delete_failed");
    }
    using (var paAfter = await GetJsonAs(http, "/api/upload/pending", "pending-a", "甲方手机"))
        Check(paAfter.RootElement.GetProperty("pending").GetArrayLength() == 0, "清除后自己名下未完成列表为空");

    using (var clearAllA = await PostJsonAs(http, "/api/upload/pending/clear", new { }, "pending-a", "甲方手机"))
    {
        Check(clearAllA.StatusCode == HttpStatusCode.OK, "整体清除只看自己名下条目");
        using var doc = JsonDocument.Parse(await clearAllA.Content.ReadAsStringAsync());
        Check(doc.RootElement.GetProperty("cleared").GetInt32() == 0, "整体清除不触碰他人与旧无主分片");
    }
    Check(File.Exists(partB) && File.Exists(partLegacy) && File.Exists(partOldMeta),
        "整体清除后 B 与旧无主分片仍保留");

    using (var clearAllB = await PostJsonAs(http, "/api/upload/pending/clear", new { }, "pending-b", "乙方手机"))
    {
        Check(clearAllB.StatusCode == HttpStatusCode.OK, "B 可整体清除自己的未完成项");
        using var doc = JsonDocument.Parse(await clearAllB.Content.ReadAsStringAsync());
        Check(doc.RootElement.GetProperty("cleared").GetInt32() == 1, "B 整体清除 cleared = 1");
    }
    Check(!File.Exists(partB) && !File.Exists(metaB), "B 的未完成文件已删除");
    using (var pbAfter = await GetJsonAs(http, "/api/upload/pending", "pending-b", "乙方手机"))
        Check(pbAfter.RootElement.GetProperty("pending").GetArrayLength() == 0, "B 清除后列表为空");
    Check(File.Exists(partLegacy) && File.Exists(partOldMeta), "旧无主分片与 meta 仍需在本机目录处理");

    // 并发清除同一未完成项：串行化 + 幂等，不能出现 delete_failed/500。
    SeedPartial("pending-dup", "并发清除.bin", 100, 30, "pending-a");
    Task<HttpResponseMessage> dup1 = PostJsonAs(http, "/api/upload/pending/clear",
        new { uploadId = "pending-dup" }, "pending-a", "甲方手机");
    Task<HttpResponseMessage> dup2 = PostJsonAs(http, "/api/upload/pending/clear",
        new { uploadId = "pending-dup" }, "pending-a", "甲方手机");
    HttpResponseMessage[] dupResponses = await Task.WhenAll(dup1, dup2);
    Check(dupResponses.All(r => r.StatusCode == HttpStatusCode.OK),
        "并发重复清除同一项均成功（不报 active/delete_failed）");
    Check(!File.Exists(Path.Combine(partialDir, "pending-dup.part"))
          && !File.Exists(Path.Combine(partialDir, "pending-dup.json")),
        "并发清除后 .part/.json 均删除");

    // 清理测试用旧无主分片，避免影响后续断言。
    foreach (string p in new[] { partLegacy, partOldMeta, metaOldMeta })
    {
        try { if (File.Exists(p)) File.Delete(p); } catch { /* 临时目录 */ }
    }
    storeType.GetMethod("TryDeleteEmptyDirectory", BindingFlags.Public | BindingFlags.Static)?
        .Invoke(null, new object[] { partialDir });

    Console.WriteLine("== 手机发来的文字 ==");
    MethodInfo itemsMethod = storeType.GetMethod("Items")!;
    int OutCount() => ((System.Collections.IEnumerable)itemsMethod.Invoke(store, null)!).Cast<object>().Count();

    int outBeforeText = OutCount();
    using (var text = await PostJsonAs(http, "/api/text", new { text = "手机发来的" }, "text-client", "我的手机"))
        Check(text.IsSuccessStatusCode, "/api/text 收下文字");

    Check(OutCount() == outBeforeText, "对方发来的文字不进发送清单");

    string inboxText = Directory.EnumerateFiles(Path.Combine(tempRoot, "inbox"), "文字 *.txt")
        .FirstOrDefault() ?? "";
    Check(inboxText.Length > 0, "文字落进 inbox/文字 <时间>.txt");
    Check(inboxText.Length > 0 && File.ReadAllText(inboxText) == "手机发来的", "落盘内容对得上");

    using (var state = await GetJson(http, "/api/state"))
    {
        var got = state.RootElement.GetProperty("inbox").EnumerateArray()
            .FirstOrDefault(e => e.GetProperty("name").GetString() == Path.GetFileName(inboxText));
        Check(got.ValueKind != JsonValueKind.Undefined && got.GetProperty("from").GetString() == "我的手机",
            "文字接收也记录「来自 我的手机」");
    }

    Console.WriteLine("== 接收目录 ==");
    string customInbox = Path.Combine(tempRoot, "custom-inbox");
    Directory.CreateDirectory(customInbox);
    File.WriteAllText(Path.Combine(customInbox, "目录原有文件.txt"), "private");
    apply.Invoke(null, new object[]
    {
        new ShareOptions
        {
            Port = port, Running = true, Inbound = ShareInbound.allow,
            InboxDir = customInbox, MaxUploadBytes = 64L * 1024 * 1024,
        }
    });
    Check(await WaitReady(http), "换接收目录后生效（同端口原地热更新）");

    using (var state = await GetJson(http, "/api/state"))
    {
        Check(!state.RootElement.GetProperty("inbox").EnumerateArray()
                .Any(e => e.GetProperty("name").GetString() == "目录原有文件.txt"),
            "自定义目录里原有的文件不会被列出");
    }
    Check((await http.GetAsync("/api/raw/inbox/" + Uri.EscapeDataString("目录原有文件.txt"))).StatusCode
          == HttpStatusCode.NotFound, "自定义目录里原有的文件不能下载");

    using (var changed = await PostJsonAs(http, "/api/text", new { text = "进自定义目录" }, "custom-client", "平板"))
        Check(changed.IsSuccessStatusCode, "文字收下");

    string customFile = Directory.Exists(customInbox)
        ? Directory.EnumerateFiles(customInbox, "文字 *.txt")
            .FirstOrDefault(f => File.ReadAllText(f) == "进自定义目录") ?? ""
        : "";
    Check(customFile.Length > 0, "文字落在配置的目录里：" + customInbox);
    Check(!Directory.EnumerateFiles(Path.Combine(tempRoot, "inbox"), "*.txt")
            .Any(f => File.ReadAllText(f) == "进自定义目录"),
        "默认 inbox 里没有它（按内容比：名字带分钟，可能撞名）");

    using (var state = await GetJson(http, "/api/state"))
    {
        var got = state.RootElement.GetProperty("inbox").EnumerateArray()
            .FirstOrDefault(e => e.GetProperty("name").GetString() == Path.GetFileName(customFile));
        Check(got.ValueKind != JsonValueKind.Undefined, "状态里列的是自定义目录接收的内容");
        Check(got.ValueKind != JsonValueKind.Undefined && got.GetProperty("from").GetString() == "平板",
            "自定义目录收件也记来源昵称");
        Check(!state.RootElement.GetProperty("inbox").EnumerateArray()
                .Any(e => e.GetProperty("name").GetString() == "目录原有文件.txt"),
            "状态仍不列原有文件");
    }

    using (var raw = await http.GetAsync("/api/raw/inbox/" + Uri.EscapeDataString(Path.GetFileName(customFile))))
        Check(raw.IsSuccessStatusCode && await raw.Content.ReadAsStringAsync() == "进自定义目录",
            "自定义目录里通过共享接收的文件能下载");

    // 回到默认：后面的窗口段按默认 inbox 断言。
    apply.Invoke(null, new object[]
    {
        new ShareOptions { Port = port, Running = true, Inbound = ShareInbound.allow, MaxUploadBytes = 64L * 1024 * 1024 }
    });
    Check(await WaitReady(http), "恢复默认目录后生效（同端口原地热更新）");

    Console.WriteLine("== 单文件上限（字节 / 0 = 不限 / 413 JSON 错误码）==");
    apply.Invoke(null, new object[]
    {
        new ShareOptions { Port = port, Running = true, Inbound = ShareInbound.allow, MaxUploadBytes = 1024 }
    });
    Check(await WaitReady(http), "改小单文件上限后生效（同端口原地热更新）");
    using (var tooBig = await PostJsonAs(http, "/api/upload/init",
               new { name = "太大.bin", size = 2048, uploadId = "too-big" }, "limit-client", "大文件手机"))
    {
        Check(tooBig.StatusCode == HttpStatusCode.RequestEntityTooLarge, "超过上限 init 返回 413");
        string body = await tooBig.Content.ReadAsStringAsync();
        Check(body.Contains("\"error\":\"too_large\"", StringComparison.Ordinal),
            "413 返回明确 JSON error code=too_large：" + body);
        Check(body.Contains("1024", StringComparison.Ordinal), "413 带上限数值");
    }

    apply.Invoke(null, new object[]
    {
        new ShareOptions { Port = port, Running = true, Inbound = ShareInbound.allow, MaxUploadBytes = 0 }
    });
    Check(await WaitReady(http), "改为 0 = 不限后生效（同端口原地热更新）");
    using (var state = await GetJson(http, "/api/state"))
        Check(state.RootElement.GetProperty("maxUploadBytes").GetInt64() == 0, "状态里报 0 = 不限");
    byte[] unbounded = RandomNumberGenerator.GetBytes(2048);
    string unlimitSession = "";
    using (var init = await PostJsonAsDoc(http, "/api/upload/init",
               new { name = "不限.bin", size = unbounded.Length, uploadId = "unlimited" },
               "unlimit-client", "不限连接端"))
    {
        Check(init.RootElement.GetProperty("ok").GetBoolean(), "0 = 不限时超过旧硬顶的文件也能 init");
        unlimitSession = init.RootElement.GetProperty("sessionId").GetString() ?? "";
    }
    Check(await Append(http, "unlimited", unlimitSession, 0, unbounded), "0 = 不限时能追加");
    using (var finish = await PostJsonAs(http,
               $"/api/upload/finish?uploadId=unlimited&sessionId={unlimitSession}&name={Uri.EscapeDataString("不限.bin")}&size={unbounded.Length}",
               new { }, "unlimit-client", "不限连接端"))
        Check(finish.StatusCode == HttpStatusCode.OK, "0 = 不限时能收尾");
    Check(File.Exists(Path.Combine(tempRoot, "inbox", "不限.bin")), "不限模式收下的文件落盘");

    // 停掉再启动（真正重启）后服务端内存注册表清空（临时昵称不跨重启保留）。
    apply.Invoke(null, new object[]
    {
        new ShareOptions { Port = port, Running = false, Inbound = ShareInbound.allow, MaxUploadBytes = 64L * 1024 * 1024 }
    });
    apply.Invoke(null, new object[]
    {
        new ShareOptions { Port = port, Running = true, Inbound = ShareInbound.allow, MaxUploadBytes = 64L * 1024 * 1024 }
    });
    Check(await WaitReady(http), "停止再启动服务");
    using (var state = await GetJson(http, "/api/state"))
        Check(!state.RootElement.GetProperty("peers").EnumerateArray()
            .Any(p => p.GetProperty("clientId").GetString() == "unlimit-client"),
            "重启后临时昵称注册表重置");

    Console.WriteLine("== 热更新配置（同端口不重启 / 保留临时昵称）==");
    using (var warm = await PostJsonAs(http, "/api/text", new { text = "热更新前" }, "hot-client", "热更新手机"))
        Check(warm.IsSuccessStatusCode, "热更新前登记连接端临时昵称");
    ShareOptions beforeHot = (ShareOptions)serverType.GetProperty("Options")!.GetValue(null)!;
    int hotPort = (int)serverType.GetProperty("RunningPort")!.GetValue(null)!;
    ShareOptions hotNext = new()
    {
        Port = beforeHot.Port,
        Running = true,
        Inbound = ShareInbound.confirm,
        InboxDir = beforeHot.InboxDir,
        MaxUploadBytes = 128L * 1024 * 1024,
        RequireToken = beforeHot.RequireToken,
        Token = beforeHot.Token,
        DeviceName = beforeHot.DeviceName,
    };
    bool hotOk = (bool)apply.Invoke(null, new object[] { hotNext })!;
    Check(hotOk, "同端口改上限 / 接收方式 Apply 成功");
    Check((int)serverType.GetProperty("RunningPort")!.GetValue(null)! == hotPort,
        "改上限 / 接收方式后服务仍绑同一端口（没有重启 Kestrel）");
    using (var hotState = await GetJsonAs(http, "/api/state", "hot-client", "热更新手机"))
    {
        Check(hotState.RootElement.GetProperty("maxUploadBytes").GetInt64() == 128L * 1024 * 1024
              && hotState.RootElement.GetProperty("inbound").GetString() == "confirm",
            "热更新后新配置立即生效");
        Check(hotState.RootElement.GetProperty("peers").EnumerateArray()
                .Any(p => p.GetProperty("clientId").GetString() == "hot-client"
                          && p.GetProperty("name").GetString() == "热更新手机"),
            "热更新后对端临时昵称仍在注册表里");
    }

    // 主机昵称同样原地更新（SetDeviceName），不重启服务、不清注册表。
    serverType.GetMethod("SetDeviceName")!.Invoke(null, new object[] { "热更新主机" });
    Check((int)serverType.GetProperty("RunningPort")!.GetValue(null)! == hotPort,
        "改主机临时昵称后服务端口不变");
    using (var hotState = await GetJsonAs(http, "/api/state", "hot-client", "热更新手机"))
    {
        Check(hotState.RootElement.GetProperty("deviceName").GetString() == "热更新主机",
            "状态里报新的主机临时昵称");
        Check(hotState.RootElement.GetProperty("peers").EnumerateArray()
                .Any(p => p.GetProperty("clientId").GetString() == "hot-client"
                          && p.GetProperty("name").GetString() == "热更新手机"),
            "改主机昵称后对端临时昵称仍保留");
    }

    ShareOptions afterHot = (ShareOptions)serverType.GetProperty("Options")!.GetValue(null)!;
    ShareOptions hotBack = new()
    {
        Port = afterHot.Port,
        Running = true,
        Inbound = ShareInbound.allow,
        InboxDir = afterHot.InboxDir,
        MaxUploadBytes = 64L * 1024 * 1024,
        RequireToken = afterHot.RequireToken,
        Token = afterHot.Token,
        DeviceName = afterHot.DeviceName,
    };
    Check((bool)apply.Invoke(null, new object[] { hotBack })!, "再热更新回自动接收 / 64 MB");
    Check((int)serverType.GetProperty("RunningPort")!.GetValue(null)! == hotPort,
        "再次热更新后端口仍不变");
    using (var hotText = await PostJsonAs(http, "/api/text", new { text = "热更新之后" }, "hot-client", "热更新手机"))
        Check(hotText.IsSuccessStatusCode, "热更新后同一连接端能继续请求");
    using (var hotState = await GetJson(http, "/api/state"))
    {
        Check(hotState.RootElement.GetProperty("peers").EnumerateArray()
                .Any(p => p.GetProperty("clientId").GetString() == "hot-client"
                          && p.GetProperty("name").GetString() == "热更新手机"),
            "多次热更新后临时昵称仍未被清空");
        var got = hotState.RootElement.GetProperty("inbox").EnumerateArray()
            .FirstOrDefault(e => e.GetProperty("name").GetString() is { } n && n.StartsWith("文字 ", StringComparison.Ordinal)
                                 && e.GetProperty("from").GetString() == "热更新手机");
        Check(got.ValueKind != JsonValueKind.Undefined, "热更新后接收的文字仍记来源临时昵称");
    }

    Console.WriteLine("== P2：传输任务（接收进度 / 取消续传 / 断线清理）==");
    Type transfersType = asm.GetType("LTools.Core.Share.ShareTransfers", true)!;
    object transferBoard = transfersType.GetProperty("Default", BindingFlags.Public | BindingFlags.Static)!.GetValue(null)!;
    Type boardType = transferBoard.GetType();

    byte[] progressPayload = RandomNumberGenerator.GetBytes(256 * 1024);
    string progressSession = "";
    using (var init = await PostJsonAsDoc(http, "/api/upload/init",
               new { name = "进度.bin", size = progressPayload.Length, uploadId = "progress-upload" },
               "progress-client", "进度手机"))
    {
        Check(init.RootElement.GetProperty("ok").GetBoolean(), "P2 接收：init 成功");
        progressSession = init.RootElement.GetProperty("sessionId").GetString() ?? "";
    }
    using (var appendReq = new HttpRequestMessage(HttpMethod.Post,
               $"/api/upload/append?uploadId=progress-upload&offset=0&sessionId={progressSession}")
           {
               Content = new SlowByteContent(progressPayload, 16 * 1024, 70),
           })
    {
        appendReq.Headers.TryAddWithoutValidation("X-Share-Client", "progress-client");
        appendReq.Headers.TryAddWithoutValidation("X-Share-Device", Uri.EscapeDataString("进度手机"));
        Task<HttpResponseMessage> appendSlow = http.SendAsync(appendReq);

        bool sawReceive = false;
        bool sawPositive = false;
        bool monotonic = true;
        bool peerOk = true;
        bool etaConsistent = true;
        long lastDone = 0;
        long maxDone = 0;
        for (int i = 0; i < 100 && !appendSlow.IsCompleted; i++)
        {
            await Task.Delay(25);
            object? snap = SnapOf(boardType, transferBoard, name: "进度.bin", kind: "Receive");
            if (snap == null) continue;
            sawReceive = true;
            long done = SnapLong(snap, "DoneBytes");
            long total = SnapLong(snap, "TotalBytes");
            if (done < lastDone) monotonic = false;
            if (done > 0) sawPositive = true;
            lastDone = done;
            maxDone = Math.Max(maxDone, done);
            if (SnapStr(snap, "PeerName") != "进度手机") peerOk = false;
            double speed = Convert.ToDouble(SnapProp(snap, "SpeedBytesPerSec"));
            object? eta = SnapProp(snap, "EtaSeconds");
            if (double.IsNaN(speed) || speed < 0) etaConsistent = false;
            if (speed > 0 && done > 0 && done < total && eta == null) etaConsistent = false;
        }

        using (HttpResponseMessage appendResponse = await appendSlow)
            Check(appendResponse.IsSuccessStatusCode, "P2 接收：慢速追加完成");
        Check(sawReceive && sawPositive, "P2 接收：追加过程中出现接收任务并推进进度");
        Check(monotonic, "P2 接收：进度单调递增");
        Check(maxDone > 0 && maxDone <= progressPayload.Length, $"P2 接收：已接收字节不超过总量（最大 {maxDone}）");
        Check(peerOk, "P2 接收：任务记录来源临时昵称");
        Check(etaConsistent, "P2 接收：速度 / 剩余时间字段合理（无速度时显示计算中）");
    }
    using (var finish = await PostJsonAs(http,
               $"/api/upload/finish?uploadId=progress-upload&sessionId={progressSession}&name={Uri.EscapeDataString("进度.bin")}&size={progressPayload.Length}",
               new { }, "progress-client", "进度手机"))
        Check(finish.IsSuccessStatusCode, "P2 接收：完成后收尾成功");
    Check(File.Exists(Path.Combine(tempRoot, "inbox", "进度.bin")), "P2 接收：文件落盘");
    Check(SnapOf(boardType, transferBoard, name: "进度.bin", kind: "Receive") == null,
        "P2 接收：完成后任务从进行中移除");
    Check(!Directory.Exists(Path.Combine(tempRoot, "inbox", ".partial")),
        "P2 接收：完成后不存在空 .partial 目录");

    Console.WriteLine("== P2：主机取消接收删除半截文件 ==");
    byte[] hostCancelPayload = RandomNumberGenerator.GetBytes(64 * 1024);
    string hostCancelSession = "";
    using (var init = await PostJsonAsDoc(http, "/api/upload/init",
               new { name = "主机取消.bin", size = hostCancelPayload.Length, uploadId = "host-cancel-upload" },
               "host-cancel-client", "主机取消手机"))
    {
        Check(init.RootElement.GetProperty("ok").GetBoolean(), "主机取消：init 成功");
        hostCancelSession = init.RootElement.GetProperty("sessionId").GetString() ?? "";
    }
    object? hostCancelSnap = null;
    HttpResponseMessage? hostCancelResp = null;
    using (var cancelReq = new HttpRequestMessage(HttpMethod.Post,
               $"/api/upload/append?uploadId=host-cancel-upload&sessionId={hostCancelSession}&offset=0")
           {
               Content = new SlowByteContent(hostCancelPayload, 16 * 1024, 60),
           })
    {
        cancelReq.Headers.TryAddWithoutValidation("X-Share-Client", "host-cancel-client");
        cancelReq.Headers.TryAddWithoutValidation("X-Share-Device", Uri.EscapeDataString("主机取消手机"));
        Task<HttpResponseMessage> hostCancelSend = http.SendAsync(cancelReq);
        for (int i = 0; i < 80; i++)
        {
            await Task.Delay(25);
            hostCancelSnap = SnapOf(boardType, transferBoard, name: "主机取消.bin", kind: "Receive");
            if (hostCancelSnap != null && SnapLong(hostCancelSnap, "DoneBytes") > 0) break;
        }
        string hostCancelTaskId = hostCancelSnap == null ? "" : SnapStr(hostCancelSnap, "Id");
        bool accepted = hostCancelTaskId.Length > 0
            && (bool)boardType.GetMethod("Cancel")!.Invoke(transferBoard, new object[] { hostCancelTaskId })!;
        Check(hostCancelSnap != null && accepted, "主机取消：任务出现且任务表接受取消");
        try { hostCancelResp = await hostCancelSend; }
        catch (Exception ex)
        {
            Check(false, "主机取消：追加请求应返回 409 cancelled，但出现异常：" + ex);
        }
        if (hostCancelResp != null)
        {
            string body = await hostCancelResp.Content.ReadAsStringAsync();
            Check(hostCancelResp.StatusCode == HttpStatusCode.Conflict
                  && body.Contains("\"error\":\"cancelled\"", StringComparison.Ordinal),
                $"主机取消：追加返回 409 cancelled（实际 {(int)hostCancelResp.StatusCode}：{body}）");
        }
    }
    hostCancelResp?.Dispose();
    bool hostCancelGone = await WaitUntilAsync(
        () => SnapOf(boardType, transferBoard, name: "主机取消.bin", kind: "Receive") == null, 3000);
    Check(hostCancelGone, "主机取消：任务从进行中移除");
    string hostCancelPart = Path.Combine(tempRoot, "inbox", ".partial", "host-cancel-upload.part");
    string hostCancelMeta = Path.Combine(tempRoot, "inbox", ".partial", "host-cancel-upload.json");
    Check(!File.Exists(hostCancelPart) && !File.Exists(hostCancelMeta),
        "主机取消：半截 .part 与 .json 已删除（不留下半截文件）");
    Check(!File.Exists(Path.Combine(tempRoot, "inbox", "主机取消.bin")),
        "主机取消：不会把半截文件放进接收目录");
    Check(!Directory.Exists(Path.Combine(tempRoot, "inbox", ".partial")),
        "主机取消后空 .partial 目录已清理");
    using (var hostPending = await GetJsonAs(http, "/api/upload/pending", "host-cancel-client", "主机取消手机"))
        Check(hostPending.RootElement.GetProperty("pending").GetArrayLength() == 0,
            "主机取消后不再出现在未完成传输");

    Console.WriteLine("== P2：主机取消删除失败保留残留记录并可重试 ==");
    byte[] residualPayload = RandomNumberGenerator.GetBytes(16 * 1024);
    string residualSession = "";
    using (var init = await PostJsonAsDoc(http, "/api/upload/init",
               new { name = "残留.bin", size = residualPayload.Length, uploadId = "host-residual-upload" },
               "residual-client", "残留手机"))
    {
        residualSession = init.RootElement.GetProperty("sessionId").GetString() ?? "";
        Check(init.RootElement.GetProperty("ok").GetBoolean(), "残留用例：init 成功");
    }
    Check(await Append(http, "host-residual-upload", residualSession, 0, residualPayload[..8192]),
        "残留用例：先写入半截分片");
    string residualPart = Path.Combine(tempRoot, "inbox", ".partial", "host-residual-upload.part");
    string residualMeta = Path.Combine(tempRoot, "inbox", ".partial", "host-residual-upload.json");
    object? residualSnap = SnapOf(boardType, transferBoard, name: "残留.bin", kind: "Receive");
    string residualTaskId = residualSnap == null ? "" : SnapStr(residualSnap, "Id");
    Check(!string.IsNullOrEmpty(residualTaskId), "残留用例：接收任务存在");
    using (var hold = new FileStream(residualPart, FileMode.Open, FileAccess.Read, FileShare.None))
    {
        Check((bool)boardType.GetMethod("Cancel")!.Invoke(transferBoard, new object[] { residualTaskId })!,
            "残留用例：主机取消任务");
        bool becameResidual = await WaitUntilAsync(() =>
            SnapOf(boardType, transferBoard, name: "残留.bin", kind: "Receive") is { } s
            && SnapProp(s, "State")!.ToString() == "Residual", 3000);
        Check(becameResidual, "残留用例：删除失败保留传输记录（Residual）");
        Check(File.Exists(residualPart), "残留用例：被占用的半截文件仍在");
        Check(!File.Exists(residualMeta), "残留用例：锁释放前仍尝试删除元数据");
        using (var pendingResidual = await GetJsonAs(http, "/api/upload/pending", "residual-client", "残留手机"))
            Check(pendingResidual.RootElement.GetProperty("pending").GetArrayLength() == 0,
                "残留清理中的条目不当成未完成可续传项");
        using (var retryInit = await PostJsonAs(http, "/api/upload/init",
                   new { name = "残留.bin", size = residualPayload.Length, uploadId = "host-residual-upload" },
                   "residual-client", "残留手机"))
            Check(retryInit.StatusCode == HttpStatusCode.Conflict
                  && (await retryInit.Content.ReadAsStringAsync()).Contains("\"error\":\"residual\"", StringComparison.Ordinal),
                "残留记录存在时同 uploadId 新 init 被 residual 拒绝，避免续写半截文件");
    }
    bool retried = (bool)boardType.GetMethod("RetryResidualCleanup")!.Invoke(transferBoard, new object[] { residualTaskId })!;
    Check(retried, "残留用例：触发删除残留文件重试");
    Check(await WaitUntilAsync(
        () => SnapOf(boardType, transferBoard, name: "残留.bin", kind: "Receive") == null, 3000),
        "残留用例：重试删除成功后记录移除");
    Check(!File.Exists(residualPart) && !File.Exists(residualMeta),
        "残留用例：重试后 .part/.json 均删除");
    Check(!Directory.Exists(Path.Combine(tempRoot, "inbox", ".partial")),
        "残留清理成功后空 .partial 目录已删除");

    Console.WriteLine("== P2：发送端显式取消保留断点并可续传 ==");
    byte[] cancelPayload = RandomNumberGenerator.GetBytes(128 * 1024);
    string cancelSession = "";
    using (var init = await PostJsonAsDoc(http, "/api/upload/init",
               new { name = "续传.bin", size = cancelPayload.Length, uploadId = "cancel-upload" },
               "cancel-client", "取消手机"))
    {
        Check(init.RootElement.GetProperty("ok").GetBoolean(), "发送端取消：init 成功");
        cancelSession = init.RootElement.GetProperty("sessionId").GetString() ?? "";
    }

    object? cancelSnap = null;
    Task<HttpResponseMessage>? cancelSend = null;
    using (var cancelReq = new HttpRequestMessage(HttpMethod.Post,
               $"/api/upload/append?uploadId=cancel-upload&sessionId={cancelSession}&offset=0")
           {
               Content = new SlowByteContent(cancelPayload, 16 * 1024, 80),
           })
    {
        cancelReq.Headers.TryAddWithoutValidation("X-Share-Client", "cancel-client");
        cancelReq.Headers.TryAddWithoutValidation("X-Share-Device", Uri.EscapeDataString("取消手机"));
        cancelSend = http.SendAsync(cancelReq);
        for (int i = 0; i < 80; i++)
        {
            await Task.Delay(25);
            cancelSnap = SnapOf(boardType, transferBoard, name: "续传.bin", kind: "Receive");
            if (cancelSnap != null && SnapLong(cancelSnap, "DoneBytes") > 0) break;
        }
        Check(cancelSnap != null, "发送端取消：任务出现");
        using var cancelCall = await PostJsonAs(http, "/api/upload/cancel",
            new { uploadId = "cancel-upload", sessionId = cancelSession }, "cancel-client", "取消手机");
        Check(cancelCall.StatusCode == HttpStatusCode.OK, "发送端显式取消接口返回 200");
        try { using HttpResponseMessage ignored = await cancelSend; }
        catch { /* 连接被中止是预期 */ }
    }
    object? cancelKept = null;
    bool cancelInterrupted = await WaitUntilAsync(() =>
    {
        cancelKept = SnapOf(boardType, transferBoard, name: "续传.bin", kind: "Receive");
        return cancelKept != null && SnapProp(cancelKept, "State")!.ToString() == "Interrupted";
    }, 3000);
    Check(cancelInterrupted, "发送端取消：主机保留 Interrupted 行（不直接消失）");
    string cancelPart = Path.Combine(tempRoot, "inbox", ".partial", "cancel-upload.part");
    string cancelMeta = Path.Combine(tempRoot, "inbox", ".partial", "cancel-upload.json");
    long kept = File.Exists(cancelPart) ? new FileInfo(cancelPart).Length : 0;
    Check(kept > 0 && kept < cancelPayload.Length && File.Exists(cancelMeta),
        $"发送端取消：保留 .part + .json 供续传（已接收 {kept} 字节）");
    Check(cancelKept != null && SnapLong(cancelKept, "DoneBytes") == kept
          && SnapLong(cancelKept, "TotalBytes") == cancelPayload.Length
          && SnapProp(cancelKept, "CancelReason")!.ToString() == "Peer"
          && SnapLong(cancelKept, "Percent") == kept * 100 / cancelPayload.Length,
        $"发送端取消：中断行保留恰好已完成进度 {kept} / {cancelPayload.Length} 与取消来源");
    Check(!(bool)boardType.GetMethod("IsReceiveActive")!.Invoke(transferBoard, new object[] { "cancel-upload" })!
          && (bool)boardType.GetMethod("IsReceiveInterrupted")!.Invoke(transferBoard, new object[] { "cancel-upload" })!,
        "发送端取消：中断行不计入活跃接收，但标记可清理 / 可续传");
    using (var pendingCancel = await GetJsonAs(http, "/api/upload/pending", "cancel-client", "取消手机"))
        Check(pendingCancel.RootElement.GetProperty("pending").EnumerateArray()
                .Any(e => e.GetProperty("uploadId").GetString() == "cancel-upload"),
            "发送端取消后可以重新看到未完成项");

    long resumeOffset = 0;
    string cancelSession2 = "";
    using (var again = await PostJsonAsDoc(http, "/api/upload/init",
               new { name = "续传.bin", size = cancelPayload.Length, uploadId = "cancel-upload" },
               "cancel-client", "续传手机"))
    {
        resumeOffset = again.RootElement.GetProperty("offset").GetInt64();
        cancelSession2 = again.RootElement.GetProperty("sessionId").GetString() ?? "";
    }
    Check(resumeOffset == kept && resumeOffset > 0, $"发送端取消：重新 init 返回断点 offset={resumeOffset}（保留 {kept}）");
    Check(cancelSession2.Length > 0 && cancelSession2 != cancelSession, "重新 init 生成新会话");
    object? cancelResumed = SnapOf(boardType, transferBoard, name: "续传.bin", kind: "Receive");
    Check(cancelResumed != null && SnapProp(cancelResumed, "State")!.ToString() == "Active"
          && SnapLong(cancelResumed, "DoneBytes") == resumeOffset,
        "发送端重新 init 同一 uploadId：主机行恢复 Active、清理按钮消失并可继续进度");
    Check((bool)boardType.GetMethod("IsReceiveActive")!.Invoke(transferBoard, new object[] { "cancel-upload" })!
          && !(bool)boardType.GetMethod("IsReceiveInterrupted")!.Invoke(transferBoard, new object[] { "cancel-upload" })!,
        "重新 init 后中断标记清除、恢复活跃接收");
    using (var pendingDuring = await GetJsonAs(http, "/api/upload/pending", "cancel-client", "续传手机"))
        Check(!pendingDuring.RootElement.GetProperty("pending").EnumerateArray()
                .Any(e => e.GetProperty("uploadId").GetString() == "cancel-upload"),
            "重试活跃期间不再显示为未完成传输");
    using (var staleReq = new HttpRequestMessage(HttpMethod.Post,
               $"/api/upload/append?uploadId=cancel-upload&sessionId={cancelSession}&offset={resumeOffset}")
           {
               Content = new ByteArrayContent(cancelPayload[(int)resumeOffset..((int)resumeOffset + 1)]),
           })
    {
        staleReq.Headers.TryAddWithoutValidation("X-Share-Client", "cancel-client");
        staleReq.Headers.TryAddWithoutValidation("X-Share-Device", Uri.EscapeDataString("续传手机"));
        using HttpResponseMessage staleResp = await http.SendAsync(staleReq);
        string staleBody = await staleResp.Content.ReadAsStringAsync();
        Check(staleResp.StatusCode == HttpStatusCode.Conflict
              && staleBody.Contains("\"error\":\"stale\"", StringComparison.Ordinal),
            "旧 session 的 append 被 409 stale 拒绝，不污染新会话");
    }
    using (var activeClear = await PostJsonAs(http, "/api/upload/pending/clear",
               new { uploadId = "cancel-upload" }, "cancel-client", "续传手机"))
    {
        string body = await activeClear.Content.ReadAsStringAsync();
        Check(activeClear.StatusCode == HttpStatusCode.Conflict
              && body.Contains("\"error\":\"active\"", StringComparison.Ordinal),
            "真正活跃的续传任务仍拒绝清除并准确返回 active");
    }
    Check(await Append(http, "cancel-upload", cancelSession2, resumeOffset, cancelPayload[(int)resumeOffset..]),
        "发送端取消：从断点续传成功");
    using (var finish = await PostJsonAs(http,
               $"/api/upload/finish?uploadId=cancel-upload&sessionId={cancelSession2}&name={Uri.EscapeDataString("续传.bin")}&size={cancelPayload.Length}",
               new { }, "cancel-client", "续传手机"))
        Check(finish.IsSuccessStatusCode, "发送端取消：续传后收尾成功");
    string resumedPath = Path.Combine(tempRoot, "inbox", "续传.bin");
    Check(File.Exists(resumedPath) && File.ReadAllBytes(resumedPath).SequenceEqual(cancelPayload),
        "发送端取消：续传文件与原始字节一致");
    Check(!File.Exists(cancelPart) && !File.Exists(cancelMeta) && !Directory.Exists(Path.Combine(tempRoot, "inbox", ".partial")),
        "续传完成：.part/.json 与空 .partial 目录均清理");

    Console.WriteLine("== P2：取消后立即清除竞态 / 重复清除幂等 ==");
    byte[] racePayload = RandomNumberGenerator.GetBytes(64 * 1024);
    string raceSession = "";
    using (var init = await PostJsonAsDoc(http, "/api/upload/init",
               new { name = "立即清除.bin", size = racePayload.Length, uploadId = "race-clear-upload" },
               "race-client", "竞态手机"))
    {
        raceSession = init.RootElement.GetProperty("sessionId").GetString() ?? "";
        Check(init.RootElement.GetProperty("ok").GetBoolean(), "竞态用例：init 成功");
    }
    using (var raceReq = new HttpRequestMessage(HttpMethod.Post,
               $"/api/upload/append?uploadId=race-clear-upload&sessionId={raceSession}&offset=0")
           {
               Content = new SlowByteContent(racePayload, 16 * 1024, 90),
           })
    {
        raceReq.Headers.TryAddWithoutValidation("X-Share-Client", "race-client");
        raceReq.Headers.TryAddWithoutValidation("X-Share-Device", Uri.EscapeDataString("竞态手机"));
        Task<HttpResponseMessage> raceSend = http.SendAsync(raceReq);
        object? raceSnap = null;
        for (int i = 0; i < 80; i++)
        {
            await Task.Delay(20);
            raceSnap = SnapOf(boardType, transferBoard, name: "立即清除.bin");
            if (raceSnap != null && SnapLong(raceSnap, "DoneBytes") > 0) break;
        }
        Check(raceSnap != null, "竞态用例：慢速 append 在途");
        Task<HttpResponseMessage> raceCancel = PostJsonAs(http, "/api/upload/cancel",
            new { uploadId = "race-clear-upload", sessionId = raceSession }, "race-client", "竞态手机");
        bool sawCancelling = await WaitUntilAsync(() =>
        {
            object? s = SnapOf(boardType, transferBoard, name: "立即清除.bin", kind: "Receive");
            return s == null || SnapProp(s, "State")!.ToString() == "Cancelling";
        }, 3000);
        Check(sawCancelling, "竞态用例：取消请求已标记正在取消");
        // 不等取消响应结束，立刻发清除：服务端必须等待正在取消的请求释放文件后删除。
        using HttpResponseMessage raceClear = await PostJsonAs(http, "/api/upload/pending/clear",
            new { uploadId = "race-clear-upload" }, "race-client", "竞态手机");
        using HttpResponseMessage raceCancelResp = await raceCancel;
        Check(raceCancelResp.StatusCode == HttpStatusCode.OK, "取消后立即清除：取消请求成功");
        Check(raceClear.StatusCode == HttpStatusCode.OK,
            "取消后立即清除：清除请求成功（不报 active/delete_failed）");
        try { using HttpResponseMessage ignored = await raceSend; }
        catch { /* 连接被中止是预期 */ }
    }
    string racePart = Path.Combine(tempRoot, "inbox", ".partial", "race-clear-upload.part");
    string raceMeta = Path.Combine(tempRoot, "inbox", ".partial", "race-clear-upload.json");
    Check(!File.Exists(racePart) && !File.Exists(raceMeta), "取消后立即清除：分片与记录均已删除");
    Check(!Directory.Exists(Path.Combine(tempRoot, "inbox", ".partial")),
        "取消后立即清除：空 .partial 目录已删除");

    // 重复并发清除同一断点：两个请求都成功，无 delete_failed。
    byte[] dupPayload = RandomNumberGenerator.GetBytes(16 * 1024);
    string dupSession = "";
    using (var init = await PostJsonAsDoc(http, "/api/upload/init",
               new { name = "重复清除.bin", size = dupPayload.Length, uploadId = "dup-clear-upload" },
               "dup-client", "重复手机"))
        dupSession = init.RootElement.GetProperty("sessionId").GetString() ?? "";
    Check(await Append(http, "dup-clear-upload", dupSession, 0, dupPayload[..1024]), "重复清除用例：写入半截");
    using (var cancelDup = await PostJsonAs(http, "/api/upload/cancel",
               new { uploadId = "dup-clear-upload", sessionId = dupSession }, "dup-client", "重复手机"))
        Check(cancelDup.StatusCode == HttpStatusCode.OK, "重复清除用例：发送端取消成功");
    Task<HttpResponseMessage> dupClear1 = PostJsonAs(http, "/api/upload/pending/clear",
        new { uploadId = "dup-clear-upload" }, "dup-client", "重复手机");
    Task<HttpResponseMessage> dupClear2 = PostJsonAs(http, "/api/upload/pending/clear",
        new { uploadId = "dup-clear-upload" }, "dup-client", "重复手机");
    HttpResponseMessage[] dupClearResponses = await Task.WhenAll(dupClear1, dupClear2);
    Check(dupClearResponses.All(r => r.StatusCode == HttpStatusCode.OK),
        "取消后重复/并发清除同一项均幂等成功");
    Check(!Directory.Exists(Path.Combine(tempRoot, "inbox", ".partial")),
        "重复清除后不残留空 .partial 目录");

    Console.WriteLine("== P2：校验失败清理 .part/.meta 与空目录 ==");
    string badSizeSession = "";
    using (var init = await PostJsonAsDoc(http, "/api/upload/init",
               new { name = "坏大小.bin", size = 8, uploadId = "bad-size-upload" }, "bad-client", "校验手机"))
        badSizeSession = init.RootElement.GetProperty("sessionId").GetString() ?? "";
    Check(await Append(http, "bad-size-upload", badSizeSession, 0, new byte[4]), "坏大小用例：写入 4 字节");
    using (var badFinish = await PostJsonAs(http,
               $"/api/upload/finish?uploadId=bad-size-upload&sessionId={badSizeSession}&name={Uri.EscapeDataString("坏大小.bin")}&size=8",
               new { }, "bad-client", "校验手机"))
        Check(badFinish.StatusCode == HttpStatusCode.UnprocessableEntity, "大小不符 finish 返回 422");
    Check(!Directory.Exists(Path.Combine(tempRoot, "inbox", ".partial")),
        "大小不符失败后 .part/.json 与空 .partial 目录均清理");
    string badSumSession = "";
    using (var init = await PostJsonAsDoc(http, "/api/upload/init",
               new { name = "坏校验.bin", size = 4, uploadId = "bad-sum-upload" }, "bad-client", "校验手机"))
        badSumSession = init.RootElement.GetProperty("sessionId").GetString() ?? "";
    Check(await Append(http, "bad-sum-upload", badSumSession, 0, new byte[4]), "坏校验用例：写入 4 字节");
    using (var badFinish = await PostJsonAs(http,
               $"/api/upload/finish?uploadId=bad-sum-upload&sessionId={badSumSession}&name={Uri.EscapeDataString("坏校验.bin")}&size=4&sha256=deadbeef",
               new { }, "bad-client", "校验手机"))
        Check(badFinish.StatusCode == HttpStatusCode.UnprocessableEntity, "校验失败 finish 返回 422");
    Check(!Directory.Exists(Path.Combine(tempRoot, "inbox", ".partial")),
        "校验失败后 .part/.json 与空 .partial 目录均清理");

    Console.WriteLine("== P2：连接端断开清理接收任务并保留断点 ==");
    byte[] abortPayload = RandomNumberGenerator.GetBytes(64 * 1024);
    string abortSession = "";
    using (var init = await PostJsonAsDoc(http, "/api/upload/init",
               new { name = "断开.bin", size = abortPayload.Length, uploadId = "abort-upload" },
               "abort-client", "断开手机"))
    {
        Check(init.RootElement.GetProperty("ok").GetBoolean(), "断线清理：init 成功");
        abortSession = init.RootElement.GetProperty("sessionId").GetString() ?? "";
    }
    using (var abortCts = new CancellationTokenSource())
    using (var abortReq = new HttpRequestMessage(HttpMethod.Post,
               $"/api/upload/append?uploadId=abort-upload&sessionId={abortSession}&offset=0")
           {
               Content = new SlowByteContent(abortPayload, 16 * 1024, 80),
           })
    {
        abortReq.Headers.TryAddWithoutValidation("X-Share-Client", "abort-client");
        abortReq.Headers.TryAddWithoutValidation("X-Share-Device", Uri.EscapeDataString("断开手机"));
        Task<HttpResponseMessage> abortSend = http.SendAsync(abortReq, abortCts.Token);
        object? abortSnap = null;
        for (int i = 0; i < 80; i++)
        {
            await Task.Delay(25);
            abortSnap = SnapOf(boardType, transferBoard, name: "断开.bin", kind: "Receive");
            if (abortSnap != null && SnapLong(abortSnap, "DoneBytes") > 0) break;
        }
        Check(abortSnap != null && SnapLong(abortSnap, "DoneBytes") > 0, "断线清理：断开前接收任务存在且已有进度");
        abortCts.Cancel();
        try { using HttpResponseMessage ignored = await abortSend; }
        catch { /* 客户端主动取消，连接断开 */ }
    }
    object? abortKept = null;
    bool abortInterrupted = await WaitUntilAsync(() =>
    {
        abortKept = SnapOf(boardType, transferBoard, name: "断开.bin", kind: "Receive");
        return abortKept != null && SnapProp(abortKept, "State")!.ToString() == "Interrupted";
    }, 3000);
    Check(abortInterrupted, "断线清理：连接端断开后主机保留 Interrupted 行");
    Check(abortKept != null && SnapLong(abortKept, "DoneBytes") > 0
          && SnapLong(abortKept, "DoneBytes") <= abortPayload.Length
          && SnapProp(abortKept, "CancelReason")!.ToString() == "Disconnected"
          && SnapLong(abortKept, "TotalBytes") == abortPayload.Length,
        "断线清理：保留断线前的已完成进度与 Disconnected 来源");
    Check(!(bool)boardType.GetMethod("IsReceiveActive")!.Invoke(transferBoard, new object[] { "abort-upload" })!,
        "断线清理：中断行不是活跃接收（可被连接端清除或主机清理）");
    string abortPart = Path.Combine(tempRoot, "inbox", ".partial", "abort-upload.part");
    Check(File.Exists(abortPart), "断线清理：保留 .part 供重试续传");
    using (var abortPending = await GetJsonAs(http, "/api/upload/pending", "abort-client", "断开手机"))
        Check(abortPending.RootElement.GetProperty("pending").EnumerateArray()
                .Any(e => e.GetProperty("uploadId").GetString() == "abort-upload"),
            "断线后未完成项可被重新发现");
    using (var abortClear = await PostJsonAs(http, "/api/upload/pending/clear",
               new { uploadId = "abort-upload" }, "abort-client", "断开手机"))
        Check(abortClear.StatusCode == HttpStatusCode.OK, "断线后清除未完成成功");
    Check(await WaitUntilAsync(() => SnapOf(boardType, transferBoard, name: "断开.bin", kind: "Receive") == null, 2000),
        "网页清除未完成后主机中断行同步消失");
    Check(!Directory.Exists(Path.Combine(tempRoot, "inbox", ".partial")),
        "断线后清除未完成：空 .partial 目录清理");

    Console.WriteLine("== P2：主机中断行清理失败重试（保留原因可重试）==");
    byte[] cleanFailPayload = RandomNumberGenerator.GetBytes(32 * 1024);
    string cleanFailSession = "";
    using (var init = await PostJsonAsDoc(http, "/api/upload/init",
               new { name = "中断清理失败.bin", size = cleanFailPayload.Length, uploadId = "interrupt-clean-fail" },
               "interrupt-clean-client", "中断清理手机"))
    {
        Check(init.RootElement.GetProperty("ok").GetBoolean(), "中断清理用例：init 成功");
        cleanFailSession = init.RootElement.GetProperty("sessionId").GetString() ?? "";
    }
    Check(await Append(http, "interrupt-clean-fail", cleanFailSession, 0, cleanFailPayload[..8192]),
        "中断清理用例：先写入半截分片");
    using (var cancelClean = await PostJsonAs(http, "/api/upload/cancel",
               new { uploadId = "interrupt-clean-fail", sessionId = cleanFailSession },
               "interrupt-clean-client", "中断清理手机"))
        Check(cancelClean.StatusCode == HttpStatusCode.OK, "中断清理用例：发送方取消成功");
    object? cleanSnap = null;
    bool cleanInterrupted = await WaitUntilAsync(() =>
    {
        cleanSnap = SnapOf(boardType, transferBoard, name: "中断清理失败.bin", kind: "Receive");
        return cleanSnap != null && SnapProp(cleanSnap, "State")!.ToString() == "Interrupted";
    }, 3000);
    Check(cleanInterrupted, "中断清理用例：主机保留 Interrupted 行");
    string cleanTaskId = cleanSnap == null ? "" : SnapStr(cleanSnap, "Id");
    string cleanPart = Path.Combine(tempRoot, "inbox", ".partial", "interrupt-clean-fail.part");
    string cleanMeta = Path.Combine(tempRoot, "inbox", ".partial", "interrupt-clean-fail.json");
    using (var hold = new FileStream(cleanPart, FileMode.Open, FileAccess.Read, FileShare.None))
    {
        bool started = cleanTaskId.Length > 0
            && (bool)boardType.GetMethod("CleanupInterruptedReceive")!.Invoke(transferBoard, new object[] { cleanTaskId })!;
        Check(started, "中断清理用例：主机点击「清理已传分片」");
        bool cleanResidual = await WaitUntilAsync(() =>
        {
            object? s = SnapOf(boardType, transferBoard, id: cleanTaskId);
            return s != null && SnapProp(s, "State")!.ToString() == "Residual"
                   && !string.IsNullOrEmpty(SnapStr(s, "Error"));
        }, 3000);
        Check(cleanResidual, "中断清理用例：删除失败保留 Residual 行与失败原因，可重试");
        Check(File.Exists(cleanPart), "中断清理用例：失败时 .part 仍保留");
    }
    bool cleanRetried = cleanTaskId.Length > 0
        && (bool)boardType.GetMethod("RetryResidualCleanup")!.Invoke(transferBoard, new object[] { cleanTaskId })!;
    Check(cleanRetried, "中断清理用例：重试删除残留");
    Check(await WaitUntilAsync(() => SnapOf(boardType, transferBoard, id: cleanTaskId) == null, 3000),
        "中断清理用例：重试成功后行移除");
    Check(!File.Exists(cleanPart) || !File.Exists(cleanMeta), "中断清理用例：重试后删除 .part/.json");
    Check(!Directory.Exists(Path.Combine(tempRoot, "inbox", ".partial")) || !Directory.EnumerateFileSystemEntries(
        Path.Combine(tempRoot, "inbox", ".partial")).Any(), "中断清理用例：空 .partial 目录清理");

    Console.WriteLine("== P2：磁盘残留分片扫描 / 清理 / 重启孤儿 / 空目录 ==");
    string residualRoot = Path.Combine(tempRoot, "inbox", ".partial");
    Directory.CreateDirectory(residualRoot);
    string restartOrphanPart = Path.Combine(residualRoot, "restart-orphan.part");
    string restartOrphanMeta = Path.Combine(residualRoot, "restart-orphan.json");
    string restartPendingPart = Path.Combine(residualRoot, "resume-after-restart.part");
    string restartPendingMeta = Path.Combine(residualRoot, "resume-after-restart.json");
    File.WriteAllBytes(restartOrphanPart, new byte[9]);
    File.WriteAllText(restartOrphanMeta, "{broken-after-crash");
    File.WriteAllBytes(restartPendingPart, new byte[5]);
    File.WriteAllText(restartPendingMeta,
        "{\"name\":\"重启可续传.bin\",\"size\":20,\"clientId\":\"restart-client\",\"fromName\":\"重启手机\"}");
    int synced = (int)boardType.GetMethod("SyncDiskResiduals")!.Invoke(transferBoard, new object[] { residualRoot })!;
    Check(synced == 1, "磁盘残留：重启后孤儿 .part + 坏 .json 被发现（可续传未完成项不列入）");
    object? diskSnap = SnapOf(boardType, transferBoard, name: "restart-orphan", kind: "Receive");
    Check(diskSnap != null && SnapProp(diskSnap, "State")!.ToString() == "Residual"
          && (bool)SnapProp(diskSnap, "DiskResidual")!
          && SnapLong(diskSnap, "DoneBytes") == 9,
        "磁盘残留：行显示名称 / 大小进度 / 明确残留状态");
    Check(File.Exists(restartPendingPart) && File.Exists(restartPendingMeta),
        "磁盘残留：不展示也不删除可续传未完成项对应的分片");
    using (var restartPending = await GetJsonAs(http, "/api/upload/pending", "restart-client", "重启手机"))
        Check(restartPending.RootElement.GetProperty("pending").EnumerateArray()
                .Any(e => e.GetProperty("uploadId").GetString() == "resume-after-restart"),
            "重启后可续传未完成项仍归网页未完成列表");
    string diskTaskId = diskSnap == null ? "" : SnapStr(diskSnap, "Id");
    using (var hold = new FileStream(restartOrphanPart, FileMode.Open, FileAccess.Read, FileShare.None))
    {
        Check((bool)boardType.GetMethod("RetryResidualCleanup")!.Invoke(transferBoard, new object[] { diskTaskId })!,
            "磁盘残留：点击清理重组残留分片");
        bool diskFailed = await WaitUntilAsync(() =>
        {
            object? s = SnapOf(boardType, transferBoard, id: diskTaskId);
            return s != null && SnapProp(s, "State")!.ToString() == "Residual"
                   && !string.IsNullOrEmpty(SnapStr(s, "Error"));
        }, 3000);
        Check(diskFailed, "磁盘残留：删除失败保留原因，可重试");
        Check(File.Exists(restartOrphanPart), "磁盘残留：失败时文件仍在");
    }
    Check((bool)boardType.GetMethod("RetryResidualCleanup")!.Invoke(transferBoard, new object[] { diskTaskId })!,
        "磁盘残留：重试删除残留文件");
    Check(await WaitUntilAsync(() => SnapOf(boardType, transferBoard, id: diskTaskId) == null, 3000),
        "磁盘残留：重试成功后行移除");
    Check(!File.Exists(restartOrphanPart) && !File.Exists(restartOrphanMeta),
        "磁盘残留：清理删除 .part 与 .json");
    Check(File.Exists(restartPendingPart) && File.Exists(restartPendingMeta),
        "磁盘残留：清理孤儿不误删可续传分片");
    File.Delete(restartPendingPart);
    File.Delete(restartPendingMeta);
    if (Directory.Exists(residualRoot) && !Directory.EnumerateFileSystemEntries(residualRoot).Any())
        Directory.Delete(residualRoot);
    Directory.CreateDirectory(residualRoot);
    string lastOrphan = Path.Combine(residualRoot, "last-orphan.part");
    File.WriteAllBytes(lastOrphan, new byte[3]);
    Check((int)boardType.GetMethod("SyncDiskResiduals")!.Invoke(transferBoard, new object[] { residualRoot })! == 1,
        "磁盘残留：独立残留分片被重新发现");
    object? lastSnap = SnapOf(boardType, transferBoard, name: "last-orphan", kind: "Receive");
    string lastId = lastSnap == null ? "" : SnapStr(lastSnap, "Id");
    Check(lastId.Length > 0
          && (bool)boardType.GetMethod("RetryResidualCleanup")!.Invoke(transferBoard, new object[] { lastId })!,
        "磁盘残留：清理最后一个分片");
    Check(await WaitUntilAsync(() => SnapOf(boardType, transferBoard, id: lastId) == null, 3000),
        "磁盘残留：最后一个分片清理后行移除");
    Check(!File.Exists(lastOrphan), "磁盘残留：最后一个分片文件被删除");
    Check(!Directory.Exists(residualRoot), "磁盘残留：最后一个分片清理后删除空 .partial 目录");

    Console.WriteLine("== P2：下载传输任务（Range / 取消 / 断线清理）==");
    byte[] bigPayload = RandomNumberGenerator.GetBytes(8 * 1024 * 1024);
    string bigSource = Path.Combine(tempRoot, "大文件.bin");
    File.WriteAllBytes(bigSource, bigPayload);
    object bigItem = addPath.Invoke(store, new object[] { bigSource, false })!;
    string bigId = (string)bigItem.GetType().GetProperty("Id")!.GetValue(bigItem)!;

    using (var rangeReq = new HttpRequestMessage(HttpMethod.Get, $"/api/raw/item/{bigId}"))
    {
        rangeReq.Headers.Range = new RangeHeaderValue(100, 199);
        rangeReq.Headers.TryAddWithoutValidation("X-Share-Client", "range-client");
        rangeReq.Headers.TryAddWithoutValidation("X-Share-Device", Uri.EscapeDataString("分段手机"));
        using HttpResponseMessage rangeResp = await http.SendAsync(rangeReq);
        byte[] rangeBytes = await rangeResp.Content.ReadAsByteArrayAsync();
        Check(rangeResp.StatusCode == HttpStatusCode.PartialContent, "Range 请求返回 206");
        Check(rangeResp.Content.Headers.ContentRange?.ToString() == $"bytes 100-199/{bigPayload.Length}",
            "Range 响应带上 Content-Range：" + rangeResp.Content.Headers.ContentRange);
        Check(rangeResp.Content.Headers.ContentLength == 100 && rangeBytes.SequenceEqual(bigPayload[100..200]),
            "Range 响应字节与长度正确");
        Check(rangeResp.Headers.AcceptRanges.Contains("bytes"), "下载仍声明 Accept-Ranges");
        using (var state = await GetJson(http, "/api/state"))
            Check(state.RootElement.GetProperty("items").GetArrayLength() >= 2, "大文件进入共享清单");
    }
    await WaitUntilAsync(
        () => SnapOf(boardType, transferBoard, name: "大文件.bin", kind: "Send", peer: "分段手机") == null, 2000);

    Console.WriteLine("== P2：缩略图预览不入传输任务 / 列表签名 ==");
    var previewCounter = new SmokeCounter();
    Type snapshotType = boardType.Assembly.GetType("LTools.Core.Share.ShareTransferSnapshot", true)!;
    Type finishedDelegateType = typeof(Action<>).MakeGenericType(snapshotType);
    ParameterExpression snapParam = Expression.Parameter(snapshotType, "s");
    Delegate finishedHandler = Expression.Lambda(
        finishedDelegateType,
        Expression.Increment(Expression.Property(Expression.Constant(previewCounter), nameof(SmokeCounter.Value))),
        snapParam).Compile();
    EventInfo finishedEvent = boardType.GetEvent("Finished")!;
    finishedEvent.AddEventHandler(transferBoard, finishedHandler);
    try
    {
        for (int i = 0; i < 3; i++)
        {
            using var previewReq = new HttpRequestMessage(HttpMethod.Get,
                $"/api/raw/item/{bigId}?client=preview-client&device={Uri.EscapeDataString("预览手机")}&preview=1");
            using HttpResponseMessage previewResp = await http.SendAsync(previewReq);
            byte[] previewBytes = await previewResp.Content.ReadAsByteArrayAsync();
            Check(previewResp.StatusCode == HttpStatusCode.OK && previewBytes.SequenceEqual(bigPayload),
                "缩略图 / 预览请求正常返回字节");
            Check(previewResp.Content.Headers.ContentDisposition == null, "预览响应不带 Content-Disposition");
            Check(SnapOf(boardType, transferBoard, name: "大文件.bin", kind: "Send") == null,
                "预览请求不建立发送任务");
        }
        Check(previewCounter.Value == 0, "预览请求不触发完成事件（无完成提示）");
    }
    finally
    {
        finishedEvent.RemoveEventHandler(transferBoard, finishedHandler);
    }

    Console.WriteLine("== P2：原生下载（仅查询参数身份，无自定义头）==");
    using (var anchorReq = new HttpRequestMessage(HttpMethod.Get,
               $"/api/raw/item/{bigId}?client=anchor-client&device={Uri.EscapeDataString("原生下载手机")}"))
    using (HttpResponseMessage anchorResp = await http.SendAsync(anchorReq, HttpCompletionOption.ResponseHeadersRead))
    {
        Check(anchorResp.StatusCode == HttpStatusCode.OK, "原生下载（仅查询参数身份）200");
        object? anchorSnap = null;
        for (int i = 0; i < 60; i++)
        {
            await Task.Delay(20);
            anchorSnap = SnapOf(boardType, transferBoard, name: "大文件.bin", kind: "Send", peer: "原生下载手机");
            if (anchorSnap != null) break;
        }
        Check(anchorSnap != null, "原生下载建立发送任务");
        if (anchorSnap != null)
            Check(SnapStr(anchorSnap, "PeerName") == "原生下载手机", "原生下载任务记录连接端临时昵称");
        System.Collections.IEnumerable peers = (System.Collections.IEnumerable)serverType.GetProperty("Peers")!.GetValue(null)!;
        bool peerRegistered = false;
        foreach (object? p in peers)
        {
            if (p == null) continue;
            Type pt = p.GetType();
            if ((string?)pt.GetProperty("ClientId")!.GetValue(p) == "anchor-client"
                && (string?)pt.GetProperty("Name")!.GetValue(p) == "原生下载手机")
                peerRegistered = true;
        }
        Check(peerRegistered, "查询参数身份登记进连接端注册表");
        string? last = (string?)serverType.GetProperty("LastDevice")!.GetValue(null);
        Check(last == "原生下载手机", "最近连接保持为该连接端昵称（实际：" + (last ?? "空") + "）");
        byte[] body = await anchorResp.Content.ReadAsByteArrayAsync();
        Check(body.SequenceEqual(bigPayload), "原生下载字节与原文一致");
    }
    bool anchorGone = await WaitUntilAsync(
        () => SnapOf(boardType, transferBoard, name: "大文件.bin", kind: "Send", peer: "原生下载手机") == null, 3000);
    Check(anchorGone, "原生下载完成后发送任务移除");

    using (var slowReq = new HttpRequestMessage(HttpMethod.Get, $"/api/raw/item/{bigId}"))
    {
        slowReq.Headers.TryAddWithoutValidation("X-Share-Client", "download-client");
        slowReq.Headers.TryAddWithoutValidation("X-Share-Device", Uri.EscapeDataString("下载手机"));
        using HttpResponseMessage slowResp = await http.SendAsync(slowReq, HttpCompletionOption.ResponseHeadersRead);
        Check(slowResp.StatusCode == HttpStatusCode.OK && slowResp.Content.Headers.ContentLength == bigPayload.Length,
            "慢速下载：响应状态与 Content-Length 正确");

        object? sendSnap = null;
        for (int i = 0; i < 40; i++)
        {
            await Task.Delay(25);
            sendSnap = SnapOf(boardType, transferBoard, name: "大文件.bin", kind: "Send", peer: "下载手机");
            if (sendSnap != null) break;
        }
        Check(sendSnap != null, "下载过程中出现「发送」任务");
        if (sendSnap != null)
        {
            Check(SnapStr(sendSnap, "PeerName") == "下载手机", "下载任务记录去往连接端昵称");
            Check(SnapLong(sendSnap, "TotalBytes") == bigPayload.Length,
                "下载任务总字节等于本次响应 Content-Length");
            string sendId = SnapStr(sendSnap, "Id");
            using var stream = await slowResp.Content.ReadAsStreamAsync();
            byte[] first = new byte[64 * 1024];
            await stream.ReadExactlyAsync(first);
            await Task.Delay(60);
            object? progressed = SnapOf(boardType, transferBoard, id: sendId);
            Check(progressed == null || SnapLong(progressed, "DoneBytes") >= first.Length,
                "下载任务已发送字节随实际写出增长");
            Check((bool)boardType.GetMethod("Cancel")!.Invoke(transferBoard, new object[] { sendId })!,
                "下载任务可取消");
            long downloaded = first.Length;
            bool cutOff = false;
            try
            {
                byte[] buffer = new byte[64 * 1024];
                while (downloaded < bigPayload.Length)
                {
                    int n = await stream.ReadAsync(buffer);
                    if (n <= 0) break;
                    downloaded += n;
                }
            }
            catch (Exception) { cutOff = true; }
            Check(cutOff || downloaded < bigPayload.Length,
                $"取消下载：响应流提前中止（已读取 {downloaded} / {bigPayload.Length}）");
            bool sendGone = await WaitUntilAsync(
                () => SnapOf(boardType, transferBoard, id: sendId) == null, 3000);
            Check(sendGone, "取消下载后任务移除");
        }
    }

    using (var abortDownloadReq = new HttpRequestMessage(HttpMethod.Get, $"/api/raw/item/{bigId}"))
    {
        abortDownloadReq.Headers.TryAddWithoutValidation("X-Share-Client", "download-abort");
        abortDownloadReq.Headers.TryAddWithoutValidation("X-Share-Device", Uri.EscapeDataString("断线手机"));
        using HttpResponseMessage abortDownloadResp =
            await http.SendAsync(abortDownloadReq, HttpCompletionOption.ResponseHeadersRead);
        using (var abortStream = await abortDownloadResp.Content.ReadAsStreamAsync())
        {
            byte[] small = new byte[4096];
            await abortStream.ReadExactlyAsync(small);
            Check(SnapOf(boardType, transferBoard, name: "大文件.bin", kind: "Send", peer: "断线手机") != null,
                "连接端取消下载前发送任务存在");
        }
    }
    bool downloadAbortGone = await WaitUntilAsync(
        () => SnapOf(boardType, transferBoard, name: "大文件.bin", kind: "Send", peer: "断线手机") == null, 3000);
    Check(downloadAbortGone, "连接端取消下载后清理发送任务");

    Console.WriteLine("== P2：另存为（异步 / 重复目标 / 取消清理）==");
    Type saveAsType = asm.GetType("LTools.Core.Share.ShareSaveAs", true)!;
    MethodInfo trySaveAs = saveAsType.GetMethod("TryStart", BindingFlags.Public | BindingFlags.Static)!;
    string saveDir = Path.Combine(tempRoot, "save-as");
    Directory.CreateDirectory(saveDir);
    byte[] saveBytes = RandomNumberGenerator.GetBytes(512 * 1024);
    string saveSrc = Path.Combine(tempRoot, "另存源.bin");
    File.WriteAllBytes(saveSrc, saveBytes);
    string saveDest = Path.Combine(saveDir, "另存结果.bin");

    object? blockerHandle = boardType.GetMethod("TryStartSaveAs")!.Invoke(
        transferBoard, new object[] { Path.GetFileName(saveDest), saveDest, 100L });
    Check(blockerHandle != null, "另存为阻塞任务建立");
    object?[] blockedArgs = { saveSrc, saveDest, null };
    bool blockedStart = (bool)trySaveAs.Invoke(null, blockedArgs)!;
    Check(!blockedStart && ((string?)blockedArgs[2] ?? "").Contains("已有", StringComparison.Ordinal),
        "同一目标已有另存为任务时拒绝并提示：" + blockedArgs[2]);
    if (blockerHandle != null)
        blockerHandle.GetType().GetMethod("Cancelled")!.Invoke(blockerHandle, new object?[] { "测试清理" });

    object?[] saveOkArgs = { saveSrc, saveDest, null };
    Check((bool)trySaveAs.Invoke(null, saveOkArgs)!, "另存为任务启动成功");
    bool saved = await WaitUntilAsync(
        () => File.Exists(saveDest)
              && SnapOf(boardType, transferBoard, kind: "SaveAs") == null, 5000);
    Check(saved, "另存为完成并移除任务");
    Check(File.Exists(saveDest) && File.ReadAllBytes(saveDest).SequenceEqual(saveBytes), "另存为内容与源文件一致");
    Check(!Directory.EnumerateFiles(saveDir).Any(f => Path.GetFileName(f).Contains(".ltools-save-", StringComparison.Ordinal)),
        "另存为成功后不残留临时文件");

    string bigSaveSrc = Path.Combine(tempRoot, "另存大源.bin");
    using (var fs = File.Create(bigSaveSrc)) fs.SetLength(256L * 1024 * 1024);
    string cancelDest = Path.Combine(saveDir, "取消结果.bin");
    object?[] cancelSaveArgs = { bigSaveSrc, cancelDest, null };
    Check((bool)trySaveAs.Invoke(null, cancelSaveArgs)!, "大文件另存为启动");
    object? saveTask = SnapOf(boardType, transferBoard, kind: "SaveAs");
    string saveTaskId = saveTask == null ? "" : SnapStr(saveTask, "Id");
    bool saveCancelOk = saveTaskId.Length > 0
        && (bool)boardType.GetMethod("Cancel")!.Invoke(transferBoard, new object[] { saveTaskId })!;
    Check(saveCancelOk, "另存为任务可取消");
    bool saveCleared = await WaitUntilAsync(
        () => SnapOf(boardType, transferBoard, kind: "SaveAs") == null, 5000);
    Check(saveCleared, "取消另存为后任务移除");
    Check(!File.Exists(cancelDest), "取消另存为不生成目标文件");
    string cancelDestPrefix = "." + Path.GetFileName(cancelDest) + ".ltools-save-";
    Check(!Directory.EnumerateFiles(saveDir).Any(f => Path.GetFileName(f).StartsWith(cancelDestPrefix, StringComparison.Ordinal)),
        "取消另存为清理临时文件");
    Check(File.Exists(bigSaveSrc), "取消另存为不影响源文件");

    Console.WriteLine("== 无限流：连续分片 / 状态查询 / 初始化均不 429 ==");
    {
        const int manyChunks = 205;
        const int chunkSize = 4096;
        long chunkTotal = (long)manyChunks * chunkSize;
        byte[] chunk = new byte[chunkSize];
        string manySession;
        using (var manyInit = await PostJsonAsDoc(http, "/api/upload/init",
                   new { name = "连续分片.bin", size = chunkTotal, uploadId = "many-chunks" },
                   "many-client", "连续发送手机"))
        {
            Check(manyInit.RootElement.GetProperty("ok").GetBoolean(), "连续分片：init 成功");
            manySession = manyInit.RootElement.GetProperty("sessionId").GetString() ?? "";
        }

        bool appendAllOk = true;
        bool interspersedStateOk = true;
        int appendBad = -1;
        for (int i = 0; i < manyChunks; i++)
        {
            using var content = new ByteArrayContent(chunk);
            using HttpResponseMessage resp = await http.PostAsync(
                $"/api/upload/append?uploadId=many-chunks&sessionId={manySession}&offset={(long)i * chunkSize}", content);
            if (resp.StatusCode != HttpStatusCode.OK)
            {
                appendAllOk = false;
                if (appendBad < 0) appendBad = i + 1;
            }
            if ((i + 1) % 10 == 0 || i == manyChunks - 1)
            {
                using HttpResponseMessage st = await http.GetAsync("/api/state");
                if (st.StatusCode != HttpStatusCode.OK) interspersedStateOk = false;
            }
        }
        Check(appendAllOk, $"同一分钟连续 {manyChunks} 次 append 全部 200（首个失败={appendBad}）");
        Check(interspersedStateOk, $"{manyChunks} 次 append 期间穿插 /api/state 全部 200");
        using (var manyFinish = await PostJson(http,
                   "/api/upload/finish?uploadId=many-chunks&sessionId=" + manySession + "&name=" + Uri.EscapeDataString("连续分片.bin")
                   + "&size=" + chunkTotal, new { }))
            Check(manyFinish.IsSuccessStatusCode, "连续分片：205 片后 finish 成功");
        Check(File.Exists(Path.Combine(tempRoot, "inbox", "连续分片.bin")),
            "连续分片：分片完整落盘");

        int stateBad = 0;
        for (int i = 0; i < 320; i++)
        {
            using HttpResponseMessage st = await http.GetAsync("/api/state");
            if (st.StatusCode != HttpStatusCode.OK) stateBad++;
        }
        Check(stateBad == 0, $"连续 320 次 /api/state 全部 200（不再有 300 次/分钟上限，失败 {stateBad}）");

        bool initAllOk = true;
        int initBad = -1;
        string batchSession = "";
        for (int i = 1; i <= 35; i++)
        {
            using HttpResponseMessage resp = await PostJsonAs(http, "/api/upload/init",
                new { name = "批量初始化.bin", size = 4L, uploadId = "many-init" },
                "many-client", "连续发送手机");
            if (!resp.IsSuccessStatusCode)
            {
                initAllOk = false;
                if (initBad < 0) initBad = i;
            }
            else
            {
                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
                batchSession = doc.RootElement.GetProperty("sessionId").GetString() ?? batchSession;
            }
        }
        Check(initAllOk, $"连续 35 次 /api/upload/init 全部 200（不再有 30 次/分钟上限，首个失败={initBad}）");
        using (var initChunk = new ByteArrayContent(new byte[4]))
        using (HttpResponseMessage appended = await http.PostAsync(
                   $"/api/upload/append?uploadId=many-init&offset=0&sessionId={batchSession}", initChunk))
            Check(appended.StatusCode == HttpStatusCode.OK, "批量初始化后追加成功");
        using (var initFinish = await PostJson(http,
                   "/api/upload/finish?uploadId=many-init&sessionId=" + batchSession + "&name=" + Uri.EscapeDataString("批量初始化.bin")
                   + "&size=4", new { }))
            Check(initFinish.IsSuccessStatusCode, "批量初始化：finish 成功");
    }

    Console.WriteLine("== 需要确认 ==");
    Type promptType = asm.GetType("LTools.Views.ShareInboundPrompt", throwOnError: true)!;
    PropertyInfo autoAnswer = promptType.GetProperty("AutoAnswer", BindingFlags.Public | BindingFlags.Static)!;

    apply.Invoke(null, new object[]
    {
        new ShareOptions { Port = port, Running = true, Inbound = ShareInbound.confirm, MaxUploadBytes = 64L * 1024 * 1024 }
    });
    Check(await WaitReady(http), "切成「需要确认」后生效（同端口原地热更新）");

    using (var state = await GetJson(http, "/api/state"))
        Check(state.RootElement.GetProperty("inbound").GetString() == "confirm", "状态里报「需要确认」");

    // 本机先点「取消」
    autoAnswer.SetValue(null, new Func<string, string, bool>((_, _) => false));
    using (var deniedText = await PostJsonAs(http, "/api/text", new { text = "不该收下的文字" }, "deny-client", "拒绝测试机"))
    {
        Check(deniedText.StatusCode == HttpStatusCode.Forbidden, "拒绝时文字 403");
        Check((await deniedText.Content.ReadAsStringAsync()).Contains("declined", StringComparison.Ordinal),
            "回执写明 declined（页面据此说「主机拒绝了本次发送」）");
    }
    Check(!Directory.EnumerateFiles(Path.Combine(tempRoot, "inbox"), "文字 *.txt")
            .Any(f => File.ReadAllText(f) == "不该收下的文字"),
        "拒绝的文字没落盘");

    // 本机点「允许接收」：确认框拿到的是发送端临时昵称
    string? promptDevice = null;
    autoAnswer.SetValue(null, new Func<string, string, bool>((who, what) =>
    {
        promptDevice = who;
        return what.Contains("确认.bin");
    }));
    const string confirmId = "confirm-upload";
    string confirmSession = "";
    using (var init = await PostJsonAsDoc(http, "/api/upload/init", new { name = "确认.bin", size = 8, uploadId = confirmId },
               "confirm-client", "确认手机"))
    {
        Check(init.RootElement.GetProperty("ok").GetBoolean(), "允许之后才 init");
        confirmSession = init.RootElement.GetProperty("sessionId").GetString() ?? "";
    }
    Check(promptDevice == "确认手机", "接收确认框显示发送端临时昵称（实际：" + (promptDevice ?? "空") + "）");
    Check(!File.Exists(Path.Combine(tempRoot, "inbox", ".partial", confirmId + ".part")),
        "允许之后也还没写字节（等 append）");

    // 已经允许过的同一个 uploadId 不再问：把回答改成「拒绝」也照样放行
    autoAnswer.SetValue(null, new Func<string, string, bool>((_, _) => false));
    string confirmSession2 = "";
    using (var againInit = await PostJsonAsDoc(http, "/api/upload/init", new { name = "确认.bin", size = 8, uploadId = confirmId },
               "confirm-client", "确认手机"))
    {
        Check(againInit.RootElement.GetProperty("ok").GetBoolean(), "同一个 uploadId 不重复问");
        confirmSession2 = againInit.RootElement.GetProperty("sessionId").GetString() ?? "";
        Check(confirmSession2 != confirmSession, "重新 init 生成新的会话");
    }

    // 没经过 init 的接收请求（没被允许过）不许追加
    using (var rogue = await PostJson(http, "/api/upload/append?uploadId=rogue&offset=0", new { }))
    {
        Check(rogue.StatusCode == HttpStatusCode.Forbidden, "没确认过的接收请求不许追加");
        Check((await rogue.Content.ReadAsStringAsync()).Contains("unapproved", StringComparison.Ordinal),
            "回执写明 unapproved");
    }

    Check(await Append(http, confirmId, confirmSession2, 0, new byte[8]), "允许后能追加分片");
    using (var finish = await PostJsonAs(http,
               $"/api/upload/finish?uploadId={confirmId}&sessionId={confirmSession2}&name={Uri.EscapeDataString("确认.bin")}&size=8", new { },
               "confirm-client", "确认手机"))
        Check(finish.StatusCode == HttpStatusCode.OK, "允许后能收尾");
    Check(File.Exists(Path.Combine(tempRoot, "inbox", "确认.bin")), "确认过的文件落进 inbox/");
    autoAnswer.SetValue(null, null);

    Console.WriteLine("== 不接受 ==");
    apply.Invoke(null, new object[]
    {
        new ShareOptions { Port = port, Running = true, Inbound = ShareInbound.block, MaxUploadBytes = 64L * 1024 * 1024 }
    });
    Check(await WaitReady(http), "改配置后生效（同端口原地热更新）");
    using (var denied = await PostJson(http, "/api/upload/init", new { name = "x.bin", size = 10, uploadId = "x" }))
    {
        Check(denied.StatusCode == HttpStatusCode.Forbidden, "不接受时接收请求 403");
        Check((await denied.Content.ReadAsStringAsync()).Contains("paused", StringComparison.Ordinal),
            "回执写明 paused");
    }
    using (var deniedText = await PostJson(http, "/api/text", new { text = "暂停时的文字" }))
        Check(deniedText.StatusCode == HttpStatusCode.Forbidden, "不接受时文字 403");
    using (var state = await GetJson(http, "/api/state"))
        Check(state.RootElement.GetProperty("inbound").GetString() == "block", "状态里报「不接受」");

    Console.WriteLine("== 令牌 ==");
    string token = ShareOptions.NewToken();
    apply.Invoke(null, new object[]
    {
        new ShareOptions { Port = port, Running = true, Inbound = ShareInbound.allow, MaxUploadBytes = 64L * 1024 * 1024, RequireToken = true, Token = token }
    });
    Check(await WaitReady(http), "开令牌后生效（同端口原地热更新）");

    Check((await http.GetAsync("/api/state")).StatusCode == HttpStatusCode.Unauthorized, "无令牌 401");
    Check((await http.GetAsync("/api/state?k=wrong")).StatusCode == HttpStatusCode.Unauthorized, "错令牌 401");
    using (var clearNoToken = await http.PostAsync("/api/upload/pending/clear",
               new StringContent("{}", Encoding.UTF8, "application/json")))
        Check(clearNoToken.StatusCode == HttpStatusCode.Unauthorized, "清除未完成接口同样需要访问令牌");

    string hint = await http.GetStringAsync("/");
    Check(hint.Contains("访问令牌", StringComparison.Ordinal), "根路径只回提示页");

    using (var ok = await http.GetAsync("/api/state?k=" + token))
        Check(ok.StatusCode == HttpStatusCode.OK, "带令牌 200");

    using (var pageWithToken = await http.GetAsync("/s/" + token))
    {
        Check(pageWithToken.StatusCode == HttpStatusCode.OK, "/s/<令牌> 返回页面");
        Check((await pageWithToken.Content.ReadAsStringAsync()).Contains("LTools", StringComparison.Ordinal),
            "令牌页是真正的共享页");
    }

    Console.WriteLine("== 手机浏览器：移动视口触摸点击本端昵称 ==");
    RunMobileWebSmoke($"http://127.0.0.1:{port}/s/{Uri.EscapeDataString(token)}", Check);

    Console.WriteLine("== 浏览器：未完成传输重试 / 句柄续传 / 选择器回退 / 句柄清理 ==");
    RunWebRetrySmoke($"http://127.0.0.1:{port}/s/{Uri.EscapeDataString(token)}", Check);

    Console.WriteLine("== 共享窗口 ==");
    UiSmoke.Run(Check, tempRoot, args.Contains("--explorer"));

    if (args.Contains("--uihost"))
    {
        Console.WriteLine("== 界面宿主（普通权限进程）==");
        UiHostSmoke.Run(Check, repo);
    }
}
catch (Exception ex)
{
    failed++;
    Console.WriteLine("  ✗ 冒烟异常：" + ex);
}
finally
{
    try { stop.Invoke(null, null); } catch { /* 关停失败不影响结论 */ }
    Thread.Sleep(300);
    try { Directory.Delete(tempRoot, recursive: true); } catch { /* 临时目录 */ }
}

Console.WriteLine();
Console.WriteLine($"通过 {passed} / 失败 {failed}");
return failed == 0 ? 0 : 1;

// ============ 工具 ============

static void RunMobileWebSmoke(string url, Action<bool, string> check) =>
    RunBrowserSmoke("mobile-web-smoke.mjs", url, check, "移动端浏览器冒烟", 90000);

static void RunWebRetrySmoke(string url, Action<bool, string> check) =>
    RunBrowserSmoke("web-retry-smoke.mjs", url, check, "网页重试续传浏览器冒烟", 120000);

static void RunBrowserSmoke(string scriptFile, string url, Action<bool, string> check, string label, int timeoutMs)
{
    string script = Path.Combine(AppContext.BaseDirectory, scriptFile);
    if (!File.Exists(script))
    {
        check(false, label + "脚本缺失：" + script);
        return;
    }

    var psi = new ProcessStartInfo("node", $"\"{script}\" \"{url}\"")
    {
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        UseShellExecute = false,
        CreateNoWindow = true,
        StandardOutputEncoding = Encoding.UTF8,
        StandardErrorEncoding = Encoding.UTF8,
    };

    Process? proc;
    try { proc = Process.Start(psi); }
    catch (Exception ex)
    {
        Console.WriteLine("  · 跳过" + label + "（未找到 node）：" + ex.Message);
        return;
    }
    if (proc == null)
    {
        Console.WriteLine("  · 跳过" + label + "（无法启动 node）");
        return;
    }

    using (proc)
    {
        Task<string> stdoutTask = proc.StandardOutput.ReadToEndAsync();
        Task<string> stderrTask = proc.StandardError.ReadToEndAsync();
        if (!proc.WaitForExit(timeoutMs))
        {
            try { proc.Kill(entireProcessTree: true); } catch { /* 已退出 */ }
            check(false, label + "超时（" + (timeoutMs / 1000) + " 秒）");
            return;
        }
        string stdout = stdoutTask.GetAwaiter().GetResult();
        string stderr = stderrTask.GetAwaiter().GetResult();
        int assertions = 0;
        foreach (string raw in stdout.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
        {
            string line = raw.Trim();
            if (line.StartsWith("ASSERT|1|", StringComparison.Ordinal))
            {
                assertions++;
                check(true, line[9..]);
            }
            else if (line.StartsWith("ASSERT|0|", StringComparison.Ordinal))
            {
                assertions++;
                check(false, line[9..]);
            }
            else if (line.StartsWith("SKIP|", StringComparison.Ordinal))
            {
                Console.WriteLine("  · 跳过" + label + "：" + line[5..]);
                return;
            }
        }
        if (assertions == 0)
        {
            check(false, label + "未输出断言（退出码 " + proc.ExitCode + "）：" +
                         (stderr.Length > 0 ? stderr.Trim() : stdout.Trim()));
        }
        else if (proc.ExitCode != 0 && !stdout.Contains("ASSERT|0|", StringComparison.Ordinal))
        {
            check(false, label + "异常退出（退出码 " + proc.ExitCode + "）：" + stderr.Trim());
        }
    }
}

static string FindRepoRoot()
{
    string? dir = AppContext.BaseDirectory;
    while (dir != null)
    {
        if (File.Exists(Path.Combine(dir, "LTools.csproj"))) return dir;
        dir = Path.GetDirectoryName(dir);
    }
    throw new InvalidOperationException("找不到 LTools.csproj（先 dotnet build）");
}

static async Task<bool> WaitReady(HttpClient http)
{
    for (int i = 0; i < 60; i++)
    {
        try
        {
            using var r = await http.GetAsync("/api/state");
            if (r.StatusCode is HttpStatusCode.OK or HttpStatusCode.Unauthorized) return true;
        }
        catch { /* 还没起来 */ }
        await Task.Delay(100);
    }
    return false;
}

static async Task<JsonDocument> GetJson(HttpClient http, string path)
{
    using var r = await http.GetAsync(path);
    r.EnsureSuccessStatusCode();
    return JsonDocument.Parse(await r.Content.ReadAsStringAsync());
}

static async Task<JsonDocument> GetJsonAs(HttpClient http, string path, string clientId, string nickname)
{
    using var request = new HttpRequestMessage(HttpMethod.Get, path);
    request.Headers.TryAddWithoutValidation("X-Share-Client", clientId);
    request.Headers.TryAddWithoutValidation("X-Share-Device", Uri.EscapeDataString(nickname));
    using var r = await http.SendAsync(request);
    r.EnsureSuccessStatusCode();
    return JsonDocument.Parse(await r.Content.ReadAsStringAsync());
}

static async Task<HttpResponseMessage> PostJson(HttpClient http, string path, object body)
{
    var content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
    return await http.PostAsync(path, content);
}

static async Task<HttpResponseMessage> PostJsonAs(HttpClient http, string path, object body, string clientId, string nickname)
{
    using var request = new HttpRequestMessage(HttpMethod.Post, path)
    {
        Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"),
    };
    request.Headers.TryAddWithoutValidation("X-Share-Client", clientId);
    request.Headers.TryAddWithoutValidation("X-Share-Device", Uri.EscapeDataString(nickname));
    return await http.SendAsync(request);
}

static async Task<JsonDocument> PostJsonAsDoc(HttpClient http, string path, object body, string clientId, string nickname)
{
    using var r = await PostJsonAs(http, path, body, clientId, nickname);
    r.EnsureSuccessStatusCode();
    return JsonDocument.Parse(await r.Content.ReadAsStringAsync());
}

static async Task<JsonDocument> PostJsonDoc(HttpClient http, string path, object body)
{
    using var r = await PostJson(http, path, body);
    r.EnsureSuccessStatusCode();
    return JsonDocument.Parse(await r.Content.ReadAsStringAsync());
}

static async Task<bool> Append(HttpClient http, string uploadId, string sessionId, long offset, byte[] data)
{
    using var content = new ByteArrayContent(data);
    using var r = await http.PostAsync(
        $"/api/upload/append?uploadId={uploadId}&sessionId={Uri.EscapeDataString(sessionId)}&offset={offset}", content);
    if (!r.IsSuccessStatusCode) return false;
    using var doc = JsonDocument.Parse(await r.Content.ReadAsStringAsync());
    return doc.RootElement.GetProperty("offset").GetInt64() == offset + data.Length;
}

static IReadOnlyList<object> SnapshotsOf(Type boardType, object board)
{
    var snap = (System.Collections.IEnumerable)boardType.GetMethod("Snapshot")!.Invoke(board, null)!;
    return snap.Cast<object>().ToList();
}

static object? SnapOf(Type boardType, object board, string? name = null, string? kind = null,
    string? id = null, string? peer = null)
{
    foreach (object snap in SnapshotsOf(boardType, board))
    {
        Type type = snap.GetType();
        if (name != null && SnapStr(snap, "Name") != name) continue;
        if (kind != null && type.GetProperty("Kind")!.GetValue(snap)!.ToString() != kind) continue;
        if (id != null && SnapStr(snap, "Id") != id) continue;
        if (peer != null && SnapStr(snap, "PeerName") != peer) continue;
        return snap;
    }
    return null;
}

static object? SnapProp(object snap, string name) => snap.GetType().GetProperty(name)!.GetValue(snap);

static long SnapLong(object snap, string name) => Convert.ToInt64(SnapProp(snap, name)!);

static string SnapStr(object snap, string name) => SnapProp(snap, name) as string ?? "";

static async Task<bool> WaitUntilAsync(Func<bool> condition, int timeoutMs)
{
    var sw = System.Diagnostics.Stopwatch.StartNew();
    while (sw.ElapsedMilliseconds < timeoutMs)
    {
        if (condition()) return true;
        await Task.Delay(40);
    }
    return condition();
}

sealed class SlowByteContent : HttpContent
{
    private readonly byte[] _data;
    private readonly int _chunk;
    private readonly int _delayMs;

    public SlowByteContent(byte[] data, int chunk, int delayMs)
    {
        _data = data;
        _chunk = chunk;
        _delayMs = delayMs;
        Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
    }

    protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
    {
        for (int offset = 0; offset < _data.Length; offset += _chunk)
        {
            int count = Math.Min(_chunk, _data.Length - offset);
            await stream.WriteAsync(_data.AsMemory(offset, count));
            await stream.FlushAsync();
            if (_delayMs > 0) await Task.Delay(_delayMs);
        }
    }

    protected override bool TryComputeLength(out long length)
    {
        length = _data.Length;
        return true;
    }
}

sealed class SmokeCounter
{
    public int Value { get; set; }
}
