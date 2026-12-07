namespace LTools.Features.Browser;

/// <summary>浏览器桥的固定名字与目录约定（BrowserHost 与 LTools 共用）。</summary>
internal static class BrowserProtocol
{
    /// <summary>Native Messaging host 名，注册表项与扩展 manifest 必须一致。</summary>
    public const string NativeHostName = "com.lazyst.ltools.browser";

    /// <summary>管道名前缀，完整名称为 <c>LTools.Browser.&lt;pid&gt;.&lt;random&gt;</c>。</summary>
    public const string PipePrefix = "LTools.Browser";

    /// <summary>安装器写在 BrowserHost.exe 同目录的数据根提示文件。</summary>
    public const string HostConfigFile = "browser-host.json";

    /// <summary>发现文件目录（相对数据根）。</summary>
    public const string HostsFolder = "browser/hosts";

    /// <summary>随包扩展目录名。</summary>
    public const string ExtensionFolder = "browser-extension";

    /// <summary>固定扩展 ID（由 manifest.key 的公钥算出）。</summary>
    public const string ExtensionId = "llfenioepbdalgfajlajcfgdhodbngll";

    /// <summary>Firefox 扩展 ID（manifest 的 browser_specific_settings.gecko.id）。</summary>
    public const string FirefoxExtensionId = "ltools@lazyst.local";

    /// <summary>
    /// 扩展版本（与 <c>browser-extension/manifest.json</c> 和 <c>background.js</c> 的 VERSION 三处一致，
    /// selftest 有断言）。设置页据此提示「重新加载 / 安装 / 修复扩展」。
    /// </summary>
    public const string ExtensionVersion = "1.6.2";

    /// <summary>BrowserHost 版本。</summary>
    public const string HostVersion = "1.6.0";

    /// <summary>
    /// Native Messaging 的 host→浏览器方向上限（Chrome / Firefox 都是 1 MiB）。
    /// 命令帧超过它浏览器会直接杀掉 Host，必须提前拦住；大文件走分片上传。
    /// </summary>
    public const int NativeOutMaxBytes = 1_000_000;
}
