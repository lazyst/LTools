using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using LTools.Core;
using LTools.Core.Actions;
using LTools.Core.Storage;
using LTools.Features;
using LTools.Views.Controls;

namespace LTools.Views;

/// <summary>
/// 动作编辑器（W4）：左「工具箱」· 中「步骤」· 右「变量 + 属性」。
/// </summary>
/// <remarks>
/// <para>
/// 步骤是**扁平行**：嵌套用缩进 +「否则 / 结束如果 / 结束循环」标记行表达；
/// 空分支有一行可选的占位行，选中后从左侧添加即可插进该分支。
/// </para>
/// <para>
/// 工具箱完全由 <see cref="StepRegistry"/> 的 <see cref="UnitSpec"/> 生成：
/// 新增一个动作单元不需要改这个窗口（W4 验收）。
/// </para>
/// <para>保存契约不变：<see cref="Result"/> 由调用方 <c>ActionWrites.Add</c> / <c>Update</c> 落盘。</para>
/// </remarks>
public partial class ActionEditorWindow : Window
{
    /// <summary>宿主的动作库维护用：有编辑器开着时，编辑中的新图 / 新目录还没落盘，清理必须让路。</summary>
    private static int _openCount;
    private bool _countedOpen;

    public static bool AnyOpen => Volatile.Read(ref _openCount) > 0;

    private readonly ActionDto? _draft;

    /// <summary>当前编辑目标（动作 / 动作内子动作 / 公共子动作）。切换时整套 UI 跟着重建。</summary>
    private ActionProgram _program;

    /// <summary>动作本体；独立子动作窗口（<see cref="ForSubAction"/> / <see cref="ForLocalSubAction"/>）为 null。</summary>
    private readonly ActionProgram? _actionProgram;

    /// <summary>当前子动作；动作模式为 null。</summary>
    private SubActionDef? _subDef;

    /// <summary>当前子动作是动作内的（false = 公共子动作）。</summary>
    private bool _isLocalSub;

    /// <summary>本地子动作所属的动作（校验 / 试运行解析同动作其他子动作用）。</summary>
    private ActionProgram? _localOwner;

    private bool _isSubAction => _subDef != null;
    private readonly ObservableCollection<StepRow> _rows = new();
    private readonly List<VariableRowUi> _variables = new();
    private readonly DragVisuals _dragGhost;

    /// <summary>右栏（变量页）宽度：抽屉收起时回到这个值。动作与子动作都有「方向」列，统一 360。</summary>
    private const double VariablesColumnWidth = 360;

    /// <summary>
    /// 编辑期的资源根（动作 / 子动作 / 草稿的 <c>files/</c>）：框选 / 选图 / 粘贴写进这里，
    /// 试运行与校验也把它交给图片解析，所以 <c>files/x.png</c> 能直接找到。
    /// </summary>
    /// <remarks>
    /// 记住打开时目录是否存在：本次会话新建的根在「不保存」关闭时整个删掉，
    /// 别给新建动作留下 <c>actions/&lt;id&gt;/files</c> 空壳（崩溃残留由启动清理收）。
    /// </remarks>
    public string? ResourceRoot
    {
        get => _resourceRoot;
        set
        {
            _resourceRoot = value;
            _resourceRootExisted = !string.IsNullOrWhiteSpace(value) && Directory.Exists(value);
        }
    }

    private string? _resourceRoot;
    private bool _resourceRootExisted;

    // —— 试运行 ——
    private readonly ObservableCollection<TraceRow> _traceRows = new();
    private readonly ObservableCollection<SnapshotRow> _snapshotRows = new();
    private readonly List<StepTrace> _pendingTraces = new();
    private readonly Dictionary<string, TraceRow> _traceRowsByPath = new(StringComparer.Ordinal);
    private readonly Dictionary<string, StepRow> _traceTargets = new(StringComparer.Ordinal);

    /// <summary>上一次试运行结束时各变量的完整文本（「本次 / 上次」对比用，关窗即丢）。</summary>
    private readonly Dictionary<string, string> _previousValues = new(StringComparer.OrdinalIgnoreCase);
    private DispatcherTimer? _traceFlush;
    private bool _running;

    /// <summary>程序化改变量类型时置位，避免被当成「用户改过」。</summary>
    private bool _syncingKinds;

    /// <summary>改名时同步过步骤引用：等变量名输入框失焦后重建步骤列表（别在每次按键时重建）。</summary>
    private bool _renameTouchedSteps;

    // 拖动排序（子步骤跟着走；标记行 / 空分支占位行不是落点）
    private StepRow? _dragRow;

    /// <summary>这次拖动要移动的行：按在已选中的行上时是整组，否则只有按下的那一行。</summary>
    private List<StepRow> _dragRows = new();

    private int _dragRowIndex;
    private Point _dragOrigin;
    private bool _dragPending;
    private bool _dragging;
    private Border? _insertLine;
    private (List<Step> List, int Index)? _dropTarget;

    private bool _closed;

    // 从工具箱拖动作单元 / 操作进步骤列表（松手按默认参数直接插入）
    private UnitCatalogEntry? _unitEntry;
    private FrameworkElement? _unitSource;
    private Point _unitOrigin;
    private Point _unitPoint;
    private bool _unitPending;
    private bool _unitDragging;
    private bool _suppressUnitClick;
    private DropSpot? _unitDrop;
    private DispatcherTimer? _unitScroll;
    private readonly SearchDebounce _toolboxSearchDebounce;

    public ActionEditorWindow(string title, ActionDto? existing)
        : this(title, existing, null) { }

    /// <summary>
    /// 编辑全局子动作（变量多一列「方向」，用来标记输入 / 输出）。
    /// id 为空时自动生成——id 是对外调用名，生成后不再让用户随手改。
    /// </summary>
    public static ActionEditorWindow ForSubAction(string title, SubActionDef? existing)
    {
        var def = existing?.Clone() ?? new SubActionDef();
        if (string.IsNullOrWhiteSpace(def.Id)) def.Id = SubActionStore.NewId();
        return new ActionEditorWindow(title, null, def)
        {
            ResourceRoot = SubActionStore.ResourceRootFor(def.Id),
        };
    }

    /// <summary>
    /// 编辑一个**动作内**子动作：id 用动作内 slug（如 <c>sub1</c>），不写全局库；
    /// 保存后由调用方放回 <see cref="ActionProgram.SubActions"/>。
    /// </summary>
    public static ActionEditorWindow ForLocalSubAction(string title, SubActionDef? existing, ActionProgram owner)
    {
        ArgumentNullException.ThrowIfNull(owner);

        var def = existing?.Clone() ?? new SubActionDef();
        if (string.IsNullOrWhiteSpace(def.Id)) def.Id = NextLocalId(owner);
        return new ActionEditorWindow(title, null, def, owner);
    }

    /// <summary>
    /// 动作内下一个可用的 slug：<c>sub-xxxxxx</c>。
    /// 带随机后缀，避免「删掉 sub1 再新建一个」把旧的悬空引用悄悄接走。
    /// </summary>
    internal static string NextLocalId(ActionProgram owner)
    {
        var used = new HashSet<string>(
            owner.SubActions.Select(s => (s.Id ?? "").Trim()), StringComparer.OrdinalIgnoreCase);

        for (int i = 0; i < 100; i++)
        {
            string id = "sub-" + Guid.NewGuid().ToString("N")[..6];
            if (!used.Contains(id)) return id;
        }

        return "sub-" + Guid.NewGuid().ToString("N");
    }

    private ActionEditorWindow(string title, ActionDto? existing, SubActionDef? subAction,
        ActionProgram? localOwner = null)
    {
        InitializeComponent();
        IconPicker.SelectedIconChanged += (_, _) => UpdateIconPreview();
        UpdateRightPages();
        WindowChromeHelper.FixMaximize(this);
        _toolboxSearchDebounce = new SearchDebounce(150, BuildToolbox);

        _subDef = subAction;
        _localOwner = localOwner;
        _isLocalSub = localOwner != null;

        if (_isSubAction)
        {
            // 子动作与动作同构：步骤 + 变量，差别只在变量的「方向」标记。
            _program = new ActionProgram
            {
                Id = subAction!.Id,
                Name = subAction.Name,
                Icon = subAction.Icon,
                Description = subAction.Description,
            };
            foreach (var variable in subAction.Variables) _program.Variables.Add(variable.Clone());
            foreach (var step in subAction.Steps) _program.Steps.Add(step.Clone());
            _draft = null;

            IconSection.Visibility = Visibility.Collapsed;
            UpdateCodeHint();
            EmptyHint.Text = "（空子动作）从左侧点一个动作单元开始，例如：设置变量 → 提示弹窗";
        }
        else if (existing != null)
        {
            _draft = existing.Clone();
            _program = _draft.Program?.Clone() ?? new ActionProgram();
            _draft.Program = _program;
        }
        else
        {
            _draft = new ActionDto { Icon = IconCatalog.Default };
            _program = new ActionProgram();
            _draft.Program = _program;
        }

        // 只有「编辑动作」这扇窗口有导航；独立子动作窗口保持原样（左栏工具箱）。
        _actionProgram = _isSubAction ? null : _program;
        TargetNav.Visibility = _actionProgram != null ? Visibility.Visible : Visibility.Collapsed;

        // 「方向」两种编辑器都有，但含义不同：子动作是 输入 / 本地 / 输出（子动作的参数与回传），
        // 动作只有 输入 / 本地——输入 = 运行前问你（面板 / 快捷键 / 悬浮都会弹参数框，填过的记住），
        // 输出在动作里没有落点，所以不给这个选项。方向解释挂在每行的下拉上（见 AddVariableRow）。
        RightColumn.Width = new GridLength(VariablesColumnWidth);
        SetupDrawerWidth();
        SetupAutoSaveOnLeave();
        ApplyPaneState(animate: false);
        SetupRunPanelHeight();
        Deactivated += (_, _) => OnAutoSaveWindowDeactivated();

        // 窗口变窄时把右栏收回到放得下的宽度：三栏总宽超过窗口时，多出来的部分会被直接裁掉
        // （右栏右侧看不见、按钮点不到）。抽屉开着就按偏好重算，关着就只往下夹。
        EditorColumns.SizeChanged += (_, _) =>
        {
            if (DrawerOpen) ApplyDrawerWidth();
            else ClampRightColumn();
        };
        VariablesHint.Text = _isSubAction
            ? "子动作的变量：输入 = 调用方传入（可标必填、写说明）；输出 = 运行完带回；本地 = 只在子动作里用。"
            : "步骤写出的变量（输出、设置变量）会自动登记在这里。方向选「输入」的变量会在运行前问你，" +
              "填过的值会记住；「本地」直接用默认值。";
        VariableSyntaxHint.Text = VariableHelp.Syntax;
        VariableDefaultHint.Text = VariableHelp.Defaults;

        if (!string.IsNullOrWhiteSpace(title)) Title = title;
        _baseTitle = Title;
        NameBox.Text = _isSubAction ? _program.Name : _draft!.Name;
        DescriptionBox.Text = _program.Description ?? "";
        ReadRunSettings(_program);
        string? icon = _isSubAction ? _program.Icon : _draft!.Icon;
        IconPicker.SelectedIcon = string.IsNullOrWhiteSpace(icon) ? IconCatalog.Default : icon;
        UpdateIconPreview();

        StepList.ItemsSource = _rows;
        StepList.PreviewKeyDown += StepList_PreviewKeyDown;

        _dragGhost = new DragVisuals(this, GhostLayer);
        PreviewMouseMove += OnDragMove;
        PreviewMouseLeftButtonUp += OnDragUp;
        PreviewKeyDown += OnDragKeyDown;

        PreviewMouseMove += OnUnitDragMove;
        PreviewMouseLeftButtonUp += OnUnitDragUp;
        PreviewKeyDown += OnEditorKeyDown;

        BuildVariableRows();
        BuildToolbox();
        ReloadRows();
        CaptureBaseline();
        SetupAutosave();

        TraceList.ItemsSource = _traceRows;
        SnapshotList.ItemsSource = _snapshotRows;

        // 关窗时别把正在跑的试运行留在后台（它会继续操作键鼠）。
        Closed += (_, _) =>
        {
            _closed = true;
            _toolboxSearchDebounce.Cancel();
            StopCategoryNavTimers();   // 别让「等布局再滚」的一次性计时器去碰已经关掉的窗口
            _traceFlush?.Stop();
            _autosaveTimer?.Stop();
            if (_running) ProgramRunner.Stop();
            MacroRecording.Started -= OnMacroRecordingStarted;
            MacroRecording.Stopped -= OnMacroRecordingStopped;

            // 关窗时还在重录（窗口是让开的，用户看不到）：先收尾保存，别留下无界面的录制。
            if (_macroSteppedAside && MacroRecording.IsRecording)
            {
                _macroSteppedAside = false;
                MacroRecording.Stop(force: true);
            }
            _macroSteppedAside = false;

            // 动作库维护看这个计数：窗口真的关掉了才恢复清理。
            if (_countedOpen)
            {
                _countedOpen = false;
                Interlocked.Decrement(ref _openCount);
            }
        };

        MacroRecording.Started += OnMacroRecordingStarted;
        MacroRecording.Stopped += OnMacroRecordingStopped;

        // 窗口高度变了，试运行面板按记住的比例跟着变（没拖过就一直是默认 220）。
        SizeChanged += (_, _) => ApplyRunPanelHeight();


        Loaded += (_, _) =>
        {
            if (!_countedOpen)
            {
                _countedOpen = true;
                Interlocked.Increment(ref _openCount);
            }

            ApplyRunPanelHeight();
            NameBox.Focus();

            // 自动存盘要在窗口显示之后再问（对话框要宿主窗口），而且让 Show 先返回，打开动作不卡。
            Dispatcher.BeginInvoke(new Action(TryRestoreAutosave), DispatcherPriority.Background);
        };

        // 导航在字段都就绪之后再落选中项（SelectionChanged 会去读 _actionProgram / 各面板）。
        _navReady = true;
        if (_actionProgram != null) TargetNav.SelectedIndex = 0;
    }

    /// <summary>确定后的动作；取消时为 null。</summary>
    public ActionDto? Result { get; private set; }

    /// <summary>子动作模式下的结果；取消时为 null。</summary>
    public SubActionDef? SubResult { get; private set; }

    public sealed record KindChoice(ValueKind Kind, string Label)
    {
        public override string ToString() => Label;
    }

    public sealed record DirectionChoice(VariableDirection Direction, string Label)
    {
        public override string ToString() => Label;
    }

    private sealed class VariableRowUi
    {
        public TextBox Name = null!;
        public ComboBox Type = null!;
        public ComboBox? Direction;
        public TextBox Default = null!;
        public Grid Host = null!;
        public TextBlock OriginText = null!;

        /// <summary>子动作输入参数的「必填」与「说明」控件（动作变量没有这两行）。</summary>
        public Grid? ParamRow;
        public CheckBox? Required;
        public TextBox? Description;

        /// <summary>这个变量是谁写进来的（「第 2 步 · 截图（输出 file）」/「手动创建」）。</summary>
        public string Origin = "";

        /// <summary>类型由动作单元声明决定（用户改过类型就为 false，不再被步骤覆盖）。</summary>
        public bool AutoType;

        /// <summary>上一次确认过的变量名（改名时用它找出要同步的 ${旧名}）。</summary>
        public string LastName = "";
    }

    /// <summary>刷新「基本」页图标预览行：内置键显示名称与中文标签，空值 / 未知键说明回退默认图标。</summary>
    private void UpdateIconPreview()
    {
        string? icon = IconPicker.SelectedIcon;
        if (string.IsNullOrEmpty(icon))
        {
            IconPreviewView.IconRef = ActionIconRef.FromKey(IconCatalog.Default);
            IconPreviewTitle.Text = "未选择图标";
            IconPreviewSub.Text = "将使用默认「应用」图标";
            return;
        }

        if (IconCatalog.Contains(icon))
        {
            IconPreviewView.IconRef = ActionIconRef.FromKey(icon);
            IconPreviewTitle.Text = $"内置图标 · {icon}";
            IconPreviewSub.Text = $"Phosphor Regular · {IconCatalog.LabelOf(icon)}";
            return;
        }

        if (IconStore.IsCustomLike(icon))
        {
            IconPreviewView.IconRef = ActionIconRef.FromKey(icon);
            if (IconStore.TryParse(icon, out string sha16))
            {
                string display = IconStore.DisplayNameOf(icon, out bool missing);
                IconPreviewTitle.Text = $"自定义图标 · {display}";
                IconPreviewSub.Text = missing
                    ? $"custom:{sha16} · 文件缺失，将使用默认「应用」图标"
                    : $"custom:{sha16}";
            }
            else
            {
                IconPreviewTitle.Text = $"自定义图标 · {icon}";
                IconPreviewSub.Text = "引用格式不合法，将使用默认「应用」图标";
            }
            return;
        }

        IconPreviewView.IconRef = ActionIconRef.FromKey(IconCatalog.Default);
        IconPreviewTitle.Text = $"未知图标 · {icon}";
        IconPreviewSub.Text = "将使用默认「应用」图标";
    }
}

/// <summary>步骤列表的一行：真实步骤 / 标记行 / 空分支占位行。</summary>
/// <remarks>
/// 行对象建得**很便宜**：摘要、片段、chips、问题标记这些要格式化文本的东西都是第一次读才计算并缓存
/// （虚拟化列表只会读已实化的那几十行）。几千上万步时重建整张表也不会卡。
/// <see cref="Number"/> / <see cref="Index"/> / 问题标记可变并带通知：插入一步后只改这几个字段，
/// 不用重建整张表、也不会把已实化的容器扔掉重来。
/// </remarks>
public sealed class StepRow : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    private static readonly PropertyChangedEventArgs SummaryArgs = new(nameof(Summary));
    private static readonly PropertyChangedEventArgs SegmentsArgs = new(nameof(Segments));
    private static readonly PropertyChangedEventArgs RowTipArgs = new(nameof(RowTip));
    private static readonly PropertyChangedEventArgs OutputArgs = new(nameof(Output));
    private static readonly PropertyChangedEventArgs ChipsArgs = new(nameof(Chips));
    private static readonly PropertyChangedEventArgs ChipsVisibilityArgs = new(nameof(ChipsVisibility));
    private static readonly PropertyChangedEventArgs NoteTextArgs = new(nameof(NoteText));
    private static readonly PropertyChangedEventArgs NoteVisibilityArgs = new(nameof(NoteVisibility));
    private static readonly PropertyChangedEventArgs NoteTipArgs = new(nameof(NoteTip));
    private static readonly PropertyChangedEventArgs OutputVisibilityArgs = new(nameof(OutputVisibility));
    private static readonly PropertyChangedEventArgs NumberArgs = new(nameof(Number));
    private static readonly PropertyChangedEventArgs IndexArgs = new(nameof(Index));
    private static readonly PropertyChangedEventArgs IssueMarkArgs = new(nameof(IssueMark));
    private static readonly PropertyChangedEventArgs IssueBrushArgs = new(nameof(IssueBrush));
    private static readonly PropertyChangedEventArgs IssueTipArgs = new(nameof(IssueTip));
    private static readonly PropertyChangedEventArgs IssueVisibilityArgs = new(nameof(IssueVisibility));

    /// <summary>复用的行内容作废（步骤被就地改过 / 变量改名）：清缓存并通知已实化的行重读。</summary>
    internal void InvalidateContent()
    {
        _summary = null;
        _segments = null;
        _rowTip = null;
        _output = null;
        _chips = null;
        _noteText = null;
        _jump = null;
        _issueLoaded = false;
        _issueMark = "";
        _issueBrush = Brushes.Transparent;
        _issueTip = "";

        PropertyChangedEventHandler? handler = PropertyChanged;
        if (handler == null) return;

        handler(this, SummaryArgs);
        handler(this, SegmentsArgs);
        handler(this, RowTipArgs);
        handler(this, OutputArgs);
        handler(this, ChipsArgs);
        handler(this, ChipsVisibilityArgs);
        handler(this, NoteTextArgs);
        handler(this, NoteVisibilityArgs);
        handler(this, NoteTipArgs);
        handler(this, OutputVisibilityArgs);
        handler(this, IssueMarkArgs);
        handler(this, IssueBrushArgs);
        handler(this, IssueTipArgs);
        handler(this, IssueVisibilityArgs);
    }

    /// <summary>延迟算显示内容的上下文（标记行没有步骤，为 null）。</summary>
    internal ActionEditorWindow? Host { get; init; }

    internal ActionProgram? Program { get; init; }

    internal ActionProgram? ActionProgram { get; init; }

    public Step? Step { get; init; }

    /// <summary>该步骤所在的列表（新增 / 删除 / 移动都作用在这里）。</summary>
    public List<Step>? Owner { get; init; }

    private int _index;

    /// <summary>在这一列表里的位置；插入 / 拖动后会就地更新（不重建行）。</summary>
    public int Index
    {
        get => _index;
        internal set
        {
            if (_index == value) return;
            _index = value;
            PropertyChanged?.Invoke(this, IndexArgs);
        }
    }

    public int Depth { get; init; }

    /// <summary>带子步骤的块（如果 / 循环 / 并行 / 步骤组）才有折叠箭头。</summary>
    public bool HasChildren { get; init; }

    /// <summary>这个块现在是折叠的（子步骤不占行）。</summary>
    public bool IsCollapsed { get; init; }

    public Visibility FoldVisibility =>
        HasChildren ? Visibility.Visible : Visibility.Collapsed;

    public string FoldGlyph => IsCollapsed ? "▸" : "▾";

    public string FoldTip => IsCollapsed ? "展开子步骤" : "折叠子步骤（收起这一块）";

    public bool IsMarker { get; init; }

    /// <summary>「否则如果」标记行对应的分支（普通标记行为 null）；双击它改条件。</summary>
    public Branch? Branch { get; init; }

    /// <summary>这个分支属于哪个「如果」步骤（删除 / 加支时用）。</summary>
    public Step? BranchOwner { get; init; }

    /// <summary>能加「否则如果」的块（只有「如果」）：行内给一个常驻的「＋」入口。</summary>
    public bool CanAddElif { get; init; }

    /// <summary>能加「并行分支」的块（只有「并行」）：行内「＋」改加成一支。</summary>
    public bool CanAddParallel { get; init; }

    public Visibility AddElifVisibility =>
        CanAddElif || CanAddParallel ? Visibility.Visible : Visibility.Collapsed;

    public string AddChildTip => CanAddParallel
        ? "加一路并行分支"
        : "加一路「否则如果」（加在「否则」之前）";

    /// <summary>「并行分支」标记行对应的分支（普通标记行为 null）；双击它改名称 / 输出。</summary>
    public ParallelBranch? Parallel { get; init; }

    /// <summary>这个并行分支属于哪个「并行」步骤（删除 / 编辑时用）。</summary>
    public Step? ParallelOwner { get; init; }

    public bool IsPlaceholder { get; init; }

    public string MarkerText { get; init; } = "";

    private string _number = "";

    /// <summary>执行顺序里的步号；插入 / 删除后只改这个字段（带通知，已实化的行跟着刷新）。</summary>
    public string Number
    {
        get => _number;
        internal set
        {
            if (string.Equals(_number, value, StringComparison.Ordinal)) return;
            _number = value;
            PropertyChanged?.Invoke(this, NumberArgs);
        }
    }

    public string Title { get; init; } = "";

    private string? _summary;

    /// <summary>一行摘要（动作单元名 + 参数）；第一次读时才算。</summary>
    public string Summary => _summary ??= BuildSummary();

    private string BuildSummary()
    {
        if (Step == null) return "";
        string summary = StepSummary.Describe(Step, Program);
        if (!IsCollapsed) return summary;

        string folded = $"已折叠 {ActionEditorWindow.DescendantCount(Step)} 步";
        return summary.Length == 0 ? folded : $"{summary} · {folded}";
    }

    private IReadOnlyList<StepSegment>? _segments;

    /// <summary>按语气拆开的行内容（名称 / 参数 / 字符串 / 数字 / 变量…）；注释行只有正文。</summary>
    public IReadOnlyList<StepSegment> Segments
    {
        get
        {
            if (_segments != null) return _segments;
            if (Step == null) return _segments = Array.Empty<StepSegment>();

            List<StepSegment> segments = StepSummary.Segments(Step, Program);
            if (IsCollapsed)
                segments.Add(new($"  · 已折叠 {ActionEditorWindow.DescendantCount(Step)} 步", StepTone.Muted));
            return _segments = segments;
        }
    }

    /// <summary>标记行的内容（否则 / 否则如果 / 结束如果…）；连接符由行模板单独画。</summary>
    public IReadOnlyList<StepSegment> MarkerSegments { get; init; } = Array.Empty<StepSegment>();

    /// <summary>带子步骤的块（如果 / 循环 / 并行 / 步骤组）：块头有流程色关键字与淡色底。</summary>
    public bool IsBlock { get; init; }

    /// <summary>编辑器专用步骤（注释）：行首 <c>//</c>、次要色斜体。</summary>
    public bool IsComment { get; init; }

    /// <summary>流程控制的一行步骤（跳出循环 / 继续下一次 / 停止 / 结束子动作）：行首 ↳。</summary>
    public bool IsFlowControl { get; init; }

    private (bool CanJump, string Tip)? _jump;

    private (bool CanJump, string Tip) JumpInfo()
    {
        if (_jump != null) return _jump.Value;
        if (Step == null)
        {
            _jump = (false, "");
            return _jump.Value;
        }

        SubActionMatch match = SubActionLookup.Resolve(Step, ActionProgram);
        bool canJump = match.CanJump && ActionProgram != null;
        string name = match.Def != null && !string.IsNullOrWhiteSpace(match.Def.Name) ? match.Def.Name! : match.Id;
        _jump = (canJump, canJump ? $"打开子动作「{name}」" : "");
        return _jump.Value;
    }

    /// <summary>「调用子动作」能跳到被调用子动作的编辑页（动作内或公共库都算）。</summary>
    public bool CanJumpSubAction => JumpInfo().CanJump;

    public string SubActionJumpTip => JumpInfo().Tip;

    public Visibility SubActionJumpVisibility =>
        CanJumpSubAction ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>流程分组（色 / 导轨 / 块底色都从它来）。</summary>
    public FlowKind FlowKind { get; init; }

    /// <summary>流程关键字 / 折叠箭头 / 控制符的颜色。</summary>
    public Brush FlowBrush { get; init; } = Brushes.Transparent;

    /// <summary>行底：块头用流程淡色，其余透明；注释 / 悬停 / 选中由模板触发器覆盖。</summary>
    public Brush RowTintBrush { get; init; } = Brushes.Transparent;

    /// <summary>祖先块的导轨颜色，从外到内；子步骤 / 标记行按它画竖线。</summary>
    public IReadOnlyList<Brush> Rails { get; init; } = Array.Empty<Brush>();

    /// <summary>缩进导轨宽度：每层 20px（与 <c>StepRails.StepWidth</c> 同一份）。</summary>
    public double IndentWidth => Rails.Count * 20.0;

    /// <summary>流程控制行首的 ↳。</summary>
    public Visibility LeadGlyphVisibility =>
        IsFlowControl ? Visibility.Visible : Visibility.Collapsed;

    public string LeadGlyph => "↳";

    /// <summary>标记行画连接符（否则 / 分支 / 结束…）；空分支占位不画。</summary>
    public bool MarkerConnected { get; init; }

    /// <summary>连接符收尾（结束如果 / 结束循环 / 结束并行）：竖线到这一行就停。</summary>
    public bool MarkerClosing { get; init; }

    public Brush MarkerConnectorBrush { get; init; } = Brushes.Transparent;

    public Visibility MarkerConnectorVisibility =>
        MarkerConnected ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>连接符下半段：<c>├</c> 要接着往下画，<c>└</c> 停在横线处。</summary>
    public Visibility MarkerStemBottomVisibility =>
        MarkerConnected && !MarkerClosing ? Visibility.Visible : Visibility.Collapsed;

    private string? _rowTip;

    /// <summary>整行悬停说明：动作单元名 + 参数摘要 + 输出（内容被省略时看这里）。</summary>
    public string RowTip
    {
        get
        {
            if (_rowTip != null) return _rowTip;
            if (Step == null) return _rowTip = Title;

            string tip = Title;
            string summary = Summary;
            if (summary.Length > 0) tip += "\n" + summary;
            string output = Output;
            if (output.Length > 0) tip += "\n输出 → " + output;
            string note = Step.Note?.Trim() ?? "";
            if (note.Length > 0) tip += "\n备注：" + note;
            return _rowTip = tip;
        }
    }

    private string? _output;

    public string Output => _output ??= Step == null ? "" : StepSummary.OutputText(Step);

    private IReadOnlyList<StepChip>? _chips;

    /// <summary>状态 chip（跳过 / 失败继续 / ⟳3 / 延迟），空列表 = 不占地方。</summary>
    public IReadOnlyList<StepChip> Chips =>
        _chips ??= Step == null
            ? Array.Empty<StepChip>()
            : StepRowChips.Describe(Step, Program?.StepDefaults);

    public Visibility ChipsVisibility =>
        Chips.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

    private string? _noteText;

    /// <summary>备注（压成一行、超长截断）；空串 = 没有备注。</summary>
    public string NoteText => _noteText ??= StepNoteText.Flatten(Step?.Note);

    /// <summary>完整备注（原文，保留换行）：行内只显示截断版，悬停看这个。</summary>
    public string NoteTip => Step?.Note?.Trim() ?? "";

    public Visibility NoteVisibility => NoteText.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

    public Visibility OutputVisibility =>
        Output.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

    public Visibility ButtonVisibility =>
        Step != null ? Visibility.Visible : Visibility.Collapsed;

    private bool _issueLoaded;
    private string _issueMark = "";
    private Brush _issueBrush = Brushes.Transparent;
    private string _issueTip = "";

    private void LoadIssue()
    {
        if (_issueLoaded) return;
        _issueLoaded = true;
        if (Step == null || Host == null) return;
        (_issueMark, _issueBrush, _issueTip) = Host.IssueMarkForRow(Step, IsCollapsed);
    }

    /// <summary>校验标记：<c>✕</c> = 这一步有错误、<c>！</c> = 只有提醒；空 = 没问题。</summary>
    public string IssueMark
    {
        get
        {
            LoadIssue();
            return _issueMark;
        }
    }

    public Brush IssueBrush
    {
        get
        {
            LoadIssue();
            return _issueBrush;
        }
    }

    /// <summary>悬停提示：这一步的全部问题逐行列出。</summary>
    public string IssueTip
    {
        get
        {
            LoadIssue();
            return _issueTip;
        }
    }

    public Visibility IssueVisibility =>
        IssueMark.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>校验结果更新后：[问题标记] 变了才发通知（其余行不动）。</summary>
    internal void RefreshIssueMark()
    {
        if (Step == null || Host == null) return;
        _issueLoaded = true;
        (string mark, Brush brush, string tip) = Host.IssueMarkForRow(Step, IsCollapsed);
        if (string.Equals(mark, _issueMark, StringComparison.Ordinal)
            && ReferenceEquals(brush, _issueBrush)
            && string.Equals(tip, _issueTip, StringComparison.Ordinal))
            return;

        _issueMark = mark;
        _issueBrush = brush;
        _issueTip = tip;
        PropertyChangedEventHandler? handler = PropertyChanged;
        if (handler == null) return;
        handler(this, IssueMarkArgs);
        handler(this, IssueBrushArgs);
        handler(this, IssueTipArgs);
        handler(this, IssueVisibilityArgs);
    }
}

/// <summary>
/// 试运行轨迹的一行（按**步骤路径**聚合：循环跑十轮，同一行只留一条，右侧显示 ×N）。
/// </summary>
/// <remarks>
/// 轨迹在后台线程到达，面板攒批后在这里更新——所以属性都带变更通知，
/// 循环里反复命中同一行时只是「改一个属性」，不重建列表。
/// </remarks>
public sealed class TraceRow : INotifyPropertyChanged
{
    private string _glyph = "·";
    private Brush _brush = Brushes.Gray;
    private string _elapsed = "";
    private string _detail = "";
    private string _toolTip = "";
    private string _failureInfo = "";
    private bool _isFailed;
    private int _count = 1;

    public TraceRow(StepTrace trace)
    {
        Path = trace.Path;
        Label = trace.Label;
        Unit = trace.UnitName;
        Merge(trace);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Path { get; }

    public string Label { get; }

    public string Unit { get; }

    /// <summary>状态图标：✓ 成功、✕ 失败、! 失败但继续、■ 被停止。</summary>
    public string Glyph
    {
        get => _glyph;
        private set => Set(ref _glyph, value, nameof(Glyph));
    }

    public Brush Brush
    {
        get => _brush;
        private set => Set(ref _brush, value, nameof(Brush));
    }

    /// <summary>耗时（末次），重复执行时带 ×N。</summary>
    public string Elapsed
    {
        get => _elapsed;
        private set => Set(ref _elapsed, value, nameof(Elapsed));
    }

    /// <summary>错误信息优先，其次本步写入的变量（<c>text = 你好</c>），最后是实际拿到的参数。</summary>
    public string Detail
    {
        get => _detail;
        private set => Set(ref _detail, value, nameof(Detail));
    }

    /// <summary>悬停看全文：位置 / 耗时 / 解析后的参数 / 输出 / 错误（单行 Detail 放不下这些）。</summary>
    public string ToolTip
    {
        get => _toolTip;
        private set => Set(ref _toolTip, value, nameof(ToolTip));
    }

    /// <summary>失败行第二行：解析后的参数与已写入输出（成功 / 继续 / 停止不占高度，信息在 ToolTip）。</summary>
    public string FailureInfo
    {
        get => _failureInfo;
        private set => Set(ref _failureInfo, value, nameof(FailureInfo));
    }

    /// <summary>是否失败（失败定位用）。</summary>
    public bool IsFailed
    {
        get => _isFailed;
        private set => Set(ref _isFailed, value, nameof(IsFailed));
    }

    /// <summary>同一步骤又执行了一次（循环）：更新耗时 / 状态 / 详情，并累加次数。</summary>
    public void Merge(StepTrace trace)
    {
        if (_count > 1 || _elapsed.Length > 0) _count++;

        (Glyph, IsFailed, Brush) = trace.Status switch
        {
            StepTraceStatus.ok => ("✓", false, Done),
            StepTraceStatus.failed => ("✕", true, Fail),
            StepTraceStatus.continued => ("!", true, Warn),
            _ => ("■", false, Muted),
        };

        Elapsed = _count > 1 ? $"{trace.ElapsedMs} ms ×{_count}" : $"{trace.ElapsedMs} ms";
        if (trace.Attempt > 1) Elapsed += $" ⟳{trace.Attempt}";

        if (!string.IsNullOrEmpty(trace.Error)) Detail = trace.Error!;
        else if (trace.Outputs.Count > 0) Detail = Compact(trace.Outputs);
        else Detail = Compact(trace.Inputs);

        FailureInfo = trace.Status == StepTraceStatus.ok ? "" : FailureInfoOf(trace);
        ToolTip = BuildToolTip(trace, _count);
    }

    /// <summary>失败行第二行：参数与输出各一段，空的那段不占字。</summary>
    private static string FailureInfoOf(StepTrace trace)
    {
        string inputs = trace.Inputs.Count == 0 ? "" : "参数 " + Compact(trace.Inputs);
        string outputs = trace.Outputs.Count == 0 ? "" : "输出 " + Compact(trace.Outputs);
        return inputs.Length == 0 ? outputs
            : outputs.Length == 0 ? inputs
            : inputs + " · " + outputs;
    }

    /// <summary>参数 / 输出的单行摘要（每项值压缩到 80 字，整行由界面再截断）。</summary>
    internal static string Compact(IReadOnlyDictionary<string, Value> values) =>
        string.Join(" · ", values.Select(p => $"{p.Key} = {Short(p.Value)}"));

    private static string BuildToolTip(StepTrace trace, int count)
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"{trace.Label}　{trace.UnitName}");
        sb.AppendLine($"耗时 {trace.ElapsedMs} ms" + (count > 1 ? $"（同一行执行了 {count} 次）" : ""));
        if (trace.Attempt > 1 || trace.MaxAttempts > 1)
            sb.AppendLine($"重试：第 {trace.Attempt} 次尝试（这一步最多 {trace.MaxAttempts} 次）");
        AppendSection(sb, "参数（解析后）", trace.Inputs);
        AppendSection(sb, "输出", trace.Outputs);
        if (trace.Error is { Length: > 0 }) sb.AppendLine($"错误：{trace.Error}");
        return sb.ToString().TrimEnd();
    }

    private static void AppendSection(System.Text.StringBuilder sb,
        string title, IReadOnlyDictionary<string, Value> values)
    {
        if (values.Count == 0) return;

        sb.AppendLine(title);
        int shown = 0;
        foreach (var pair in values)
        {
            if (shown++ >= 16)
            {
                sb.AppendLine($"  …（还有 {values.Count - 16} 项）");
                break;
            }
            sb.AppendLine($"  {pair.Key} = {Short(pair.Value)}");
        }
    }

    private static string Short(Value value)
    {
        string text = SnapshotRow.Display(value);
        text = text.Replace("\r", " ").Replace("\n", " ");
        return text.Length > 80 ? text[..80] + "…" : text;
    }

    private static readonly Brush Done = Freeze(Color.FromRgb(0x22, 0xC5, 0x5E));
    private static readonly Brush Fail = Freeze(Color.FromRgb(0xEF, 0x44, 0x44));
    private static readonly Brush Warn = Freeze(Color.FromRgb(0xF5, 0x9E, 0x0B));
    private static readonly Brush Muted = Freeze(Color.FromRgb(0x9C, 0xA3, 0xAF));

    private static Brush Freeze(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private void Set<T>(ref T field, T value, string name)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}

/// <summary>
/// 变量快照的一行：本次运行结束时的值，以及上一次试运行的值（变了才加粗 + 圆点）。
/// </summary>
/// <remarks>
/// 「上次」只在同一个编辑器窗口里记（关掉就没了）：要回答的是「改了一处，再跑一次，哪个变量变了」，
/// 不是长期历史——长期要看动作历史（<see cref="LTools.Core.Storage.ActionHistory"/>）。
/// </remarks>
public sealed class SnapshotRow
{
    public SnapshotRow(string name, string value, string previous, bool changed,
        bool placeholder, string copyValue)
    {
        Name = name;
        Value = value;
        Previous = previous;
        Changed = changed;
        IsPlaceholder = placeholder;
        CopyValue = copyValue;
    }

    public string Name { get; }

    /// <summary>显示用值（空值已换成类型占位符，长文本截到 300 字）。</summary>
    public string Value { get; }

    /// <summary>上一次试运行的显示值；第一次运行是空串。</summary>
    public string Previous { get; }

    public bool Changed { get; }

    /// <summary>本次是空值（空文本 / 空列表 / 空对象）；界面用灰斜体。</summary>
    public bool IsPlaceholder { get; }

    /// <summary>双击复制用：完整原文，不截断、不换占位符。</summary>
    public string CopyValue { get; }

    /// <summary>变过的行前面点一个圆点（灰阶主题里比颜色更可靠）。</summary>
    public string Marker => Changed ? "•" : "";

    public FontWeight Weight => Changed ? FontWeights.SemiBold : FontWeights.Normal;

    /// <summary>只有变化过才多显示一行「上次」，平时把宽度全留给本次值。</summary>
    public bool ShowPrevious => Changed;

    public string PreviousLine => ShowPrevious ? "上次：" + Previous : "";

    public string ValueTip => Changed
        ? $"本次：{Value}\n上次：{Previous}"
        : Value;

    /// <summary>
    /// 生成整张表：按变量名排序，碰上「上次」就比一次（按完整文本比，不是按显示用的截断串）。
    /// 抽成纯函数是为了能直接断言，不依赖窗口。
    /// </summary>
    internal static List<SnapshotRow> Build(IReadOnlyDictionary<string, Value> variables,
        IReadOnlyDictionary<string, string>? previous)
    {
        var rows = new List<SnapshotRow>();
        foreach (var pair in variables
                     .Where(p => !p.Key.StartsWith("__", StringComparison.Ordinal))
                     .OrderBy(p => p.Key, StringComparer.CurrentCultureIgnoreCase))
        {
            string raw = TextOf(pair.Value);
            string? was = null;
            previous?.TryGetValue(pair.Key, out was);
            bool changed = was != null && !string.Equals(was, raw, StringComparison.Ordinal);
            string previousText = was == null ? "" : was.Length == 0 ? "（空）" : was;
            rows.Add(new SnapshotRow(
                pair.Key, Clip(Display(pair.Value)),
                was == null ? "" : Clip(previousText),
                changed, IsEmpty(pair.Value), raw));
        }

        return rows;
    }

    /// <summary>变量值取文本；取不出来给占位，别让一个变量毁掉整张表。</summary>
    internal static string TextOf(Value value)
    {
        try { return value.AsText(); }
        catch { return "(无法显示)"; }
    }

    /// <summary>是不是「空值」（空文本 / 空列表 / 空对象）。数字 0、布尔 false 不算空。</summary>
    internal static bool IsEmpty(Value value)
    {
        try
        {
            return value.Kind switch
            {
                ValueKind.list => value.Items.Count == 0,
                ValueKind.@object => value.Members.Count == 0 || value.AsText().Length == 0,
                _ => value.AsText().Length == 0,
            };
        }
        catch
        {
            return false;
        }
    }

    /// <summary>显示用值：空值按类型给「（空）/（空列表）/（空对象）」，不显示空白单元格。</summary>
    internal static string Display(Value value)
    {
        try
        {
            if (value.Kind == ValueKind.list && value.Items.Count == 0) return "（空列表）";
            if (value.Kind == ValueKind.@object && value.Members.Count == 0) return "（空对象）";

            string text = value.AsText();
            if (text.Length > 0) return text;

            // 对象带一个空 text 成员时 AsText 也是空；把成员摊开，比只写「（空）」有用。
            if (value.Kind == ValueKind.@object)
                return "{" + string.Join(", ", value.Members.Select(kv => $"{kv.Key}={Display(kv.Value)}")) + "}";

            return "（空）";
        }
        catch
        {
            return "(无法显示)";
        }
    }

    private static string Clip(string text) => text.Length > 300 ? text[..300] + "…" : text;

    /// <summary>双击复制用：取数据行的完整值；表头 / 空白 / 别的行返回 null（什么都不做）。</summary>
    internal static string? CopyValueOf(object? item) => (item as SnapshotRow)?.CopyValue;
}
