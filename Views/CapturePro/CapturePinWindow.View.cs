using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LTools.Features;
using LTools.Features.CapturePro;
using LTools.Views.Controls;

namespace LTools.Views.CapturePro;

/// <summary>
/// 贴图的显示形态：局部显示（取景框）、缩略图小方块、标注回填，以及它们共用的内容尺寸 / 偏移落地。
/// </summary>
public partial class CapturePinWindow
{
    // ============ 局部显示 ============

    /// <summary>
    /// 开 / 关局部显示。开：窗口缩成取景框（不超过内容，也不超过工作区），内容居中；
    /// 关：窗口回到普通视图（按内容尺寸、装不下夹到工作区），内容居中。两种切换都不跳走。
    /// </summary>
    public void SetViewport(bool on)
    {
        if (_live) return;                    // 实时贴图不切取景框：窗口尺寸一变就和选区那块脱钩了
        if (on && _ocrMode) ExitOcrMode();    // 取景框里文字层拖不动也看不全：先退出文字层
        ExitHideToTop();                      // 换形态前先退出收顶部（几何要变了）
        if (_viewport == on) return;
        if (on && _thumb) SetThumbnail(false);        // 两种特殊形态互斥
        _viewport = on;

        var content = ContentSize;

        if (on)
        {
            var view = PinMath.ViewportSize(content, WindowSizing.WorkAreaOf(this));
            ResizeCentered(view);
            _pan = PinMath.CenterPan(content, new Size(Width, Height));
        }
        else
        {
            FitNormalView();
        }

        ApplyContent();
        ApplyFrame();
        ApplyCursor();
        RefreshHoverChrome();
        SyncHiddenTextLayer();          // 取景框里拖动是平移内容，文字划选先收起
    }

    /// <summary>工作区（窗口所在显示器的 DIP 矩形）。</summary>
    private Rect CurrentWorkArea() => WindowSizing.WorkAreaOf(this);

    /// <summary>内容在当前缩放下的尺寸是否超过窗口（超过就可以拖动平移看别处）。</summary>
    internal bool ContentOverflow
    {
        get
        {
            var content = ContentSize;
            return content.Width > Width + 0.5 || content.Height > Height + 0.5;
        }
    }

    /// <summary>
    /// 普通贴图回到「装得下就按内容、装不下就夹到工作区」的窗口尺寸，内容居中去中间那块；
    /// 退出取景框 / 缩略图 / 换内容 / 缩放取消后都走这一处。
    /// </summary>
    private void FitNormalView()
    {
        var content = ContentSize;
        var view = PinMath.FitView(content, CurrentWorkArea().Size);
        ResizeCentered(view);
        _pan = PinMath.CenterPan(content, new Size(Width, Height));
    }

    /// <summary>按当前窗口几何算一次缩放的框架落点（普通贴图 / 局部显示共用，见 <see cref="PinMath.ZoomTo"/>）。</summary>
    private PinMath.ZoomFrame ZoomFrameTo(double zoom, Point at, string? mode)
    {
        Rect work = CurrentWorkArea();
        return PinMath.ZoomTo(new Point(Left, Top), _pan, new Size(Width, Height), _zoom, zoom,
            new Size(_baseWidth, _baseHeight), at, mode, work.Size, _viewport, work);
    }

    /// <summary>把缩放结果一次落到窗口与内容上（滚轮 / 菜单 / 快捷键共用，别各写一套）。</summary>
    private void ApplyZoomFrame(PinMath.ZoomFrame frame)
    {
        _zoom = frame.Zoom;
        _pan = frame.Pan;
        Width = frame.View.Width;
        Height = frame.View.Height;
        Left = frame.Origin.X;
        Top = frame.Origin.Y;
        ApplyContent();
        RefreshHoverChrome();
    }

    /// <summary>改窗口尺寸但守住中心（进入 / 退出取景框、缩小到工作区里都用它）。</summary>
    private void ResizeCentered(Size size)
    {
        double cx = Left + Width / 2;
        double cy = Top + Height / 2;

        Width = Math.Max(1, size.Width);
        Height = Math.Max(1, size.Height);

        var box = new Rect(cx - Width / 2, cy - Height / 2, Width, Height);
        Rect work = CurrentWorkArea();
        if (work.Width > 0 && work.Height > 0 && Width <= work.Width + 0.5 && Height <= work.Height + 0.5)
        {
            // 正常形态（取景框 / 缩略图 / 退出特殊形态）：窗口整块留在工作区里
            Point placed = PinMath.PlaceWindow(new Point(box.Left, box.Top), new Size(Width, Height), work);
            Left = placed.X;
            Top = placed.Y;
            return;
        }

        // 比工作区还大（标注覆盖层临时铺满整张图）：守住中心，只保证至少一块留在这个桌面里
        Vector delta = PinMath.ConstrainGroupMove(new Vector(0, 0), new[] { box },
            PinMath.VirtualDesktop, PinMath.KeepVisible);

        Left = box.Left + delta.X;
        Top = box.Top + delta.Y;
    }

    /// <summary>把内容尺寸与偏移写到界面（缩放 / 平移 / 进出取景框 / 缩略图都只调它）。</summary>
    private void ApplyContent()
    {
        Title = $"贴图 {PinMath.ZoomPercent(_zoom)}%";

        // 文字层 / 隐形文字层跟着同一套几何走（源图像素 × _zoom ÷ _scale，平移共用 PanTransform）
        if (_ocrMode || _hiddenTextSelection) ApplyOcrGeometry();

        // 圆角跟着缩放走（图里的圆角是成品图像素，窗口描边要用当前 DIP 半径）
        Frame.CornerRadius = new CornerRadius(_thumb ? 0 : _appearance.RadiusDip(_scale, _zoom));

        if (_thumb)
        {
            // 缩略图：整张图等比塞进方块（按 100% 铺的话只能看见左上角一块）
            Shot.Width = Math.Max(1, Width);
            Shot.Height = Math.Max(1, Height);
            PanTransform.X = 0;
            PanTransform.Y = 0;
            return;
        }

        var content = ContentSize;
        Shot.Width = content.Width;
        Shot.Height = content.Height;
        PanTransform.X = _pan.X;
        PanTransform.Y = _pan.Y;
    }

    // ============ 缩略图模式 ============

    /// <summary>
    /// 缩略图模式：缩成一个 <see cref="PinMath.ThumbnailSide"/> 的小方块（图等比放进去），再点一次还原。
    /// 与局部显示互斥（一个是「只露一块」、一个是「整张缩小」）；开关放在右键菜单里，双击也能还原。
    /// </summary>
    public void SetThumbnail(bool on)
    {
        if (_live && on) return;              // 缩成方块就看不见实时的内容了；退出实时之后随便切
        if (on && _ocrMode) ExitOcrMode();    // 83 DIP 的方块里读不了字，先退出文字层
        ExitHideToTop();                      // 缩略图是另一种形态：先退出收顶部
        if (_thumb == on) return;

        if (on)
        {
            if (_clickThrough) SetClickThrough(false);  // 穿透态里这块方块也点不到，先退出去（照上游 setThumbnailMode）
            if (_viewport) SetViewport(false);        // 两种特殊形态互斥
            _thumb = true;
            Shot.Stretch = Stretch.Uniform;
            ResizeCentered(new Size(PinMath.ThumbnailSide, PinMath.ThumbnailSide));
            _pan = default;
        }
        else
        {
            _thumb = false;
            Shot.Stretch = Stretch.Fill;
            FitNormalView();                      // 回到整张图（缩放不变；装不下才夹到工作区）
        }

        ApplyContent();
        ApplyChrome();
        ApplyCursor();
        RefreshHoverChrome();
        RefreshBadges();                              // 方块里不挂徽标
        SyncHiddenTextLayer();                        // 83 DIP 的方块里不划选文字
    }

    // ============ 标注 ============

    /// <summary>
    /// 标注这张贴图：覆盖层开在贴图上面（冻结画面就是它自己），标完的结果换回这张贴图。
    /// 热键 / 鼠标钩子的让路在 <see cref="CaptureSession.TryEdit"/> 里，别在这里另写一份。
    /// </summary>
    private void AnnotateContent()
    {
        if (_live) return;                    // 实时贴图的内容每 200ms 换一次，标了也留不住
        ExitOcrMode();                        // 标注要回到整张图的 100%：文字层先退出
        ExitHideToTop();                      // 覆盖层要按整张图定位，收顶部状态先退出

        // 覆盖层只能把图按「像素 1:1」铺开，所以标注前先回到整张图的 100%：
        // 缩略图 / 取景框里都只看得见一部分，缩放 200% 时覆盖层与贴图本身对不上。
        if (_thumb) SetThumbnail(false);
        if (_viewport) SetViewport(false);
        if (Math.Abs(_zoom - 1) > 0.001) SetZoom(1);

        // 覆盖层临时要盖满整张图（物理像素 1:1），窗口在这一步铺到内容全尺寸，不受工作区上限；
        // 取消或标完都会回到受工作区约束的普通视图（见 ReplaceContent / FitNormalView）。
        ResizeCentered(ContentSize);
        _pan = default;
        ApplyContent();

        var result = CaptureSession.TryEdit(_content, PhysicalArea());
        if (result == null)
        {
            FitNormalView();
            ApplyContent();
            return;
        }

        ReplaceContent(result);
    }

    /// <summary>窗口现在占着的屏幕物理像素矩形（被拖到别的显示器时按当前 DPI 算）。</summary>
    private Int32Rect PhysicalArea()
    {
        double sx = _scale, sy = _scale;
        if (PresentationSource.FromVisual(this)?.CompositionTarget is { } target)
        {
            var ttd = target.TransformToDevice;
            if (ttd.M11 > 0) sx = ttd.M11;
            if (ttd.M22 > 0) sy = ttd.M22;
        }

        return new Int32Rect(
            (int)Math.Round(Left * sx), (int)Math.Round(Top * sy),
            Math.Max(2, (int)Math.Round(Width * sx)), Math.Max(2, (int)Math.Round(Height * sy)));
    }

    /// <summary>换掉贴的内容（标注之后）：回到 100% 并按新图尺寸贴合窗口（受工作区约束）。</summary>
    private void ReplaceContent(BitmapSource image)
    {
        ResetOcrCache();                      // 换图之后旧的文字层对不上了
        ExitHideToTop();                      // 内容是拖放换的：先退出收顶部再重排几何
        _content = image;
        Shot.Source = image;
        _zoom = 1;
        _copies = Array.Empty<PinCardCopy>();     // 标注之后卡片上的复制热区对不上了
        _baseWidth = Math.Max(1, image.PixelWidth / _scale);
        _baseHeight = Math.Max(1, image.PixelHeight / _scale);

        if (!_viewport && !_thumb) FitNormalView();
        else _pan = PinMath.CenterPan(ContentSize, new Size(Width, Height));
        ApplyContent();
        ApplyCursor();
        RefreshHoverChrome();
    }
}
