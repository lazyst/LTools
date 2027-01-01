using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using LTools.Core;
using LTools.Core.Actions;
using LTools.Features.Browser;
using Microsoft.Win32;

namespace BrowserSmoke;

/// <summary>
/// 真浏览器冒烟：临时数据根 + 临时 profile 启动 Chrome / Edge，加载随包扩展，
/// 用真 <see cref="ActionEngine"/> 跑 P0 的八个浏览器动作单元。
/// </summary>
internal static class Program
{
    private const string TestHtml = """
<!doctype html>
<html lang="zh-CN">
<head>
  <meta charset="utf-8"><title>LTools 测试站</title>
  <style>
    #hoverbox { width: 80px; height: 24px; background: rgb(255, 0, 0); }
    #hoverbox:hover { background: rgb(0, 128, 0); }
  </style>
</head>
<body>
  <button id="btn" data-testid="save"
          onclick="document.getElementById('out').textContent='clicked'">保存</button>
  <button id="save-close" onclick="document.getElementById('out').textContent='save-close'">保存并关闭</button>
  <button id="login-btn" onclick="document.getElementById('out').textContent='login'">登录系统</button>
  <button id="hidden-login" style="display:none">登录</button>
  <label for="label-input">用户名</label>
  <input id="label-input" placeholder="请输入用户名">
  <label>邮箱 <input id="wrap-input"></label>
  <input id="aria-input" aria-label="搜索框">
  <input id="phone" placeholder="请输入手机号">
  <label for="spaced">姓  名</label>
  <input id="spaced">
  <button class="dup" id="dup-hidden" style="display:none">隐藏</button>
  <button class="dup" id="dup-visible"
          onclick="document.getElementById('dupOut').textContent='dup-visible'">可见</button>
  <div id="dupOut">dup-idle</div>
  <button class="alldead" style="display:none">死1</button>
  <button class="alldead" style="display:none">死2</button>
  <div style="position:relative;width:120px;height:32px">
    <button id="covered" style="width:120px;height:32px"
            onclick="document.getElementById('out').textContent='covered-clicked'">被盖</button>
    <div id="cover" style="position:absolute;inset:0;background:#eee;z-index:2">盖住</div>
  </div>
  <button class="samebtn" onclick="window.__sameClicks=(window.__sameClicks||0)+1;document.getElementById('sameOut').textContent='same1'">同样</button>
  <button class="samebtn" onclick="window.__sameClicks=(window.__sameClicks||0)+1;document.getElementById('sameOut').textContent='same2'">同样</button>
  <div id="sameOut">same-idle</div>
  <button id=":r1:" data-testid="volatile-btn"
          onclick="document.getElementById('out').textContent='volatile'">动态按钮</button>
  <div id="mui-123" class="volatile-card">动态卡片</div>
  <div id="hoverbox"></div>
  <div id="out">idle</div>
  <a id="blank" href="/blank.html" target="_blank">新标签</a>
  <div id="hover">none</div>
  <div id="keys">none</div>
  <div id="clickTrusted">?</div>
  <div id="typeTrusted">?</div>
  <div id="keyTrusted">?</div>
  <input id="name" value="">
  <select id="sel">
    <option value="a">甲</option>
    <option value="b">乙</option>
  </select>
  <label><input type="checkbox" id="chk"> 同意</label>
  <input type="file" id="file">
  <a id="dl" href="/download.bin" download="ltools-smoke.bin">下载</a>
  <ul>
    <li class="row" data-title="一">一</li>
    <li class="row" data-title="二">二</li>
  </ul>
  <div style="height:3000px"></div>
  <script>
    document.getElementById('btn').addEventListener('mouseover', () => {
      document.getElementById('hover').textContent = 'hovered';
    });
    document.getElementById('btn').addEventListener('click', (event) => {
      document.getElementById('clickTrusted').textContent = String(event.isTrusted);
    });
    document.getElementById('name').addEventListener('input', (event) => {
      document.getElementById('typeTrusted').textContent = String(event.isTrusted);
    });
    document.addEventListener('keydown', (event) => {
      document.getElementById('keys').textContent = event.key;
      document.getElementById('keyTrusted').textContent = String(event.isTrusted);
    });
  </script>
</body>
</html>
""";

    private const string OtherHtml = """
<!doctype html>
<html lang="zh-CN">
<head><meta charset="utf-8"><title>LTools 第二页</title></head>
<body><div id="out">other</div></body>
</html>
""";

    private const string BlankHtml = """
<!doctype html>
<html lang="zh-CN">
<head><meta charset="utf-8"><title>LTools 新标签页</title></head>
<body><div id="out">opened</div></body>
</html>
""";

    private static int _passed;
    private static int _failed;

    private static async Task<int> Main(string[] args)
    {
        bool useChrome = args.Contains("--chrome", StringComparer.OrdinalIgnoreCase);
        bool keep = args.Contains("--keep", StringComparer.OrdinalIgnoreCase);

        // Chrome 137+ 默认不再接受 --load-extension（开发者模式加载不受影响），
        // 所以冒烟默认用仍可命令行加载扩展的 Edge；要试 Chrome 传 --chrome。
        string browser = useChrome ? "chrome" : "edge";
        string? exe = FindBrowser(browser);
        if (exe == null && !useChrome) exe = FindBrowser("chrome");
        if (exe == null)
        {
            Console.Error.WriteLine("找不到 Chrome 或 Edge，跳过真浏览器冒烟。");
            return 2;
        }

        browser = Path.GetFileNameWithoutExtension(exe).ToLowerInvariant() switch
        {
            "msedge" => "edge",
            "brave" => "brave",
            "vivaldi" => "vivaldi",
            _ => "chrome",
        };

        string root = Path.Combine(Path.GetTempPath(), "opencode",
            "browser-smoke-" + Guid.NewGuid().ToString("N")[..8]);
        string dataRoot = Path.Combine(root, "data");
        string appDir = Path.Combine(root, "app");
        string profile = Path.Combine(root, "profile");
        string hostRoot = Path.Combine(root, "local", "LTools", "browser-host");
        string hostsDir = Path.Combine(dataRoot, "browser", "hosts");
        string extensionDir = Path.Combine(dataRoot, "browser", "extension");

        Directory.CreateDirectory(root);
        Directory.CreateDirectory(appDir);
        Directory.CreateDirectory(profile);

        // Native Host + 扩展都先放到临时 app 目录：安装器写的 browser-host.json 不污染仓库 bin。
        foreach (string file in Directory.GetFiles(AppContext.BaseDirectory, "LTools.BrowserHost.*"))
            File.Copy(file, Path.Combine(appDir, Path.GetFileName(file)), true);

        CopyDirectory(Path.Combine(AppContext.BaseDirectory, "browser-extension"),
            Path.Combine(appDir, "browser-extension"));

        int port = StartSite(out TcpListener listener);
        string url = $"http://127.0.0.1:{port}/basic.html";
        string uploadFile = Path.Combine(root, "upload.txt");
        File.WriteAllText(uploadFile, "hello upload", Encoding.UTF8);

        var restore = new RegistryRestore();
        Process? chrome = null;
        try
        {
            // 升级路径：先放一个旧版本副本与旧 manifest，再用当前版本触发启动刷新。
            var legacy = new BrowserInstaller(dataRoot, appDir, hostRoot, "0.0.1");
            legacy.Install(writeRegistry: false);
            string legacyDir = Path.Combine(hostRoot, "0.0.1");
            Check(Directory.Exists(legacyDir), "旧版本宿主副本已建立");

            var installer = new BrowserInstaller(dataRoot, appDir, hostRoot);
            BrowserHostRefreshResult refresh = installer.EnsureHost();
            Check(refresh.Copied, "升级后 EnsureHost 复制新版本副本");
            Check(Path.GetFullPath(refresh.HostExe).StartsWith(
                      Path.GetFullPath(hostRoot) + Path.DirectorySeparatorChar,
                      StringComparison.OrdinalIgnoreCase), "宿主副本在 LOCALAPPDATA 根下");
            Check(!Path.GetFullPath(refresh.HostExe).StartsWith(
                      Path.GetFullPath(appDir) + Path.DirectorySeparatorChar,
                      StringComparison.OrdinalIgnoreCase), "宿主副本不在安装目录内");
            Check(!Directory.Exists(legacyDir), "升级刷新清掉旧版本副本");

            BrowserInstallResult install = installer.Install(writeRegistry: true);
            Check(install.Warnings.Count == 0, "安装器没有警告：" + string.Join(" / ", install.Warnings));
            Check(install.Registered.Contains(browser, StringComparer.OrdinalIgnoreCase),
                "写了 Native Host 注册表项：" + string.Join(",", install.Registered));
            Check(File.Exists(Path.Combine(extensionDir, "manifest.json")), "扩展复制到数据根");
            Check(string.Equals(install.HostExe, refresh.HostExe, StringComparison.OrdinalIgnoreCase),
                "安装过的清单与刷新后的副本路径一致");

            chrome = Launch(exe, profile, extensionDir);
            Console.WriteLine($"浏览器：{browser}（{exe}）");
            Console.WriteLine($"测试站：{url}");

            BrowserSessions.HostsDirOverride = hostsDir;
            AppState.Browser.Enabled = true;
            bool connected = false;
            for (int i = 0; i < 240 && !connected; i++)
            {
                connected = BrowserSessions.Hosts().Count > 0;
                if (!connected) await Task.Delay(250);
            }

            Check(connected, "扩展连上了 Native Host");

            // 锁验证：宿主正连着浏览器，安装目录里的同名 exe 仍可覆盖，且没有宿主进程在安装目录内。
            if (connected)
            {
                string installHost = Path.Combine(appDir, "LTools.BrowserHost.exe");
                bool overwritten = true;
                try { File.WriteAllText(installHost, "overwritten-while-host-connected"); }
                catch { overwritten = false; }
                Check(overwritten, "宿主保持连接时安装目录同名文件可覆盖");

                string appPrefix = Path.GetFullPath(appDir) + Path.DirectorySeparatorChar;
                string hostPrefix = Path.GetFullPath(hostRoot) + Path.DirectorySeparatorChar;
                var paths = new List<string>();
                foreach (Process process in Process.GetProcessesByName("LTools.BrowserHost"))
                {
                    using (process)
                    {
                        try
                        {
                            string? path = process.MainModule?.FileName;
                            if (!string.IsNullOrEmpty(path)) paths.Add(Path.GetFullPath(path));
                        }
                        catch { /* 读不到路径就跳过 */ }
                    }
                }

                Check(!paths.Any(path => path.StartsWith(appPrefix, StringComparison.OrdinalIgnoreCase)),
                    "没有运行中的 LTools.BrowserHost.exe 位于安装目录内：" + string.Join("；", paths));
                Check(paths.Any(path => path.StartsWith(hostPrefix, StringComparison.OrdinalIgnoreCase)),
                    "有运行中的 LTools.BrowserHost.exe 位于副本目录：" + string.Join("；", paths));
            }

            if (!connected)
            {
                Console.Error.WriteLine("发现目录：" + hostsDir +
                                        "（存在 " + Directory.Exists(hostsDir) + "，文件 " +
                                        (Directory.Exists(hostsDir)
                                            ? Directory.GetFiles(hostsDir).Length
                                            : 0) + "）");
                if (chrome is { HasExited: true }) Console.Error.WriteLine("浏览器提前退出：" + chrome.ExitCode);
                return 1;
            }

            // 诊断 MV3 保活：BROWSER_SMOKE_IDLE_SECONDS=70 时空闲一会儿再看 Host 还在不在。
            if (int.TryParse(Environment.GetEnvironmentVariable("BROWSER_SMOKE_IDLE_SECONDS"),
                    out int idleSeconds) && idleSeconds > 0)
            {
                Console.WriteLine($"空闲 {idleSeconds} 秒，观察 service worker 是否丢掉 native port…");
                await Task.Delay(TimeSpan.FromSeconds(idleSeconds));
                Check(BrowserSessions.Hosts().Count > 0,
                    $"空闲 {idleSeconds} 秒后扩展仍连着 Native Host");
            }

            RunFlow(url, Path.Combine(root, "upload.txt"));
        }
        finally
        {
            BrowserSessions.CloseAll();
            BrowserSessions.HostsDirOverride = null;
            restore.Apply();

            try { if (chrome is { HasExited: false }) chrome.Kill(entireProcessTree: true); }
            catch { /* 已经退出 */ }
            try { listener.Stop(); } catch { /* 已经停止 */ }

            if (keep) Console.WriteLine("临时目录保留在：" + root);
            else TryDelete(root);
        }

        Console.WriteLine($"通过 {_passed} / 失败 {_failed}");
        return _failed == 0 ? 0 : 1;
    }

    private static void RunFlow(string url, string uploadFile)
    {
        var happy = new ActionProgram { Name = "browser-smoke-happy" };

        Step status = Add(happy, "browser", "status");
        status.Out["count"] = "browserCount";
        status.Out["browsers"] = "browsers";

        Step attach = Add(happy, "browser", "attach");
        attach.Out["session"] = "session";
        attach.Out["browser"] = "browserName";

        Step open = Add(happy, "browser", "open");
        open.In["url"] = StepArg.FromText(url);
        open.In["newTab"] = StepArg.FromBool(true);
        open.Out["tab"] = "tab";
        open.Out["url"] = "pageUrl";
        open.Out["title"] = "pageTitle";

        Step text1 = Add(happy, "browser", "getText");
        text1.In["locator"] = StepArg.FromText("#out");
        text1.Out["text"] = "before";

        Step click = Add(happy, "browser", "click");
        click.In["locator"] = StepArg.FromText("#btn");
        click.Out["count"] = "clickCount";

        Step text2 = Add(happy, "browser", "getText");
        text2.In["locator"] = StepArg.FromText("text=clicked");
        text2.Out["text"] = "after";

        Step list = Add(happy, "browser", "getText");
        list.In["locator"] = StepArg.FromText("css=.row");
        list.In["index"] = StepArg.FromNumber(2);
        list.Out["text"] = "second";

        Step script = Add(happy, "browser", "script");
        script.In["code"] = StepArg.FromText("document.title");
        script.Out["result"] = "title";

        Step type = Add(happy, "browser", "type");
        type.In["locator"] = StepArg.FromText("#name");
        type.In["text"] = StepArg.FromText("hello");
        type.Out["value"] = "inputValue";

        Step inputValue = Add(happy, "browser", "getValue");
        inputValue.In["locator"] = StepArg.FromText("#name");
        inputValue.Out["value"] = "nameValue";

        Step press = Add(happy, "browser", "press");
        press.In["locator"] = StepArg.FromText("#name");
        press.In["key"] = StepArg.FromText("Enter");
        press.Out["key"] = "pressedKey";

        Step keys = Add(happy, "browser", "getText");
        keys.In["locator"] = StepArg.FromText("#keys");
        keys.Out["text"] = "keyText";

        Step hover = Add(happy, "browser", "hover");
        hover.In["locator"] = StepArg.FromText("#btn");

        Step hoverText = Add(happy, "browser", "getText");
        hoverText.In["locator"] = StepArg.FromText("#hover");
        hoverText.Out["text"] = "hoverText";

        // CSS :hover 只有真实鼠标事件才会触发；合成事件不会，所以这条能证明走了调试协议。
        Step hoverBox = Add(happy, "browser", "hover");
        hoverBox.In["locator"] = StepArg.FromText("#hoverbox");

        Step hoverColor = Add(happy, "browser", "script");
        hoverColor.In["code"] = StepArg.FromText(
            "getComputedStyle(document.getElementById('hoverbox')).backgroundColor");
        hoverColor.Out["result"] = "hoverColor";

        Step clickTrusted = Add(happy, "browser", "script");
        clickTrusted.In["code"] = StepArg.FromText(
            "document.getElementById('clickTrusted').textContent");
        clickTrusted.Out["result"] = "clickTrusted";

        Step typeTrusted = Add(happy, "browser", "script");
        typeTrusted.In["code"] = StepArg.FromText(
            "document.getElementById('typeTrusted').textContent");
        typeTrusted.Out["result"] = "typeTrusted";

        Step keyTrusted = Add(happy, "browser", "script");
        keyTrusted.In["code"] = StepArg.FromText(
            "document.getElementById('keyTrusted').textContent");
        keyTrusted.Out["result"] = "keyTrusted";

        Step selectStep = Add(happy, "browser", "select");
        selectStep.In["locator"] = StepArg.FromText("#sel");
        selectStep.In["value"] = StepArg.FromText("b");
        selectStep.Out["value"] = "selectValue";

        Step check = Add(happy, "browser", "check");
        check.In["locator"] = StepArg.FromText("#chk");
        check.In["checked"] = StepArg.FromBool(true);
        check.Out["checked"] = "checkedValue";

        Step uncheck = Add(happy, "browser", "check");
        uncheck.In["locator"] = StepArg.FromText("#chk");
        uncheck.In["checked"] = StepArg.FromBool(false);
        uncheck.Out["checked"] = "uncheckedValue";

        Step scroll = Add(happy, "browser", "scroll");
        scroll.In["to"] = StepArg.FromText("bottom");
        scroll.Out["y"] = "scrollY";

        Step scrollCheck = Add(happy, "browser", "script");
        scrollCheck.In["code"] = StepArg.FromText("window.scrollY > 0");
        scrollCheck.Out["result"] = "scrolled";

        Step padding = Add(happy, "browser", "getAttribute");
        padding.In["locator"] = StepArg.FromText("#btn");
        padding.In["attribute"] = StepArg.FromText("data-testid");
        padding.Out["value"] = "attrValue";

        Step count = Add(happy, "browser", "getCount");
        count.In["locator"] = StepArg.FromText("css=.row");
        count.Out["count"] = "rowCount";

        Step html = Add(happy, "browser", "getHtml");
        html.In["locator"] = StepArg.FromText("#out");
        html.Out["html"] = "htmlText";

        Step waitText = Add(happy, "browser", "wait");
        waitText.In["condition"] = StepArg.FromText("text");
        waitText.In["locator"] = StepArg.FromText("#out");
        waitText.In["value"] = StepArg.FromText("clicked");
        waitText.Out["done"] = "waitDone";

        Step waitHidden = Add(happy, "browser", "wait");
        waitHidden.In["condition"] = StepArg.FromText("hidden");
        waitHidden.In["locator"] = StepArg.FromText("#no-such-element");
        waitHidden.Out["done"] = "waitHiddenDone";

        Step waitMissing = Add(happy, "browser", "wait");
        waitMissing.In["condition"] = StepArg.FromText("text");
        waitMissing.In["locator"] = StepArg.FromText("#out");
        waitMissing.In["value"] = StepArg.FromText("never");
        waitMissing.In["timeoutMs"] = StepArg.FromNumber(300);
        waitMissing.Out["done"] = "waitMissingDone";
        waitMissing.Out["lastReason"] = "waitMissingReason";

        Step tabs = Add(happy, "browser", "listTabs");
        tabs.Out["count"] = "tabCount";

        Step activate = Add(happy, "browser", "activateTab");
        activate.In["tab"] = StepArg.FromVar("tab");
        activate.Out["url"] = "activateUrl";

        Step reload = Add(happy, "browser", "reload");
        reload.In["tab"] = StepArg.FromVar("tab");
        reload.Out["url"] = "reloadUrl";

        Step reloadText = Add(happy, "browser", "getText");
        reloadText.In["locator"] = StepArg.FromText("#out");
        reloadText.Out["text"] = "reloadText";

        Step other = Add(happy, "browser", "open");
        other.In["url"] = StepArg.FromText(url.Replace("basic.html", "other.html"));
        other.In["newTab"] = StepArg.FromBool(false);

        Step back = Add(happy, "browser", "back");
        back.In["tab"] = StepArg.FromVar("tab");
        back.Out["url"] = "backUrl";

        Step backText = Add(happy, "browser", "getText");
        backText.In["locator"] = StepArg.FromText("#out");
        backText.Out["text"] = "backText";

        Step newWindow = Add(happy, "browser", "newWindow");
        newWindow.In["url"] = StepArg.FromText(url);
        newWindow.Out["tab"] = "newWindowTab";
        newWindow.Out["url"] = "newWindowUrl";

        Step closeNewWindow = Add(happy, "browser", "closeTab");
        closeNewWindow.In["tab"] = StepArg.FromVar("newWindowTab");
        closeNewWindow.Out["closed"] = "newWindowClosed";

        Step screenshotVisible = Add(happy, "browser", "screenshot");
        screenshotVisible.In["target"] = StepArg.FromText("visible");
        screenshotVisible.Out["path"] = "visibleShotPath";
        screenshotVisible.Out["bytes"] = "visibleShotBytes";

        Step screenshotElement = Add(happy, "browser", "screenshot");
        screenshotElement.In["target"] = StepArg.FromText("element");
        screenshotElement.In["locator"] = StepArg.FromText("#btn");
        screenshotElement.Out["path"] = "elementShotPath";
        screenshotElement.Out["width"] = "elementShotWidth";

        Step screenshotFull = Add(happy, "browser", "screenshot");
        screenshotFull.In["target"] = StepArg.FromText("full");
        screenshotFull.Out["path"] = "fullShotPath";
        screenshotFull.Out["height"] = "fullShotHeight";

        Step upload = Add(happy, "browser", "upload");
        upload.In["locator"] = StepArg.FromText("#file");
        upload.In["paths"] = StepArg.FromText(uploadFile);
        upload.Out["count"] = "uploadCount";
        upload.Out["names"] = "uploadNames";

        Step uploadCheck = Add(happy, "browser", "script");
        uploadCheck.In["code"] = StepArg.FromText(
            "document.getElementById('file').files[0]?.name || ''");
        uploadCheck.Out["result"] = "uploadName";

        Step extract = Add(happy, "browser", "extractList");
        extract.In["itemLocator"] = StepArg.FromText("css=.row");
        extract.In["fields"] = StepArg.FromText("{\"text\":\"\",\"title\":\"@data-title\"}");
        extract.Out["items"] = "extracted";
        extract.Out["count"] = "extractCount";

        Step fill = Add(happy, "browser", "fillForm");
        fill.In["fields"] = StepArg.FromText("{\"#name\":\"表单\",\"#sel\":\"a\"}");
        fill.Out["count"] = "fillCount";

        Step fillName = Add(happy, "browser", "getValue");
        fillName.In["locator"] = StepArg.FromText("#name");
        fillName.Out["value"] = "formName";

        Step setCookie = Add(happy, "browser", "setCookie");
        setCookie.In["name"] = StepArg.FromText("ltools_smoke");
        setCookie.In["value"] = StepArg.FromText("on");
        setCookie.In["url"] = StepArg.FromVar("pageUrl");

        Step getCookie = Add(happy, "browser", "getCookies");
        getCookie.In["url"] = StepArg.FromVar("pageUrl");
        getCookie.Out["count"] = "cookieCount";

        Step deleteCookie = Add(happy, "browser", "deleteCookies");
        deleteCookie.In["name"] = StepArg.FromText("ltools_smoke");
        deleteCookie.In["url"] = StepArg.FromVar("pageUrl");
        deleteCookie.Out["removed"] = "cookieRemoved";

        Step cookieGone = Add(happy, "browser", "getCookies");
        cookieGone.In["url"] = StepArg.FromVar("pageUrl");
        cookieGone.Out["count"] = "cookieCountAfter";

        Step schedulePing = Add(happy, "browser", "script");
        schedulePing.In["code"] = StepArg.FromText(
            "(() => { setTimeout(() => fetch('/api/ping'), 300); return 'scheduled'; })()");

        Step waitPing = Add(happy, "browser", "waitResponse");
        waitPing.In["urlContains"] = StepArg.FromText("/api/ping");
        waitPing.In["status"] = StepArg.FromNumber(200);
        waitPing.Out["url"] = "pingUrl";
        waitPing.Out["status"] = "pingStatus";

        Step download = Add(happy, "browser", "download");
        download.In["locator"] = StepArg.FromText("#dl");
        download.Out["path"] = "downloadPath";
        download.Out["bytes"] = "downloadBytes";

        Step schedulePick = Add(happy, "browser", "script");
        schedulePick.In["code"] = StepArg.FromText(
            "(() => { setTimeout(() => document.getElementById('btn').click(), 700); return 'scheduled'; })()");

        Step pick = Add(happy, "browser", "pick");
        pick.In["timeoutMs"] = StepArg.FromNumber(8000);
        pick.Out["locator"] = "pickedLocator";

        Step closeTab = Add(happy, "browser", "closeTab");
        closeTab.In["tab"] = StepArg.FromVar("tab");
        closeTab.Out["closed"] = "tabClosed";

        Step close = Add(happy, "browser", "close");
        close.Out["closed"] = "closed";

        // 主流程强制 cdp：任何一处真实输入 / 整页截图退化成合成事件或滚动拼接都会失败，
        // 这样门禁真的覆盖调试协议，而不是被 auto 的兜底悄悄掩过去。
        AppState.Browser.InputMode = "cdp";
        ActionRunResult result;
        try
        {
            result = RunAction(happy);
        }
        finally
        {
            AppState.Browser.InputMode = "auto";
        }

        Check(result.Ok, "正向流程全部成功：" + result.Error);
        Check(Num(result.Variables, "browserCount") >= 1, "browser#status 至少看到一个扩展");
        Check(Text(result.Variables, "browserName").Length > 0,
            "browser#attach 带回浏览器名");
        Check(Num(result.Variables, "tab") > 0, "browser#open 带回标签页 id");
        Check(Text(result.Variables, "pageUrl").Contains("basic.html"),
            "browser#open 带回最终地址");
        Check(Text(result.Variables, "pageTitle") == "LTools 测试站",
            "browser#open 等到标题");
        Check(Text(result.Variables, "before") == "idle", "getText 读到初始文本");
        Check(Num(result.Variables, "clickCount") == 1, "click 命中 1 个元素");
        Check(Text(result.Variables, "after") == "clicked", "点击后文本变了");
        Check(Text(result.Variables, "second") == "二", "getText 的 index 取第二个");
        Check(Text(result.Variables, "title") == "LTools 测试站", "script 返回 document.title");
        Check(Text(result.Variables, "inputValue") == "hello", "type 填入了文字");
        Check(Text(result.Variables, "nameValue") == "hello", "getValue 读到输入框");
        Check(Text(result.Variables, "pressedKey") == "Enter", "press 带回按键");
        Check(Text(result.Variables, "keyText") == "Enter", "网页收到了 keydown");
        Check(Text(result.Variables, "hoverText") == "hovered", "hover 触发了 mouseover");
        Check(Text(result.Variables, "hoverColor").Contains("0, 128, 0"),
            "真实悬停触发了 CSS :hover（实际 " + Text(result.Variables, "hoverColor") + "）");
        Check(Text(result.Variables, "clickTrusted") == "true", "点击是受信任事件");
        Check(Text(result.Variables, "typeTrusted") == "true", "输入是受信任事件");
        Check(Text(result.Variables, "keyTrusted") == "true", "按键是受信任事件");
        Check(Text(result.Variables, "selectValue") == "b", "select 选中了下拉选项");
        Check(Bool(result.Variables, "checkedValue"), "check 勾上了复选框");
        Check(!Bool(result.Variables, "uncheckedValue"), "check 取消了复选框");
        Check(Num(result.Variables, "scrollY") > 0, "scroll 把页面滚下去了");
        Check(Bool(result.Variables, "scrolled"), "script 看到页面已滚动");
        Check(Text(result.Variables, "attrValue") == "save", "getAttribute 读到 data-testid");
        Check(Num(result.Variables, "rowCount") == 2, "getCount 数到两行");
        Check(Text(result.Variables, "htmlText").Contains("clicked"), "getHtml 读到元素 HTML");
        Check(Bool(result.Variables, "waitDone"), "wait 等到文本");
        Check(Bool(result.Variables, "waitHiddenDone"), "wait 等到元素消失");
        Check(!Bool(result.Variables, "waitMissingDone"), "wait 超时返回 done=false");
        Check(Text(result.Variables, "waitMissingReason").Contains("文本不包含", StringComparison.Ordinal),
            "wait 超时输出 lastReason（实际 " + Text(result.Variables, "waitMissingReason") + "）");
        Check(Num(result.Variables, "tabCount") >= 1, "listTabs 列出了标签页");
        Check(Text(result.Variables, "activateUrl").Contains("basic.html"), "activateTab 激活了标签页");
        Check(Text(result.Variables, "reloadUrl").Contains("basic.html"), "reload 带回地址");
        Check(Text(result.Variables, "reloadText") == "idle", "reload 后页面重置");
        Check(Text(result.Variables, "backUrl").Contains("basic.html"), "back 回到上一页");
        Check(Text(result.Variables, "backText") == "idle", "back 后读到上一页内容");
        Check(Num(result.Variables, "newWindowTab") > 0, "newWindow 返回标签页");
        Check(Text(result.Variables, "newWindowUrl").Contains("basic.html"), "newWindow 打开网址");
        Check(Bool(result.Variables, "newWindowClosed"), "新窗口的标签页能关掉");
        Check(File.Exists(Text(result.Variables, "visibleShotPath")) &&
              Num(result.Variables, "visibleShotBytes") > 0, "视口截图画出来了");
        Check(File.Exists(Text(result.Variables, "elementShotPath")) &&
              Num(result.Variables, "elementShotWidth") > 0, "元素截图裁出来了");
        Check(File.Exists(Text(result.Variables, "fullShotPath")) &&
              Num(result.Variables, "fullShotHeight") > 1500, "整页截图拼出来了");
        Check(Num(result.Variables, "uploadCount") == 1, "upload 写入了文件");
        Check(Text(result.Variables, "uploadName") == "upload.txt", "页面看到上传文件名");
        Check(Num(result.Variables, "extractCount") == 2 &&
              result.Variables.TryGetValue("extracted", out Value? extracted) &&
              extracted.AsList().Count == 2 &&
              extracted.AsList()[0].AsObject()["title"].AsText() == "一",
            "extractList 提取了两行与属性");
        Check(Num(result.Variables, "fillCount") == 2, "fillForm 填了两个字段");
        Check(Text(result.Variables, "formName") == "表单", "fillForm 的文本生效");
        Check(Num(result.Variables, "cookieCount") == 1, "setCookie 后读到一个 Cookie");
        Check(Bool(result.Variables, "cookieRemoved"), "deleteCookies 删除了 Cookie");
        Check(Num(result.Variables, "cookieCountAfter") == 0, "删除后读不到 Cookie");
        Check(Text(result.Variables, "pingUrl").Contains("/api/ping"), "waitResponse 等到地址");
        Check(Num(result.Variables, "pingStatus") == 200, "waitResponse 等到状态码");
        Check(File.Exists(Text(result.Variables, "downloadPath")) &&
              Num(result.Variables, "downloadBytes") == 1024, "download 落盘 1024 字节");
        Check(Text(result.Variables, "pickedLocator").Contains("保存") ||
              Text(result.Variables, "pickedLocator").Contains("testid=save") ||
              Text(result.Variables, "pickedLocator").Contains("btn"),
            "pick 生成了定位器（实际 " + Text(result.Variables, "pickedLocator") + "）");
        Check(Text(result.Variables, "pickedLocator").Length > 0, "pick 定位器非空");
        Check(Bool(result.Variables, "tabClosed"), "closeTab 真的关了标签页");
        Check(Bool(result.Variables, "closed"), "close 断开了会话");

        // 二次运行：没有浏览器会话时应自动重新发现（close 断开之后），失败性质是 timeout。
        var missingFlow = new ActionProgram { Name = "browser-smoke-missing" };
        Step reopen = Add(missingFlow, "browser", "open");
        reopen.In["url"] = StepArg.FromText(url);
        reopen.In["newTab"] = StepArg.FromBool(true);

        Step missing = Add(missingFlow, "browser", "click");
        missing.In["locator"] = StepArg.FromText("#no-such-element");
        missing.In["timeoutMs"] = StepArg.FromNumber(400);

        ActionRunResult missingResult = RunAction(missingFlow);

        Check(missingResult.Error != null, "找不到元素时动作失败（不是悄悄成功）");
        Check(missingResult.ErrorKind == ActionErrorKind.timeout,
            "找不到元素的失败性质是 timeout（实际 " + missingResult.ErrorKind + "：" + missingResult.Error + "）");
        Check(missingResult.FailedStepLabel != null,
            "失败定位到步骤：" + missingResult.FailedStepLabel);
        string missingError = missingResult.Error ?? "";
        Check(missingError.Contains("最后原因", StringComparison.Ordinal) &&
              missingError.Contains("没有找到元素", StringComparison.Ordinal),
            "超时错误保留最后原因：" + missingError);
        Check(missingError.Contains("当前匹配数", StringComparison.Ordinal) &&
              missingError.Contains("页面：LTools 测试站", StringComparison.Ordinal) &&
              missingError.Contains("basic.html", StringComparison.Ordinal),
            "超时错误带匹配数与页面标题 / 地址：" + missingError);

        // 站点白名单：127.0.0.1 不在 example.com 里，browser#open 应在扩展侧被拦成 precondition。
        AppState.Browser.AllowedHosts = "example.com";
        try
        {
            var whitelistFlow = new ActionProgram { Name = "browser-smoke-whitelist" };
            Step blocked = Add(whitelistFlow, "browser", "open");
            blocked.In["url"] = StepArg.FromText(url);
            blocked.In["newTab"] = StepArg.FromBool(true);

            ActionRunResult blockedResult = RunAction(whitelistFlow);
            Check(blockedResult.Error != null, "白名单外站点被拦住");
            Check(blockedResult.ErrorKind == ActionErrorKind.precondition,
                "白名单拦截的失败性质是 precondition（实际 " + blockedResult.ErrorKind + "）");
            Check((blockedResult.Error ?? "").Contains("白名单"),
                "白名单拦截的提示可诊断：" + blockedResult.Error);
        }
        finally
        {
            AppState.Browser.AllowedHosts = "*";
        }

        // 强制合成事件：同一套单元仍要能用，且页面能看出事件不是浏览器原生发出的。
        AppState.Browser.InputMode = "synthetic";
        try
        {
            var syntheticFlow = new ActionProgram { Name = "browser-smoke-synthetic" };
            Step openSynthetic = Add(syntheticFlow, "browser", "open");
            openSynthetic.In["url"] = StepArg.FromText(url);
            openSynthetic.In["newTab"] = StepArg.FromBool(true);

            Step clickSynthetic = Add(syntheticFlow, "browser", "click");
            clickSynthetic.In["locator"] = StepArg.FromText("#btn");

            Step trustedSynthetic = Add(syntheticFlow, "browser", "script");
            trustedSynthetic.In["code"] = StepArg.FromText(
                "document.getElementById('clickTrusted').textContent");
            trustedSynthetic.Out["result"] = "syntheticTrusted";

            ActionRunResult syntheticResult = RunAction(syntheticFlow);
            Check(syntheticResult.Ok, "synthetic 模式仍能点击：" + syntheticResult.Error);
            Check(Text(syntheticResult.Variables, "syntheticTrusted") == "false",
                "synthetic 模式的事件不是受信任事件");
        }
        finally
        {
            AppState.Browser.InputMode = "auto";
        }

        // 拾取器：滚轮向上切父元素（#chk 的父元素是 label），Enter 确认。
        var wheelFlow = new ActionProgram { Name = "browser-smoke-pick-wheel" };
        Step openWheel = Add(wheelFlow, "browser", "open");
        openWheel.In["url"] = StepArg.FromText(url);
        openWheel.In["newTab"] = StepArg.FromBool(true);

        Step scheduleWheel = Add(wheelFlow, "browser", "script");
        scheduleWheel.In["code"] = StepArg.FromText("""
            (() => {
              const el = document.getElementById('chk');
              const r = el.getBoundingClientRect();
              const x = r.left + r.width / 2;
              const y = r.top + r.height / 2;
              setTimeout(() => document.dispatchEvent(new MouseEvent('mousemove',
                { clientX: x, clientY: y, bubbles: true })), 500);
              setTimeout(() => document.dispatchEvent(new WheelEvent('wheel',
                { deltaY: -100, bubbles: true, cancelable: true })), 700);
              setTimeout(() => document.dispatchEvent(new KeyboardEvent('keydown',
                { key: 'Enter', bubbles: true, cancelable: true })), 900);
              return 'scheduled';
            })()
            """);

        Step pickWheel = Add(wheelFlow, "browser", "pick");
        pickWheel.In["timeoutMs"] = StepArg.FromNumber(8000);
        pickWheel.Out["locator"] = "wheelLocator";
        pickWheel.Out["matches"] = "wheelMatches";

        Step closeWheel = Add(wheelFlow, "browser", "close");
        closeWheel.Out["closed"] = "wheelClosed";

        ActionRunResult wheelResult = RunAction(wheelFlow);
        Check(wheelResult.Ok, "滚轮 + Enter 完成拾取：" + wheelResult.Error);
        Check(Text(wheelResult.Variables, "wheelLocator").Contains("同意"),
            "滚轮向上选中父元素（实际 " + Text(wheelResult.Variables, "wheelLocator") + "）");
        Check(Num(wheelResult.Variables, "wheelMatches") == 1,
            "父元素定位器匹配 1 个（实际 " + Num(wheelResult.Variables, "wheelMatches") + "）");

        // 拾取器：Esc 取消 → 失败性质 precondition，字段不写。
        var escFlow = new ActionProgram { Name = "browser-smoke-pick-esc" };
        Step openEsc = Add(escFlow, "browser", "open");
        openEsc.In["url"] = StepArg.FromText(url);
        openEsc.In["newTab"] = StepArg.FromBool(true);

        Step scheduleEsc = Add(escFlow, "browser", "script");
        scheduleEsc.In["code"] = StepArg.FromText(
            "(() => { setTimeout(() => document.dispatchEvent(new KeyboardEvent('keydown', "
            + "{ key: 'Escape', bubbles: true, cancelable: true })), 700); return 'scheduled'; })()");

        Step pickEsc = Add(escFlow, "browser", "pick");
        pickEsc.In["timeoutMs"] = StepArg.FromNumber(8000);
        pickEsc.Out["locator"] = "escLocator";

        ActionRunResult escResult = RunAction(escFlow);
        Check(escResult.Error != null, "Esc 取消拾取（不是悄悄成功）");
        Check(escResult.ErrorKind == ActionErrorKind.precondition,
            "取消的失败性质是 precondition（实际 " + escResult.ErrorKind + "：" + escResult.Error + "）");
        Check((escResult.Error ?? "").Contains("取消"), "取消的提示可诊断：" + escResult.Error);

        // 拾取器：右键预选（useLastContext）从右键元素开始，Enter 确认。
        var contextFlow = new ActionProgram { Name = "browser-smoke-pick-context" };
        Step openContext = Add(contextFlow, "browser", "open");
        openContext.In["url"] = StepArg.FromText(url);
        openContext.In["newTab"] = StepArg.FromBool(true);

        Step scheduleContext = Add(contextFlow, "browser", "script");
        scheduleContext.In["code"] = StepArg.FromText("""
            (() => {
              document.getElementById('btn').dispatchEvent(
                new MouseEvent('contextmenu', { bubbles: true, cancelable: true }));
              setTimeout(() => document.dispatchEvent(new KeyboardEvent('keydown',
                { key: 'Enter', bubbles: true, cancelable: true })), 700);
              return 'scheduled';
            })()
            """);

        ActionRunResult contextResult = RunAction(contextFlow);
        Check(contextResult.Ok, "右键预选前的准备步骤成功：" + contextResult.Error);

        BrowserBridge contextBridge = BrowserSessions.Require(null, 5000);
        JsonNode? contextPick = contextBridge.Call("element.pick", new JsonObject
        {
            ["timeoutMs"] = 8000,
            ["useLastContext"] = true,
        }, 9000, CancellationToken.None);
        string contextLocator = contextPick?["locator"]?.GetValue<string>() ?? "";
        Check(contextLocator.Contains("保存") || contextLocator.Contains("save"),
            "右键预选从右键元素开始（实际 " + contextLocator + "）");
        Check(contextPick?["candidates"] is JsonArray { Count: > 0 }, "拾取结果带回候选数组");

        // 只读工具：页面地址 / 标题 / 匹配数 / 元素属性都要回来，且不改页面。
        JsonNode? probe = BrowserProbe.Inspect(null, "#btn", null, null, 5);
        Check((probe?["url"]?.GetValue<string>() ?? "").StartsWith("http"), "只读工具返回页面地址");
        Check(probe?["title"]?.GetValue<string>() == "LTools 测试站", "只读工具返回页面标题");
        Check(probe?["count"]?.GetValue<int>() == 1, "只读工具命中 1 个元素");
        JsonNode? first = probe?["elements"]?.AsArray().FirstOrDefault();
        Check(first?["tag"]?.GetValue<string>() == "button", "只读工具元素标签");
        Check(first?["attributes"]?["data-testid"]?.GetValue<string>() == "save", "只读工具带回元素属性");
        Check(first?["rect"]?["width"]?.GetValue<int>() > 0, "只读工具带回元素尺寸");
        Check((first?["locator"]?.GetValue<string>() ?? "").Length > 0, "只读工具给出候选定位器");
        JsonNode? firstCandidates = first?["candidates"];
        Check(firstCandidates is JsonArray && firstCandidates.AsArray().Count >= 2,
            "只读工具元素带多套候选");
        Check(firstCandidates?.AsArray().Any(c => c?["kind"]?.GetValue<string>() == "testid" &&
                                                    c?["matches"]?.GetValue<int>() == 1) == true,
            "探针候选含 testid 与各自 matches");

        // 不带定位器 = 页面大纲：可交互元素 + 高频 class，agent 不用先猜定位器。
        JsonNode? outline = BrowserProbe.Inspect(null, null, null, null, 0);
        Check(outline?["mode"]?.GetValue<string>() == "outline", "无定位器返回页面大纲");
        JsonNode? outlineElements = outline?["elements"];
        Check(outlineElements?.AsArray().Any(e => e?["tag"]?.GetValue<string>() == "button") == true,
            "大纲里有按钮");
        Check(outlineElements?.AsArray().Any(e =>
                (e?["locator"]?.GetValue<string>() ?? "").Length > 0 &&
                e?["candidates"] is JsonArray { Count: > 0 }) == true,
            "大纲元素带候选定位器与多候选");
        Check(outline?["classes"]?.AsArray().Any(c => c?["name"]?.GetValue<string>() == "row") == true,
            "大纲带高频 class");

        // 批量取字段：B 站这类「卡片里有子元素属性」不用再写 browser#script 探索。
        JsonNode? fields = JsonNode.Parse("{\"title\":\"@data-title\",\"text\":\"\"}");
        JsonNode? probeFields = BrowserProbe.Inspect(null, "css=ul li.row", fields, null, 10);
        Check(probeFields?["mode"]?.GetValue<string>() == "fields", "带 fields 返回字段提取");
        Check(probeFields?["total"]?.GetValue<int>() == 2, "字段提取总数正确");
        Check(probeFields?["items"]?[0]?["title"]?.GetValue<string>() == "一", "字段提取属性");
        Check(probeFields?["items"]?[1]?["text"]?.GetValue<string>() == "二", "字段提取文本");

        LocatorFlow(url);

        // 直连导航 / 标签页：探索阶段打开页面不再需要临时动作。
        JsonNode? opened = BrowserNavigation.Open(null, url, newTab: true, waitLoad: true, timeoutMs: 15000);
        int openedTab = opened?["tab"]?["id"]?.GetValue<int>() ?? 0;
        Check(openedTab > 0, "直连 open 返回标签页 id");
        Check((opened?["session"]?.GetValue<string>() ?? "").Length > 0, "直连 open 返回会话");

        JsonNode? probeTabList = BrowserNavigation.Tabs(null, "list", null, 15000);
        Check(probeTabList?["count"]?.GetValue<int>() > 0, "直连 tabs list 有结果");

        JsonNode? activated = BrowserNavigation.Tabs(null, "activate", openedTab, 15000);
        Check((activated?["tab"]?["url"]?.GetValue<string>() ?? "").StartsWith("http"), "直连 tabs activate 切到标签页");

        JsonNode? closed = BrowserNavigation.Tabs(null, "close", openedTab, 15000);
        Check(closed?["closed"]?.GetValue<bool>() == true, "直连 tabs close 关掉标签页");

        BackgroundFlow(url, Path.Combine(Path.GetDirectoryName(uploadFile)!, "background-shot.png"));
        PopupFlow(url);
    }

    /// <summary>
    /// 页面自己开的新标签：默认不跟随（弹窗压回后台、你的标签不动、后续步骤留在原标签）；
    /// 勾「跟随新标签页」才跟到新页面——正看着被点的页面时新标签接上，后台标签上不抢视图；
    /// 显式 tab 不受当前标签影响。
    /// </summary>
    private static void PopupFlow(string url)
    {
        BrowserBridge bridge = BrowserSessions.Require(null, 5000);
        // 直连调用：别继承上一个单元留下的 tab / runScope。
        bridge.Tab = "";
        bridge.RunScope = "";
        HashSet<int> known = TabIds(bridge).ToHashSet();

        // 第一次：默认不跟随。点击和后面的读取放在同一次运行里，才是真实动作的样子。
        var flow = new ActionProgram { Name = "browser-smoke-popup" };
        Step openA = Add(flow, "browser", "open");
        openA.In["url"] = StepArg.FromText(url);
        openA.In["newTab"] = StepArg.FromBool(true);
        openA.In["active"] = StepArg.FromText("foreground");
        openA.Out["tab"] = "popupTabA";

        Step openB = Add(flow, "browser", "open");
        openB.In["url"] = StepArg.FromText(url);
        openB.In["newTab"] = StepArg.FromBool(true);
        openB.In["active"] = StepArg.FromText("background");
        openB.Out["tab"] = "popupTabB";

        Step clickNoFollow = Add(flow, "browser", "click");
        clickNoFollow.In["locator"] = StepArg.FromText("#blank");
        clickNoFollow.In["timeoutMs"] = StepArg.FromNumber(5000);

        Step readNoFollow = Add(flow, "browser", "getText");
        readNoFollow.In["locator"] = StepArg.FromText("#out");
        readNoFollow.Out["text"] = "popupTextNoFollow";

        ActionRunResult opened = RunAction(flow);
        Check(opened.Ok, "打开两个标签并点出弹窗：" + opened.Error);
        if (!opened.Ok) return;

        int tabA = (int)Num(opened.Variables, "popupTabA");
        int tabB = (int)Num(opened.Variables, "popupTabB");
        Thread.Sleep(800);

        List<int> after = TabIds(bridge);
        // 这一节自己开的 A / B 也是「新的」，排掉它们剩下的才是页面弹出来的标签。
        List<int> popups = after.Where(id => !known.Contains(id) && id != tabA && id != tabB).ToList();
        Check(popups.Count == 1, "点击打开了一个新标签页（实际 " + popups.Count + "）");
        Check(TabActive(bridge, tabA), "默认不跟随：用户的活动标签没被弹窗抢走");
        Check(popups.Count == 1 && !TabActive(bridge, popups[0]), "弹窗被压回后台");
        Check(Text(opened.Variables, "popupTextNoFollow") == "idle",
            "默认不跟随：后续步骤还在原标签（实际「" + Text(opened.Variables, "popupTextNoFollow") + "」）");

        // 第二次：正看着被点的 A + 跟随 = 新标签接上，用户能一直看到过程。
        var followFlow = new ActionProgram { Name = "browser-smoke-popup-follow" };
        Step clickFollow = Add(followFlow, "browser", "click");
        clickFollow.In["tab"] = StepArg.FromText(tabA.ToString());
        clickFollow.In["locator"] = StepArg.FromText("#blank");
        clickFollow.In["timeoutMs"] = StepArg.FromNumber(5000);
        clickFollow.In["follow"] = StepArg.FromBool(true);

        Step readFollow = Add(followFlow, "browser", "getText");
        readFollow.In["locator"] = StepArg.FromText("#out");
        readFollow.Out["text"] = "popupTextFollow";

        Step readExplicit = Add(followFlow, "browser", "getText");
        readExplicit.In["locator"] = StepArg.FromText("#out");
        readExplicit.In["tab"] = StepArg.FromText(tabA.ToString());
        readExplicit.Out["text"] = "popupTextExplicit";

        ActionRunResult followed = RunAction(followFlow);
        Check(followed.Ok, "看着的页面跟随：流程成功：" + followed.Error);
        Thread.Sleep(800);
        List<int> followNew = TabIds(bridge).Where(id => !after.Contains(id)).ToList();
        Check(followNew.Count == 1, "看着的页面跟随：打开了一个新标签页（实际 " + followNew.Count + "）");
        Check(followNew.Count == 1 && TabActive(bridge, followNew[0]), "看着的页面跟随：新标签接上了");
        Check(Text(followed.Variables, "popupTextFollow") == "opened",
            "看着的页面跟随：后续步骤落在新页面（实际「" + Text(followed.Variables, "popupTextFollow") + "」）");
        Check(Text(followed.Variables, "popupTextExplicit") == "idle",
            "显式 tab 不受当前标签影响（实际「" + Text(followed.Variables, "popupTextExplicit") + "」）");

        // 第三次：A 在后台（当前活动的是上一轮的新标签）+ 跟随 = 新标签留在后台，但后续步骤跟过去。
        List<int> beforeBackground = TabIds(bridge);
        var backgroundFollow = new ActionProgram { Name = "browser-smoke-popup-background-follow" };
        Step clickBackground = Add(backgroundFollow, "browser", "click");
        clickBackground.In["tab"] = StepArg.FromText(tabA.ToString());
        clickBackground.In["locator"] = StepArg.FromText("#blank");
        clickBackground.In["timeoutMs"] = StepArg.FromNumber(5000);
        clickBackground.In["follow"] = StepArg.FromBool(true);

        Step readBackground = Add(backgroundFollow, "browser", "getText");
        readBackground.In["locator"] = StepArg.FromText("#out");
        readBackground.Out["text"] = "popupTextBackground";

        ActionRunResult backgroundFollowed = RunAction(backgroundFollow);
        Check(backgroundFollowed.Ok, "后台标签上的跟随：流程成功：" + backgroundFollowed.Error);
        Thread.Sleep(800);
        List<int> backgroundNew = TabIds(bridge).Where(id => !beforeBackground.Contains(id)).ToList();
        Check(backgroundNew.Count == 1, "后台标签上的跟随：打开了一个新标签页（实际 " + backgroundNew.Count + "）");
        Check(backgroundNew.Count == 1 && !TabActive(bridge, backgroundNew[0]),
            "后台标签上的跟随：新标签留在后台");
        Check(followNew.Count == 1 && TabActive(bridge, followNew[0]),
            "后台标签上的跟随：用户的活动标签不动");
        Check(Text(backgroundFollowed.Variables, "popupTextBackground") == "opened",
            "后台标签上的跟随：后续步骤也跟到新页面（实际「" + Text(backgroundFollowed.Variables, "popupTextBackground") + "」）");

        // 收尾：关掉这一节开出来的标签。
        foreach (int id in TabIds(bridge))
        {
            if (id == tabA || id == tabB ||
                (!known.Contains(id) && TabTitle(bridge, id).Contains("新标签页", StringComparison.Ordinal)))
            {
                BrowserNavigation.Tabs(null, "close", id, 15000);
            }
        }
    }

    private static void LocatorFlow(string url)
    {
        string evidenceDir = Path.Combine(Path.GetTempPath(), "opencode", "browser-locators");
        Directory.CreateDirectory(evidenceDir);

        var openFlow = new ActionProgram { Name = "browser-smoke-locators-open" };
        Step open = Add(openFlow, "browser", "open");
        open.In["url"] = StepArg.FromText(url);
        open.In["newTab"] = StepArg.FromBool(true);
        open.In["active"] = StepArg.FromText("foreground");
        open.Out["tab"] = "locatorTab";
        ActionRunResult opened = RunAction(openFlow);
        Check(opened.Ok, "定位器测试页打开成功：" + opened.Error);
        if (!opened.Ok) return;

        int tab = (int)Num(opened.Variables, "locatorTab");
        BrowserBridge bridge = BrowserSessions.Require(null, 5000);
        bridge.Tab = "";
        bridge.RunScope = "";

        JsonNode? Call(string method, JsonObject parameters, int timeout = 10_000)
        {
            parameters["tab"] = tab;
            return bridge.Call(method, parameters, timeout, CancellationToken.None);
        }

        int Count(string locator) =>
            Call("element.getCount", new JsonObject { ["locator"] = locator })?["count"]?.GetValue<int>() ?? -1;

        string Eval(string code)
        {
            JsonNode? result = Call("script.execute", new JsonObject { ["code"] = code });
            JsonNode? value = result?["value"];
            if (value == null) return "";
            if (value is JsonValue jv && jv.TryGetValue<string>(out string? text)) return text ?? "";
            return value.ToJsonString();
        }

        string Attr(string locator, string attribute) =>
            Call("element.getAttribute", new JsonObject
            {
                ["locator"] = locator,
                ["attribute"] = attribute,
            })?["value"]?.GetValue<string>() ?? "";

        // C2：label= / placeholder= / role 可访问名补 label 关联与空白折叠；name= 精确，name~= 包含。
        Check(Count("label=用户名") == 1, "label=用户名 命中 1 个");
        Check(Attr("label=用户名", "id") == "label-input",
            "label= 通过 <label for> 命中输入框（实际 " + Attr("label=用户名", "id") + "）");
        Check(Count("label=邮箱") == 1 && Attr("label=邮箱", "id") == "wrap-input",
            "label= 通过包裹 label 命中输入框");
        Check(Count("label=搜索框") == 1 && Attr("label=搜索框", "id") == "aria-input",
            "label= 回退 aria-label");
        Check(Count("label=请输入手机号") == 1 && Attr("label=请输入手机号", "id") == "phone",
            "label= 无关联 label 时回退 placeholder");
        Check(Count("placeholder=请输入手机号") == 1 && Attr("placeholder=请输入手机号", "id") == "phone",
            "placeholder= 命中输入框");
        Check(Count("placeholder=请输入用户名") == 1, "placeholder=请输入用户名 命中 1 个");
        Check(Count("role=textbox[name=\"用户名\"]") == 1,
            "role 可访问名支持 <label for> 关联（旧行为 0，新行为 1）");
        Check(Count("role=textbox[name=\"邮箱\"]") == 1,
            "role 可访问名支持包裹 label（旧行为 0，新行为 1）");
        Check(Count("role=textbox[name=\"搜索框\"]") == 1, "role 可访问名支持 aria-label");
        Check(Count("role=textbox[name=\"姓 名\"]") == 1, "role 可访问名空白折叠");
        Check(Count("role=button[name=\"保存\"]") == 1, "role name= 保持精确匹配");
        Check(Count("role=button[name~=\"保存\"]") == 2, "role name~= 支持包含匹配");
        string labelValue = Eval("''");
        var typeFlow = new ActionProgram { Name = "browser-smoke-label-type" };
        Step typeLabel = Add(typeFlow, "browser", "type");
        typeLabel.In["tab"] = StepArg.FromText(tab.ToString());
        typeLabel.In["locator"] = StepArg.FromText("label=用户名");
        typeLabel.In["text"] = StepArg.FromText("来自label");
        typeLabel.Out["value"] = "labelTyped";
        ActionRunResult typed = RunAction(typeFlow);
        Check(typed.Ok && Text(typed.Variables, "labelTyped") == "来自label",
            "browser#type 用 label= 真的写进输入框：" + typed.Error);
        labelValue = Text(typed.Variables, "labelTyped");
        File.WriteAllText(Path.Combine(evidenceDir, "label-locator.txt"),
            "label=用户名 -> id=" + Attr("label=用户名", "id") + "\n" +
            "placeholder=请输入手机号 -> id=" + Attr("placeholder=请输入手机号", "id") + "\n" +
            "role=textbox[name=\"用户名\"] count=" + Count("role=textbox[name=\"用户名\"]") + "\n" +
            "role=button[name~=\"保存\"] count=" + Count("role=button[name~=\"保存\"]") + "\n" +
            "browser#type label=用户名 value=" + labelValue + "\n", Encoding.UTF8);

        // C3：没写 nth / index 且多匹配时取第一个可见可操作候选；显式 nth / index 精确取第 N 个。
        Check(Call("element.getText", new JsonObject { ["locator"] = "css=.dup" })?["text"]?.GetValue<string>() == "可见",
            "多匹配默认取可见的第二个（不看隐藏的首元素）");
        Check(Call("element.getText", new JsonObject { ["locator"] = "css=.dup >> nth=1" })?["text"]?.GetValue<string>() == "隐藏",
            "显式 nth=1 仍精确取隐藏的首元素");
        JsonNode? dupClick = Call("element.click", new JsonObject { ["locator"] = "css=.dup" });
        Check(dupClick?["tag"]?.GetValue<string>() == "button" &&
              Eval("document.getElementById('dupOut').textContent") == "dup-visible",
            "多匹配默认点击可见的第二个");

        string timedOutClick(string locator, int timeoutMs)
        {
            var flow = new ActionProgram { Name = "browser-smoke-click-fail" };
            Step step = Add(flow, "browser", "click");
            step.In["tab"] = StepArg.FromText(tab.ToString());
            step.In["locator"] = StepArg.FromText(locator);
            step.In["timeoutMs"] = StepArg.FromNumber(timeoutMs);
            ActionRunResult result = RunAction(flow);
            Check(!result.Ok && result.ErrorKind == ActionErrorKind.timeout,
                locator + " 失败性质是 timeout（实际 " + result.ErrorKind + "：" + result.Error + "）");
            return result.Error ?? "";
        }

        string explicitErrors = new StringBuilder()
            .AppendLine("css=.dup >> nth=1:")
            .AppendLine(timedOutClick("css=.dup >> nth=1", 300))
            .AppendLine("role=button[name=\"登录\"]:")
            .AppendLine("notfound hidden role probe below")
            .ToString();
        Check(explicitErrors.Contains("不可见", StringComparison.Ordinal),
            "显式 nth 取隐藏元素按旧语义失败，原因写不可见");
        string coveredError = timedOutClick("#covered", 300);
        Check(coveredError.Contains("被其他元素遮挡", StringComparison.Ordinal),
            "被遮挡的元素失败原因写遮挡：" + coveredError);
        string nthError = timedOutClick("#btn >> nth=3", 200);
        Check(nthError.Contains("取不到第 3 个", StringComparison.Ordinal) &&
              nthError.Contains("当前匹配数：1", StringComparison.Ordinal),
            "nth 越界原因与当前匹配数进错误：" + nthError);
        string deadError = timedOutClick("css=.alldead", 250);
        Check(deadError.Contains("没有一个可操作", StringComparison.Ordinal) &&
              deadError.Contains("第 1 个：不可见", StringComparison.Ordinal),
            "全部不可操作时失败文案列出各候选状态：" + deadError);
        File.WriteAllText(Path.Combine(evidenceDir, "failure-context.txt"),
            explicitErrors + "\n" + coveredError + "\n" + nthError + "\n" + deadError + "\n", Encoding.UTF8);

        JsonNode? waitVisible = Call("element.find", new JsonObject { ["locator"] = "#no-such-element" });
        Check(waitVisible?["found"]?.GetValue<bool>() == false, "find 不存在元素返回 found=false");

        // C4：字段键报错与非法相对选择器。
        var badExtract = new ActionProgram { Name = "browser-smoke-bad-extract" };
        Step extractStep = Add(badExtract, "browser", "extractList");
        extractStep.In["tab"] = StepArg.FromText(tab.ToString());
        extractStep.In["itemLocator"] = StepArg.FromText("css=.row");
        extractStep.In["fields"] = StepArg.FromText("{\"坏字段\":\".row[\"}");
        ActionRunResult badExtractResult = RunAction(badExtract);
        Check(!badExtractResult.Ok && badExtractResult.ErrorKind == ActionErrorKind.precondition &&
              (badExtractResult.Error ?? "").Contains("坏字段", StringComparison.Ordinal) &&
              (badExtractResult.Error ?? "").Contains(".row[", StringComparison.Ordinal),
            "extractList 非法相对选择器报错带字段键与选择器：" + badExtractResult.Error);

        var multiMissing = new ActionProgram { Name = "browser-smoke-fill-missing" };
        Step fillStep = Add(multiMissing, "browser", "fillForm");
        fillStep.In["tab"] = StepArg.FromText(tab.ToString());
        fillStep.In["fields"] = StepArg.FromText("{\"#missing1\":\"a\",\"#missing2\":\"b\",\"#missing3\":\"c\"}");
        ActionRunResult fillResult = RunAction(multiMissing);
        string fillError = fillResult.Error ?? "";
        Check(!fillResult.Ok && fillResult.ErrorKind == ActionErrorKind.precondition &&
              fillError.Contains("#missing1", StringComparison.Ordinal) &&
              fillError.Contains("#missing2", StringComparison.Ordinal) &&
              fillError.Contains("#missing3", StringComparison.Ordinal) &&
              fillError.Contains("3 个", StringComparison.Ordinal),
            "fillForm 全失败列出全部缺失字段键：" + fillError);

        // C6 / C8：拾取器多候选 HUD、按键循环、多匹配 nth、易变 id 过滤、探针多候选与近邻。
        Eval(@"(() => {
            const el = document.getElementById('label-input');
            const r = el.getBoundingClientRect();
            const x = r.left + r.width / 2, y = r.top + r.height / 2;
            setTimeout(() => document.dispatchEvent(new MouseEvent('mousemove',
              { clientX: x, clientY: y, bubbles: true })), 600);
            setTimeout(() => {
              const hud = document.querySelector('[data-ltools-pick=hud]');
              window.__hudCandidate1 = hud ? hud.textContent : '';
              document.dispatchEvent(new KeyboardEvent('keydown',
                { key: ']', bubbles: true, cancelable: true }));
            }, 900);
            setTimeout(() => {
              const hud = document.querySelector('[data-ltools-pick=hud]');
              window.__hudCandidate2 = hud ? hud.textContent : '';
              document.dispatchEvent(new KeyboardEvent('keydown',
                { key: 'Enter', bubbles: true, cancelable: true }));
            }, 1150);
            return 'scheduled';
        })()");
        JsonNode? pickCycle = bridge.Call("element.pick",
            new JsonObject { ["tab"] = tab, ["timeoutMs"] = 8000 }, 9000, CancellationToken.None);
        string hudCandidate1 = Eval("window.__hudCandidate1 || ''");
        string hudCandidate2 = Eval("window.__hudCandidate2 || ''");
        string cycleLocator = pickCycle?["locator"]?.GetValue<string>() ?? "";
        Check(hudCandidate1.Contains("role=textbox", StringComparison.Ordinal) &&
              hudCandidate1.Contains("个匹配", StringComparison.Ordinal),
            "拾取 HUD 显示首候选与匹配数：" + hudCandidate1);
        Check(hudCandidate2.Contains("label=用户名", StringComparison.Ordinal) &&
              cycleLocator == "label=用户名",
            "拾取 HUD 按 ] 切到 label= 候选并确认（实际 " + cycleLocator + "）");
        JsonNode? cycleCandidates = pickCycle?["candidates"];
        Check(cycleCandidates is JsonArray && cycleCandidates.AsArray().Count >= 4 &&
              cycleCandidates.AsArray().All(c => c?["matches"] != null),
            "拾取结果每个候选带 matches");

        Eval(@"(() => {
            const el = document.querySelectorAll('.samebtn')[1];
            const r = el.getBoundingClientRect();
            const x = r.left + r.width / 2, y = r.top + r.height / 2;
            setTimeout(() => document.dispatchEvent(new MouseEvent('mousemove',
              { clientX: x, clientY: y, bubbles: true })), 600);
            setTimeout(() => {
              const hud = document.querySelector('[data-ltools-pick=hud]');
              window.__hudSame1 = hud ? hud.textContent : '';
              document.dispatchEvent(new KeyboardEvent('keydown',
                { key: 'ArrowLeft', bubbles: true, cancelable: true }));
            }, 900);
            setTimeout(() => {
              const hud = document.querySelector('[data-ltools-pick=hud]');
              window.__hudSame2 = hud ? hud.textContent : '';
              document.dispatchEvent(new KeyboardEvent('keydown',
                { key: 'Enter', bubbles: true, cancelable: true }));
            }, 1150);
            return 'scheduled';
        })()");
        JsonNode? pickSame = bridge.Call("element.pick",
            new JsonObject { ["tab"] = tab, ["timeoutMs"] = 8000 }, 9000, CancellationToken.None);
        string hudSame1 = Eval("window.__hudSame1 || ''");
        string hudSame2 = Eval("window.__hudSame2 || ''");
        string sameLocator = pickSame?["locator"]?.GetValue<string>() ?? "";
        Check(hudSame1.Contains("第 2/2 个", StringComparison.Ordinal),
            "拾取 HUD 显示多匹配当前第 2/2 个：" + hudSame1);
        Check(hudSame2.Contains("第 1/2 个", StringComparison.Ordinal),
            "拾取 HUD 按 ← 选第 1 个：" + hudSame2);
        Check(sameLocator.Contains(">> nth=1", StringComparison.Ordinal) &&
              pickSame?["matches"]?.GetValue<int>() == 2,
            "多匹配拾取结果带显式 nth 与匹配数（实际 " + sameLocator + "）");

        Eval(@"(() => {
            const el = document.getElementById(':r1:');
            el.dispatchEvent(new MouseEvent('contextmenu', { bubbles: true, cancelable: true }));
            setTimeout(() => document.dispatchEvent(new KeyboardEvent('keydown',
              { key: 'Enter', bubbles: true, cancelable: true })), 600);
            return 'scheduled';
        })()");
        JsonNode? volatilePick = bridge.Call("element.pick",
            new JsonObject { ["tab"] = tab, ["timeoutMs"] = 8000, ["useLastContext"] = true },
            9000, CancellationToken.None);
        string volatileLocator = volatilePick?["locator"]?.GetValue<string>() ?? "";
        JsonNode? volatileCandidates = volatilePick?["candidates"];
        Check(!volatileLocator.Contains(":r1:", StringComparison.Ordinal),
            "易变 id 不优先作为定位器（实际 " + volatileLocator + "）");
        Check(volatileCandidates is JsonArray &&
              volatileCandidates.AsArray().All(c => !(c?["locator"]?.GetValue<string>() ?? "").Contains(":r1:", StringComparison.Ordinal)) &&
              volatileCandidates.AsArray().Any(c => c?["kind"]?.GetValue<string>() == "testid"),
            "候选生成过滤易变 id 且优先稳定属性");

        File.WriteAllText(Path.Combine(evidenceDir, "picker-hud.txt"),
            "=== HUD 候选切换 ===\n" + hudCandidate1 + "\n---\n" + hudCandidate2 + "\n" +
            "confirmed locator: " + cycleLocator + "\n" +
            "candidates: " + cycleCandidates?.ToJsonString() + "\n\n" +
            "=== HUD 多匹配 ===\n" + hudSame1 + "\n---\n" + hudSame2 + "\n" +
            "confirmed locator: " + sameLocator + "\n\n" +
            "=== 易变 id ===\nlocator: " + volatileLocator + "\n" +
            "candidates: " + volatileCandidates?.ToJsonString() + "\n", Encoding.UTF8);

        JsonNode? labelProbe = BrowserProbe.Inspect(null, "label=用户名", null, null, 5);
        JsonNode? labelElement = labelProbe?["elements"]?.AsArray().FirstOrDefault();
        JsonNode? labelCandidates = labelElement?["candidates"];
        Check(labelProbe?["count"]?.GetValue<int>() == 1 &&
              labelCandidates is JsonArray && labelCandidates.AsArray().Count >= 4,
            "探针按 label= 命中并给多候选");
        Check(labelCandidates?.AsArray().Any(c => c?["kind"]?.GetValue<string>() == "label" &&
                                                    c?["locator"]?.GetValue<string>() == "label=用户名" &&
                                                    c?["matches"]?.GetValue<int>() == 1) == true &&
              labelCandidates?.AsArray().Any(c => c?["kind"]?.GetValue<string>() == "placeholder") == true,
            "探针候选含 label / placeholder 与各自 matches");

        JsonNode? missingProbe = BrowserProbe.Inspect(null, "role=button[name=\"登录\"]", null, null, 5);
        Check(missingProbe?["count"]?.GetValue<int>() == 0, "0 命中探针返回 count=0");
        Check(missingProbe?["hiddenMatches"]?.GetValue<int>() >= 1,
            "0 命中探针说明被过滤的隐藏匹配数（实际 " + missingProbe?["hiddenMatches"] + "）");
        JsonNode? near = missingProbe?["near"];
        Check(near is JsonArray && near.AsArray().Count > 0,
            "0 命中探针给出最接近的候选");
        Check(near is JsonArray && near.AsArray().Any(n =>
                (n?["why"]?.GetValue<string>() ?? "").Contains("同角色", StringComparison.Ordinal) ||
                (n?["why"]?.GetValue<string>() ?? "").Contains("相近文本", StringComparison.Ordinal)) &&
              near.AsArray().Any(n => (n?["locator"]?.GetValue<string>() ?? "").Length > 0),
            "近邻候选说明相近文本 / 同角色并带定位器");

        File.WriteAllText(Path.Combine(evidenceDir, "probe-candidates.txt"),
            "=== probe(label=用户名) ===\n" + labelProbe?.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n\n" +
            "=== probe(role=button[name=\"登录\"]) 0 命中 ===\n" +
            missingProbe?.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n", Encoding.UTF8);

        BrowserNavigation.Tabs(null, "close", tab, 15000);
    }

    private static List<int> TabIds(BrowserBridge bridge) =>
        bridge.Call("tabs.list", new JsonObject(), 5000, CancellationToken.None)
            ?["tabs"]?.AsArray()
            .Select(tab => tab?["id"]?.GetValue<int>() ?? 0)
            .Where(id => id > 0)
            .ToList() ?? new List<int>();

    private static bool TabActive(BrowserBridge bridge, int tabId) =>
        bridge.Call("tabs.info", new JsonObject { ["tab"] = tabId }, 5000, CancellationToken.None)
            ?["tab"]?["active"]?.GetValue<bool>() == true;

    private static string TabTitle(BrowserBridge bridge, int tabId) =>
        bridge.Call("tabs.info", new JsonObject { ["tab"] = tabId }, 5000, CancellationToken.None)
            ?["tab"]?["title"]?.GetValue<string>() ?? "";

    /// <summary>
    /// 后台标签：目标标签不在前台时，点击 / 输入 / 悬停 / 截图都不抢焦点。
    /// 两个标签对照：A = 用户正在看的（前台），B = 动作后台打开的（隐藏）；留空 tab 的步骤应该打到 B，
    /// 再回头确认 A 的页面一点没被动过。最后把 B 关掉，验证留空 tab 回落到活动标签。
    /// </summary>
    private static void BackgroundFlow(string url, string shotFile)
    {
        var flow = new ActionProgram { Name = "browser-smoke-background" };

        Step openA = Add(flow, "browser", "open");
        openA.In["url"] = StepArg.FromText(url);
        openA.In["newTab"] = StepArg.FromBool(true);
        openA.In["active"] = StepArg.FromText("foreground");
        openA.Out["tab"] = "backgroundTabA";

        Step openB = Add(flow, "browser", "open");
        openB.In["url"] = StepArg.FromText(url);
        openB.In["newTab"] = StepArg.FromBool(true);
        openB.In["active"] = StepArg.FromText("background");
        openB.Out["tab"] = "backgroundTabB";

        // 留空 tab：应该命中「最近打开的标签」= B，而不是用户正在看的 A。
        Step clickB = Add(flow, "browser", "click");
        clickB.In["locator"] = StepArg.FromText("#btn");
        clickB.In["timeoutMs"] = StepArg.FromNumber(5000);

        Step typeB = Add(flow, "browser", "type");
        typeB.In["locator"] = StepArg.FromText("#name");
        typeB.In["text"] = StepArg.FromText("bg");
        typeB.In["timeoutMs"] = StepArg.FromNumber(5000);

        Step hoverB = Add(flow, "browser", "hover");
        hoverB.In["locator"] = StepArg.FromText("#btn");
        hoverB.In["timeoutMs"] = StepArg.FromNumber(5000);

        Step shotB = Add(flow, "browser", "screenshot");
        shotB.In["target"] = StepArg.FromText("visible");
        shotB.In["outputPath"] = StepArg.FromText(shotFile);
        shotB.Out["bytes"] = "backgroundShotBytes";

        ActionRunResult result = RunAction(flow);
        Check(result.Ok, "后台标签流程全部成功：" + result.Error);
        if (!result.Ok) return;

        int tabA = (int)Num(result.Variables, "backgroundTabA");
        int tabB = (int)Num(result.Variables, "backgroundTabB");
        Check(tabA > 0 && tabB > 0 && tabA != tabB, "前后台各开了一个标签");

        BrowserBridge bridge = BrowserSessions.Require(null, 5000);
        JsonNode? infoA = bridge.Call("tabs.info", new JsonObject { ["tab"] = tabA },
            5000, CancellationToken.None);
        JsonNode? infoB = bridge.Call("tabs.info", new JsonObject { ["tab"] = tabB },
            5000, CancellationToken.None);
        Check(infoA?["tab"]?["active"]?.GetValue<bool>() == true, "用户标签仍在活动状态（没被切走）");
        Check(infoB?["tab"]?["active"]?.GetValue<bool>() == false, "后台标签确实不在前台");

        Check(PageText(bridge, tabA, "#out") == "idle", "用户标签的页面没有被动过");
        Check(PageText(bridge, tabB, "#out") == "clicked", "后台标签收到了点击");
        Check(PageText(bridge, tabB, "#hover") == "hovered", "后台标签上悬停生效（:hover 链路）");
        Check(PageText(bridge, tabB, "#clickTrusted") == "true", "后台标签的点击是受信任事件");
        Check(PageText(bridge, tabB, "#typeTrusted") == "true", "后台标签的输入是受信任事件");
        Check(bridge.Call("element.getValue",
            new JsonObject { ["locator"] = "#name", ["tab"] = tabB }, 5000,
            CancellationToken.None)?["value"]?.GetValue<string>() == "bg", "后台标签的输入真的写进了页面");
        Check(Num(result.Variables, "backgroundShotBytes") > 0 && File.Exists(shotFile),
            "后台标签的视口截图画出来了");
        Check(infoA?["tab"]?["active"]?.GetValue<bool>() == true, "截图之后用户标签仍是活动标签（没抢焦点）");

        // B 还开着，但换成另一次运行：留空 tab 不能沿用上一次运行记下的标签（回落到活动标签 A）。
        var after = new ActionProgram { Name = "browser-smoke-background-after" };
        Step readA = Add(after, "browser", "getText");
        readA.In["locator"] = StepArg.FromText("#out");
        readA.Out["text"] = "backgroundAfterText";
        ActionRunResult afterResult = RunAction(after);
        Check(afterResult.Ok && Text(afterResult.Variables, "backgroundAfterText") == "idle",
            "换一次运行后，留空 tab 不沿用上次运行的标签：" + afterResult.Error);

        // 关掉 B：这一次运行里也没有记下的标签，继续回落到活动标签。
        JsonNode? closeB = BrowserNavigation.Tabs(null, "close", tabB, 15000);
        Check(closeB?["closed"]?.GetValue<bool>() == true, "关掉后台标签");

        var afterClose = new ActionProgram { Name = "browser-smoke-background-close" };
        Step readAgain = Add(afterClose, "browser", "getText");
        readAgain.In["locator"] = StepArg.FromText("#out");
        readAgain.Out["text"] = "backgroundAfterCloseText";
        ActionRunResult closeResult = RunAction(afterClose);
        Check(closeResult.Ok && Text(closeResult.Variables, "backgroundAfterCloseText") == "idle",
            "关掉后台标签后，留空 tab 回落到活动标签：" + closeResult.Error);

        // 打开网页默认后台：设置开着时，留空 active 的步骤也不抢前台。
        bool saved = AppState.Browser.OpenInBackground;
        try
        {
            AppState.Browser.OpenInBackground = true;
            var settingFlow = new ActionProgram { Name = "browser-smoke-background-setting" };
            Step openC = Add(settingFlow, "browser", "open");
            openC.In["url"] = StepArg.FromText(url);
            openC.In["newTab"] = StepArg.FromBool(true);
            openC.Out["tab"] = "backgroundTabC";
            ActionRunResult settingResult = RunAction(settingFlow);
            Check(settingResult.Ok, "设置「默认后台」时打开网页成功：" + settingResult.Error);
            int tabC = (int)Num(settingResult.Variables, "backgroundTabC");
            JsonNode? infoC = bridge.Call("tabs.info", new JsonObject { ["tab"] = tabC },
                5000, CancellationToken.None);
            Check(infoC?["tab"]?["active"]?.GetValue<bool>() == false,
                "设置「默认后台」后标签不在前台");
            BrowserNavigation.Tabs(null, "close", tabC, 15000);
        }
        finally
        {
            AppState.Browser.OpenInBackground = saved;
        }
    }

    private static string PageText(BrowserBridge bridge, int tab, string locator) =>
        bridge.Call("element.getText", new JsonObject { ["locator"] = locator, ["tab"] = tab },
            5000, CancellationToken.None)?["text"]?.GetValue<string>() ?? "";

    private static ActionRunResult RunAction(ActionProgram action) =>
        new ActionEngine().Run(action, new ActionRunOptions
        {
            // 每次运行一个独立 id：浏览器「当前标签」按运行分开记，和真实入口一致。
            RunId = "run-smoke-" + Guid.NewGuid().ToString("N")[..6],
            MaxDuration = TimeSpan.FromMinutes(3),
        });

    private static Step Add(ActionProgram action, string unit, string? operation = null)
    {
        var step = new Step { Unit = unit };
        if (operation != null) step.In["operation"] = StepArg.FromText(operation);
        action.Steps.Add(step);
        return step;
    }

    private static double Num(IReadOnlyDictionary<string, Value> values, string key) =>
        values.TryGetValue(key, out Value? value) ? value.AsNumber() : double.NaN;

    private static string Text(IReadOnlyDictionary<string, Value> values, string key) =>
        values.TryGetValue(key, out Value? value) ? value.AsText() : "";

    private static bool Bool(IReadOnlyDictionary<string, Value> values, string key) =>
        values.TryGetValue(key, out Value? value) && value.AsBool();

    private static Process Launch(string exe, string profile, string extension)
    {
        var info = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
        };

        foreach (string arg in new[]
                 {
                     "--user-data-dir=" + profile,
                     "--load-extension=" + extension,
                     "--disable-extensions-except=" + extension,
                     // Chrome 137+ 默认关掉 --load-extension，这个开关把它放回来（只用于冒烟）。
                     "--disable-features=DisableLoadExtensionCommandLineSwitch",
                     "--no-first-run",
                     "--no-default-browser-check",
                     "--disable-background-networking",
                     "--disable-component-update",
                     "--disable-default-apps",
                     "--disable-popup-blocking",
                     "--disable-sync",
                     "about:blank",
                 })
        {
            info.ArgumentList.Add(arg);
        }

        return Process.Start(info) ?? throw new InvalidOperationException("启动浏览器失败");
    }

    private static int StartSite(out TcpListener listener)
    {
        listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        TcpListener server = listener;
        int port = ((IPEndPoint)server.LocalEndpoint).Port;

        _ = Task.Run(async () =>
        {
            while (true)
            {
                TcpClient client;
                try
                {
                    client = await server.AcceptTcpClientAsync();
                }
                catch
                {
                    return;
                }

                _ = Task.Run(async () =>
                {
                    using (client)
                    {
                        try
                        {
                            using NetworkStream stream = client.GetStream();
                            string path = await ReadRequestAsync(stream);
                            byte[] body;
                            string contentType;
                            string extra = "";

                            if (path.StartsWith("/download.bin", StringComparison.OrdinalIgnoreCase))
                            {
                                body = new byte[1024];
                                Array.Fill(body, (byte)7);
                                contentType = "application/octet-stream";
                                extra = "Content-Disposition: attachment; filename=\"ltools-smoke.bin\"\r\n";
                            }
                            else if (path.StartsWith("/api/ping", StringComparison.OrdinalIgnoreCase))
                            {
                                body = Encoding.UTF8.GetBytes("{\"ok\":true}");
                                contentType = "application/json; charset=utf-8";
                            }
                            else
                            {
                                string page = path.Contains("other.html", StringComparison.OrdinalIgnoreCase)
                                    ? OtherHtml
                                    : path.Contains("blank.html", StringComparison.OrdinalIgnoreCase)
                                        ? BlankHtml
                                        : TestHtml;
                                body = Encoding.UTF8.GetBytes(page);
                                contentType = "text/html; charset=utf-8";
                            }

                            string head = "HTTP/1.1 200 OK\r\nContent-Type: " + contentType + "\r\n" +
                                          extra +
                                          "Content-Length: " + body.Length + "\r\nConnection: close\r\n\r\n";
                            await stream.WriteAsync(Encoding.ASCII.GetBytes(head));
                            await stream.WriteAsync(body);
                        }
                        catch
                        {
                            // 浏览器断开连接，正常。
                        }
                    }
                });
            }
        });

        return port;
    }

    private static async Task<string> ReadRequestAsync(Stream stream)
    {
        var buffer = new byte[4096];
        var text = new StringBuilder();
        while (!text.ToString().Contains("\r\n\r\n", StringComparison.Ordinal))
        {
            int n = await stream.ReadAsync(buffer);
            if (n == 0) return "";
            text.Append(Encoding.ASCII.GetString(buffer, 0, n));
            if (text.Length > 64 * 1024) break;
        }

        string first = text.ToString().Split("\r\n")[0];
        string[] parts = first.Split(' ');
        return parts.Length >= 2 ? parts[1] : "";
    }

    private static string? FindBrowser(string browser)
    {
        string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

        string[] candidates = browser switch
        {
            "edge" => new[]
            {
                Path.Combine(programFilesX86, "Microsoft", "Edge", "Application", "msedge.exe"),
                Path.Combine(programFiles, "Microsoft", "Edge", "Application", "msedge.exe"),
            },
            "brave" => new[]
            {
                Path.Combine(programFiles, "BraveSoftware", "Brave-Browser", "Application", "brave.exe"),
                Path.Combine(programFilesX86, "BraveSoftware", "Brave-Browser", "Application", "brave.exe"),
            },
            _ => new[]
            {
                Path.Combine(programFiles, "Google", "Chrome", "Application", "chrome.exe"),
                Path.Combine(programFilesX86, "Google", "Chrome", "Application", "chrome.exe"),
                Path.Combine(local, "Google", "Chrome", "Application", "chrome.exe"),
            },
        };

        return candidates.FirstOrDefault(File.Exists);
    }

    private static void CopyDirectory(string source, string target)
    {
        if (!Directory.Exists(source))
            throw new DirectoryNotFoundException("找不到随包扩展：" + source);

        Directory.CreateDirectory(target);
        foreach (string dir in Directory.GetDirectories(source, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(dir.Replace(source, target, StringComparison.OrdinalIgnoreCase));
        foreach (string file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
            File.Copy(file, file.Replace(source, target, StringComparison.OrdinalIgnoreCase), true);
    }

    private static void TryDelete(string dir)
    {
        for (int i = 0; i < 5; i++)
        {
            try
            {
                Directory.Delete(dir, recursive: true);
                return;
            }
            catch
            {
                Thread.Sleep(300);
            }
        }
    }

    private static void Check(bool condition, string what)
    {
        if (condition)
        {
            _passed++;
            Console.WriteLine("ok   " + what);
        }
        else
        {
            _failed++;
            Console.WriteLine("FAIL " + what);
        }
    }

    /// <summary>冒烟会临时写 HKCU 的 Native Messaging 项，跑完还原（没有就删）。</summary>
    private sealed class RegistryRestore
    {
        private static readonly (string Name, string Key)[] Keys =
        {
            ("chrome", @"Software\Google\Chrome\NativeMessagingHosts\" + BrowserProtocol.NativeHostName),
            ("edge", @"Software\Microsoft\Edge\NativeMessagingHosts\" + BrowserProtocol.NativeHostName),
            ("brave", @"Software\BraveSoftware\Brave-Browser\NativeMessagingHosts\" + BrowserProtocol.NativeHostName),
            ("vivaldi", @"Software\Vivaldi\NativeMessagingHosts\" + BrowserProtocol.NativeHostName),
            ("chromium", @"Software\Chromium\NativeMessagingHosts\" + BrowserProtocol.NativeHostName),
            ("firefox", @"Software\Mozilla\NativeMessagingHosts\" + BrowserProtocol.NativeHostName),
        };

        private readonly Dictionary<string, string?> _previous = new(StringComparer.OrdinalIgnoreCase);

        public RegistryRestore()
        {
            foreach ((string name, string key) in Keys)
            {
                using RegistryKey? reg = Registry.CurrentUser.OpenSubKey(key);
                _previous[name] = reg?.GetValue(null) as string;
            }
        }

        public void Apply()
        {
            foreach ((string name, string key) in Keys)
            {
                string? value = _previous.TryGetValue(name, out string? saved) ? saved : null;
                try
                {
                    if (value == null)
                    {
                        Registry.CurrentUser.DeleteSubKey(key, throwOnMissingSubKey: false);
                    }
                    else
                    {
                        using RegistryKey write = Registry.CurrentUser.CreateSubKey(key);
                        write.SetValue(null, value);
                    }
                }
                catch
                {
                    // 关掉时被别的进程占用，不影响冒烟结论。
                }
            }
        }
    }
}
