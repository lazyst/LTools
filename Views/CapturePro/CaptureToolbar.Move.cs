using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using LTools.Features.CapturePro;
using ShapePath = System.Windows.Shapes.Path;
using SelectionMode = LTools.Features.CapturePro.SelectionMode;

namespace LTools.Views.CapturePro;

/// <summary>
/// 「移动」参数条的状态快照：覆盖层把当前值一次性推给工具条，
/// 工具条只负责照着点亮 / 显示数字（不回头读配置，读写只有覆盖层一处）。
/// </summary>
internal sealed record MoveBarState
{
    /// <summary>「加选区」按下了，等下一次拖 / 画。</summary>
    public bool ArmedAdd { get; init; }

    /// <summary>「减选区」按下了，等下一次拖 / 画。</summary>
    public bool ArmedSubtract { get; init; }

    /// <summary>已经有选区（没有选区时减区没意义，按钮置灰）。</summary>
    public bool HasRegions { get; init; }

    /// <summary>下一块选区的形状。</summary>
    public SelectionMode Shape { get; init; } = SelectionMode.Rect;

    /// <summary>紧凑布局开关（多块选区之间的整段空白压掉）。</summary>
    public bool Compaction { get; init; }

    /// <summary>紧凑之后每段之间留多少像素。</summary>
    public int CompactionSpacing { get; init; } = 100;

    /// <summary>选区背景不透明度（0–100）。</summary>
    public int BackgroundOpacity { get; init; }

    /// <summary>选区背景模糊（0–100）。</summary>
    public int BackgroundBlur { get; init; }

    /// <summary>区外光标会不会画进成品。</summary>
    public bool CursorVisible { get; init; }

    /// <summary>这一次截屏里有没有光标（没有就置灰）。</summary>
    public bool CursorAvailable { get; init; } = true;

    /// <summary>二维码可不可用（识别出来才可点）。</summary>
    public bool QrAvailable { get; init; }

    /// <summary>二维码标记是不是正在显示。</summary>
    public bool QrVisible { get; init; }

    /// <summary>信息条显示逻辑像素（dp）而不是物理像素（px）。</summary>
    public bool LogicalUnits { get; init; }

    /// <summary>选区信息条被隐藏了。</summary>
    public bool BarHidden { get; init; }

    /// <summary>正在重截（按钮置灰）。</summary>
    public bool RecaptureBusy { get; init; }
}

/// <summary>
/// CaptureToolbar 的「移动参数条」部分（照 Snow Shot 的 <c>createMoveActionFamily</c>）。
/// </summary>
/// <remarks>
/// 顺序与分组照上游：加区 · 减区 ｜ 四种区域形状 ｜ 紧凑布局 · 间距 · 背景不透明度 ｜
/// 光标 · 重新截图 · 二维码 ｜ 物理 / 逻辑像素 · 隐藏信息条。
/// 工具条只抛事件，真正的读写（<see cref="SelectionStore"/> / <see cref="OverlayUiSettings"/>）在覆盖层。
/// </remarks>
public partial class CaptureToolbar
{
    private readonly Dictionary<SelectionMode, RadioButton> _moveShapes = new();
    private readonly List<Action> _moveRefreshers = new();
    private readonly List<MoveSlider> _moveSliders = new();
    private ToggleButton? _moveAddBtn, _moveSubtractBtn;
    private ToggleButton? _moveCompaction;
    private Button? _moveSpacingBtn, _moveOpacityBtn;
    private ToggleButton? _moveCursor, _moveQr, _moveBarHidden;
    private RadioButton? _moveUnitPhysical, _moveUnitLogical;
    private Button? _moveRecapture;
    private MoveBarState _moveState = new();
    private bool _moveBuilt;

    /// <summary>「加选区 / 减选区」按下了（参数 = 加还是减）。</summary>
    internal event Action<RegionMode>? RegionModeRequested;

    /// <summary>换了「下一块选区的形状」。</summary>
    internal event Action<SelectionMode>? RegionTypeRequested;

    /// <summary>紧凑布局开关。</summary>
    internal event Action<bool>? CompactionRequested;

    /// <summary>紧凑之后每段之间留多少像素。</summary>
    internal event Action<int>? CompactionSpacingRequested;

    /// <summary>选区背景不透明度（0–100）。</summary>
    internal event Action<int>? BackgroundOpacityRequested;

    /// <summary>选区背景模糊（0–100）。</summary>
    internal event Action<int>? BackgroundBlurRequested;

    /// <summary>点了「显示光标」。</summary>
    internal event Action? CursorToggleRequested;

    /// <summary>点了「重新截图」。</summary>
    internal event Action? RecaptureRequested;

    /// <summary>点了「隐藏选区信息条」。</summary>
    internal event Action<bool>? SelectionBarHiddenRequested;

    /// <summary>换了显示单位（<see cref="OverlayUiSettings.UnitPhysical"/> / <see cref="OverlayUiSettings.UnitLogical"/>）。</summary>
    internal event Action<string>? DisplayUnitRequested;

    /// <summary>移动参数条建了没有（编辑窗 / 参数框选 / 全屏画布没有这一条）。</summary>
    internal bool HasMoveBar => _moveBuilt;

    // ============ 构建 ============

    private void BuildMoveBar()
    {
        if (_mode != ToolbarMode.Capture || _pickMode || _moveBuilt) return;
        _moveBuilt = true;

        // ① 加区 / 减区（照上游 region-add / region-reduce）：按下 = 整格点亮，用掉一次就灭
        _moveAddBtn = MoveArmButton("加选区：点一下，下一次拖 / 画就是加区（Shift 拖动同义）",
            "IconRegionAdd", RegionMode.Add);
        _moveSubtractBtn = MoveArmButton("减选区：点一下，下一次拖 / 画就是减区（Alt 拖动同义）",
            "IconRegionReduce", RegionMode.Subtract);

        MoveGap(4);

        // ② 四种区域形状：矩形 / 折线 / 曲线 / 自由（上游同一组单选）
        AddMoveShape("矩形选区：拖出一个矩形", "IconRegionRect", SelectionMode.Rect);
        AddMoveShape("折线选区：逐点单击围出区域，双击 / Enter 结束", "IconRegionPolyline", SelectionMode.Polyline);
        AddMoveShape("曲线选区：逐点单击，收尾时平滑成曲线", "IconRegionCurved", SelectionMode.Curve);
        AddMoveShape("自由选区：按住拖一圈，松手闭合", "IconRegionFreehand", SelectionMode.Lasso);

        MoveGap(4);

        // ③ 紧凑布局 + 间距 + 背景不透明度（点数字 = 归零，滚轮微调，悬停出滑杆）
        _moveCompaction = MoveToggle("紧凑布局：多块选区之间整段空白的行列压掉",
            "IconLayoutCompaction", on => CompactionRequested?.Invoke(on));

        _moveSpacingBtn = MoveNumericButton("IconLayoutSpacing",
            "布局间距：滚轮微调 · 点一下归零 · 悬停拖动滑杆",
            () => _moveState.CompactionSpacing, 0, 100,
            value => CompactionSpacingRequested?.Invoke(value),
            rows: () => new[]
            {
                ("布局间距", 100, (Func<int>)(() => _moveState.CompactionSpacing),
                    (Action<int>)(v => CompactionSpacingRequested?.Invoke(v))),
            },
            format: v => v + (_moveState.LogicalUnits ? "dp" : "px"));

        _moveOpacityBtn = MoveNumericButton("IconBackgroundOpacity",
            "选区背景不透明度：滚轮微调 · 点一下归零 · 悬停拖动滑杆（含背景模糊）",
            () => _moveState.BackgroundOpacity, 0, 100,
            value => BackgroundOpacityRequested?.Invoke(value),
            rows: () => new[]
            {
                ("不透明度", 100, (Func<int>)(() => _moveState.BackgroundOpacity),
                    (Action<int>)(v => BackgroundOpacityRequested?.Invoke(v))),
                ("背景模糊", 100, (Func<int>)(() => _moveState.BackgroundBlur),
                    (Action<int>)(v => BackgroundBlurRequested?.Invoke(v))),
            },
            format: v => v + "%");

        AddMoveSeparator();

        // ④ 光标 / 重新截图 / 二维码
        _moveCursor = MoveToggle("显示光标：把鼠标指针画进成品", "IconRecCursor",
            _ => CursorToggleRequested?.Invoke());
        _moveRecapture = MoveIconButton("重新截图（抓一次新的画面，标注与选区都留着）",
            "IconReload", () => RecaptureRequested?.Invoke());
        _moveQr = MoveToggle("显示二维码：识别选区里的码并标出来", "IconScanQr",
            on => QrVisibilityRequested?.Invoke(on));

        AddMoveSeparator();

        // ⑤ 物理 / 逻辑像素 + 隐藏信息条
        _moveUnitPhysical = AddMoveRadio("物理像素（px）", "IconPhysicalPixels", OverlayUiSettings.UnitPhysical);
        _moveUnitLogical = AddMoveRadio("逻辑像素（dp）", "IconLogicalPixels", OverlayUiSettings.UnitLogical);

        MoveGap(2);

        _moveBarHidden = MoveToggle("隐藏选区信息条（X / Y / 宽 / 高那一行）", "IconEyeOff",
            on => SelectionBarHiddenRequested?.Invoke(on));
    }

    private Button MoveIconButton(string tip, string icon, Action click)
    {
        var button = new Button
        {
            Style = (Style)FindResource("BarBtnSm"),
            ToolTip = tip,
            Margin = new Thickness(2, 0, 2, 0),
            Content = new ShapePath
            {
                Data = (Geometry)FindResource(icon),
                Style = (Style)FindResource("IconPathSm"),
            },
        };
        button.Click += (_, _) => click();
        MoveRow.Children.Add(button);
        return button;
    }

    /// <summary>
    /// 「加区 / 减区」按钮：点一下点亮（等下一次拖 / 画），再点一下关掉；
    /// 用掉一次由覆盖层清掉 <see cref="MoveBarState.ArmedAdd"/> / <see cref="MoveBarState.ArmedSubtract"/>，这里跟着灭。
    /// </summary>
    private ToggleButton MoveArmButton(string tip, string icon, RegionMode mode)
    {
        var button = new ToggleButton
        {
            Style = (Style)FindResource("BarToggleSm"),
            ToolTip = tip,
            Margin = new Thickness(2, 0, 2, 0),
            Content = new ShapePath
            {
                Data = (Geometry)FindResource(icon),
                Style = (Style)FindResource("IconPathSm"),
            },
        };
        button.Click += (_, _) =>
        {
            if (_syncing) return;
            RegionModeRequested?.Invoke(mode);
        };
        MoveRow.Children.Add(button);
        return button;
    }

    private ToggleButton MoveToggle(string tip, string icon, Action<bool> click)
    {
        var button = new ToggleButton
        {
            Style = (Style)FindResource("BarToggleSm"),
            ToolTip = tip,
            Margin = new Thickness(2, 0, 2, 0),
            Content = new ShapePath
            {
                Data = (Geometry)FindResource(icon),
                Style = (Style)FindResource("IconPathSm"),
            },
        };
        // 程序化改 IsChecked（同步状态）不该再抛一次事件
        button.Click += (_, _) =>
        {
            if (_syncing) return;
            click(button.IsChecked == true);
        };
        MoveRow.Children.Add(button);
        return button;
    }

    private void AddMoveShape(string tip, string icon, SelectionMode mode)
    {
        var button = new RadioButton
        {
            Style = (Style)FindResource("BarToolBtnSm"),
            GroupName = "captureRegionType",
            ToolTip = tip,
            Margin = new Thickness(2, 0, 2, 0),
            Content = new ShapePath
            {
                Data = (Geometry)FindResource(icon),
                Style = (Style)FindResource("IconPathSm"),
            },
        };
        button.Checked += (_, _) =>
        {
            if (_syncing) return;
            RegionTypeRequested?.Invoke(mode);
        };
        _moveShapes[mode] = button;
        MoveRow.Children.Add(button);
    }

    private RadioButton AddMoveRadio(string tip, string icon, string unit)
    {
        var button = new RadioButton
        {
            Style = (Style)FindResource("BarToolBtnSm"),
            GroupName = "captureDisplayUnit",
            ToolTip = tip,
            Margin = new Thickness(2, 0, 2, 0),
            Tag = unit,
            Content = new ShapePath
            {
                Data = (Geometry)FindResource(icon),
                Style = (Style)FindResource("IconPathSm"),
            },
        };
        button.Checked += (_, _) =>
        {
            if (_syncing) return;
            DisplayUnitRequested?.Invoke(unit);
        };
        MoveRow.Children.Add(button);
        return button;
    }

    /// <summary>
    /// 数字按钮（照上游 <c>IconNumericValueButton</c>）：图标 + 数值，
    /// 点一下归零、滚轮 ±1、悬停弹出滑杆（可以一次给多行，背景不透明度那格带「背景模糊」）。
    /// </summary>
    private Button MoveNumericButton(string icon, string tip, Func<int> read, int min, int max,
        Action<int> set, Func<(string Label, int Max, Func<int> Read, Action<int> Commit)[]> rows,
        Func<int, string> format)
    {
        var value = new TextBlock
        {
            Text = format(read()),
            FontSize = 12.5,
            MinWidth = 34,
            Margin = new Thickness(4, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            TextAlignment = TextAlignment.Center,
        };

        var content = new StackPanel { Orientation = Orientation.Horizontal };
        content.Children.Add(new ShapePath
        {
            Data = (Geometry)FindResource(icon),
            Style = (Style)FindResource("IconPathSm"),
        });
        content.Children.Add(value);

        var button = new Button
        {
            Style = (Style)FindResource("BarBtnSm"),
            Width = double.NaN,
            Padding = new Thickness(4, 0, 6, 0),
            ToolTip = tip,
            Margin = new Thickness(2, 0, 2, 0),
            Content = content,
        };

        button.Click += (_, _) =>
        {
            if (read() == min) return;
            set(min);
            value.Text = format(min);
            StyleChanged?.Invoke();
        };
        button.MouseWheel += (_, e) =>
        {
            int next = Math.Clamp(read() + (e.Delta > 0 ? 1 : -1), min, max);
            if (next == read()) return;
            set(next);
            value.Text = format(next);
            StyleChanged?.Invoke();
            e.Handled = true;
        };

        // 悬停出滑杆：离开按钮 / 滑杆 200ms 才收（鼠标要跨过那条缝）
        var slider = new MoveSlider(button);
        _moveSliders.Add(slider);
        foreach (var row in rows())
        {
            slider.Add(button, row.Label, row.Max, row.Read, row.Commit,
                v => value.Text = format(v));
        }
        slider.Closed += () => value.Text = format(read());

        var open = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) };
        open.Tick += (_, _) =>
        {
            open.Stop();
            if (!button.IsMouseOver) return;
            // 按住鼠标（正在拖工具条 / 点按钮）时别弹：那一下不该被滑杆截走
            if (Mouse.LeftButton != MouseButtonState.Released) return;
            value.Text = format(read());
            slider.Show();
        };
        button.MouseEnter += (_, _) => { open.Stop(); open.Start(); };
        button.MouseLeave += (_, _) => { open.Stop(); slider.CloseSoon(); };
        button.PreviewMouseDown += (_, _) => { open.Stop(); slider.Hide(); };

        _moveRefreshers.Add(() => value.Text = format(read()));
        MoveRow.Children.Add(button);
        return button;
    }

    private void MoveGap(double width) =>
        MoveRow.Children.Add(new Border { Width = width, Background = Brushes.Transparent });

    private void AddMoveSeparator()
    {
        MoveGap(4);
        MoveRow.Children.Add(new Border
        {
            Style = (Style)FindResource("ParamSeparator"),
            Margin = new Thickness(4, 0, 4, 0),
        });
        MoveGap(4);
    }

    // ============ 状态 ============

    /// <summary>覆盖层把移动参数条的当前值推过来（只在移动模式下有意义）。</summary>
    internal void SetMoveState(MoveBarState state)
    {
        if (!_moveBuilt) return;
        _moveState = state;

        _syncing = true;
        try
        {
            if (_moveAddBtn != null) _moveAddBtn.IsChecked = state.ArmedAdd;
            if (_moveSubtractBtn != null)
            {
                // 没有选区时减区没意义（上游也是置灰）
                _moveSubtractBtn.IsChecked = state.ArmedSubtract;
                _moveSubtractBtn.IsEnabled = state.HasRegions;
            }
            if (_moveCompaction != null) _moveCompaction.IsChecked = state.Compaction;
            if (_moveCursor != null)
            {
                _moveCursor.IsChecked = state.CursorVisible;
                _moveCursor.IsEnabled = state.CursorAvailable;
            }

            if (_moveQr != null)
            {
                _moveQr.IsChecked = state.QrVisible;
                _moveQr.IsEnabled = state.QrAvailable;
                _moveQr.ToolTip = state.QrAvailable
                    ? "显示二维码：识别选区里的码并标出来"
                    : "还没有识别到二维码（选区里有码时才会亮）";
            }

            if (_moveUnitPhysical != null) _moveUnitPhysical.IsChecked = !state.LogicalUnits;
            if (_moveUnitLogical != null) _moveUnitLogical.IsChecked = state.LogicalUnits;
            if (_moveBarHidden != null) _moveBarHidden.IsChecked = state.BarHidden;
            if (_moveRecapture != null) _moveRecapture.IsEnabled = !state.RecaptureBusy;

            foreach (var (mode, button) in _moveShapes) button.IsChecked = mode == state.Shape;
        }
        finally
        {
            _syncing = false;
        }

        foreach (var refresh in _moveRefreshers) refresh();
    }

    /// <summary>移动参数条显不显示（移动模式开 = 显示；其它工具 / 编辑窗不显示）。</summary>
    private void ShowMoveBar(bool show)
    {
        if (!_moveBuilt) return;
        if (!show) foreach (var slider in _moveSliders) slider.Hide();   // 收起时别把悬停滑杆留在屏幕上
        MoveBar.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
    }
}
