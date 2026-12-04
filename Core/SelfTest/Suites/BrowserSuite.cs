using System.Diagnostics;
using System.IO.Pipes;
using System.Text.Json.Nodes;
using LTools.Core.Actions;
using LTools.Features.Browser;

namespace LTools.Core.SelfTest;

/// <summary>
/// 浏览器桥的纯逻辑回归：定位器、帧协议、发现文件、安装器、假 Host 请求 / 超时 / 断线。
/// </summary>
/// <remarks>
/// 不启动真实浏览器，也不写真实注册表；真浏览器验收在 <c>tests/BrowserSmoke</c>。
/// </remarks>
internal static class BrowserSuite
{
    public static void Register(List<SelfTestCase> cases)
    {
        cases.Add(new SelfTestCase("browser", "定位器解析", LocatorParsing));
        cases.Add(new SelfTestCase("browser", "帧协议往返与坏帧", FrameRoundTrip));
        cases.Add(new SelfTestCase("browser", "发现文件扫描", RegistryScan));
        cases.Add(new SelfTestCase("browser", "站点白名单归一化", AllowedHostsNormalize));
        cases.Add(new SelfTestCase("browser", "输入方式归一化", InputModeNormalize));
        cases.Add(new SelfTestCase("browser", "安装器复制扩展与 manifest", InstallerCopy));
        cases.Add(new SelfTestCase("browser", "假 Host：请求 / 超时 / 断线", FakeHost));
        cases.Add(new SelfTestCase("browser", "单元声明与分类顺序", UnitDeclarations));
    }

    private static void LocatorParsing()
    {
        BrowserLocator css = BrowserLocator.Parse("css=.order-row");
        Check.Equal("css", css.By, "css 前缀");
        Check.Equal(".order-row", css.Value, "css 值");
        Check.Equal(1, css.Index, "默认第 1 个");

        Check.Equal("css", BrowserLocator.Parse(".item").By, "无前缀默认 css");
        Check.Equal("xpath", BrowserLocator.Parse("xpath=//button").By, "xpath 前缀");
        Check.Equal("text", BrowserLocator.Parse("text=登录").By, "text 精确");
        Check.Equal("text~", BrowserLocator.Parse("text~=登录").By, "text 包含");
        Check.Equal("role", BrowserLocator.Parse("role=button[name=\"保存\"]").By, "role 前缀");
        Check.Equal("testid", BrowserLocator.Parse("testid=submit").By, "testid 前缀");

        BrowserLocator nth = BrowserLocator.Parse("css=.row >> nth=3");
        Check.Equal(".row", nth.Value, "nth 前面的选择器");
        Check.Equal(3, nth.Index, "nth 解析");

        Check.Equal(5, nth.WithIndex(5).Index, "参数 index 覆盖 nth");
        Check.Equal(3, nth.WithIndex(0).Index, "index 0 不覆盖 nth");

        Check.True(Throws(() => BrowserLocator.Parse("")), "空选择器报错");
        Check.True(Throws(() => BrowserLocator.Parse("css=")), "只有前缀报错");
        Check.True(Throws(() => BrowserLocator.Parse("css=.a >> nth=0")), "nth=0 报错");
        Check.True(Throws(() => BrowserLocator.Parse("css=.a >> nth=1 >> nth=2")), "重复 nth 报错");
        Check.True(Throws(() => BrowserLocator.Parse("css=" + new string('x', 5000))), "超长选择器报错");
        Check.Equal("css=.row >> nth=3", nth.ToString(), "ToString 还原");
    }

    private static void FrameRoundTrip()
    {
        var payload = new JsonObject
        {
            ["id"] = 7,
            ["method"] = "ping",
            ["params"] = new JsonObject { ["text"] = "中文 / 符号 \" \\" },
        };

        using var stream = new MemoryStream();
        BrowserFrames.WriteAsync(stream, payload, CancellationToken.None).GetAwaiter().GetResult();
        stream.Position = 0;

        JsonNode? read = BrowserFrames.ReadAsync(stream, CancellationToken.None)
            .GetAwaiter().GetResult();
        Check.Equal(7L, read?["id"]?.GetValue<long>(), "id 往返");
        Check.Equal("中文 / 符号 \" \\", read?["params"]?["text"]?.GetValue<string>(), "中文与转义");

        // 每次只吐 1 字节，验证帧正文是循环读满而不是假设一次读完。
        byte[] raw = stream.ToArray();
        using var chunked = new ChunkedStream(raw, 1);
        JsonNode? again = BrowserFrames.ReadAsync(chunked, CancellationToken.None)
            .GetAwaiter().GetResult();
        Check.Equal("ping", again?["method"]?.GetValue<string>(), "分片读取");

        // 重试循环会复用同一个参数对象：Request 必须深拷贝，否则第二次挂父节点会抛异常。
        var shared = new JsonObject { ["locator"] = "#btn" };
        JsonObject firstCall = BrowserFrames.Request(1, "element.click", shared);
        JsonObject secondCall = BrowserFrames.Request(2, "element.click", shared);
        Check.Equal("#btn", secondCall["params"]?["locator"]?.GetValue<string>(),
            "复用的参数对象能再次成帧");
        Check.True(!ReferenceEquals(firstCall["params"], secondCall["params"]),
            "两次请求的参数不是同一个节点");

        using var bad = new MemoryStream(new byte[] { 0, 0, 0, 0 });
        Check.True(Throws(() => BrowserFrames.ReadAsync(bad, CancellationToken.None)
            .GetAwaiter().GetResult()), "长度 0 的帧被拒绝");

        using var huge = new MemoryStream(BitConverter.GetBytes(BrowserFrames.MaxBytes + 1));
        Check.True(Throws(() => BrowserFrames.ReadAsync(huge, CancellationToken.None)
            .GetAwaiter().GetResult()), "超限帧被拒绝");

        // host→扩展方向只有 1 MB：超限必须在 Host 里拦住，而不是写给浏览器后把 Host 杀掉。
        using var limited = new MemoryStream();
        Check.True(Throws(() => BrowserFrames.WriteAsync(
            limited, payload, CancellationToken.None, 8).GetAwaiter().GetResult()),
            "超过 host→扩展上限的帧被拒绝");
    }

    private static void RegistryScan()
    {
        string dir = TempDir("hosts");
        try
        {
            string alive = Path.Combine(dir, Environment.ProcessId + ".json");
            File.WriteAllText(alive, new JsonObject
            {
                ["pid"] = Environment.ProcessId,
                ["pipe"] = "LTools.Browser.test.alive",
                ["token"] = "token-alive",
                ["browser"] = "chrome",
                ["profile"] = "default",
                ["version"] = "1.0.0",
                ["extension"] = "1.0.0",
                ["started"] = 1,
            }.ToJsonString());

            string dead = Path.Combine(dir, "999999.json");
            File.WriteAllText(dead, new JsonObject
            {
                ["pid"] = 999_999,
                ["pipe"] = "LTools.Browser.test.dead",
                ["token"] = "token-dead",
                ["browser"] = "edge",
                ["profile"] = "default",
                ["version"] = "1.0.0",
                ["extension"] = "1.0.0",
                ["started"] = 2,
            }.ToJsonString());

            File.WriteAllText(Path.Combine(dir, "broken.json"), "{ not json");
            File.WriteAllText(Path.Combine(dir, "empty.json"), "{}");

            // 数据根可写：伪造发现文件不能把提权客户端带到任意命名管道。
            string forged = Path.Combine(dir, "forged.json");
            File.WriteAllText(forged, new JsonObject
            {
                ["pid"] = Environment.ProcessId,
                ["pipe"] = "evil.pipe",
                ["token"] = "token-forged",
                ["browser"] = "chrome",
                ["profile"] = "default",
                ["version"] = "1.0.0",
                ["extension"] = "1.0.0",
                ["started"] = 3,
            }.ToJsonString());

            IReadOnlyList<BrowserHostInfo> hosts = BrowserHostRegistry.Scan(dir);
            Check.Equal(1, hosts.Count, "只留下活着的 host");
            Check.Equal("chrome", hosts[0].Browser, "读到浏览器名");
            Check.Equal("token-alive", hosts[0].Token, "读到 token");
            Check.True(!File.Exists(dead), "死进程的发现文件被清掉");
            Check.True(!File.Exists(forged), "伪造管道名的发现文件被清掉");

            Check.Equal("chrome", BrowserHostRegistry.Pick("chrome", dir)?.Browser, "按浏览器挑选");
            Check.Equal(0, BrowserHostRegistry.Scan(dir + "-missing").Count, "目录不存在返回空");
        }
        finally
        {
            TryDeleteDir(dir);
        }
    }

    private static void AllowedHostsNormalize()
    {
        Check.Equal("*", Settings.NormalizeAllowedHosts(""), "空 = 不限制");
        Check.Equal("*", Settings.NormalizeAllowedHosts("  \n ;\r\n"), "只有分隔符 = 不限制");
        Check.Equal("*", Settings.NormalizeAllowedHosts("example.com\n*"), "有一项 * 就整体不限制");
        Check.Equal("Example.com\n*.foo.com",
            Settings.NormalizeAllowedHosts(" Example.com,*.foo.com \n example.com "),
            "去空白 / 去重 / 保留大小写");
        Check.Equal("file:", Settings.NormalizeAllowedHosts("file:"), "file: 单独一项");
    }

    private static bool HasPermission(JsonNode? manifest, string permission) =>
        manifest?["permissions"] is JsonArray array &&
        array.Any(item => item?.GetValue<string>() == permission);

    private static void InputModeNormalize()
    {
        Check.Equal("auto", Settings.NormalizeInputMode(""), "空 = auto");
        Check.Equal("auto", Settings.NormalizeInputMode(null), "null = auto");
        Check.Equal("auto", Settings.NormalizeInputMode("bogus"), "未知值 = auto");
        Check.Equal("synthetic", Settings.NormalizeInputMode(" SYNTHETIC "), "大小写 / 空白归一");
        Check.Equal("cdp", Settings.NormalizeInputMode("cdp"), "cdp 原样");
    }

    private static void InstallerCopy()
    {
        string root = TempDir("install");
        string dataRoot = Path.Combine(root, "data");
        string appDir = Path.Combine(root, "app");
        Directory.CreateDirectory(appDir);
        Directory.CreateDirectory(Path.Combine(appDir, BrowserProtocol.ExtensionFolder));
        File.WriteAllText(Path.Combine(appDir, BrowserProtocol.ExtensionFolder, "manifest.json"),
            "{\"version\":\"1.0.0\",\"permissions\":[\"debugger\",\"identity.email\"]}");
        File.WriteAllText(Path.Combine(appDir, BrowserProtocol.ExtensionFolder, "background.js"), "//");
        File.WriteAllText(Path.Combine(appDir, "LTools.BrowserHost.exe"), "");

        try
        {
            var installer = new BrowserInstaller(dataRoot, appDir);
            // Status 只认本数据根的注册；仍比较前后数量，确保 Install(writeRegistry:false) 真没写。
            int registeredBefore = installer.Status().Registered.Count;
            BrowserInstallResult result = installer.Install(writeRegistry: false);

            Check.True(File.Exists(Path.Combine(result.ExtensionDir, "manifest.json")), "扩展被复制");
            Check.True(File.Exists(Path.Combine(result.ExtensionDir, "background.js")), "扩展资源被复制");
            Check.Equal(Path.Combine(appDir, "LTools.BrowserHost.exe"), result.HostExe, "Host 路径");

            string manifest = Path.Combine(result.NativeHostDir, "chrome.json");
            Check.True(File.Exists(manifest), "写了 Chrome Native Host manifest");

            JsonNode? node = JsonNode.Parse(File.ReadAllText(manifest));
            Check.Equal(BrowserProtocol.NativeHostName, node?["name"]?.GetValue<string>(), "host 名");
            Check.Equal(result.HostExe, node?["path"]?.GetValue<string>(), "manifest 指向 Host");
            Check.Equal("chrome-extension://" + BrowserProtocol.ExtensionId + "/",
                node?["allowed_origins"]?[0]?.GetValue<string>(), "allowed_origins 固定扩展 ID");

            string firefoxManifest = Path.Combine(result.NativeHostDir, "firefox.json");
            Check.True(File.Exists(firefoxManifest), "写了 Firefox Native Host manifest");
            JsonNode? firefox = JsonNode.Parse(File.ReadAllText(firefoxManifest));
            Check.Equal(BrowserProtocol.FirefoxExtensionId,
                firefox?["allowed_extensions"]?[0]?.GetValue<string>(), "Firefox allowed_extensions");
            Check.True(firefox?["allowed_origins"] == null, "Firefox manifest 不带 allowed_origins");

            string firefoxExtension = Path.Combine(dataRoot, "browser", "extension-firefox", "manifest.json");
            Check.True(File.Exists(firefoxExtension), "写了 Firefox 扩展副本");
            JsonNode? gecko = JsonNode.Parse(File.ReadAllText(firefoxExtension));
            Check.Equal("background.js",
                gecko?["background"]?["scripts"]?[0]?.GetValue<string>(), "Firefox 用 background.scripts");
            Check.Equal(BrowserProtocol.FirefoxExtensionId,
                gecko?["browser_specific_settings"]?["gecko"]?["id"]?.GetValue<string>(), "Firefox 扩展 ID");
            Check.True(gecko?["key"] == null, "Firefox manifest 去掉了 Chrome key");
            Check.True(!HasPermission(gecko, "debugger"), "Firefox manifest 去掉了 debugger");
            Check.True(!HasPermission(gecko, "identity.email"), "Firefox manifest 去掉了 identity.email");

            JsonNode? chromeCopy = JsonNode.Parse(
                File.ReadAllText(Path.Combine(result.ExtensionDir, "manifest.json")));
            Check.True(HasPermission(chromeCopy, "debugger"), "Chrome 扩展带 debugger 权限");

            string hostConfig = Path.Combine(appDir, BrowserProtocol.HostConfigFile);
            Check.True(File.Exists(hostConfig), "写了 browser-host.json");
            Check.Equal(Path.GetFullPath(dataRoot),
                JsonNode.Parse(File.ReadAllText(hostConfig))?["dataRoot"]?.GetValue<string>(),
                "dataRoot 写对");

            BrowserInstallStatus status = installer.Status();
            Check.True(status.ExtensionInstalled, "安装后状态为已安装");
            Check.Equal("1.0.0", status.ExtensionVersion, "读到扩展 manifest 版本");
            Check.Equal(registeredBefore, status.Registered.Count, "测试不写注册表（前后数量不变）");

            // 自测绝不能动真实注册表：只清临时数据根，注册表留给真实安装 / 卸载。
            installer.Uninstall(deleteExtension: true, deleteRegistry: false);
            Check.False(Directory.Exists(result.ExtensionDir), "卸载删掉了扩展副本");
            Check.False(installer.Status().ExtensionInstalled, "卸载后状态为未安装");
        }
        finally
        {
            TryDeleteDir(root);
        }
    }

    private static void FakeHost()
    {
        string pipe = BrowserProtocol.PipePrefix + ".test." + Guid.NewGuid().ToString("N")[..8];
        string token = "token-" + Guid.NewGuid().ToString("N")[..8];
        var server = new NamedPipeServerStream(pipe, PipeDirection.InOut, 1,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous);

        var hostThread = new Thread(() => RunFakeHost(server, token))
        {
            IsBackground = true,
            Name = "browser-fake-host",
        };
        hostThread.Start();

        var info = new BrowserHostInfo(Environment.ProcessId, pipe, token,
            "chrome", "default", "1.0.0", "1.0.0", 1);

        BrowserBridge? bridge = null;
        try
        {
            bridge = BrowserBridge.Connect(info, 3000);
            JsonNode? pong = bridge.Call("ping", new JsonObject(), 1000, CancellationToken.None);
            Check.Equal(true, pong?["pong"]?.GetValue<bool>(), "假 Host 回 pong");
            Check.Equal("ping", pong?["method"]?.GetValue<string>(), "方法原样带回");

            bool timedOut = false;
            try
            {
                bridge.Call("slow", new JsonObject(), 120, CancellationToken.None);
            }
            catch (BrowserException ex)
            {
                timedOut = ex.Code == "timeout";
            }

            Check.True(timedOut, "慢命令超时");

            JsonNode? after = bridge.Call("ping", new JsonObject(), 1000, CancellationToken.None);
            Check.Equal(true, after?["pong"]?.GetValue<bool>(), "超时后还能继续用");

            server.Dispose();
            Thread.Sleep(120);
            Check.False(bridge.IsAlive, "Host 断开后 bridge 不再可用");
            Check.True(Throws(() => bridge.Call("ping", new JsonObject(), 300, CancellationToken.None)),
                "断开后调用报错");
        }
        finally
        {
            bridge?.Dispose();
            try { server.Dispose(); } catch { /* 已释放 */ }
        }
    }

    private static void RunFakeHost(NamedPipeServerStream server, string token)
    {
        try
        {
            server.WaitForConnection();

            JsonNode? auth = BrowserFrames.ReadAsync(server, CancellationToken.None)
                .GetAwaiter().GetResult();
            long authId = auth?["id"]?.GetValue<long>() ?? 0;
            Check.Equal(token, auth?["params"]?["token"]?.GetValue<string>(), "假 Host 收到 token");

            BrowserFrames.WriteAsync(server, new JsonObject
            {
                ["id"] = authId,
                ["ok"] = true,
                ["result"] = new JsonObject(),
            }, CancellationToken.None).GetAwaiter().GetResult();

            while (true)
            {
                JsonNode? command = BrowserFrames.ReadAsync(server, CancellationToken.None)
                    .GetAwaiter().GetResult();
                if (command == null) return;

                string method = command["method"]?.GetValue<string>() ?? "";
                long id = command["id"]?.GetValue<long>() ?? 0;
                if (method == "slow") continue;

                BrowserFrames.WriteAsync(server, new JsonObject
                {
                    ["id"] = id,
                    ["ok"] = true,
                    ["result"] = new JsonObject
                    {
                        ["pong"] = true,
                        ["method"] = method,
                    },
                }, CancellationToken.None).GetAwaiter().GetResult();
            }
        }
        catch
        {
            // 测试结束时管道被关，正常。
        }
    }

    private static void UnitDeclarations()
    {
        foreach (string key in new[]
                 {
                     "browser.status", "browser.attach", "browser.open", "browser.click",
                     "browser.getText", "browser.script", "browser.closeTab", "browser.close",
                     "browser.type", "browser.press", "browser.hover", "browser.select",
                     "browser.check", "browser.focus", "browser.scroll", "browser.wait",
                     "browser.getValue", "browser.getAttribute", "browser.getCount", "browser.getHtml",
                     "browser.listTabs", "browser.activateTab", "browser.reload", "browser.back",
                     "browser.newWindow",
                     "browser.screenshot", "browser.upload", "browser.download",
                     "browser.getCookies", "browser.setCookie", "browser.deleteCookies",
                     "browser.pick", "browser.extractList", "browser.fillForm",
                     "browser.waitResponse",
                 })
        {
            Check.True(StepRegistry.Default.Get(key) != null, "注册了 " + key);
        }

        Check.Equal(0, StepRegistry.Default.Get("browser.status")!.Spec.Inputs.Count,
            "浏览器状态不需要输入");
        Check.True(StepRegistry.Default.Get("browser.click")!.Spec.Inputs
            .Any(input => input.Key == "locator" && input.Required), "点击要求 locator");
        Check.True(StepRegistry.Default.Get("browser.wait")!.Spec.Inputs
            .Any(input => input.Key == "condition" && input.Options?.Count == 6), "等待有六种条件");
        Check.True(StepRegistry.Default.Get("browser.getHtml")!.Spec.Inputs
            .Any(input => input.Key == "html") == false, "读取 HTML 没有名为 html 的输入");

        Check.True(UnitCategories.Rank("浏览器") > UnitCategories.Rank("网络"),
            "浏览器分类排在网络后面");
        Check.True(UnitCategories.Rank("浏览器") < UnitCategories.Rank("窗口与程序"),
            "浏览器分类排在窗口与程序前面");
    }

    private sealed class ChunkedStream : Stream
    {
        private readonly byte[] _data;
        private readonly int _chunk;
        private int _offset;

        public ChunkedStream(byte[] data, int chunk)
        {
            _data = data;
            _chunk = Math.Max(1, chunk);
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => _data.Length;

        public override long Position
        {
            get => _offset;
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_offset >= _data.Length) return 0;
            int n = Math.Min(Math.Min(_chunk, count), _data.Length - _offset);
            Array.Copy(_data, _offset, buffer, offset, n);
            _offset += n;
            return n;
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private static string TempDir(string name)
    {
        string dir = Path.Combine(Path.GetTempPath(),
            "ltools-browser-" + name + "-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void TryDeleteDir(string dir)
    {
        try { Directory.Delete(dir, recursive: true); } catch { /* 测试临时目录 */ }
    }

    private static bool Throws(Action action)
    {
        try
        {
            action();
            return false;
        }
        catch
        {
            return true;
        }
    }
}
