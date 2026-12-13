using System;
using System.Collections.Generic;
using System.IO;
using LTools.Config;
using LTools.Features;

namespace LTools.Core.SelfTest;

/// <summary>
/// 快速搜索/打开：引擎地址、模板校验、浏览器回退、三条分支，以及设置字段落盘。
/// </summary>
/// <remarks>
/// 分派用注入的假启动器，断言收到的地址 / 浏览器 / 路径；**不真的开浏览器或资源管理器**。
/// 落盘用临时目录里的 <c>configs/</c>，不碰用户数据根。
/// </remarks>
internal static class QuickSearchSuite
{
    private const string Query = "a b&c=d 中文";

    public static void Register(List<SelfTestCase> cases)
    {
        cases.Add(new("quicksearch", "引擎：四种地址与关键词转义", Engines));
        cases.Add(new("quicksearch", "引擎：自定义模板非法时保存被闸门拒绝", TemplateGate));
        cases.Add(new("quicksearch", "引擎：非法自定义模板运行时回退 Bing", RuntimeFallback));
        cases.Add(new("quicksearch", "浏览器：按配置选，空 / 不存在回退系统默认", BrowserChoice));
        cases.Add(new("quicksearch", "分派：网址 / 已有路径 / 其余搜索，空选区不动", DispatchBranches));
        cases.Add(new("quicksearch", "路径：UNC 与成对引号", PathShapes));
        cases.Add(new("quicksearch", "设置：字段落盘与重开读回", SettingsRoundTrip));
        cases.Add(new("quicksearch", "设置：改引擎后模板输入框可编辑状态", TemplateEditable));
    }

    private static void Engines()
    {
        string escaped = Uri.EscapeDataString(Query);
        Check.Equal("https://www.bing.com/search?q=" + escaped,
            QuickSearchRules.BuildUrl("bing", "", Query), "Bing 地址");
        Check.Equal("https://www.google.com/search?q=" + escaped,
            QuickSearchRules.BuildUrl("google", "", Query), "Google 地址");
        Check.Equal("https://www.baidu.com/s?wd=" + escaped,
            QuickSearchRules.BuildUrl("baidu", "", Query), "百度地址");
        Check.Equal("https://search.example.com/?term=" + escaped + "&lang=zh",
            QuickSearchRules.BuildUrl("custom", "https://search.example.com/?term={q}&lang=zh", Query),
            "自定义模板替换 {q}");
        Check.Contains(escaped, "%20", "空格转义");
        Check.Contains(escaped, "%26", "& 转义");
        Check.Contains(escaped, "%3D", "= 转义");
        Check.Contains(escaped, "%E4%B8%AD%E6%96%87", "中文按 UTF-8 转义");
    }

    private static void TemplateGate()
    {
        // Settings.TrySetQuickSearch 写盘前用的就是这一个函数：返回非空即拒绝保存。
        Check.True(QuickSearchRules.TemplateError("custom", "") != null, "空模板被拒绝");
        Check.True(QuickSearchRules.TemplateError("custom", "https://x/?q=abc") != null,
            "缺 {q} 被拒绝");
        Check.True(QuickSearchRules.TemplateError("custom", "ftp://x/?q={q}") != null,
            "非 http(s) 被拒绝");
        Check.True(QuickSearchRules.TemplateError("custom", "www.example.com/?q={q}") != null,
            "非绝对地址被拒绝");
        Check.True(QuickSearchRules.TemplateError("custom", "https://x/?q={q}") == null,
            "合法模板可保存");
        Check.True(QuickSearchRules.TemplateError("bing", "") == null,
            "非自定义允许空模板");
        Check.True(QuickSearchRules.TemplateError("bing", "not a url") != null,
            "非自定义也拒绝非法模板（不留死值）");
    }

    private static void RuntimeFallback()
    {
        string bing = QuickSearchRules.BuildUrl("bing", "", "x");
        Check.Equal(bing, QuickSearchRules.BuildUrl("custom", "https://x/?q=abc", "x"),
            "缺 {q} 运行期回退 Bing");
        Check.Equal(bing, QuickSearchRules.BuildUrl("custom", "ftp://x/?q={q}", "x"),
            "非 http(s) 运行期回退 Bing");
        Check.Equal(bing, QuickSearchRules.BuildUrl("unknown", "", "x"),
            "未知引擎按 Bing");
    }

    private static void BrowserChoice()
    {
        string root = TempRoot("browser");
        try
        {
            string browser = Path.Combine(root, "browser.exe");
            File.WriteAllText(browser, "");
            Check.Equal(browser, QuickSearchRules.ResolveBrowser(browser), "存在的浏览器路径");
            Check.True(QuickSearchRules.ResolveBrowser("") == null, "空 = 系统默认");
            Check.True(QuickSearchRules.ResolveBrowser("   ") == null, "只有空白 = 系统默认");
            Check.True(QuickSearchRules.ResolveBrowser(Path.Combine(root, "missing.exe")) == null,
                "不存在的路径回退系统默认");

            var fake = new FakeLauncher();
            var configured = new QuickSearchSettings("bing", "", browser);
            QuickSearch.Dispatch("hello", configured, fake);
            Check.Equal(browser, fake.Browsers.Count > 0 ? fake.Browsers[0] : "",
                "启动器收到配置的浏览器");

            fake.Reset();
            QuickSearch.Dispatch("hello", QuickSearchSettings.Default, fake);
            Check.Equal("", fake.Browsers.Count > 0 ? fake.Browsers[0] : "",
                "空配置时启动器收到空 = shell 默认");
        }
        finally
        {
            TryDelete(root);
        }
    }

    private static void DispatchBranches()
    {
        string root = TempRoot("branches");
        try
        {
            string file = Path.Combine(root, "a b.txt");
            File.WriteAllText(file, "x");
            var fake = new FakeLauncher();
            var settings = QuickSearchSettings.Default;

            Check.True(QuickSearch.Dispatch("https://example.com/a?b=1", settings, fake),
                "网址分支返回 true");
            Check.Equal("https://example.com/a?b=1", fake.LastUrl, "网址原样交给浏览器");
            Check.Equal("", fake.LastBrowser, "默认浏览器");

            fake.Reset();
            Check.True(QuickSearch.Dispatch(file, settings, fake), "存在路径返回 true");
            Check.Equal(file, fake.LastPath, "存在的文件交给资源管理器");
            Check.Equal(0, fake.Urls.Count, "路径分支不拼搜索地址");

            fake.Reset();
            Check.True(QuickSearch.Dispatch("hello world", settings, fake), "普通文本走搜索");
            Check.Equal(QuickSearchRules.BuildUrl("bing", "", "hello world"), fake.LastUrl,
                "普通文本按 Bing 拼地址");

            fake.Reset();
            Check.False(QuickSearch.Dispatch("   ", settings, fake), "空选区返回 false");
            Check.Equal(0, fake.Calls, "空选区什么都不做");

            fake.Reset();
            QuickSearch.Dispatch(@"C:\definitely-not-here\no.txt", settings, fake);
            Check.Equal(QuickSearchRules.BuildUrl("bing", "", @"C:\definitely-not-here\no.txt"), fake.LastUrl,
                "不存在的路径按搜索词处理");
        }
        finally
        {
            TryDelete(root);
        }
    }

    private static void PathShapes()
    {
        string root = TempRoot("paths");
        try
        {
            string file = Path.Combine(root, "a b.txt");
            File.WriteAllText(file, "x");

            Check.True(QuickSearchRules.IsAbsolutePath(@"\\server\share\a.txt"), "UNC 形状");
            Check.True(QuickSearchRules.IsAbsolutePath("//server/share/a.txt"), "正斜杠 UNC 形状");
            Check.True(QuickSearchRules.IsAbsolutePath("\"" + file + "\""), "成对引号包着的盘符路径");

            string unc = @"\\?\" + file;
            Check.True(File.Exists(unc), "本机能构造的 UNC 等价样例存在");
            Check.True(QuickSearchRules.TryGetOpenablePath(unc, out _), "UNC 等价样例可打开");

            var fake = new FakeLauncher();
            QuickSearch.Dispatch(unc, QuickSearchSettings.Default, fake);
            Check.Equal(unc, fake.LastPath, "UNC 走资源管理器");

            fake.Reset();
            QuickSearch.Dispatch("\"" + file + "\"", QuickSearchSettings.Default, fake);
            Check.Equal(file, fake.LastPath, "带引号的盘符路径去引号后打开");

            fake.Reset();
            QuickSearch.Dispatch("'" + file + "'", QuickSearchSettings.Default, fake);
            Check.Equal(file, fake.LastPath, "单引号同上");
        }
        finally
        {
            TryDelete(root);
        }
    }

    private static void SettingsRoundTrip()
    {
        string root = TempRoot("roundtrip");
        try
        {
            string anchor = Path.Combine(root, "LTools.exe");
            var cfg = new AppConfig
            {
                QuickSearch = new QuickSearchFile
                {
                    Engine = "custom",
                    UrlTemplate = "https://search.example.com/?q={q}",
                    Browser = @"C:\Tools\browser.exe",
                },
            };
            cfg.Save(anchor);

            AppConfig loaded = AppConfig.Load(anchor);
            Check.Equal("custom", loaded.QuickSearch.Engine, "引擎读回");
            Check.Equal("https://search.example.com/?q={q}", loaded.QuickSearch.UrlTemplate, "模板读回");
            Check.Equal(@"C:\Tools\browser.exe", loaded.QuickSearch.Browser, "浏览器读回");
            Check.Equal("custom", QuickSearchSettings.From(loaded.QuickSearch).Engine, "运行期缓存读回");

            string json = File.ReadAllText(Path.Combine(root, "configs", "settings.json"));
            Check.Contains(json, "\"QuickSearch\"", "settings.json 有 QuickSearch 段");
            Check.Contains(json, "\"UrlTemplate\"", "settings.json 有模板字段");
        }
        finally
        {
            TryDelete(root);
        }
    }

    private static void TemplateEditable()
    {
        Check.False(QuickSearchRules.IsTemplateEditable("bing"), "Bing 不可编辑模板");
        Check.False(QuickSearchRules.IsTemplateEditable("google"), "Google 不可编辑模板");
        Check.False(QuickSearchRules.IsTemplateEditable("baidu"), "百度不可编辑模板");
        Check.True(QuickSearchRules.IsTemplateEditable("custom"), "自定义可编辑模板");
        Check.False(QuickSearchRules.IsTemplateEditable("unknown"), "未知引擎按 Bing（不可编辑）");
        Check.True(new QuickSearchSettings("CUSTOM", "", "").TemplateEditable, "引擎键大小写不敏感");
    }

    private static string TempRoot(string name)
    {
        string root = Path.Combine(Path.GetTempPath(),
            "ltools-quicksearch-" + name + "-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(root);
        return root;
    }

    private static void TryDelete(string root)
    {
        try { Directory.Delete(root, recursive: true); }
        catch { /* 清理失败不影响断言 */ }
    }

    /// <summary>记录调用，不启动任何进程。</summary>
    private sealed class FakeLauncher : IQuickSearchLauncher
    {
        public List<string> Urls { get; } = new();
        public List<string> Browsers { get; } = new();
        public List<string> Paths { get; } = new();

        public string LastUrl => Urls.Count > 0 ? Urls[^1] : "";
        public string LastBrowser => Browsers.Count > 0 ? Browsers[^1] : "";
        public string LastPath => Paths.Count > 0 ? Paths[^1] : "";
        public int Calls => Urls.Count + Paths.Count;

        public void OpenUrl(string url, string browserPath)
        {
            Urls.Add(url);
            Browsers.Add(browserPath);
        }

        public void OpenPath(string path) => Paths.Add(path);

        public void Reset()
        {
            Urls.Clear();
            Browsers.Clear();
            Paths.Clear();
        }
    }
}
