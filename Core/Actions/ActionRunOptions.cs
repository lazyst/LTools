namespace LTools.Core.Actions;

/// <summary>一次运行的参数与预算。</summary>
public sealed class ActionRunOptions
{
    /// <summary>停止热键 / 外部取消。</summary>
    public CancellationToken Token { get; init; }

    /// <summary>当前运行的 <c>runId</c>（run.wait / run.stop 拒绝等自己、run.start 记父运行）。</summary>
    public string RunId { get; init; } = "";

    /// <summary>当前动作的 Id（run.start 记祖先链、拒绝自调用）。</summary>
    public string ActionId { get; init; } = "";

    /// <summary>从顶层到当前动作父级的 ActionId 链（不含当前动作）。</summary>
    public IReadOnlyList<string> AncestorActionIds { get; init; } = Array.Empty<string>();

    /// <summary>从顶层到父运行的 runId 链（不含自己）；停运行族时按 runId 命中孙运行。</summary>
    public IReadOnlyList<string> AncestorRunIds { get; init; } = Array.Empty<string>();

    /// <summary>
    /// 试运行（整段独占输入）：<c>run.start</c> / <c>run.wait</c> / <c>run.stop</c> 一律拒绝，
    /// 否则子运行会等父运行持有的独占输入闸，父子互锁。
    /// </summary>
    public bool IsTrial { get; init; }

    /// <summary>
    /// 顶层遇到 <c>flow.return</c> 视为正常结束（子动作试跑用）。默认 false：
    /// 普通动作里出现「返回」仍是错误。
    /// </summary>
    public bool AllowReturn { get; init; }

    /// <summary>面板唤起时记录的光标坐标（0 = 运行时取当前位置）。</summary>
    public int CursorX { get; init; }

    public int CursorY { get; init; }

    /// <summary>单次运行最多执行的步骤数（循环体里的步骤也算）。</summary>
    public int MaxSteps { get; init; } = 100_000;

    /// <summary>单个循环最多执行的轮次。</summary>
    public int MaxLoopIterations { get; init; } = 20_000;

    /// <summary>单次运行最长时长。</summary>
    public TimeSpan MaxDuration { get; init; } = TimeSpan.FromMinutes(30);

    /// <summary>
    /// 子运行从父运行继承的剩余预算（并行分支用）。非空时覆盖
    /// <see cref="MaxSteps"/> / <see cref="MaxLoopIterations"/> / <see cref="MaxDuration"/>。
    /// </summary>
    public RunBudget? Budget { get; init; }

    /// <summary>
    /// 运行路径根（默认空 = <c>/steps/N</c>）。并行分支传父步骤路径 + <c>/branches/N</c>，
    /// 让子运行的 <see cref="StepTrace.Path"/> 与父运行的位置表 / 编辑器高亮对得上。
    /// </summary>
    public string? PathPrefix { get; init; }

    /// <summary>
    /// 常驻运行：不设时间 / 步数 / 循环轮次上限（<see cref="MaxDuration"/> / <see cref="MaxSteps"/> /
    /// <see cref="MaxLoopIterations"/> 都不生效），慢步骤看门狗也关掉。
    /// 停止令牌与单次停止仍然有效；只给动作声明了 <c>resident</c> 的正式运行用。
    /// </summary>
    public bool Unlimited { get; init; }

    /// <summary>
    /// 记录脚本写回的变量（测试面板「变量变化」页）。打开后 <see cref="OnVariableChanged"/> 会在每次
    /// <c>lt.Vars.Set*</c> 且值真的变化时回调；步骤之外的变量写入不受影响。
    /// </summary>
    public bool CaptureVariables { get; init; }

    /// <summary>脚本写变量时的回调（只有 <see cref="CaptureVariables"/> 为真时触发）。</summary>
    public Action<VariableChange>? OnVariableChanged { get; init; }

    /// <summary>诊断日志回调（不依赖 UI）。</summary>
    public Action<string>? Log { get; init; }

    /// <summary>
    /// 这次运行要跑的脚本动作入口方法（<c>[ActionMenu]</c> 点击时带方法名）。
    /// 空 = 步骤声明的 <c>entry</c>，再空 = <c>Main</c>。只对 <c>script.action</c> 有效。
    /// </summary>
    public string? ScriptEntry { get; init; }

    /// <summary>
    /// 用户需要知道的运行期提醒（子动作声明了输出却没赋值、代码与代码文件都给等）。
    /// 为空时退回 <see cref="Log"/>；正式运行接到 <c>AppLog.Warn</c>，默认日志级别下也留得下来。
    /// 和 <see cref="Log"/> 分开：诊断日志量大、默认不进日志文件，提醒不能跟着一起沉掉。
    /// </summary>
    public Action<string>? Warn { get; init; }

    /// <summary>
    /// 每一步结束时的轨迹回调（成功 / 失败 / 失败继续 / 被停止）。在后台线程同步调用，
    /// **不要在这里做重活**；抛出的异常会被引擎吞掉，不影响动作本身。
    /// </summary>
    public Action<StepTrace>? StepTrace { get; init; }

    /// <summary>
    /// 只从这个步骤路径开始执行（<c>/steps/2</c>）；空 = 从头。编辑器「从选中行开始试运行」用。
    /// 只支持顶层步骤：路径指向分支内部时前面的步骤会被跳过，等于什么都不跑。
    /// </summary>
    public string? StartPath { get; init; }

    /// <summary>
    /// 执行到这个步骤路径之前停下（<c>/steps/2</c>）；空 = 不设停止点。
    /// MCP 的「分步真跑」用：先跑前半段，把提交 / 删除这类不可逆步骤留到最后一轮。
    /// </summary>
    public string? StopBeforePath { get; init; }

    /// <summary>
    /// 每开始一步回调一次（执行计数从 1 开始，循环每轮都算）。用于进度提示 / 运行指示器；
    /// 在后台线程上同步调用，**不要在这里做重活**。位置号见 <see cref="StepPositions"/>。
    /// </summary>
    public Action<int>? StepStarted { get; init; }

    /// <summary>
    /// 步骤路径 → 位置（扁平步号 + 层级链）。空 = 引擎按 <see cref="ActionProgram.Steps"/> 现算。
    /// 「只运行选中」压紧成临时动作时，编辑器把临时路径映射回**原位置**后传进来，
    /// 这样轨迹里的 <c>#5</c> 永远指编辑器里的第 5 步。
    /// </summary>
    public IReadOnlyDictionary<string, StepPosition>? StepPositions { get; init; }

    /// <summary>
    /// 全局子动作解析（id → 定义）；缺省从数据根 <c>subactions/</c> 读取。
    /// </summary>
    public Func<string, SubActionDef?>? SubActionResolver { get; init; }

    /// <summary>
    /// 运行开始前注入的初始变量（自动触发的事件输出 / <c>ActionParam</c>）。
    /// 只覆盖变量表里**已声明**的同名变量，按声明类型 Coerce；未声明的忽略并记一条诊断日志。
    /// 编辑器试运行不传，行为不变。见 <c>docs/triggers.md</c>。
    /// </summary>
    public IReadOnlyDictionary<string, Value>? InitialVariables { get; init; }

    /// <summary>
    /// 本次运行的起始资源根（动作 / 草稿的 <c>files/</c> 目录）。
    /// 图片的相对路径先在它下面找，再走常规顺序（见 <c>ImageLibrary.Resolve</c>）；
    /// 进入公共子动作后会切到它自己的 <c>subactions/&lt;id&gt;/files</c>，返回时恢复。
    /// </summary>
    public string? ResourceRoot { get; init; }

    /// <summary>
    /// 截图前把 LTools 自己的窗口收起来。**默认不收**（2026-11-26 按用户要求改）：
    /// 面板 / 悬浮 / 贴图留在画面上，才能把它们本身截进去；
    /// 只有从动作编辑器发起的试运行才传 <c>true</c>——那时编辑器正挡着要截的地方。
    /// </summary>
    public bool HideOwnWindows { get; init; }

    /// <summary>
    /// 单步运行超过这个时长就回调一次 <see cref="OnSlowStep"/>（默认 30 秒；≤ 0 = 关掉）。
    /// 只是**看得见**，不杀线程：真正卡在 UIA / OCR / 大文件里的调用只能等它自己返回。
    /// </summary>
    public TimeSpan SlowStepWarn { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// 慢步骤回调：在计时器线程上触发，同一步（按步骤路径）每次运行只报一次。
    /// **不要在这里做重活**，抛出的异常会被引擎吞掉。
    /// </summary>
    public Action<SlowStepInfo>? OnSlowStep { get; init; }

    /// <summary>
    /// 进入 / 离开「等用户操作」阶段（<c>ui.xaml</c> 窗口、参数框）。
    /// 运行侧据此把指示器从「自动化中」切成安静态；这段时间也不计入慢步骤与运行时长。
    /// </summary>
    public Action<bool>? OnUserWait { get; init; }
}
