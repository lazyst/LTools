using System;
using LTools.Core;
using LTools.Features.CapturePro;

namespace LTools.Views.CapturePro;

/// <summary>
/// 覆盖层的「移动参数条」接线：加区 / 减区、区域形状、紧凑布局、背景不透明度 / 模糊、
/// 光标、重新截图、二维码、显示单位、隐藏信息条。
/// </summary>
/// <remarks>
/// 工具条只抛事件，值全部由这里写：外观进 <see cref="SelectionStore"/> / 文档，界面设置进
/// <see cref="OverlayUiSettings"/>。状态回推走 <see cref="UpdateMoveBar"/>（由 <c>UpdateChrome</c> 调）。
/// </remarks>
public partial class CaptureOverlayWindow
{
    /// <summary>
    /// 「加区 / 减区」按下了：**下一次**拖 / 画就用这个模式（点第二次 / Esc / 换工具取消）。
    /// 用一次就清掉——LTools 的 Esc 是「退出这次截图」，留着一个看不见的模式会把人困住。
    /// </summary>
    private RegionMode? _armedRegion;

    private void WireMoveBar()
    {
        Toolbar.RegionModeRequested += OnRegionModeRequested;
        Toolbar.RegionTypeRequested += OnRegionTypeRequested;
        Toolbar.CompactionRequested += OnCompactionRequested;
        Toolbar.CompactionSpacingRequested += OnCompactionSpacingRequested;
        Toolbar.BackgroundOpacityRequested += OnBackgroundOpacityRequested;
        Toolbar.BackgroundBlurRequested += OnBackgroundBlurRequested;
        Toolbar.CursorToggleRequested += () => SetCursorVisible(!_doc.CursorVisible);
        Toolbar.RecaptureRequested += () =>
        {
            if (!RecaptureBusy) _ = RecaptureAsync();
        };
        Toolbar.SelectionBarHiddenRequested += OnSelectionBarHiddenRequested;
        Toolbar.DisplayUnitRequested += OnDisplayUnitRequested;
    }

    /// <summary>把移动参数条的当前值推过去（只在移动模式下有意义，工具栏自己知道该不该显示）。</summary>
    private void UpdateMoveBar()
    {
        if (!Toolbar.HasMoveBar) return;

        Toolbar.SetMoveState(new MoveBarState
        {
            ArmedAdd = _armedRegion == RegionMode.Add,
            ArmedSubtract = _armedRegion == RegionMode.Subtract,
            HasRegions = _regions.Count > 0,
            Shape = _shape,
            Compaction = _doc.CompactLayout,
            CompactionSpacing = _doc.CompactSpacing,
            BackgroundOpacity = _selStyle.BackgroundOpacity,
            BackgroundBlur = _selStyle.BackgroundBlur,
            CursorVisible = _doc.CursorVisible,
            CursorAvailable = _doc.CursorAvailable,
            QrAvailable = _qrAuto && !_qrBusy && _qrHits.Count > 0,
            QrVisible = _qrVisible,
            LogicalUnits = OverlayUiSettings.LogicalUnits,
            BarHidden = OverlayUiSettings.SelectionToolbarHidden,
            RecaptureBusy = RecaptureBusy,
        });
    }

    private void OnRegionModeRequested(RegionMode mode)
    {
        _armedRegion = _armedRegion == mode ? null : mode;
        UpdateChrome();
    }

    private void OnRegionTypeRequested(SelectionMode mode) => SetSelectionShape(mode);

    /// <summary>
    /// 紧凑布局（照上游 <c>layoutCompactionChanged</c>）：立刻算一遍导出方案，
    /// 把压缩后的尺寸报出来——覆盖层画的是实时桌面，没法把「抽掉空白」直接画在屏幕上，
    /// 所以用「压缩后 812×640（原 1024×640）」这样的即时反馈代替。
    /// </summary>
    private void OnCompactionRequested(bool enabled)
    {
        SelectionStore.SetCompaction(enabled);
        _doc.CompactLayout = enabled;
        UpdateChrome();

        if (!enabled || _doc.CompactedOutputSize() is not { } size) return;

        var area = _doc.Area;
        ToastService.Show($"紧凑布局：导出 {size.Width}×{size.Height}（原 {area.Width}×{area.Height}）",
            null, 1800, ToastKind.info, key: "capture-compaction");
    }

    private void OnCompactionSpacingRequested(int spacing)
    {
        spacing = Math.Clamp(spacing, 0, 100);
        SelectionStore.SetCompactionSpacing(spacing);
        _doc.CompactSpacing = spacing;
        UpdateChrome();
    }

    private void OnBackgroundOpacityRequested(int percent)
    {
        percent = Math.Clamp(percent, 0, 100);
        SelectionStore.SetBackgroundOpacity(percent);
        ApplySelStyle(_selStyle with { BackgroundOpacity = percent });
        UpdateChrome();
    }

    private void OnBackgroundBlurRequested(int percent)
    {
        percent = Math.Clamp(percent, 0, 100);
        SelectionStore.SetBackgroundBlur(percent);
        ApplySelStyle(_selStyle with { BackgroundBlur = percent });
        UpdateChrome();
    }

    private void OnSelectionBarHiddenRequested(bool hidden)
    {
        OverlayUiSettings.SetSelectionToolbarHidden(hidden);
        UpdateChrome();
    }

    private void OnDisplayUnitRequested(string unit)
    {
        OverlayUiSettings.SetSelectionDisplayUnit(unit);
        UpdateChrome();
    }
}
