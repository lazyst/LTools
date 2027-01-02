using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Pipes;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using LTools.Config;
using LTools.Core.Actions;
using LTools.Core.Link;
using LTools.Features;
using LTools.Features.Browser;
using LTools.Features.Units.Browser;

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
        cases.Add(new SelfTestCase("browser", "「打开网页」前台 / 后台三态", OpenMode));
        cases.Add(new SelfTestCase("browser", "显式标签页与跟随新标签页", ExplicitTabAndFollow));
        cases.Add(new SelfTestCase("browser", "安装器复制扩展与 manifest", InstallerCopy));
        cases.Add(new SelfTestCase("browser", "宿主副本按版本落盘与 manifest 指向", HostDeploymentPaths));
        cases.Add(new SelfTestCase("browser", "宿主副本同版本不重拷、升级换新清旧", HostUpgrade));
        cases.Add(new SelfTestCase("browser", "旧宿主目录被占用时清理跳过", HostCleanupLocked));
        cases.Add(new SelfTestCase("browser", "后台刷新与安装共用部署锁排队", HostDeployLockSerializes));
        cases.Add(new SelfTestCase("browser", "宿主 exe 版本与主程序一致", HostVersionMatchesApp));
        cases.Add(new SelfTestCase("browser", "扩展版本三处一致", ExtensionVersionsMatch));
        cases.Add(new SelfTestCase("browser", "假 Host：请求 / 超时 / 断线", FakeHost));
        cases.Add(new SelfTestCase("browser", "单元声明与分类顺序", UnitDeclarations));
        cases.Add(new SelfTestCase("browser", "表单失败文案列出字段键", FillFailureFormat));
        cases.Add(new SelfTestCase("browser", "拾取器：定位器参数契约", PickerContract));
        cases.Add(new SelfTestCase("browser", "拾取器：跨进程消息往返", PickProtocol));
        cases.Add(new SelfTestCase("browser", "拾取器：执行器开始 / 取消 / 超时", PickExecutor));
        cases.Add(new SelfTestCase("browser", "拾取器：自动跳转偏好默认与落盘往返", PickAutoJumpPreference));
        cases.Add(new SelfTestCase("browser", "拾取器：自动跳转开关状态与结束决策", PickAutoJumpState));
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
        Check.Equal("label", BrowserLocator.Parse("label=用户名").By, "label 前缀");
        Check.Equal("用户名", BrowserLocator.Parse("label=用户名").Value, "label 值");
        Check.Equal("placeholder", BrowserLocator.Parse("placeholder=请输入手机号").By, "placeholder 前缀");
        Check.Equal("请输入手机号", BrowserLocator.Parse("placeholder=请输入手机号").Value, "placeholder 值");
        Check.Equal("role", BrowserLocator.Parse("role=button[name~=\"保存\"]").By, "role name~ 前缀");
        Check.Equal("button[name~=\"保存\"]", BrowserLocator.Parse("role=button[name~=\"保存\"]").Value,
            "role name~ 写法原样传给扩展（精确语义不变）");

        BrowserLocator nth = BrowserLocator.Parse("css=.row >> nth=3");
        Check.Equal(".row", nth.Value, "nth 前面的选择器");
        Check.Equal(3, nth.Index, "nth 解析");
        Check.True(nth.ExplicitIndex, "写了 nth 就是显式索引");
        Check.False(BrowserLocator.Parse("css=.row").ExplicitIndex, "没写 nth 不是显式索引");
        BrowserLocator nthOne = BrowserLocator.Parse("css=.row >> nth=1");
        Check.True(nthOne.ExplicitIndex && nthOne.Index == 1, "nth=1 也保留显式语义");
        Check.Equal("css=.row >> nth=1", nthOne.ToString(), "显式 nth=1 不丢");

        Check.Equal(5, nth.WithIndex(5).Index, "参数 index 覆盖 nth");
        Check.Equal(3, nth.WithIndex(0).Index, "index 0 不覆盖 nth");
        Check.True(nth.WithIndex(1).ExplicitIndex, "显式 index=1 也精确取第一个");
        Check.Equal("css=.row >> nth=1", nth.WithIndex(1).ToString(), "index=1 序列化成显式 nth");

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

    /// <summary>
    /// 「打开网页」的 active 三态：foreground / background 说了算，其余（空、auto、拼错）跟随设置。
    /// 断言里临时改 <see cref="AppState.Browser"/>，测完还原，不落盘。
    /// </summary>
    private static void OpenMode()
    {
        bool saved = AppState.Browser.OpenInBackground;
        try
        {
            AppState.Browser.OpenInBackground = false;
            Check.False(BrowserUnitHelpers.OpenInBackground(""), "留空 = 跟随设置（关）");
            Check.False(BrowserUnitHelpers.OpenInBackground("auto"), "auto = 跟随设置（关）");
            Check.False(BrowserUnitHelpers.OpenInBackground("foreground"), "foreground = 前台");
            Check.True(BrowserUnitHelpers.OpenInBackground("background"), "background = 后台");

            AppState.Browser.OpenInBackground = true;
            Check.True(BrowserUnitHelpers.OpenInBackground(""), "留空 = 跟随设置（开）");
            Check.True(BrowserUnitHelpers.OpenInBackground("auto"), "auto = 跟随设置（开）");
            Check.False(BrowserUnitHelpers.OpenInBackground("foreground"), "设置开着也能单步强制前台");
            Check.True(BrowserUnitHelpers.OpenInBackground(" BACKGROUND "), "大小写 / 空白容错");
            Check.True(BrowserUnitHelpers.OpenInBackground("bogus"), "拼错的值按跟随设置");
        }
        finally
        {
            AppState.Browser.OpenInBackground = saved;
        }

        InputSpec? active = StepRegistry.Default.Get("browser")!.Spec.Inputs
            .FirstOrDefault(input => input.Key == "active");
        Check.True(active is { Options.Count: 3 }, "「打开网页」有前台 / 后台三态参数");
        Check.Equal("auto", active!.Default?.AsText(), "默认跟随设置");
        Check.False(new Config.BrowserConfig().OpenInBackground, "默认不后台（不改现有动作行为）");

        Check.True(BrowserUnitHelpers.SupportsBackgroundOpen("1.6.2"), "扩展 1.6.2 起支持后台打开");
        Check.True(BrowserUnitHelpers.SupportsBackgroundOpen(" 1.7.0 "), "更新的扩展也支持");
        Check.False(BrowserUnitHelpers.SupportsBackgroundOpen("1.6.1"), "1.6.1 不支持（它不记当前标签）");
        Check.False(BrowserUnitHelpers.SupportsBackgroundOpen(""), "版本未知按不支持");
        Check.False(BrowserUnitHelpers.SupportsBackgroundOpen("abc"), "解析不了按不支持");

        Check.True(BrowserUnitHelpers.SupportsElementV17("1.7.0"), "扩展 1.7.0 起支持新元素协议");
        Check.True(BrowserUnitHelpers.SupportsElementV17(" 1.8.1 "), "更新的扩展也支持");
        Check.False(BrowserUnitHelpers.SupportsElementV17("1.6.3"), "旧扩展不认新定位器 / 可见优先 / 多候选");
        Check.False(BrowserUnitHelpers.SupportsElementV17(""), "版本未知按不支持");
        string oldMessage = BrowserUnitHelpers.ElementExtensionMessage("1.6.3", "拾取网页元素");
        Check.True(oldMessage.Contains("1.7.0", StringComparison.Ordinal) &&
                   oldMessage.Contains("重新加载", StringComparison.Ordinal),
            "旧扩展提示要写明 1.7.0 与重新加载：" + oldMessage);
    }

    /// <summary>显式 tab 覆盖到哪些单元；「跟随新标签页」的默认值与版本闸。</summary>
    private static void ExplicitTabAndFollow()
    {
        UnitSpec browserSpec = StepRegistry.Default.Get("browser").Spec;
        foreach (string op in new[]
                 {
                     "click", "press", "script", "type",
                     "getText", "screenshot", "upload", "download",
                     "extractList", "fillForm", "pick", "wait",
                     "getHtml", "getCount", "select", "check",
                 })
        {
            OperationSpec operation = browserSpec.Operation(op)
                ?? throw new InvalidOperationException("browser#" + op);
            Check.True(operation.Inputs.Contains("tab"), "browser#" + op + " 能显式指定标签页");
        }
        foreach (string op in new[] { "status", "attach", "close", "listTabs" })
        {
            OperationSpec operation = browserSpec.Operation(op)!;
            Check.False(operation.Inputs.Contains("tab"), "browser#" + op + " 不暴露标签页参数");
        }

        foreach (string op in new[] { "click", "press", "script" })
        {
            OperationSpec operation = browserSpec.Operation(op)!;
            Check.True(operation.Inputs.Contains("follow"), "browser#" + op + " 有「跟随新标签页」");
        }
        InputSpec? followInput = browserSpec.Inputs.FirstOrDefault(input => input.Key == "follow");
        Check.True(followInput != null && followInput.Default?.AsBool() == false, "跟随默认不跟随");

        Check.True(BrowserUnitHelpers.SupportsFollowNewTab("1.6.3"), "扩展 1.6.3 起支持跟随");
        Check.False(BrowserUnitHelpers.SupportsFollowNewTab("1.6.2"), "1.6.2 不支持跟随（会抢走标签）");
        Check.False(BrowserUnitHelpers.SupportsFollowNewTab(""), "版本未知按不支持");
    }

    private static void InstallerCopy()
    {
        string root = TempDir("install");
        string dataRoot = Path.Combine(root, "data");
        string appDir = Path.Combine(root, "app");
        string hostRoot = Path.Combine(root, "local", "LTools", "browser-host");
        MakeFakeApp(appDir);

        try
        {
            var installer = new BrowserInstaller(dataRoot, appDir, hostRoot);
            string expectedVersion = BrowserHostDeployer.ResolveVersion(
                Path.Combine(appDir, BrowserHostDeployer.HostExeName));
            string expectedHost = Path.Combine(hostRoot, expectedVersion,
                BrowserHostDeployer.HostExeName);

            // Status 只认本数据根的注册；仍比较前后数量，确保 Install(writeRegistry:false) 真没写。
            int registeredBefore = installer.Status().Registered.Count;
            BrowserInstallResult result = installer.Install(writeRegistry: false);

            Check.True(File.Exists(Path.Combine(result.ExtensionDir, "manifest.json")), "扩展被复制");
            Check.True(File.Exists(Path.Combine(result.ExtensionDir, "background.js")), "扩展资源被复制");
            Check.Equal(expectedHost, result.HostExe, "Host 路径指向外置版本副本");
            Check.True(File.Exists(expectedHost), "宿主副本被复制");
            Check.True(!DevicePath(result.HostExe).StartsWith(DevicePath(appDir) + Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase), "宿主副本不在安装目录内");

            string manifest = Path.Combine(result.NativeHostDir, "chrome.json");
            Check.True(File.Exists(manifest), "写了 Chrome Native Host manifest");

            JsonNode? node = JsonNode.Parse(File.ReadAllText(manifest));
            Check.Equal(BrowserProtocol.NativeHostName, node?["name"]?.GetValue<string>(), "host 名");
            Check.Equal(result.HostExe, node?["path"]?.GetValue<string>(), "manifest 指向副本 Host");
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

            string hostConfig = Path.Combine(Path.GetDirectoryName(result.HostExe)!,
                BrowserProtocol.HostConfigFile);
            Check.True(File.Exists(hostConfig), "副本同目录写了 browser-host.json");
            Check.False(File.Exists(Path.Combine(appDir, BrowserProtocol.HostConfigFile)),
                "安装目录不再写 browser-host.json");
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
            Check.False(File.Exists(expectedHost), "卸载尽力删掉了宿主副本");
            Check.False(installer.Status().ExtensionInstalled, "卸载后状态为未安装");
        }
        finally
        {
            TryDeleteDir(root);
        }
    }

    private static void HostDeploymentPaths()
    {
        string root = TempDir("host-paths");
        string dataRoot = Path.Combine(root, "data");
        string appDir = Path.Combine(root, "app");
        string hostRoot = Path.Combine(root, "local", "LTools", "browser-host");
        MakeFakeApp(appDir, selfContained: true);
        File.WriteAllText(Path.Combine(appDir, "Fake.Runtime.dll"), "runtime");
        File.WriteAllText(Path.Combine(appDir, "fake.native.dll"), "native");

        try
        {
            string expectedBase = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "LTools", "browser-host");
            Check.Equal(Path.GetFullPath(expectedBase),
                Path.GetFullPath(BrowserHostDeployer.DefaultHostRoot), "默认副本根在 LOCALAPPDATA 下");

            var installer = new BrowserInstaller(dataRoot, appDir, hostRoot, "3.1.4");
            Check.Equal("3.1.4", installer.HostVersion, "HostVersion 按宿主版本");

            // 没装过（没有 manifest）时启动刷新什么都不做，不提前复制几十 MB。
            BrowserHostRefreshResult nothing = installer.EnsureHost();
            Check.False(nothing.Copied, "没装过浏览器桥不复制");
            Check.False(Directory.Exists(hostRoot), "没装过浏览器桥不建副本根目录");

            BrowserInstallResult result = installer.Install(writeRegistry: false);
            string versionDir = Path.Combine(hostRoot, "3.1.4");
            string expectedExe = Path.Combine(versionDir, BrowserHostDeployer.HostExeName);
            Check.Equal(expectedExe, result.HostExe, "副本目标路径按版本");
            Check.True(File.Exists(expectedExe), "副本 exe 存在");
            Check.True(File.Exists(Path.Combine(versionDir, "LTools.BrowserHost.dll")), "宿主 dll 一并复制");
            Check.True(File.Exists(Path.Combine(versionDir, "LTools.BrowserHost.deps.json")), "宿主 deps 一并复制");
            Check.True(File.Exists(Path.Combine(versionDir, "LTools.BrowserHost.runtimeconfig.json")),
                "宿主 runtimeconfig 一并复制");
            Check.True(File.Exists(Path.Combine(versionDir, "Fake.Runtime.dll")), "自包含运行时资产被复制");
            Check.True(File.Exists(Path.Combine(versionDir, "fake.native.dll")), "自包含 native 资产被复制");
            Check.False(File.Exists(Path.Combine(appDir, "browser-host.json")),
                "安装目录没有 browser-host.json");

            foreach (string browser in new[] { "chrome", "edge", "brave", "vivaldi", "chromium", "firefox" })
            {
                string manifest = Path.Combine(dataRoot, "browser", "native-host", browser + ".json");
                JsonNode? node = JsonNode.Parse(File.ReadAllText(manifest));
                Check.Equal(expectedExe, node?["path"]?.GetValue<string>(),
                    browser + " manifest 指向副本");
            }
        }
        finally
        {
            TryDeleteDir(root);
        }
    }

    private static void HostUpgrade()
    {
        string root = TempDir("host-upgrade");
        string dataRoot = Path.Combine(root, "data");
        string appDir = Path.Combine(root, "app");
        string hostRoot = Path.Combine(root, "local", "LTools", "browser-host");
        MakeFakeApp(appDir);
        File.WriteAllText(Path.Combine(appDir, "LTools.BrowserHost.dll"), "v1");

        try
        {
            var v1 = new BrowserInstaller(dataRoot, appDir, hostRoot, "1.0.0");
            BrowserInstallResult first = v1.Install(writeRegistry: false);
            string v1Dir = Path.Combine(hostRoot, "1.0.0");
            string v1Exe = Path.Combine(v1Dir, BrowserHostDeployer.HostExeName);
            Check.Equal(v1Exe, first.HostExe, "首次装到 1.0.0");
            Check.Equal("v1",
                File.ReadAllText(Path.Combine(v1Dir, "LTools.BrowserHost.dll")), "首次副本内容对");

            // 同版本：不重复拷贝；旧 manifest 若还指向安装目录则覆盖为副本路径。
            File.WriteAllText(Path.Combine(v1Dir, "marker.txt"), "keep");
            File.WriteAllText(Path.Combine(appDir, "LTools.BrowserHost.dll"), "v1-source-changed");
            string manifest = Path.Combine(dataRoot, "browser", "native-host", "chrome.json");
            JsonNode oldManifest = JsonNode.Parse(File.ReadAllText(manifest))!;
            oldManifest["path"] = Path.Combine(appDir, BrowserHostDeployer.HostExeName);
            File.WriteAllText(manifest, oldManifest.ToJsonString());

            BrowserHostRefreshResult same = v1.EnsureHost();
            Check.False(same.Copied, "版本相同不重复拷贝");
            Check.True(same.ManifestsUpdated, "旧 manifest 被覆盖为副本路径");
            Check.True(File.Exists(Path.Combine(v1Dir, "marker.txt")), "同版本已有副本未被覆盖");
            Check.Equal("v1",
                File.ReadAllText(Path.Combine(v1Dir, "LTools.BrowserHost.dll")), "同版本不拷贝新源文件");
            Check.Equal(v1Exe,
                JsonNode.Parse(File.ReadAllText(manifest))?["path"]?.GetValue<string>(),
                "manifest 指向副本");

            // 升级：安装目录换成新版本宿主 -> 刷新副本、manifest 指向新版本、旧目录清掉。
            File.WriteAllText(Path.Combine(appDir, "LTools.BrowserHost.dll"), "v2");
            var v2 = new BrowserInstaller(dataRoot, appDir, hostRoot, "2.0.0");
            BrowserHostRefreshResult upgraded = v2.EnsureHost();
            string v2Dir = Path.Combine(hostRoot, "2.0.0");
            string v2Exe = Path.Combine(v2Dir, BrowserHostDeployer.HostExeName);
            Check.True(upgraded.Copied, "升级后复制新版本副本");
            Check.Equal("2.0.0", upgraded.Version, "刷新后版本为 2.0.0");
            Check.Equal(v2Exe, upgraded.HostExe, "刷新后指向 2.0.0 副本");
            Check.Equal("v2",
                File.ReadAllText(Path.Combine(v2Dir, "LTools.BrowserHost.dll")), "新副本内容对");
            Check.True(File.Exists(Path.Combine(v2Dir, BrowserProtocol.HostConfigFile)),
                "新副本目录有 browser-host.json");
            Check.Equal(Path.GetFullPath(dataRoot),
                JsonNode.Parse(File.ReadAllText(Path.Combine(v2Dir, BrowserProtocol.HostConfigFile)))
                    ?["dataRoot"]?.GetValue<string>(), "新副本 dataRoot 写对");
            Check.Equal(v2Exe,
                JsonNode.Parse(File.ReadAllText(manifest))?["path"]?.GetValue<string>(),
                "manifest 覆盖指向 2.0.0 副本");
            Check.False(Directory.Exists(v1Dir), "升级后旧版本目录被清理");
        }
        finally
        {
            TryDeleteDir(root);
        }
    }

    private static void HostCleanupLocked()
    {
        string root = TempDir("host-locked");
        string dataRoot = Path.Combine(root, "data");
        string appDir = Path.Combine(root, "app");
        string hostRoot = Path.Combine(root, "local", "LTools", "browser-host");
        MakeFakeApp(appDir);

        try
        {
            var installer = new BrowserInstaller(dataRoot, appDir, hostRoot, "1.0.0");
            installer.Install(writeRegistry: false);

            string oldDir = Path.Combine(hostRoot, "0.9.0");
            Directory.CreateDirectory(oldDir);
            string lockedFile = Path.Combine(oldDir, "locked.bin");
            File.WriteAllText(lockedFile, "locked");

            using (var hold = new FileStream(lockedFile, FileMode.Open,
                       FileAccess.ReadWrite, FileShare.Read))
            {
                BrowserHostRefreshResult blocked = installer.EnsureHost();
                Check.True(Directory.Exists(oldDir), "旧版本目录被占用时保留");
                Check.Equal(0, blocked.Warnings.Count, "清理失败不报错不产生警告");
            }

            BrowserHostRefreshResult next = installer.EnsureHost();
            Check.False(Directory.Exists(oldDir), "占用解除后下次刷新清掉旧版本");
            Check.Equal(0, next.Warnings.Count, "下次清理正常");
        }
        finally
        {
            TryDeleteDir(root);
        }
    }

    private static void HostDeployLockSerializes()
    {
        string root = TempDir("host-lock-serial");
        string dataRoot = Path.Combine(root, "data");
        string appDir = Path.Combine(root, "app");
        string hostRoot = Path.Combine(root, "local", "LTools", "browser-host");
        MakeFakeApp(appDir);

        try
        {
            var v1 = new BrowserInstaller(dataRoot, appDir, hostRoot, "1.0.0");
            v1.Install(writeRegistry: false);
            string manifest = Path.Combine(dataRoot, "browser", "native-host", "chrome.json");
            string v1Exe = Path.Combine(hostRoot, "1.0.0", BrowserHostDeployer.HostExeName);
            string v2Exe = Path.Combine(hostRoot, "2.0.0", BrowserHostDeployer.HostExeName);

            var v2 = new BrowserInstaller(dataRoot, appDir, hostRoot, "2.0.0");
            using (var hold = new FileStream(v2.HostDeployLockPath, FileMode.OpenOrCreate,
                       FileAccess.ReadWrite, FileShare.None))
            {
                Task<BrowserHostRefreshResult> task = Task.Run(() => v2.EnsureHost());
                Thread.Sleep(250);
                Check.False(task.IsCompleted, "部署锁被占用时刷新在等锁");
                Check.Equal(v1Exe,
                    JsonNode.Parse(File.ReadAllText(manifest))?["path"]?.GetValue<string>(),
                    "等锁期间不写 manifest");
                Check.False(File.Exists(v2Exe), "等锁期间不复制新副本");

                hold.Dispose();
                Check.True(task.Wait(5000), "锁释放后刷新完成");
                Check.Equal(v2Exe,
                    JsonNode.Parse(File.ReadAllText(manifest))?["path"]?.GetValue<string>(),
                    "取得锁后 manifest 指向 2.0.0 副本");
            }

            Check.False(Directory.Exists(Path.Combine(hostRoot, "1.0.0")), "取得锁后清掉旧版本");
        }
        finally
        {
            TryDeleteDir(root);
        }
    }

    private static void HostVersionMatchesApp()
    {
        string hostExe = Path.Combine(AppPaths.AppDirectory, BrowserHostDeployer.HostExeName);
        Check.True(File.Exists(hostExe), "随包有 LTools.BrowserHost.exe");
        if (!File.Exists(hostExe)) return;

        string appVersion = typeof(BrowserInstaller).Assembly.GetName().Version?.ToString(3) ?? "";
        string hostVersion = BrowserHostDeployer.ReadHostVersion(hostExe);
        Check.Equal(appVersion, hostVersion, "宿主 exe 版本与主程序同口径");
    }

    private static void MakeFakeApp(string appDir, bool selfContained = false)
    {
        Directory.CreateDirectory(appDir);
        Directory.CreateDirectory(Path.Combine(appDir, BrowserProtocol.ExtensionFolder));
        File.WriteAllText(Path.Combine(appDir, BrowserProtocol.ExtensionFolder, "manifest.json"),
            "{\"version\":\"1.0.0\",\"permissions\":[\"debugger\",\"identity.email\"]}");
        File.WriteAllText(Path.Combine(appDir, BrowserProtocol.ExtensionFolder, "background.js"), "//");
        File.WriteAllText(Path.Combine(appDir, BrowserHostDeployer.HostExeName), "");
        File.WriteAllText(Path.Combine(appDir, "LTools.BrowserHost.dll"), "v1");

        string runtimeConfig = selfContained
            ? "{\"runtimeOptions\":{\"includedFrameworks\":[{\"name\":\"Microsoft.NETCore.App\",\"version\":\"10.0.0\"}]}}"
            : "{\"runtimeOptions\":{}}";
        File.WriteAllText(Path.Combine(appDir, "LTools.BrowserHost.runtimeconfig.json"), runtimeConfig);
        File.WriteAllText(Path.Combine(appDir, "LTools.BrowserHost.deps.json"),
            "{\"targets\":{\".NETCoreApp,Version=v10.0/win-x64\":{" +
            "\"LTools.BrowserHost/1.0.0\":{\"runtime\":{\"LTools.BrowserHost.dll\":{}}}," +
            "\"runtimepack.Test/1.0.0\":{\"runtime\":{\"Fake.Runtime.dll\":{}}," +
            "\"native\":{\"fake.native.dll\":{}}}}}}");
    }

    private static string DevicePath(string path) => Path.GetFullPath(path).TrimEnd(
        Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    /// <summary>
    /// 扩展版本在三个地方各写一份：随包的 <c>manifest.json</c>、<c>background.js</c> 的 <c>VERSION</c>，
    /// 以及 LTools 侧的 <see cref="BrowserProtocol.ExtensionVersion"/>。只改一处会让设置页的
    /// 「重新加载 / 安装」提示失真，所以每次都断言三者一致（读的是 exe 旁边构建出来的副本）。
    /// </summary>
    private static void ExtensionVersionsMatch()
    {
        string dir = Path.Combine(AppPaths.AppDirectory, BrowserProtocol.ExtensionFolder);
        string manifestFile = Path.Combine(dir, "manifest.json");
        string scriptFile = Path.Combine(dir, "background.js");
        Check.True(File.Exists(manifestFile), "随包扩展有 manifest.json");
        Check.True(File.Exists(scriptFile), "随包扩展有 background.js");
        if (!File.Exists(manifestFile) || !File.Exists(scriptFile)) return;

        JsonNode? manifest = JsonNode.Parse(File.ReadAllText(manifestFile));
        Check.Equal(BrowserProtocol.ExtensionVersion,
            manifest?["version"]?.GetValue<string>() ?? "", "manifest.json 与协议常量一致");

        Match match = Regex.Match(File.ReadAllText(scriptFile), "const VERSION = \"([^\"]+)\"");
        Check.True(match.Success, "background.js 声明了 VERSION");
        Check.Equal(BrowserProtocol.ExtensionVersion,
            match.Success ? match.Groups[1].Value : "", "background.js 与协议常量一致");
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
        UnitSpec spec = StepRegistry.Default.Get("browser").Spec;
        string[] expectedOps =
        {
            "status", "attach", "open", "newWindow", "close", "closeTab", "listTabs", "activateTab",
            "reload", "back", "click", "hover", "focus", "type", "press", "select", "check", "scroll",
            "upload", "download", "wait", "waitResponse", "getText", "getValue", "getAttribute", "getCount",
            "getHtml", "script", "screenshot", "pick", "getCookies", "setCookie", "deleteCookies",
            "extractList", "fillForm",
        };
        Check.Equal(string.Join(",", expectedOps),
            string.Join(",", spec.Operations.Select(operation => operation.Key)),
            "browser 模块操作清单");
        Check.Equal("status", spec.DefaultOperation, "browser 默认操作是 status");
        foreach (string op in expectedOps)
        {
            Check.True(spec.Operation(op) != null, "注册了 browser#" + op);
            Check.False(StepRegistry.Default.TryGet("browser." + op, out _), "旧浏览器单元不再注册：" + op);
        }

        OperationSpec status = spec.Operation("status")!;
        Check.Equal(0, status.Inputs.Count, "浏览器状态操作不需要输入");
        Check.True(spec.VisibleInputsFor(status).All(input => input.Key == "operation"),
            "browser#status 只显示 operation");

        Check.True(spec.Operation("click")!.Inputs.Contains("locator"), "点击声明 locator");
        Check.True(spec.Inputs.Any(input => input.Key == "locator" && !input.Required),
            "共享 locator 不是全局必填（由操作级校验控制）");
        ActionValidationResult clickMissing = ActionValidator.Validate(new ActionProgram
        {
            Name = "browser-click-required",
            Steps = { Step.Of("browser").WithText("operation", "click") },
        }, null, null, draftCheck: false);
        Check.True(clickMissing.Issues.Any(issue => issue.Severity == IssueSeverity.error &&
                                                     issue.Path.EndsWith("/in/locator", StringComparison.Ordinal)),
            "browser#click 缺 locator 仍报必填");

        Check.True(spec.Inputs.Any(input => input.Key == "condition" && input.Options?.Count == 6),
            "等待有六种条件");
        Check.True(spec.Outputs.Any(output => output.Key == "lastReason"),
            "等待输出带最后原因 lastReason");
        Check.True(spec.Outputs.Any(output => output.Key == "candidates"),
            "拾取输出带可选候选数组");
        Check.True(spec.Inputs.Any(input => input.Key == "html") == false,
            "读取 HTML 没有名为 html 的输入");

        InputSpec fields = spec.Inputs.Single(input => input.Key == "fields");
        Check.Equal(CodeLanguage.json, fields.Language, "fields 按 JSON 高亮");
        foreach (string op in new[] { "extractList", "fillForm" })
            Check.True(spec.Operation(op)!.Inputs.Contains("fields"), "browser#" + op + " 使用 fields");

        Check.True(UnitCategories.Rank("网络与浏览器") > UnitCategories.Rank("窗口与系统"),
            "网络与浏览器分类排在窗口与系统后面");
        Check.True(UnitCategories.Rank("网络与浏览器") < UnitCategories.Rank("脚本"),
            "网络与浏览器分类排在脚本前面");
    }

    /// <summary>fillForm 全失败时列出多个缺失字段键（有界前 5 条），不只取第一条。</summary>
    private static void FillFailureFormat()
    {
        var missing = new JsonArray();
        for (int i = 1; i <= 7; i++)
        {
            missing.Add(new JsonObject
            {
                ["locator"] = "#field" + i,
                ["error"] = "没有找到元素：css=#field" + i,
            });
        }

        string text = BrowserModuleUnit.DescribeFillFailure(missing);
        Check.True(text.Contains("#field1", StringComparison.Ordinal) &&
                   text.Contains("#field5", StringComparison.Ordinal),
            "报错列出前 5 个缺失字段键：" + text);
        Check.False(text.Contains("#field6", StringComparison.Ordinal),
            "只列前 5 条，不无限展开");
        Check.True(text.Contains("等 7 个", StringComparison.Ordinal), "写明总共有 7 个失败字段");
        Check.True(text.Contains("没有找到元素", StringComparison.Ordinal), "保留各字段失败原因");

        Check.Contains(BrowserModuleUnit.DescribeFillFailure(new JsonArray()), "没有匹配到字段",
            "空 missing 仍给默认原因");
    }

    /// <summary>拾取器只挂在「网页元素」上：会话 / 比较值这些参数不该出现这个入口。</summary>
    private static void PickerContract()
    {
        UnitSpec spec = StepRegistry.Default.Get("browser").Spec;
        foreach (string op in new[]
                 {
                     "click", "type", "hover", "select", "check", "focus", "getText", "getValue",
                     "getAttribute", "getCount", "getHtml", "scroll", "wait", "screenshot", "press",
                     "extractList", "download", "upload",
                 })
        {
            OperationSpec operation = spec.Operation(op)
                ?? throw new InvalidOperationException("browser#" + op);
            string locatorKey = op == "extractList" ? "itemLocator" : "locator";
            Check.True(operation.Inputs.Contains(locatorKey), "browser#" + op + " 有定位器参数");

            InputSpec locator = spec.Inputs.Single(i => i.Key == locatorKey);
            Check.True((locator.Pickers ?? PickerKind.none).HasFlag(PickerKind.browserElement),
                "browser#" + op + " 的定位器可拾取");
        }

        InputSpec session = spec.Inputs.Single(i => i.Key == "session");
        Check.False((session.Pickers ?? PickerKind.none).HasFlag(PickerKind.browserElement),
            "会话不挂拾取器");

        InputSpec compare = spec.Inputs.Single(i => i.Key == "value");
        Check.False((compare.Pickers ?? PickerKind.none).HasFlag(PickerKind.browserElement),
            "比较值不挂拾取器");

        Check.False(spec.VisibleInputsFor(spec.Operation("pick")!)
                .Any(i => (i.Pickers ?? PickerKind.none).HasFlag(PickerKind.browserElement)),
            "拾取操作自己不显示 / 不挂拾取器");
    }

    /// <summary>链路 DTO 往返：token 必须原样带回，宿主靠它认领结果。</summary>
    private static void PickProtocol()
    {
        LinkMessage request = LinkMessage.Request(11, BrowserPickMethods.Start,
            new BrowserPickStartRequest("tok-1", "pipe-1", 1234, "editor"));
        BrowserPickStartRequest? read = request.Read<BrowserPickStartRequest>();
        Check.Equal("tok-1", read?.Token ?? "", "token 往返");
        Check.Equal("pipe-1", read?.Session ?? "", "会话往返");
        Check.Equal(1234, read?.TimeoutMs ?? 0, "超时往返");
        Check.Equal("editor", read?.Source ?? "", "来源往返");

        var dto = new BrowserPickResultDto(
            "testid=save", "button[data-testid='save']", "button", "保存", "", "", 2,
            new[]
            {
                new BrowserPickCandidateDto("role", "role=button[name=\"保存\"]", 1),
                new BrowserPickCandidateDto("testid", "testid=save", 2),
            });
        LinkMessage message = LinkMessage.Event(BrowserPickMethods.EventResult,
            new BrowserPickEvent("tok-1", true, Result: dto));
        BrowserPickEvent? evt = message.Read<BrowserPickEvent>();
        Check.True(evt?.Ok == true, "结果事件 ok");
        Check.Equal("tok-1", evt?.Token ?? "", "结果 token");
        Check.Equal("testid=save", evt?.Result?.Locator ?? "", "定位器往返");
        Check.Equal("button[data-testid='save']", evt?.Result?.Css ?? "", "CSS 往返");
        Check.Equal(2, evt?.Result?.Matches ?? 0, "匹配数往返");
        Check.Equal("保存", evt?.Result?.Text ?? "", "文本往返");
        Check.Equal(2, evt?.Result?.Candidates?.Count ?? 0, "候选数组往返");
        Check.Equal("role=button[name=\"保存\"]", evt?.Result?.Candidates?[0].Locator ?? "", "候选定位器往返");
        Check.Equal(1, evt?.Result?.Candidates?[0].Matches ?? 0, "候选匹配数往返");

        // 旧扩展不返回 candidates：新 DTO 仍能读，旧字段全在。
        LinkMessage legacy = LinkMessage.Event(BrowserPickMethods.EventResult,
            new BrowserPickEvent("tok-old", true, Result: new BrowserPickResultDto(
                "css=#btn", "#btn", "button", "保存", "btn", "", 1)));
        BrowserPickEvent? oldEvt = legacy.Read<BrowserPickEvent>();
        Check.Equal("css=#btn", oldEvt?.Result?.Locator ?? "", "没有候选字段的旧结果仍能读");
        Check.True(oldEvt?.Result?.Candidates == null, "旧结果没有候选数组时为 null");

        LinkMessage failed = LinkMessage.Event(BrowserPickMethods.EventResult,
            new BrowserPickEvent("tok-2", false, "已取消拾取", "cancel"));
        Check.Equal("cancel", failed.Read<BrowserPickEvent>()?.Code ?? "", "失败性质往返");
    }

    /// <summary>
    /// 执行器侧：开始 → 假 Host 收到 element.pick → 结果回推；没有会话 / 第二个拾取 / 取消 / 超时。
    /// </summary>
    private static void PickExecutor()
    {
        var events = new ConcurrentQueue<BrowserPickEvent>();
        using var signal = new AutoResetEvent(false);
        BrowserPickHost.EventObserver = evt =>
        {
            events.Enqueue(evt);
            signal.Set();
        };

        try
        {
            PickExecutorSuccess(events, signal);
            PickExecutorNoSession(events, signal);
            PickExecutorSingleFlight(events, signal);
            PickExecutorTimeout(events, signal);
            PickExecutorOldExtension(events, signal);
            PickExecutorFocus(events, signal);
        }
        finally
        {
            BrowserPickHost.EventObserver = null;
            BrowserPickHost.SessionResolver = null;
            BrowserPickHost.BrowserWindowActivator = null;
        }
    }

    private static void PickAutoJumpPreference()
    {
        Check.False(new BrowserConfig().PickAutoJump, "自动跳转默认关闭");

        string root = TempDir("autojump");
        string anchor = Path.Combine(root, "LTools.json");
        try
        {
            SettingsStore.Modify(anchor, s =>
            {
                s.Browser ??= new BrowserConfig();
                s.Browser.PickAutoJump = true;
            });
            Check.True(SettingsStore.Read(anchor).Browser.PickAutoJump, "打开后写入 settings.json 并能读回");
            string json = File.ReadAllText(ConfigBundle.SettingsPath(anchor));
            Check.Contains(json, "\"PickAutoJump\": true", "settings.json 有 PickAutoJump 字段");

            SettingsStore.Modify(anchor, s =>
            {
                s.Browser ??= new BrowserConfig();
                s.Browser.PickAutoJump = false;
            });
            Check.False(SettingsStore.Read(anchor).Browser.PickAutoJump, "关闭后写入并能读回");
        }
        finally
        {
            TryDeleteDir(root);
        }
    }

    private static void PickAutoJumpState()
    {
        var defaultOff = new BrowserPickAutoJump();
        defaultOff.Initialize(false);
        Check.False(defaultOff.Enabled, "默认关");
        Check.False(defaultOff.OnPickStarted(), "关闭时拾取开始不切浏览器");
        Check.False(defaultOff.OnEnded(), "关闭时结束不切回");

        var rememberedOn = new BrowserPickAutoJump();
        rememberedOn.Initialize(true);
        Check.True(rememberedOn.OnPickStarted(), "记住开着：拾取开始切浏览器");
        Check.True(rememberedOn.OnEnded(), "记住开着：结束切回编辑窗口");
        Check.False(rememberedOn.OnEnded(), "重复结束不重复切回");

        var midOn = new BrowserPickAutoJump();
        midOn.Initialize(false);
        Check.False(midOn.OnPickStarted(), "初始关：开始不切");
        Check.True(midOn.SetEnabled(true), "中途从关切到开：立刻切浏览器");
        Check.False(midOn.SetEnabled(true), "已开着再点不重复切");
        Check.True(midOn.OnEnded(), "结束时开着：切回编辑窗口");

        var midOff = new BrowserPickAutoJump();
        midOff.Initialize(false);
        Check.True(midOff.SetEnabled(true), "中途打开 → 切浏览器");
        midOff.SetEnabled(false);
        Check.False(midOff.OnEnded(), "结束前关掉：按结束状态不切回");

        var toggleAgain = new BrowserPickAutoJump();
        toggleAgain.Initialize(false);
        Check.True(toggleAgain.SetEnabled(true), "关→开切浏览器");
        Check.False(toggleAgain.SetEnabled(false), "开→关不切");
        Check.True(toggleAgain.SetEnabled(true), "再开→再切浏览器");

        var ended = new BrowserPickAutoJump();
        ended.Initialize(false);
        Check.False(ended.OnEnded(), "失败 / 取消等结束路径：关着不回切");
        Check.False(ended.SetEnabled(true), "拾取已结束后再开关不切浏览器");
        Check.False(ended.OnEnded(), "已结束再调用不重复回切");
    }

    private static void PickExecutorFocus(
        ConcurrentQueue<BrowserPickEvent> events, AutoResetEvent signal)
    {
        BrowserPickHost.BrowserWindowActivator = (_, _) => true;
        bool focusSeen = false;
        bool pickFlag = false;

        BrowserBridge bridge = ConnectFakePick(command =>
        {
            string method = command["method"]?.GetValue<string>() ?? "";
            if (method == "element.pick")
            {
                Thread.Sleep(120);
                return new FakePickReply(true, new JsonObject { ["locator"] = "css=#ok" }, null, null);
            }

            if (method == "tabs.focus")
            {
                focusSeen = true;
                pickFlag = command["params"]?["pick"]?.GetValue<bool>() ?? false;
                return new FakePickReply(true, new JsonObject { ["windowId"] = 7 }, null, null);
            }

            return new FakePickReply(true, new JsonObject(), null, null);
        }, out NamedPipeServerStream server);

        try
        {
            BrowserPickHost.SessionResolver = (_, _) => bridge;
            Check.True(StartPick("focus-1", 5000).Started, "开始拾取（自动跳转）");
            LinkMessage reply = BrowserPickHost.Handle(LinkMessage.Request(3, BrowserPickMethods.Focus,
                new BrowserPickFocusRequest("focus-1")));
            Check.True(reply.Read<BrowserPickFocusReply>()?.Focused == true, "切浏览器请求成功");
            Check.True(focusSeen, "假 Host 收到 tabs.focus");
            Check.True(pickFlag, "tabs.focus 带 pick=true 命中正在拾取的标签");

            BrowserPickEvent evt = WaitPick(events, signal, "focus-1");
            Check.True(evt.Ok && evt.Result?.Locator == "css=#ok", "切浏览器后拾取仍正常返回");

            LinkMessage late = BrowserPickHost.Handle(LinkMessage.Request(4, BrowserPickMethods.Focus,
                new BrowserPickFocusRequest("focus-1")));
            Check.False(late.Read<BrowserPickFocusReply>()?.Focused ?? true, "拾取结束后不再切浏览器");
        }
        finally
        {
            BrowserPickHost.SessionResolver = null;
            bridge.Dispose();
            server.Dispose();
        }

        // 旧扩展不认 tabs.focus：只回报失败，拾取照常完成（退回手动切换）。
        bool oldFocusCalled = false;
        BrowserBridge oldBridge = ConnectFakePick(command =>
        {
            string method = command["method"]?.GetValue<string>() ?? "";
            if (method == "tabs.focus")
            {
                oldFocusCalled = true;
                return new FakePickReply(true, null, "precondition", "未知命令：tabs.focus");
            }

            if (method == "element.pick")
            {
                Thread.Sleep(120);
                return new FakePickReply(true, new JsonObject { ["locator"] = "css=#old" }, null, null);
            }
            return new FakePickReply(true, new JsonObject(), null, null);
        }, out NamedPipeServerStream oldServer, version: "1.7.0");

        try
        {
            BrowserPickHost.SessionResolver = (_, _) => oldBridge;
            Check.True(StartPick("focus-old", 5000).Started, "旧扩展开始拾取");
            LinkMessage reply = BrowserPickHost.Handle(LinkMessage.Request(5, BrowserPickMethods.Focus,
                new BrowserPickFocusRequest("focus-old")));
            Check.True(oldFocusCalled, "旧扩展收到 tabs.focus 但仍按未知命令拒绝");
            Check.False(reply.Read<BrowserPickFocusReply>()?.Focused ?? true, "旧扩展切浏览器返回失败");
            BrowserPickEvent evt = WaitPick(events, signal, "focus-old");
            Check.True(evt.Ok && evt.Result?.Locator == "css=#old", "切浏览器失败不阻塞拾取");
        }
        finally
        {
            BrowserPickHost.SessionResolver = null;
            oldBridge.Dispose();
            oldServer.Dispose();
        }
    }

    private static void PickExecutorSuccess(
        ConcurrentQueue<BrowserPickEvent> events, AutoResetEvent signal)
    {
        string seenMethod = "";
        int seenTimeout = -1;
        bool seenHierarchy = false;

        BrowserBridge bridge = ConnectFakePick(command =>
        {
            seenMethod = command["method"]?.GetValue<string>() ?? "";
            seenTimeout = command["params"]?["timeoutMs"]?.GetValue<int>() ?? -1;
            seenHierarchy = command["params"]?["hierarchy"]?.GetValue<bool>() ?? false;
            return new FakePickReply(true, new JsonObject
            {
                ["locator"] = "testid=save",
                ["css"] = "button[data-testid='save']",
                ["tag"] = "button",
                ["text"] = "保存",
                ["id"] = "",
                ["className"] = "",
                ["matches"] = 1,
                ["candidates"] = new JsonArray
                {
                    new JsonObject { ["kind"] = "testid", ["locator"] = "testid=save", ["matches"] = 1 },
                    new JsonObject { ["kind"] = "text", ["locator"] = "text=保存", ["matches"] = 1 },
                },
            }, null, null);
        }, out NamedPipeServerStream server);

        try
        {
            BrowserPickHost.SessionResolver = (_, _) => bridge;
            Check.True(StartPick("ok-1", 5000).Started, "开始拾取");

            BrowserPickEvent evt = WaitPick(events, signal, "ok-1");
            Check.Equal("element.pick", seenMethod, "假 Host 收到拾取命令");
            Check.Equal(5000, seenTimeout, "超时参数传给页面");
            Check.False(seenHierarchy, "不再传死的 hierarchy 参数");
            Check.True(evt.Ok, "拾取成功");
            Check.Equal("testid=save", evt.Result?.Locator ?? "", "定位器带回");
            Check.Equal(1, evt.Result?.Matches ?? -1, "匹配数带回");
            Check.Equal(2, evt.Result?.Candidates?.Count ?? 0, "候选数组带回");
            Check.Equal("text=保存", evt.Result?.Candidates?[1].Locator ?? "", "候选内容带回");
        }
        finally
        {
            BrowserPickHost.SessionResolver = null;
            bridge.Dispose();
            server.Dispose();
        }
    }

    private static void PickExecutorNoSession(
        ConcurrentQueue<BrowserPickEvent> events, AutoResetEvent signal)
    {
        BrowserPickHost.SessionResolver = (_, _) =>
            throw new BrowserException("precondition", "没有已连接的浏览器：请先安装扩展");

        Check.True(StartPick("none-1", 5000).Started, "没有会话也先接受，结果异步回推");

        BrowserPickEvent evt = WaitPick(events, signal, "none-1");
        Check.False(evt.Ok, "没有会话 = 失败");
        Check.Equal("precondition", evt.Code ?? "", "失败性质");
        Check.True((evt.Error ?? "").Contains("浏览器", StringComparison.Ordinal), "原因能指导用户");

        BrowserPickHost.SessionResolver = null;
    }

    private static void PickExecutorSingleFlight(
        ConcurrentQueue<BrowserPickEvent> events, AutoResetEvent signal)
    {
        long pickId = 0;
        bool cancelSeen = false;

        BrowserBridge bridge = ConnectFakePick(command =>
        {
            if (command["method"]?.GetValue<string>() == "element.pick")
                pickId = command["id"]?.GetValue<long>() ?? 0;

            // 不回复：模拟用户在页面里还没选完。
            return new FakePickReply(false, null, null, null);
        }, out NamedPipeServerStream server, command =>
        {
            if ((command["params"]?["id"]?.GetValue<long>() ?? 0) == pickId) cancelSeen = true;
        });

        try
        {
            BrowserPickHost.SessionResolver = (_, _) => bridge;

            Check.True(StartPick("single-1", 60000).Started, "第一个拾取开始");
            BrowserPickStartReply second = StartPick("single-2", 60000);
            Check.False(second.Started, "第二个拾取被拒");
            Check.Equal("已有拾取在进行", second.Error ?? "", "第二个拾取的原因");

            BrowserPickHost.Handle(LinkMessage.Request(2, BrowserPickMethods.Cancel,
                new BrowserPickCancelRequest("single-1")));

            BrowserPickEvent evt = WaitPick(events, signal, "single-1");
            Check.False(evt.Ok, "取消不是成功");
            Check.Equal("cancel", evt.Code ?? "", "取消性质");

            // 取消帧是异步写的：给假 Host 一点时间读到它。
            long deadline = Environment.TickCount64 + 1000;
            while (!cancelSeen && Environment.TickCount64 < deadline) Thread.Sleep(20);
            Check.True(cancelSeen, "取消转发到了页面");
        }
        finally
        {
            BrowserPickHost.SessionResolver = null;
            bridge.Dispose();
            server.Dispose();
        }
    }

    private static void PickExecutorTimeout(
        ConcurrentQueue<BrowserPickEvent> events, AutoResetEvent signal)
    {
        BrowserBridge bridge = ConnectFakePick(command =>
        {
            if (command["method"]?.GetValue<string>() != "element.pick")
                return new FakePickReply(true, new JsonObject(), null, null);

            Thread.Sleep(command["params"]?["timeoutMs"]?.GetValue<int>() ?? 100);
            return new FakePickReply(true, new JsonObject(), "timeout", "元素拾取超时");
        }, out NamedPipeServerStream server);

        try
        {
            BrowserPickHost.SessionResolver = (_, _) => bridge;
            Check.True(StartPick("timeout-1", 120).Started, "超时拾取开始");

            BrowserPickEvent evt = WaitPick(events, signal, "timeout-1");
            Check.False(evt.Ok, "超时 = 失败");
            Check.Equal("timeout", evt.Code ?? "", "超时性质");
            Check.Equal("元素拾取超时", evt.Error ?? "", "超时原因");
        }
        finally
        {
            BrowserPickHost.SessionResolver = null;
            bridge.Dispose();
            server.Dispose();
        }
    }

    private static void PickExecutorOldExtension(
        ConcurrentQueue<BrowserPickEvent> events, AutoResetEvent signal)
    {
        bool called = false;
        BrowserBridge bridge = ConnectFakePick(command =>
        {
            called = true;
            return new FakePickReply(true, new JsonObject { ["locator"] = "css=#btn" }, null, null);
        }, out NamedPipeServerStream server, version: "1.6.3");

        try
        {
            BrowserPickHost.SessionResolver = (_, _) => bridge;
            Check.True(StartPick("old-ext-1", 5000).Started, "旧扩展也先接受，结果异步回推");

            BrowserPickEvent evt = WaitPick(events, signal, "old-ext-1");
            Check.False(evt.Ok, "旧扩展拾取被拒而不是静默按旧行为跑");
            Check.Equal("precondition", evt.Code ?? "", "旧扩展失败性质");
            Check.False(called, "旧扩展根本没收到 element.pick");
            Check.True((evt.Error ?? "").Contains("1.7.0", StringComparison.Ordinal) &&
                       (evt.Error ?? "").Contains("重新加载", StringComparison.Ordinal),
                "旧扩展提示写明升级与重新加载：" + evt.Error);
        }
        finally
        {
            BrowserPickHost.SessionResolver = null;
            bridge.Dispose();
            server.Dispose();
        }
    }

    private static BrowserPickStartReply StartPick(string token, int timeoutMs)
    {
        LinkMessage reply = BrowserPickHost.Handle(LinkMessage.Request(1, BrowserPickMethods.Start,
            new BrowserPickStartRequest(token, null, timeoutMs, "selftest")));
        Check.True(reply.Ok, "开始拾取有答复");
        return reply.Read<BrowserPickStartReply>() ?? new BrowserPickStartReply(false, "空答复");
    }

    private static BrowserPickEvent WaitPick(
        ConcurrentQueue<BrowserPickEvent> events, AutoResetEvent signal, string token)
    {
        long deadline = Environment.TickCount64 + 8000;
        while (Environment.TickCount64 < deadline)
        {
            while (events.TryDequeue(out BrowserPickEvent? evt))
            {
                if (evt != null && string.Equals(evt.Token, token, StringComparison.Ordinal)) return evt;
            }

            signal.WaitOne(50);
        }

        Check.True(false, "等拾取结果超时：" + token);
        return new BrowserPickEvent(token, false, "超时", "timeout");
    }

    private sealed record FakePickReply(bool Reply, JsonObject? Result, string? Code, string? Message);

    /// <summary>起一个假 BrowserHost（应答 auth，按 <paramref name="handle"/> 回命令），返回连上的 bridge。</summary>
    private static BrowserBridge ConnectFakePick(
        Func<JsonObject, FakePickReply> handle,
        out NamedPipeServerStream server,
        Action<JsonObject>? onCancel = null,
        string version = "1.7.0")
    {
        string pipe = BrowserProtocol.PipePrefix + ".pick." + Guid.NewGuid().ToString("N")[..8];
        string token = "token-" + Guid.NewGuid().ToString("N")[..8];
        var srv = new NamedPipeServerStream(pipe, PipeDirection.InOut, 1,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        server = srv;

        var thread = new Thread(() =>
        {
            try
            {
                srv.WaitForConnection();
                JsonNode? auth = BrowserFrames.ReadAsync(srv, CancellationToken.None)
                    .GetAwaiter().GetResult();
                WriteFake(srv, auth?["id"]?.GetValue<long>() ?? 0, new JsonObject(), null, null);

                while (true)
                {
                    JsonNode? frame = BrowserFrames.ReadAsync(srv, CancellationToken.None)
                        .GetAwaiter().GetResult();
                    if (frame is not JsonObject command) return;

                    long id = command["id"]?.GetValue<long>() ?? 0;
                    string method = command["method"]?.GetValue<string>() ?? "";
                    if (method == "cancel")
                    {
                        try { onCancel?.Invoke(command); } catch { /* 测试线程里失败不影响收尾 */ }
                        WriteFake(srv, id, new JsonObject(), null, null);
                        continue;
                    }

                    FakePickReply reply = handle(command);
                    if (reply.Reply) WriteFake(srv, id, reply.Result, reply.Code, reply.Message);
                }
            }
            catch
            {
                // 测试结束 / 管道被关，正常。
            }
        })
        {
            IsBackground = true,
            Name = "browser-fake-pick",
        };
        thread.Start();

        var info = new BrowserHostInfo(Environment.ProcessId, pipe, token,
            "chrome", "default", "1.0.0", version, 1);
        return BrowserBridge.Connect(info, 3000);
    }

    private static void WriteFake(NamedPipeServerStream server, long id, JsonObject? result,
        string? code, string? message)
    {
        var reply = new JsonObject { ["id"] = id, ["ok"] = code == null };
        if (result != null) reply["result"] = result;
        if (code != null)
            reply["error"] = new JsonObject { ["code"] = code, ["message"] = message ?? code };

        BrowserFrames.WriteAsync(server, reply, CancellationToken.None).GetAwaiter().GetResult();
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
