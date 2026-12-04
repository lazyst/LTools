using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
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
<head><meta charset="utf-8"><title>LTools 测试站</title></head>
<body>
  <button id="btn" data-testid="save"
          onclick="document.getElementById('out').textContent='clicked'">保存</button>
  <div id="out">idle</div>
  <input id="name" value="">
  <ul>
    <li class="row">一</li>
    <li class="row">二</li>
  </ul>
</body>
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

        var restore = new RegistryRestore();
        Process? chrome = null;
        try
        {
            var installer = new BrowserInstaller(dataRoot, appDir);
            BrowserInstallResult install = installer.Install(writeRegistry: true);
            Check(install.Warnings.Count == 0, "安装器没有警告：" + string.Join(" / ", install.Warnings));
            Check(install.Registered.Contains(browser, StringComparer.OrdinalIgnoreCase),
                "写了 Native Host 注册表项：" + string.Join(",", install.Registered));
            Check(File.Exists(Path.Combine(extensionDir, "manifest.json")), "扩展复制到数据根");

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

            RunFlow(url);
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

    private static void RunFlow(string url)
    {
        var happy = new ActionProgram { Name = "browser-smoke-happy" };

        Step status = Add(happy, "browser.status");
        status.Out["count"] = "browserCount";
        status.Out["browsers"] = "browsers";

        Step attach = Add(happy, "browser.attach");
        attach.Out["session"] = "session";
        attach.Out["browser"] = "browserName";

        Step open = Add(happy, "browser.open");
        open.In["url"] = StepArg.FromText(url);
        open.In["newTab"] = StepArg.FromBool(true);
        open.Out["tab"] = "tab";
        open.Out["url"] = "pageUrl";
        open.Out["title"] = "pageTitle";

        Step text1 = Add(happy, "browser.getText");
        text1.In["locator"] = StepArg.FromText("#out");
        text1.Out["text"] = "before";

        Step click = Add(happy, "browser.click");
        click.In["locator"] = StepArg.FromText("#btn");
        click.Out["count"] = "clickCount";

        Step text2 = Add(happy, "browser.getText");
        text2.In["locator"] = StepArg.FromText("text=clicked");
        text2.Out["text"] = "after";

        Step list = Add(happy, "browser.getText");
        list.In["locator"] = StepArg.FromText("css=.row");
        list.In["index"] = StepArg.FromNumber(2);
        list.Out["text"] = "second";

        Step script = Add(happy, "browser.script");
        script.In["code"] = StepArg.FromText("document.title");
        script.Out["result"] = "title";

        Step closeTab = Add(happy, "browser.closeTab");
        closeTab.In["tab"] = StepArg.FromVar("tab");
        closeTab.Out["closed"] = "tabClosed";

        Step close = Add(happy, "browser.close");
        close.Out["closed"] = "closed";

        ActionRunResult result = RunAction(happy);

        Check(result.Ok, "正向流程全部成功：" + result.Error);
        Check(Num(result.Variables, "browserCount") >= 1, "browser.status 至少看到一个扩展");
        Check(Text(result.Variables, "browserName").Length > 0,
            "browser.attach 带回浏览器名");
        Check(Num(result.Variables, "tab") > 0, "browser.open 带回标签页 id");
        Check(Text(result.Variables, "pageUrl").Contains("basic.html"),
            "browser.open 带回最终地址");
        Check(Text(result.Variables, "pageTitle") == "LTools 测试站",
            "browser.open 等到标题");
        Check(Text(result.Variables, "before") == "idle", "getText 读到初始文本");
        Check(Num(result.Variables, "clickCount") == 1, "click 命中 1 个元素");
        Check(Text(result.Variables, "after") == "clicked", "点击后文本变了");
        Check(Text(result.Variables, "second") == "二", "getText 的 index 取第二个");
        Check(Text(result.Variables, "title") == "LTools 测试站", "script 返回 document.title");
        Check(Bool(result.Variables, "tabClosed"), "closeTab 真的关了标签页");
        Check(Bool(result.Variables, "closed"), "close 断开了会话");

        // 二次运行：没有浏览器会话时应自动重新发现（close 断开之后），失败性质是 timeout。
        var missingFlow = new ActionProgram { Name = "browser-smoke-missing" };
        Step reopen = Add(missingFlow, "browser.open");
        reopen.In["url"] = StepArg.FromText(url);
        reopen.In["newTab"] = StepArg.FromBool(true);

        Step missing = Add(missingFlow, "browser.click");
        missing.In["locator"] = StepArg.FromText("#no-such-element");
        missing.In["timeoutMs"] = StepArg.FromNumber(400);

        ActionRunResult missingResult = RunAction(missingFlow);

        Check(missingResult.Error != null, "找不到元素时动作失败（不是悄悄成功）");
        Check(missingResult.ErrorKind == ActionErrorKind.timeout,
            "找不到元素的失败性质是 timeout（实际 " + missingResult.ErrorKind + "：" + missingResult.Error + "）");
        Check(missingResult.FailedStepLabel != null,
            "失败定位到步骤：" + missingResult.FailedStepLabel);
    }

    private static ActionRunResult RunAction(ActionProgram action) =>
        new ActionEngine().Run(action, new ActionRunOptions
        {
            MaxDuration = TimeSpan.FromMinutes(3),
        });

    private static Step Add(ActionProgram action, string unit)
    {
        var step = new Step { Unit = unit };
        action.Steps.Add(step);
        return step;
    }

    private static double Num(IReadOnlyDictionary<string, Value> vars, string key) =>
        vars.TryGetValue(key, out Value? value) ? value.AsNumber() : double.NaN;

    private static string Text(IReadOnlyDictionary<string, Value> vars, string key) =>
        vars.TryGetValue(key, out Value? value) ? value.AsText() : "";

    private static bool Bool(IReadOnlyDictionary<string, Value> vars, string key) =>
        vars.TryGetValue(key, out Value? value) && value.AsBool();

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
                            await ReadRequestAsync(stream);
                            byte[] body = Encoding.UTF8.GetBytes(TestHtml);
                            string head = "HTTP/1.1 200 OK\r\nContent-Type: text/html; charset=utf-8\r\n" +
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

    private static async Task ReadRequestAsync(Stream stream)
    {
        var buffer = new byte[4096];
        var text = new StringBuilder();
        while (!text.ToString().Contains("\r\n\r\n", StringComparison.Ordinal))
        {
            int n = await stream.ReadAsync(buffer);
            if (n == 0) return;
            text.Append(Encoding.ASCII.GetString(buffer, 0, n));
            if (text.Length > 64 * 1024) return;
        }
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
                    using RegistryKey? reg = Registry.CurrentUser.OpenSubKey(key, writable: true);
                    if (value == null)
                    {
                        reg?.DeleteValue("", throwOnMissingValue: false);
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
