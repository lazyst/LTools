using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using LTools.Core;
using LTools.Core.Running;
using LTools.Core.Share;
using LTools.Features;
using LTools.Features.CapturePro;

namespace LTools.Config;

/// <summary>超级面板鼠标弹出方式与阈值。</summary>
public sealed class SuperPanelConfig
{
    /// <summary>鼠标弹出总开关：管长按右键 / 按住右键移动 / 鼠标中键三种方式；CapsLock+T 与托盘打开不受它限制。</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>长按右键弹出（默认开）。</summary>
    public bool LongPressEnabled { get; set; } = true;

    /// <summary>长按阈值（ms，可调 100–800）。</summary>
    public int LongPressThresholdMs { get; set; } = 150;

    /// <summary>按住右键移动弹出（默认关）。</summary>
    public bool RightDragEnabled { get; set; }

    /// <summary>按住右键移动阈值（物理像素，可调 4–24）。</summary>
    public int RightDragThresholdPx { get; set; } = 10;

    /// <summary>鼠标中键按下弹出（默认关）。</summary>
    public bool MiddleClickEnabled { get; set; }
}

/// <summary>键鼠回放录制配置（见 <c>Features/MacroRecorder.cs</c>）。</summary>
public sealed class MacroConfig
{
    /// <summary>总开关：关闭后录制热键完全不介入。</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// 录制时保留 LTools 的键盘快捷键（CapsLock 组合 / 已绑定热键）。默认关闭 = 透明录制：
    /// 录制期间 LTools 全部暂停，录到的就是目标程序实际收到的键。
    /// 打开后被 LTools 吃掉的键不会被录进宏；鼠标手势仍然暂停。
    /// </summary>
    public bool KeepHotkeysWhileRecording { get; set; }

    /// <summary>停止录制热键（默认 <c>capslock+f2</c>；CapsLock 前缀只在键盘钩子里匹配）。</summary>
    public string RecordHotkey { get; set; } = "capslock+f2";

    /// <summary>
    /// 停止普通动作 / 宏回放的热键（默认 <c>capslock+f3</c>）。常驻动作另用 <see cref="ResidentStopHotkey"/>。
    /// </summary>
    public string PlaybackStopHotkey { get; set; } = "capslock+f3";

    /// <summary>停止常驻动作的热键（默认 <c>capslock+f4</c>）：只停 <c>ResidentActions</c>。</summary>
    public string ResidentStopHotkey { get; set; } = "capslock+f4";

    /// <summary>
    /// 热键默认值迁移版本：0 = 旧默认（ctrl+f2 / ctrl+f3），1 = 已迁移到 CapsLock 组合。
    /// 只迁移仍等于旧默认的值，用户自定义过的不动。
    /// </summary>
    public int HotkeyDefaultsVersion { get; set; }

    /// <summary>回放前倒计时的全局默认值（ms，0 = 立即回放；录制时写进新步骤）。</summary>
    public int CountdownMs { get; set; } = 0;

    /// <summary>鼠标移动最小采样间隔（ms）。</summary>
    public int MouseSampleMs { get; set; } = 8;

    /// <summary>鼠标移动最小位移（px）。</summary>
    public int MouseSamplePx { get; set; } = 1;

    /// <summary>单次录制的最大事件数。</summary>
    public int MaxEvents { get; set; } = 200_000;

    /// <summary>回放速度倍率的全局默认值（录制时写进新步骤）。</summary>
    public double DefaultSpeed { get; set; } = 1.0;

    /// <summary>回放循环次数的全局默认值（1 = 只回放一次，1–99；-1 = 无限）。</summary>
    public int Loops { get; set; } = 1;

    /// <summary>
    /// 回放内容的全局默认值：<c>all</c> 全部 / <c>keyboard</c> 仅键盘 / <c>mouse</c> 仅鼠标。
    /// 只在录制新数据 / 新建「键鼠回放」步骤时当**初值**写进步骤，之后改这里不影响已有步骤。
    /// </summary>
    public string PlaybackContent { get; set; } = "all";
}

/// <summary>运行日志配置（见 <see cref="AppLog"/>）：写入数据根下 <c>logs/</c>，按天分文件。</summary>
public sealed class LogConfig
{
    /// <summary>是否记录运行日志（默认开启，便于用户 / agent 排查问题）。</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>记录级别：error / warn / info / debug（默认 info）。</summary>
    public LogLevel Level { get; set; } = LogLevel.info;

    /// <summary>日志保留天数（按文件修改时间清理；0 = 不自动清理）。</summary>
    public int RetentionDays { get; set; } = 14;
}

/// <summary>
/// 浏览器连接配置。
/// </summary>
public sealed class BrowserConfig
{
    /// <summary>是否允许动作控制浏览器（默认关，避免动作无提示接管浏览器）。</summary>
    public bool Enabled { get; set; }

    /// <summary>默认连接哪个浏览器：auto / chrome / edge / brave / vivaldi / chromium / firefox。</summary>
    public string DefaultBrowser { get; set; } = "auto";

    /// <summary>网页操作的默认超时（毫秒）。</summary>
    public int DefaultTimeoutMs { get; set; } = 5000;

    /// <summary>
    /// 输入方式：<c>auto</c> = 先试调试协议（真实鼠标键盘），失败回退合成事件；
    /// <c>synthetic</c> = 只用合成事件；<c>cdp</c> = 只用调试协议。
    /// </summary>
    public string InputMode { get; set; } = "auto";

    /// <summary>允许操作的站点（换行分隔，支持 * 通配）；* = 不限制。</summary>
    public string AllowedHosts { get; set; } = "*";

    /// <summary>
    /// 「打开网页」默认在后台打开（不抢焦点）：勾上后标签不切到你眼前、窗口也不抬到前台。
    /// 单个步骤仍然可以用 <c>active</c> 覆盖。
    /// </summary>
    public bool OpenInBackground { get; set; }

    /// <summary>
    /// 动作编辑器「拾取网页元素」弹窗的「自动跳转」开关（默认关）：
    /// 开启后拾取时自动把浏览器切到前台，点选结束（成功 / 取消 / 失败 / 关闭）后自动切回编辑窗口。
    /// </summary>
    public bool PickAutoJump { get; set; }
}

/// <summary>
/// 应用配置的强类型模型（内存里的聚合视图 + <c>LTools.example.json</c> 的种子形状）。
/// 磁盘上按域分成 <c>configs/*.json</c>，读写细节见 <see cref="ConfigBundle"/>；
/// 发布包只携带示例文件，升级解压不会覆盖用户配置。
/// </summary>
public sealed class AppConfig
{
    /// <summary>全局快捷键（预设组 + 绑定 + 默认名单），落在 <c>configs/hotkeys.json</c>。</summary>
    public HotkeyFile Hotkeys { get; set; } = new();

    /// <summary>全局动作清单。面板 / 快捷键 / 悬浮都引用这里的 Id。</summary>
    public List<ActionDto> Actions { get; set; } = new();

    /// <summary>超级面板开关与长按阈值（面板结构本身见 <see cref="Panel"/>）。</summary>
    public SuperPanelConfig SuperPanel { get; set; } = new();

    /// <summary>动作面板配置（全局区 + 上下文区）。</summary>
    public PanelConfig? Panel { get; set; }

    /// <summary>悬浮动作 / 悬浮分组（桌面上的置顶按钮，设计见 <c>docs/floating.md</c>）。</summary>
    public FloatingConfig? Floating { get; set; }

    /// <summary>键鼠回放录制配置。</summary>
    public MacroConfig Macros { get; set; } = new();

    /// <summary>自动触发规则（<c>configs/triggers.json</c>，见 <c>docs/triggers.md</c>）。</summary>
    public TriggersFile Triggers { get; set; } = new();

    /// <summary>动作组（<c>configs/actiongroups.json</c>，用户自管的动作引用列表）。</summary>
    public ActionGroupFile ActionGroups { get; set; } = new();

    /// <summary>运行日志配置。</summary>
    public LogConfig Logging { get; set; } = new();

    /// <summary>录屏的默认开关（声音 / 摄像头 / 特效 / 编码器 / 录完裁剪），见 <c>RecordOptions</c>。</summary>
    public RecordOptions Record { get; set; } = new();

    /// <summary>局域网共享（端口 / 是否在共享 / 接收方式 / 单文件字节上限 / 可选令牌 / 本机临时昵称），见 <c>docs/share.md</c>。</summary>
    public ShareOptions Share { get; set; } = new();

    /// <summary>终端路径覆盖（如 gitbash）。</summary>
    public Dictionary<string, string> TerminalPaths { get; set; } = new();

    /// <summary>
    /// CapsLock 当快捷键修饰键：轻按发 Esc，按住配合其它键（<c>CapsLock+字母</c> 等）触发快捷键。
    /// 关闭后 CapsLock 走原生大小写切换，带 CapsLock 前缀的绑定也随之不匹配。
    /// 与 <see cref="SuperPanel.Enabled"/> 相互独立。
    /// </summary>
    public bool CapsLockModifier { get; set; } = true;

    /// <summary>鼠标停在屏幕边缘（<see cref="EdgeWheelVolumeEdge"/>）时滚轮调系统音量。</summary>
    public bool EdgeWheelVolume { get; set; } = true;

    /// <summary>边缘滚轮音量算哪条边（底部 / 顶部 / 上下）。</summary>
    public WheelVolumeEdge EdgeWheelVolumeEdge { get; set; } = WheelVolumeEdge.bottom;

    /// <summary>设置窗口上次所在的导航页（general/tray/actions/subactions/hotkeys/macros/triggers/superpanel/terminals/logs/ai/backup，或 superpanel-* / ai-* 具体子页），下次打开恢复。</summary>
    public string LastNavPage { get; set; } = "actions";

    /// <summary>
    /// 设置左栏「二级下拉导航」中处于展开状态的父项（<c>superpanel</c> / <c>ai</c>）。
    /// 页面本身由 <see cref="LastNavPage"/> 记；启动时当前页所在组一定会展开（否则看不出在哪个子页）。
    /// </summary>
    public List<string>? NavExpandedGroups { get; set; }

    /// <summary>
    /// 动作编辑器左栏「添加动作单元」里已折叠的分类名（如 <c>流程</c> / <c>剪贴板</c>）。
    /// **全局记忆**：换一个动作编辑、重开编辑器都沿用；只写 <c>configs/ui.json</c>。
    /// </summary>
    public List<string> ToolboxCollapsedGroups { get; set; } = new();

    /// <summary>
    /// 动作编辑器左栏已展开操作列表的模块单元键（如 <c>image</c> / <c>browser</c>）。
    /// 默认全部收起；与 <see cref="ToolboxCollapsedGroups"/> 一样是全局记忆，只写 <c>configs/ui.json</c>。
    /// </summary>
    public List<string> ToolboxExpandedUnits { get; set; } = new();

    /// <summary>
    /// 动作选择器（<c>ActionPoolPicker</c>）里「最近使用」的动作 Id，最新的在前，最多 6 条。
    /// 只在确定选择时写入（见选择器的 <c>SaveRecent</c>）。
    /// </summary>
    public List<string>? RecentActionIds { get; set; }

    /// <summary>
    /// 动作编辑器左栏「收藏」的动作单元键（<c>UnitSpec.Key</c>，如 <c>text</c>#trim）。
    /// 收藏的分组固定排在最上面，全局生效（不属于某个动作）。
    /// </summary>
    public List<string> FavoriteUnits { get; set; } = new();

    /// <summary>
    /// 动作编辑器左栏「最近使用」的动作单元键，最近的在前（最多 8 条）。
    /// 真正插进动作时记一次；只在 <c>configs/ui.json</c> 里，丢了不影响功能。
    /// </summary>
    public List<string> RecentUnits { get; set; } = new();

    /// <summary>
    /// 动作编辑器右栏「参数抽屉」的宽度（DIP；0 = 用默认 440）。
    /// 拖动中间那条分隔条时记下来，下次打开编辑器沿用；只在 <c>configs/ui.json</c> 里。
    /// </summary>
    public double EditorDrawerWidth { get; set; }

    /// <summary>动作编辑器左栏是否收起（默认展开）。</summary>
    public bool EditorLeftCollapsed { get; set; }

    /// <summary>动作编辑器右栏是否收起（默认展开）。</summary>
    public bool EditorRightCollapsed { get; set; }

    /// <summary>
    /// 动作编辑器试运行面板的高度占中栏高度的比例（0 = 没拖过，用默认 220）。
    /// 拖面板顶部那条细线时记下来，下次打开编辑器沿用；只在 <c>configs/ui.json</c> 里。
    /// 存比例而不是像素：换窗口大小 / 换屏幕时面板和高一截的步骤列表比例不变。
    /// </summary>
    public double EditorRunPanelRatio { get; set; }

    /// <summary>
    /// 动作编辑器「切走自动保存」开关：开启时切换步骤 / 切走窗口 / 关闭编辑器自动保存修改，
    /// 关闭后由用户手动保存。默认开启；只在 <c>configs/ui.json</c> 里。
    /// </summary>
    public bool EditorAutoSaveOnLeave { get; set; } = true;

    /// <summary>
    /// 「选择应用 / 程序」最近用过的目标（exe 路径或 AUMID），最近的在前（最多 12 条）。
    /// 只影响选择器里的排序；只在 <c>configs/ui.json</c> 里。
    /// </summary>
    public List<string>? RecentApps { get; set; }

    /// <summary>
    /// 脚本动作窗口代码区 / 输出区的字号（12–20；0 = 默认 16）。「设置 ▾」菜单、
    /// <c>Ctrl+滚轮</c>、<c>Ctrl+加号/减号</c> 改的都是这一个值，只在 <c>configs/ui.json</c> 里。
    /// 只影响这扇窗口，不改动作编辑器等其它地方的字号。
    /// </summary>
    public double ScriptEditorFontSize { get; set; }

    /// <summary>
    /// 贴图管理页每页几条（0 = 默认 20）。照上游 <c>interface/pinned_window_management_page_size</c>，
    /// 只在 <c>configs/ui.json</c> 里。
    /// </summary>
    public int PinPageSize { get; set; }

    /// <summary>
    /// 采集历史页每页几条（0 = 默认 20）。照上游 <c>AdPagination</c> 的 10 / 20 / 50，
    /// 只在 <c>configs/ui.json</c> 里。
    /// </summary>
    public int CaptureHistoryPageSize { get; set; }

    /// <summary>
    /// 速记窗口是否置顶（标题栏那个图钉）。默认不置顶——它是个随手记的小窗，
    /// 常驻置顶会一直压在别的程序上面；改了记住，只在 <c>configs/ui.json</c> 里。
    /// </summary>
    public bool QuickNoteTopmost { get; set; }

    /// <summary>
    /// 速记上次查看的分类名（<c>速记/</c> 下的子目录名）。空串 = 「全部」：第一次打开、
    /// 或上次那个分类已被删掉 / 改名时都回落到这里。只在 <c>configs/ui.json</c> 里。
    /// </summary>
    public string QuickNoteCategory { get; set; } = "";

    /// <summary>
    /// 文本编辑器是否置顶（标题栏图钉）。默认不置顶——「显示」模式常拿来一边看一边干活，
    /// 顶在最前会盖住正要操作的程序；改了记住，下一扇文本编辑器沿用，只在 <c>configs/ui.json</c> 里。
    /// </summary>
    public bool TextWindowTopmost { get; set; }

    /// <summary>
    /// 文本编辑器正文字号（12–32 的阶梯；0 = 默认 16）。源码与 Markdown 预览共用这一个值，
    /// <c>Ctrl+滚轮</c>、<c>Ctrl+加号/减号</c>、<c>Ctrl+0</c> 都读写它；只在 <c>configs/ui.json</c> 里。
    /// </summary>
    public double TextWindowFontSize { get; set; }

    /// <summary>
    /// 截图工具栏的格子布局（一行一格、格内逗号分隔工具键，如 <c>pen,highlighter</c>）；
    /// 空 = 按 <c>ToolCatalog</c> 默认（每个工具一格）。见 <c>Features/CapturePro/ToolLayout</c>。
    /// </summary>
    public List<string> CaptureToolGroups { get; set; } = new();

    /// <summary>截图工具栏里被收起来的工具键（不占格子）。</summary>
    public List<string> CaptureToolHidden { get; set; } = new();

    /// <summary>
    /// 截图工具条「完成动作」的分组布局（一行一组、组内逗号分隔动作键，如 <c>recognize,qrcode</c>）；
    /// 空 = 按默认分组。见 <c>Features/CapturePro/CaptureActionLayout</c>。
    /// </summary>
    public List<string> CaptureActionGroups { get; set; } = new();

    /// <summary>截图工具条里被收起来的完成动作键（不占位置）。</summary>
    public List<string> CaptureActionHidden { get; set; } = new();

    /// <summary>上次用过的绘图工具（「记住上次工具」打开时开新会话用它）。</summary>
    public string? CaptureLastTool { get; set; }

    /// <summary>截图 Pro 的样式记忆：每个工具家族一套。</summary>
    public CaptureStylesFile CaptureStyles { get; set; } = new();

    /// <summary>截图 Pro 的选区设置：圆角 / 阴影 / 边框 / 比例锁 / 快速集。</summary>
    public CaptureSelectionFile CaptureSelection { get; set; } = new();

    /// <summary>识别结果的在线翻译：OpenAI 兼容端点 / 模型 / 密钥 / 源与目标语言。</summary>
    public TranslationFile Translation { get; set; } = new();

    /// <summary>文字识别的默认排版 / 标点（进文字编辑时先应用一次）。</summary>
    public TextRecognitionFile TextRecognition { get; set; } = new();

    /// <summary>采集历史的保留策略（开关 / 永久保留 / 天数 / 条数 / 磁盘上限）。</summary>
    public CaptureHistoryFile CaptureHistory { get; set; } = new();

    /// <summary>贴图历史的保留策略（开关 / 永久保留 / 天数 / 条数 / 磁盘上限）。</summary>
    public PinnedHistoryFile PinnedHistory { get; set; } = new();

    /// <summary>悬浮工具条（开关 / 模式 / 不透明度 / 拖放行为 / 隐藏规则 / 落点 / 布局）。</summary>
    public FloatingToolbarFile FloatingToolbar { get; set; } = new();

    /// <summary>贴图文字样式的默认值（最大宽 / 字体 / 字号 / 字色 / 底色）。</summary>
    public PinTextFile PinText { get; set; } = new();

    /// <summary>贴图的行为开关（现在只有「拖动抖动隐藏同组其他贴图」）。</summary>
    public PinToScreenFile PinToScreen { get; set; } = new();

    /// <summary>拼图默认设置（方向 / 尺寸方式 / 外边距 / 间距 / 背景色 / 宫格行列）。</summary>
    public CollageFile Collage { get; set; } = new();

    /// <summary>快速搜索/打开：搜索引擎与浏览器（运行期缓存 <see cref="AppState.QuickSearch"/>）。</summary>
    public QuickSearchFile QuickSearch { get; set; } = new();

    /// <summary>截图 Pro 的全局设置（「延时截图」的等待秒数 + 覆盖层指针动作）。</summary>
    public ScreenshotFile Screenshot { get; set; } = new();

    /// <summary>截图 Pro 的四张快捷键表（覆盖层 / 绘图 / 贴图 / 录屏），只存改过的项。</summary>
    public CaptureShortcutsFile CaptureShortcuts { get; set; } = new();

    /// <summary>绘制行为（自动选中 / 快速选择 / 记住上次工具 / 工具组首按钮）。</summary>
    public DrawingFile Drawing { get; set; } = new();

    /// <summary>截图输出：格式 / 质量 / 压缩 / 目录 / 文件名模板 / 另存为对话框 / 自动保存。</summary>
    public ExportFile Export { get; set; } = new();

    /// <summary>
    /// 动作运行结束后的提示策略：只在失败时（默认）/ 成功也提示。
    /// 失败提示停留 15 秒后自动消失，预算超限自动停止也走失败提示。
    /// </summary>
    public RunNoticeMode RunNotice { get; set; } = RunNoticeMode.onFailure;

    /// <summary>
    /// 是否在屏幕顶部显示运行提示窗（录制 / 回放倒计时 / 动作运行 / 宏回放，默认开）。
    /// 关掉后整条 <c>RecordingIndicatorWindow</c> 都不显示，仍可从托盘 / 运行列表查看和停止；
    /// 不影响失败提示与停止热键。
    /// </summary>
    public bool ShowRunIndicator { get; set; } = true;

    /// <summary>浏览器连接：扩展安装状态、默认浏览器、超时与站点白名单。</summary>
    public BrowserConfig Browser { get; set; } = new();

    /// <summary>
    /// 动作运行时的档位与上限（独占 / 互操作 / 排队 / 并发）。
    /// 运行期缓存是 <see cref="AppState.ActionRun"/>；钩子只读那份，见 <c>docs/runtime.md</c>。
    /// </summary>
    public ActionRunConfig ActionRun { get; set; } = ActionRunConfig.Default;

    /// <summary>提示卡片的默认落点（右下角，与系统通知一致）；所有未覆盖位置的提示都跟它走。</summary>
    public ToastPosition ToastPosition { get; set; } = ToastPosition.bottomRight;

    /// <summary>左键双击托盘图标的行为（打开设置窗口并停在某页）。见 <see cref="TrayDoubleClickAction"/>。</summary>
    public TrayDoubleClickAction TrayDoubleClick { get; set; } = TrayDoubleClickAction.settings;

    /// <summary>
    /// 右键托盘菜单（条目 / 顺序，存 <c>configs/ui.json</c>）；<c>null</c> = 默认菜单。
    /// 见 <c>docs/tray.md</c>。
    /// </summary>
    public TrayMenuFile? TrayMenu { get; set; }

    /// <summary>
    /// 「Python 脚本」默认用哪个解释器：空 = 自动（PATH 上的 <c>python.exe</c> → <c>py -3</c>）；
    /// 否则是 <c>python.exe</c> 的完整路径（venv / conda 里的也行）。步骤自己的「解释器」优先。
    /// </summary>
    public string PythonInterpreter { get; set; } = "";

    /// <summary>
    /// 本次加载是否因用户配置不可读 / 损坏而回退到默认值。回退值只用于本次运行，
    /// 写盘前必须重新用 <see cref="LoadStrict"/> 读取，避免覆盖用户原文件。
    /// </summary>
    [JsonIgnore]
    public bool LoadFailed { get; internal set; }

    /// <summary>读失败（含被占用 / 共享冲突）时的重试次数与间隔——开机自启瞬间配置常被 AV / 索引器短暂占用。</summary>
    private const int ReadRetries = 15;
    private const int ReadRetryDelayMs = 200;

    /// <summary>
    /// 加载配置：合并 <c>configs/</c> 下的 7 个域文件（路径按 <paramref name="path"/> 同级的 <c>configs/</c> 解析）。
    /// 域文件不存在时从旧 <c>LTools.json</c> / 同目录示例回填；已有文件读失败（占用）会退避重试，
    /// 仍失败则按域回退默认值并置 <see cref="LoadFailed"/>——**写盘必须走 <see cref="LoadStrict"/>**
    /// （<see cref="ConfigIO"/> 与各域 store 都已如此），绝不把回退值写回磁盘。
    /// </summary>
    public static AppConfig Load(string path) => ConfigBundle.Load(path);

    /// <summary>
    /// 严格加载（写配置前使用）：**已存在**的域文件无法解析时抛出，不回退默认值。
    /// 这样一次读取失败不会让后续「读-改-写」把用户的动作清单覆盖成默认值。
    /// </summary>
    public static AppConfig LoadStrict(string path) => ConfigBundle.LoadStrict(path);

    /// <summary>
    /// 清理不可读配置留下的 <c>.bad-*</c> 现场副本（每个域文件各留最近 3 份）。
    /// </summary>
    internal static void PruneBrokenBackups(string path, int keep = 3) =>
        ConfigBundle.PruneAllBrokenBackups(path, keep);

    /// <summary>保存配置：逐域写回，内容没变的文件不动。</summary>
    public void Save(string path) => ConfigBundle.Save(path, this);
}
