using System.Collections.Generic;

namespace LTools.Core.Link;

/// <summary>
/// 网页元素拾取的跨进程命令（编辑器在宿主、浏览器会话在执行器）。
/// </summary>
/// <remarks>
/// 一次只允许一个拾取；<see cref="EventResult"/> 一定带发起时的 <c>token</c>，宿主据此丢弃迟到结果。
/// 不复用试运行：拾取不占运行互斥、不写运行记录。
/// </remarks>
internal static class BrowserPickMethods
{
    /// <summary>开始拾取（宿主 → 执行器）。负载 <see cref="BrowserPickStartRequest"/>。</summary>
    public const string Start = "browser.pick.start";

    /// <summary>取消拾取（宿主 → 执行器）。负载 <see cref="BrowserPickCancelRequest"/>。</summary>
    public const string Cancel = "browser.pick.cancel";

    /// <summary>
    /// 把正在拾取的浏览器标签页 / 窗口切到前台（宿主 → 执行器，自动跳转开关开启时用）。
    /// 负载 <see cref="BrowserPickFocusRequest"/>；失败只回报原因，不打断拾取。
    /// </summary>
    public const string Focus = "browser.pick.focus";

    /// <summary>拾取结束：成功 / 取消 / 超时都用这一条推回宿主。负载 <see cref="BrowserPickEvent"/>。</summary>
    public const string EventResult = "browser.pick.event";
}

/// <summary>开始拾取的请求；<see cref="TimeoutMs"/> ≤ 0 = 一直等（靠取消收尾）。</summary>
internal sealed record BrowserPickStartRequest(
    string Token,
    string? Session = null,
    int TimeoutMs = 60000,
    string? Source = null);

/// <summary>开始拾取的答复：<see cref="Started"/> = false 时 <see cref="Error"/> 给可显示的原因。</summary>
internal sealed record BrowserPickStartReply(bool Started, string? Error = null);

/// <summary>取消某个拾取（<see cref="Token"/> 是开始时的票号）。</summary>
internal sealed record BrowserPickCancelRequest(string Token);

/// <summary>把这次拾取的浏览器窗口切到前台（<see cref="Token"/> 是开始时的票号）。</summary>
internal sealed record BrowserPickFocusRequest(string Token);

/// <summary>切浏览器到前台的结果；失败时 <see cref="Error"/> 给原因，宿主只记日志不打断拾取。</summary>
internal sealed record BrowserPickFocusReply(bool Focused, string? Error = null);

/// <summary>拾取器为同一个元素生成的一套候选定位器与其当前匹配数。</summary>
internal sealed record BrowserPickCandidateDto(string Kind, string Locator, int Matches);

/// <summary>
/// 拾取到的元素信息。<see cref="Locator"/> 是 LTools 定位器（编辑器回填、剪贴板默认复制这个），
/// <see cref="Css"/> 是纯 CSS（扩展面板的「复制 CSS」用），<see cref="Matches"/> 是定位器在当前页面的匹配数。
/// <see cref="Candidates"/> 是可选的新字段：旧扩展不返回时为空，旧客户端忽略它即可。
/// </summary>
internal sealed record BrowserPickResultDto(
    string Locator,
    string Css,
    string Tag,
    string Text,
    string Id,
    string ClassName,
    int Matches,
    IReadOnlyList<BrowserPickCandidateDto>? Candidates = null);

/// <summary>
/// 一次拾取的结果。<see cref="Ok"/> = false 时 <see cref="Code"/> 是失败性质
/// （<c>precondition</c> / <c>timeout</c> / <c>cancel</c>），<see cref="Error"/> 是给用户看的原因。
/// </summary>
internal sealed record BrowserPickEvent(
    string Token,
    bool Ok,
    string? Error = null,
    string? Code = null,
    BrowserPickResultDto? Result = null);
