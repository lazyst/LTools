using System.Collections.Generic;
using LTools.Config;
using LTools.Features;

namespace LTools.Core.Link;

/// <summary>
/// 链路两端约定的方法名与负载形状（见 <c>docs/architecture.md</c>）。
/// </summary>
/// <remarks>
/// 这一轮只落「面板 / 动作」这一小段（拆分后第一个搬进宿主的窗口）。
/// 其它方法（<c>run</c> / <c>toast</c> / <c>trace</c> …）在真搬执行器时再补，
/// 补的时候**只加常量 + DTO**，别把收发逻辑写进这里。
/// </remarks>
internal static class LinkMethods
{
    // —— 宿主 → 提权进程（请求 / 答复，面板与动作的读写）——

    /// <summary>要一份当前面板 + 动作摘要（宿主首次显示 / 断线重连后重建）。</summary>
    public const string PanelSnapshot = "panel.snapshot";

    /// <summary>新建一个动作（整份定义），返回补过 Id / 图标的完整 <c>ActionDto</c>。</summary>
    public const string ActionAdd = "action.add";

    /// <summary>覆盖同 Id 的动作（整份定义），返回保存后的 <c>ActionDto</c>。</summary>
    public const string ActionUpdate = "action.update";

    /// <summary>删除动作（含快捷键 / 面板 / 触发 / 悬浮引用与资源回收）。</summary>
    public const string ActionDelete = "action.delete";

    /// <summary>复制动作（新 Id + 名称「副本」+ 素材一并带上）。</summary>
    public const string ActionDuplicate = "action.duplicate";

    /// <summary>导入一个单动作包（<c>.ltact</c>）：新 Id + 避重名，素材一并带上，返回保存后的 <c>ActionDto</c>。</summary>
    public const string ActionImport = "action.import";

    /// <summary>导入一个动作组包（<c>.ltag</c>）：新组 + 新动作 + 子动作 / 图标 / run.start 重映射，失败整体回滚。</summary>
    public const string ActionImportGroup = "action.importGroup";

    /// <summary>执行一个动作 / 内置功能引用（宿主的磁贴点击转给提权进程真正执行）。</summary>
    public const string RunAction = "run.action";

    /// <summary>面板的动作级操作（新建 / 添加已有 / 编辑 / 删除 / 粘贴 / 导出 / 另存为子动作）。</summary>
    public const string ActionOp = "panel.op";

    // —— 提权进程 → 宿主（事件，这一轮先定义好，宿主侧接线时用）——

    /// <summary>显示面板（鼠标手势 / 快捷键在提权侧的钩子里触发）。负载：<see cref="PanelShowRequest"/>。</summary>
    public const string EventPanelShow = "panel.show";

    /// <summary>切换面板显示 / 关闭（CapsLock+T 这类「开 / 关」入口）。</summary>
    public const string EventPanelToggle = "panel.toggle";

    /// <summary>显示面板并停在「暂存区」页（「在暂存区编辑…」）。</summary>
    public const string EventPanelStash = "panel.stash";

    /// <summary>面板状态变了（宿主 → 提权进程）：负载 <see cref="PanelStateEvent"/>。</summary>
    public const string EventPanelState = "panel.state";

    /// <summary>
    /// 收起面板（点悬浮按钮 / 点面板外面那一下）。**钉住时不收**——只有 <c>panel.close</c>
    /// 那种主动关闭才真关。宿主侧落到 <c>SuperPanel.CloseAfterUse</c>。
    /// </summary>
    public const string EventPanelDismiss = "panel.dismiss";
    /// <summary>主动关闭面板（动作单元「关闭面板」）：钉住时也真关，宿主侧落到 <c>SuperPanel.Close</c>。</summary>
    public const string EventPanelClose = "panel.close";

    /// <summary>开关「辅助工具」窗口（窗口归宿主，托盘入口在提权进程）。</summary>
    public const string EventInfoHelper = "info.toggle";

    /// <summary>
    /// 全屏点选器开 / 关（宿主 → 提权进程）：鼠标钩子靠它让开面板鼠标弹出手势。
    /// 钩子在提权进程里，点选器在宿主里，所以这条状态要过链路。负载 <see cref="PickerActiveEvent"/>。
    /// </summary>
    public const string EventPickerActive = "input.picker";

    /// <summary>
    /// 遮罩 / 覆盖层关窗时「还按着的键，抬起要吞掉」（宿主 → 提权进程）。负载 <see cref="SwallowInputEvent"/>。
    /// </summary>
    public const string EventInputSwallow = "input.swallow";

    /// <summary>截图覆盖层（宿主里跑）：框选 / 标注 / 工具条。负载 <see cref="CaptureRunRequest"/>。</summary>
    public const string CaptureRun = "capture.run";

    /// <summary>直接截图（不弹覆盖层）：抓一块 → 复制 → 记采集历史。负载 <see cref="CaptureDirectRequest"/>。</summary>
    public const string CaptureDirect = "capture.direct";

    /// <summary>
    /// 把一张图片贴到屏幕上（窗口归宿主）。负载 <see cref="PinImageRequest"/>，
    /// 答复 <see cref="PinImageReply"/>（窗口的实际屏幕矩形）。
    /// </summary>
    public const string PinImage = "pin.image";

    /// <summary>录屏跑完了（宿主 → 提权进程）：提权进程据此恢复被临时收起的自动化指示器。</summary>
    public const string EventCaptureRecordDone = "capture.recordDone";

    /// <summary>
    /// 打开一份截图相关窗口（采集历史 / 贴图管理 / 图片编辑 / 切图 / 拼图 / 贴图命令 / 全屏画布）。
    /// 负载 <see cref="CaptureWindowEvent"/>，目标取值见 <c>CaptureWindows</c>；
    /// <see cref="CaptureWindowEvent.Arg"/> / <see cref="CaptureWindowEvent.Hwnd"/> 给「贴图快捷键」这类带参数的。
    /// </summary>
    public const string EventCaptureWindow = "capture.window";

    /// <summary>
    /// 打开一份操作指南（录制完在提权进程里写盘，窗口在宿主里）。负载 <see cref="GuideOpenEvent"/>。
    /// </summary>
    public const string EventGuideOpen = "guide.open";

    /// <summary>
    /// 全局快捷键「整体挂起 + 只放行一条」（宿主 → 提权进程）：画布开着时全挂起、只留它自己那条。
    /// 负载 <see cref="InputSuspendEvent"/>。
    /// </summary>
    public const string EventInputSuspend = "input.suspend";

    /// <summary>
    /// 快捷键录入框开始 / 结束等按键（宿主 → 提权进程）：录入窗口在宿主里，钩子在这里，
    /// 录入期间钩子要让路（否则按 CapsLock+… 会直接触发那个热键）。负载 <see cref="InputCaptureEvent"/>。
    /// </summary>
    public const string EventHotkeyCapture = "input.capture";

    /// <summary>
    /// 一张贴图接 / 不接管键盘了（宿主 → 提权进程）：钩子按它决定要不要把键投给这张贴图。
    /// 负载 <see cref="PinStateEvent"/>。
    /// </summary>
    public const string EventPinState = "input.pin";

    /// <summary>
    /// 贴图的右键菜单开 / 关了（宿主 → 提权进程）：钩子据此知道「这一下点击要不要送回去判」。
    /// 负载 <see cref="PinMenuEvent"/>。
    /// </summary>
    public const string EventPinMenu = "pin.menu";

    /// <summary>
    /// 贴图窗口 / 收顶部隐藏手柄的物理屏幕矩形（宿主 → 提权进程）：中键弹出时让路用。
    /// 负载 <see cref="PinOverlayEvent"/>；与 <see cref="EventPinMenu"/> 分开更新，互不覆盖。
    /// </summary>
    public const string EventPinOverlay = "pin.overlay";

    /// <summary>
    /// 贴图菜单开着时的一下鼠标按下（提权进程 → 宿主）：负载 <see cref="PinMenuClickEvent"/>，
    /// 宿主按真实 WPF 状态判「点在菜单里还是外面」并关掉菜单。
    /// </summary>
    public const string EventPinMenuClick = "pin.menuClick";

    /// <summary>
    /// 录屏条当前的快捷键快照（宿主 → 提权进程）：指针在不在条上、录制处在什么状态。
    /// 负载 <see cref="RecordKeysEvent"/>。
    /// </summary>
    public const string EventRecordKeys = "record.keys";

    /// <summary>
    /// 长截图占用输入（宿主 → 提权进程）：滚轮照常给页面（页面自己滚），钩子只把落在目标窗口里的
    /// 滚轮**观察**一份送回来触发抓帧；Esc / Enter / 空格归拼接流程。负载 <see cref="ScrollCaptureEvent"/>。
    /// </summary>
    /// <remarks>
    /// 长截图在宿主里跑、钩子在提权进程里，所以「在观察长截图」这件事必须过链路——
    /// 光在宿主里设静态状态，钩子那一侧读不到，滚轮永远触发不了抓帧（用户报「只能截一帧」）。
    /// </remarks>
    public const string EventScrollCapture = "scroll.capture";

    /// <summary>
    /// 钩子观察到的长截图输入（提权进程 → 宿主）：一格真滚轮 / Esc / Enter / 空格。
    /// 负载 <see cref="ScrollInputEvent"/>，取值见 <see cref="ScrollInputKinds"/>。
    /// </summary>
    public const string EventScrollInput = "scroll.input";

    /// <summary>提权进程连上并握手完成（宿主收到后拉快照 / 重建界面）。</summary>
    public const string EventClientReady = "client.ready";

    /// <summary>动作库变了（新建 / 删除 / 改名 / 采纳草稿），宿主该重拉快照。</summary>
    public const string EventActionsChanged = "actions.changed";

    /// <summary>
    /// 运行表变了（开始 / 结束 / 被停止）：负载 <see cref="RunStateEvent"/>。
    /// 宿主据此在面板磁贴上显示绿色运行角标；重连后的兜底在 <see cref="PanelSnapshot.Running"/>。
    /// </summary>
    public const string EventRunState = "run.state";

    /// <summary>
    /// 悬浮项集合变了（悬浮 / 取消悬浮 / 分组拆合 / 关闭）：负载 <see cref="FloatingStateEvent"/>。
    /// 宿主据此刷新面板磁贴右键菜单的「悬浮 / 取消悬浮」文字；重连后的兜底在 <see cref="PanelSnapshot.Floating"/>。
    /// </summary>
    public const string EventFloatingChanged = "floating.changed";

    /// <summary>
    /// 执行器把磁盘配置整份重读了（导入备份 / 设置页「重新加载」）：宿主的只读副本已经过期，
    /// 要跟着重读一遍，否则面板还显示旧磁贴、点下去是「动作不存在」。
    /// </summary>
    /// <remarks>
    /// 没有负载：这几条路径都是**整份**替换（备份按 include 整体换目录），按域区分只会在
    /// 以后需要时再加，现在多一个字段只会让两边各写一套「哪个域该刷什么」。
    /// </remarks>
    public const string EventConfigReload = "config.reload";

    /// <summary>
    /// 宿主写过 <c>configs/</c>（它是写者，M2-a / M3-5c-3）：执行器要重读运行期状态
    /// （快捷键匹配表、自动触发规则、宏设置、截图 / 录屏的默认值这些缓存）。
    /// </summary>
    /// <remarks>
    /// 与 <see cref="EventConfigReload"/> 方向相反：那条是执行器整份换过磁盘、宿主跟着重读；
    /// 这条是宿主写完一个域、执行器跟着刷新。只带一句原因，不带域清单——执行器那边就是一次
    /// 「从磁盘重读各域」，按域区分只会让两边各写一套「哪个域该刷什么」。
    /// </remarks>
    public const string EventConfigChanged = "config.changed";
}

/// <summary>宿主要在网格里画的一个磁贴（只带画磁贴需要的字段）。</summary>
internal sealed record ActionSummary(string Id, string Name, string Icon, int Steps);

/// <summary>某个动作当前有几份在跑（普通 + 常驻合并）；面板据此画右上角绿点 / 数字。</summary>
internal sealed record RunTileState(string ActionId, int Count);

/// <summary>运行表整份快照（事件 <see cref="LinkMethods.EventRunState"/> 的负载）。</summary>
internal sealed record RunStateEvent(List<RunTileState> Runs);

/// <summary>正在悬浮的动作引用整份快照（事件 <see cref="LinkMethods.EventFloatingChanged"/> 的负载）。</summary>
internal sealed record FloatingStateEvent(List<string> Floating);

/// <summary>面板快照：整份配置 + 动作摘要表 + 正在悬浮的动作引用 + 正在运行的动作（宿主据此重建界面、菜单标签与角标）。</summary>
internal sealed record PanelSnapshot(
    PanelConfig Panel,
    List<ActionSummary> Actions,
    List<string> Floating,
    List<RunTileState> Running);

/// <summary>
/// 动作级写入：加 / 改带整份 <see cref="Dto"/>，删 / 复制带 <see cref="Id"/>，导入带 <see cref="Path"/>。
/// </summary>
/// <remarks>
/// 五条命令共用一个形状：它们都是「宿主里的面板 / 编辑器要动一个动作」，
/// 区别只在执行器做哪一件事。拆成两套请求只会让调用点各记一次。
/// </remarks>
internal sealed record ActionEditRequest(ActionDto? Dto = null, string? Id = null, string? Path = null);

/// <summary>
/// 动作级写入的答复：<see cref="Action"/> 是保存后的动作（补过 Id / 图标；删除时为 null），
/// <see cref="Error"/> 说明为什么没改成（宿主据此提示，别假装成功）。
/// 导入动作组时 <see cref="Group"/> 带回新组信息，<see cref="Action"/> 为空。
/// </summary>
internal sealed record ActionEditReply(bool Ok, ActionDto? Action, string? Error,
    BackupService.ActionGroupImportResult? Group = null);

/// <summary>
/// 显示面板。窗口句柄是「按下右键时鼠标所在的顶层窗口」（会话上下文按它算），
/// 用 <see cref="long"/> 而不是 <c>IntPtr</c>，跨 JSON 直接走整数。
/// 光标坐标是唤起瞬间的屏幕物理像素（面板据此定位；0/0 表示让宿主自己取当前光标）。
/// </summary>
internal sealed record PanelShowRequest(long Hwnd, int X, int Y, string? Page = null);

/// <summary>
/// 面板状态（宿主 → 提权进程）：钩子据此决定要不要起面板鼠标弹出手势、要不要按
/// 「点了面板外面」关掉它，并据此放行 / 吞掉 Esc。
/// </summary>
/// <remarks>
/// <para>
/// 面板在宿主里，钩子看不到那扇窗，所以状态必须整份推过来——<see cref="Open"/> 单独一个字段时，
/// 钩子只能做到「别起手势」，钉住 / 点击外部 / 菜单 / 对话框全都判不了。
/// </para>
/// <para>
/// <see cref="Hwnd"/> 用 <see cref="long"/>（跨 JSON 直接是整数），钩子在跨进程窗口上用
/// <c>GetWindowRect</c> 算矩形，所以窗口拖动不必推送。
/// </para>
/// </remarks>
internal sealed record PanelStateEvent(
    bool Open,
    bool Pinned = false,
    bool Interacting = false,
    bool Active = false,
    long Hwnd = 0,
    List<PanelMenuRect>? Menus = null,
    bool Modal = false);

/// <summary>面板上开着的一块右键菜单（含已展开的子菜单），屏幕物理像素。</summary>
internal sealed record PanelMenuRect(int Left, int Top, int Right, int Bottom);

/// <summary>
/// 宿主写过配置（宿主 → 执行器）：<see cref="Reason"/> 只进日志（<c>settings.json</c> / <c>reload</c> …）；
/// <c>reload</c> 表示整份配置被替换，执行器按整份重读（含面板）。
/// </summary>
internal sealed record ConfigChangedEvent(string Reason);

/// <summary>全屏点选器状态（宿主 → 提权进程）：true = 遮罩开着，鼠标钩子让开面板鼠标弹出手势。</summary>
internal sealed record PickerActiveEvent(bool Active);

/// <summary>
/// 关窗那一刻的输入状态（宿主 → 提权进程）：哪几个键物理上还按着，抬起时吞掉。
/// <see cref="Key"/> = 虚拟键号（Esc / Enter），0 = 没有。
/// </summary>
internal sealed record SwallowInputEvent(bool Left, bool Right, bool Middle, int Key);

/// <summary>
/// 交互截图：<see cref="Pending"/> 是 <c>CaptureOverlayWindow.PendingAction</c> 的枚举名
/// （<c>None</c> = 普通框选，其余 = 「选完就做」的快捷入口）；<see cref="WantImage"/> = 调用方还要成品图
/// （宿主把它存成 png，返回 <see cref="CaptureRunReply.File"/>）；
/// <see cref="HideOwn"/> = 抓帧前把两边的 LTools 窗口都收起来（只有编辑器试运行才传 true）；
/// <see cref="SelectionOnly"/> = 只取选区（参数框选：不出完成动作、不复制、不记采集历史）。
/// </summary>
internal sealed record CaptureRunRequest(string Pending, bool WantImage, bool HideOwn = false,
    bool SelectionOnly = false);

/// <summary>
/// 交互截图的结果。<see cref="Exit"/> = <c>captured</c> / <c>cancelled</c> / <c>recording</c>
/// （录屏不是取消：那一次没有成品图）；<see cref="File"/> 只在要图时有，是 <c>cache/screenshots</c> 里的 png。
/// </summary>
internal sealed record CaptureRunReply(string Exit, int X, int Y, int W, int H, string? File);

/// <summary>直接截图（当前显示器 / 前台窗口）：物理像素矩形 + 场景键 + 来源文案。</summary>
internal sealed record CaptureDirectRequest(int X, int Y, int W, int H, string Source, string Scenario);

/// <summary>直接截图的结果；失败原因原样带回来（调用方是功能入口，由 <c>FeatureRunner</c> 弹提示）。</summary>
internal sealed record CaptureDirectReply(bool Ok, string? Error);

/// <summary>
/// 贴一张图到屏幕上。<see cref="Path"/> = 已解析好的绝对路径；<see cref="X"/> / <see cref="Y"/>
/// 都给 = 左上角的屏幕物理坐标，都空 = 光标所在显示器工作区居中；<see cref="Scale"/> 空 = 窗口默认
/// （显示原尺寸，装不下等比缩小），给了 = 初始缩放比例。
/// </summary>
internal sealed record PinImageRequest(string Path, int? X = null, int? Y = null, double? Scale = null);

/// <summary>
/// 贴图结果：<see cref="Ok"/> = 窗口已经贴出；<see cref="X"/> / <see cref="Y"/> / <see cref="W"/> / <see cref="H"/>
/// 是窗口的**实际**屏幕矩形（物理像素，来自 <c>GetWindowRect</c>）；失败时 <see cref="Error"/> 带原因。
/// </summary>
internal sealed record PinImageReply(bool Ok, int X, int Y, int W, int H, string? Error);

/// <summary>
/// 要打开的截图相关窗口 / 要执行的那条贴图命令（<see cref="Target"/> 取值见 <c>CaptureWindows</c>）。
/// <see cref="Arg"/> / <see cref="Hwnd"/> 只给「贴图快捷键」用：动作名 + 哪张贴图。
/// </summary>
internal sealed record CaptureWindowEvent(string Target, string? Arg = null, long Hwnd = 0);

/// <summary>要打开的那份操作指南（<c>guides/&lt;id&gt;/</c>）。</summary>
internal sealed record GuideOpenEvent(string Id);

/// <summary>全局快捷键的挂起状态：<see cref="OnlyRef"/> = 唯一还放行的那条（null = 全挂起）。</summary>
internal sealed record InputSuspendEvent(bool Suspended, string? OnlyRef);

/// <summary>快捷键录入框在等按键（<see cref="Capturing"/>）：钩子整体让路，按键交给宿主的输入框。</summary>
internal sealed record InputCaptureEvent(bool Capturing);

/// <summary>一张贴图的状态变化（<see cref="State"/> 取值见 <c>PinStates</c>）。</summary>
internal sealed record PinStateEvent(long Hwnd, string State);

/// <summary>
/// 贴图的右键菜单开 / 关了（宿主 → 提权进程）。
/// </summary>
/// <remarks>
/// 只带一个「开着没」：贴图不抢焦点，菜单 popup 拿不到「窗口之外」的鼠标捕获，WPF 自己的点外关闭
/// 永远不触发；钩子只是**发现者**——菜单开着时把每一下按下的坐标送回去（<see cref="PinMenuClickEvent"/>），
/// 关不关由宿主按真实 WPF 状态判。钩子这边算矩形会在「菜单被别的窗口盖住」时判错。
/// </remarks>
internal sealed record PinMenuEvent(bool Open);

/// <summary>
/// 贴图窗口与隐藏手柄的物理屏幕矩形（宿主 → 提权进程）：每 4 个一组 L/T/R/B。
/// 中键按下时钩子按这份快照让路，不碰 WPF、不查进程。
/// </summary>
internal sealed record PinOverlayEvent(int[] Rects);

/// <summary>
/// 贴图菜单开着时的一下鼠标按下（提权进程 → 宿主）：屏幕物理像素坐标。
/// </summary>
/// <remarks>
/// 钩子不在自己的线程上判几何：宿主是窗口的东家，<c>WindowFromPoint</c> 能看出这一下到底给了谁
/// （菜单自己 / 盖在菜单上面的别的窗口 / 贴图本体），据此决定关不关。判定落在
/// <c>CapturePinManager.CloseMenuOnClick</c>，冒烟直接调它验行为。
/// </remarks>
internal sealed record PinMenuClickEvent(int X, int Y);

/// <summary>贴图接管状态里的三种变化。</summary>
internal static class PinStates
{
    /// <summary>点过这张贴图：键盘交给它。</summary>
    public const string Engage = "engage";

    /// <summary>指针离开 / 又点别处：不再接管。</summary>
    public const string Release = "release";

    /// <summary>这张贴图关了：把它从执行器的镜像里摘掉。</summary>
    public const string Closed = "closed";
}

/// <summary>
/// 录屏条发布的快捷键快照（宿主 → 提权进程）：<see cref="Hot"/> = 指针停在条上，
/// 其余是 <c>RecordShortcutState</c> 里决定「这个键能不能触发」的几个状态。
/// </summary>
/// <remarks>
/// 录屏条在宿主里、钩子在提权进程，所以匹配要用到的状态必须随快照送过来——
/// 别让钩子那边去读一份「自己猜的」默认状态（那样暂停 / 收尾期间会放行不该放行的键）。
/// </remarks>
internal sealed record RecordKeysEvent(
    bool Hot,
    bool Recording,
    bool Paused,
    bool Busy,
    bool HasLastRecord,
    bool ExportRowVisible,
    bool AreaHistory,
    bool CanUndo,
    bool CanRedo,
    bool DrawingAllowed);

/// <summary>
/// 长截图占用输入（宿主 → 提权进程）：<see cref="Active"/> 时钩子只观察目标窗口里的滚轮，
/// 并把 Esc / Enter / 空格交给拼接流程；矩形是目标窗口（虚拟桌面物理像素，与截图 / 注入同一套）。
/// </summary>
internal sealed record ScrollCaptureEvent(bool Active, int Left = 0, int Top = 0, int Right = 0, int Bottom = 0);

/// <summary>钩子观察到的长截图输入（提权进程 → 宿主）。<see cref="Kind"/> 取值见 <see cref="ScrollInputKinds"/>；
/// <see cref="Delta"/> 只对滚轮有效（原始 WHEEL_DELTA，正数往上）。</summary>
internal sealed record ScrollInputEvent(string Kind, int Delta = 0);

/// <summary>长截图输入的来源：手动滚轮 / 完成 / 放弃 / 开关自动滚动。</summary>
internal static class ScrollInputKinds
{
    public const string Wheel = "wheel";
    public const string Finish = "finish";
    public const string Cancel = "cancel";
    public const string AutoScroll = "auto";
}

/// <summary>
/// 执行一个动作 / 内置功能。引用形如 <c>01abc…</c>（动作 Id）或 <c>common.capture</c>（内置功能）。
/// <c>Source</c> 是 <c>RunSource</c> 的枚举名（宿主不直接引用它，字符串最省事）。
/// </summary>
internal sealed record RunActionRequest(string Reference, int X, int Y, string Source, string? ScriptEntry = null);

/// <summary>
/// 面板的结构与执行类操作（**只剩提权进程才做得了的**）。建 / 改 / 删 / 复制动作本身走
/// <c>action.add</c> 那一组（M3-5c-2 起面板与编辑器都在宿主里，不再绕 <c>panel.op</c>）。
/// </summary>
internal static class PanelOps
{
    /// <summary>悬浮 / 取消悬浮一个动作（悬浮窗在提权进程）。</summary>
    public const string Float = "float";

    /// <summary>
    /// 停掉某个动作当前所有运行（面板磁贴右键「停止运行」；<see cref="ActionOpRequest.Id"/> = 动作 Id）。
    /// 普通 + 常驻都停，并撤掉它在队列里还排着的那一条。
    /// </summary>
    public const string StopAction = "stopAction";

    /// <summary>整组悬浮到桌面。</summary>
    public const string FloatGroup = "floatGroup";

    /// <summary>关掉桌面上全部悬浮项（设置 → 面板管理那个「全部关闭」按钮）。</summary>
    public const string FloatCloseAll = "floatCloseAll";

    /// <summary>试放一个键鼠回放（<see cref="ActionOpRequest.Id"/> = 动作 Id）。</summary>
    public const string ReplayMacro = "replayMacro";

    /// <summary>开始录制键鼠回放（录完新建一个动作；编辑器里的「重新录制」走 <c>macro.record</c>）。</summary>
    public const string RecordMacro = "recordMacro";

    /// <summary>把动作复制进暂存区（草稿写 staging/）并打开暂存区。</summary>
    public const string EditInStash = "editInStash";

    /// <summary>暂存区：在编辑器里打开草稿（<see cref="ActionOpRequest.Id"/> = 草稿 Id）。</summary>
    public const string StashOpen = "stashOpen";

    /// <summary>暂存区：试运行草稿。</summary>
    public const string StashRun = "stashRun";

    /// <summary>暂存区：采纳草稿（<see cref="ActionOpRequest.Kind"/> = <c>new</c> / <c>replace</c>）。</summary>
    public const string StashPromote = "stashPromote";

    /// <summary>暂存区：删除一份草稿。</summary>
    public const string StashDelete = "stashDelete";

    /// <summary>暂存区：清空全部草稿。</summary>
    public const string StashClear = "stashClear";
}

/// <summary>
/// 一次面板操作。字段按操作取用：悬浮整组 / 暂存区建草稿要 <see cref="GroupId"/>；
/// 悬浮 / 编辑草稿 / 试放键鼠回放要 <see cref="Id"/>；暂存区采纳要 <see cref="Kind"/>；
/// 录制键鼠回放不用 <see cref="Id"/> / <see cref="Name"/>。
/// </summary>
internal sealed record ActionOpRequest(
    string Op,
    string? Id = null,
    string? GroupId = null,
    string? Kind = null,
    string? Name = null,
    bool Topmost = false);
