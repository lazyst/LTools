using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LTools.Core;
using LTools.Features;
using LTools.Features.CapturePro;
using LTools.Native;

namespace LTools.Views.CapturePro;

/// <summary>CaptureResultWindow 的「原图预览」部分。</summary>
public partial class CaptureResultWindow : Window
{
    // ============ 原文预览 ============

    /// <summary>
    /// 「原文预览」（照上游 <c>text_recognition/show_original_image_preview</c> +
    /// <c>setOriginalImagePreviewEnabled</c>）：勾上就在识别窗里**内嵌一栏**显示原图
    /// （默认形态，不遮挡任何东西、没有第二个窗口 / 层级问题）；点栏头的「⧉」弹出成独立小窗，
    /// 那时这一栏收起，小窗关掉再回到这一栏。
    /// </summary>
    private void Original_Changed(object sender, RoutedEventArgs e)
    {
        if (OriginalToggle.IsChecked == true) OpenPreview();
        else ClosePreview();
    }

    private CaptureOriginalPreviewWindow? _floating;
    private bool _previewDetached;
    private bool _previewPending;
    private bool _previewReplanQueued;
    private int _previewReplanQueuedCount;
    private int _previewReplanAppliedCount;
    private int _applyPreviewPlanCount;
    private int _setPaneSideCount;
    private OriginalPaneSide _paneSide;
    private double _paneSize;
    private bool _paneConfigured;
    private bool _closed;

    /// <summary>当前是否有一次合并后的预览重排在队列里（冒烟断言连写 Width/Height 只排一次）。</summary>
    internal bool PreviewReplanQueued => _previewReplanQueued;

    internal int PreviewReplanQueuedCount => _previewReplanQueuedCount;

    internal int PreviewReplanAppliedCount => _previewReplanAppliedCount;

    internal int ApplyPreviewPlanCount => _applyPreviewPlanCount;

    internal int SetPaneSideCount => _setPaneSideCount;

    /// <summary>为了 1:1 把窗口撑大之前的矩形（收起预览时收回去）。</summary>
    private Rect _beforePreview;

    /// <summary>内嵌栏 / 小窗的按钮接线（两个构造函数都要走一遍）。</summary>
    private void WirePreview()
    {
        PreviewPane.PopOutRequested += DetachPreview;
        PreviewPane.CloseRequested += () => OriginalToggle.IsChecked = false;
    }

    private void OpenPreview()
    {
        if (_image == null) return;

        // 构造期 / Loaded 之前 ActualWidth 还是 0：等窗口量好尺寸再来
        if (!IsLoaded)
        {
            _previewPending = true;
            return;
        }

        if (_previewDetached) ShowFloatingPreview();
        else ShowPreviewPane();
    }

    /// <summary>
    /// 摆原文栏：**能 1:1 就 1:1**——文字层和原图都按 100% 完整显示（不滚不缩）。
    /// 宽度够就左右并列；宽度不够但高度够就上下并列；两样都不够才退回「右侧一栏 + 缩放」。
    /// </summary>
    /// <param name="fitWindow">
    /// true = 为了 1:1 可以把窗口撑大（用户刚勾上预览）；false = 窗口尺寸已经定了（最大化 / 还原后重排），
    /// 只按现在的内容区选边和大小。
    /// </param>
    private void ApplyPreviewPlan(bool fitWindow)
    {
        _applyPreviewPlanCount++;
        if (_image == null) return;

        Rect work = WorkAreaOfWindow();
        Size chrome = Chrome();
        var image = new Size(Math.Max(1, _image.PixelWidth / _scale),
            Math.Max(1, _image.PixelHeight / _scale));

        // 能用多少内容区：要撑窗口时按「工作区 − 固定开销」，否则按现在这一块（扣掉边框）
        Size contentArea = ContentAreaSize();
        var available = fitWindow
            ? new Size(Math.Max(1, work.Width - chrome.Width), Math.Max(1, work.Height - chrome.Height))
            : new Size(Math.Max(1, contentArea.Width), Math.Max(1, contentArea.Height));

        OriginalPanePlan plan = OriginalPreviewLayout.Plan(image, available, chrome);

        // 用户刚勾上预览：按方案把窗口撑到该有的大小（左右约 2 倍图宽 / 上下约 2 倍图高；
        // 都放不下时方案是「撑满可用区的左右对照」），再把窗口夹回工作区并居中。
        double finalWindowWidth;
        double finalWindowHeight;
        if (fitWindow)
        {
            // Rect 的 default(0,0,0,0) 不是 IsEmpty（那个只认 Rect.Empty 的哨兵），所以按宽度判
            // ——踩过：没记过时收起预览会把窗口缩成 MinWidth。
            if (_beforePreview.Width <= 0)
                _beforePreview = new Rect(Left, Top, ActualWidth, ActualHeight);

            double cx = Left + ActualWidth / 2, cy = Top + ActualHeight / 2;
            Width = Math.Min(plan.Window.Width, work.Width);
            Height = Math.Min(plan.Window.Height, work.Height);
            Left = Math.Clamp(cx - Width / 2, work.Left, Math.Max(work.Left, work.Right - Width));
            Top = Math.Clamp(cy - Height / 2, work.Top, Math.Max(work.Top, work.Bottom - Height));
            finalWindowWidth = Width;
            finalWindowHeight = Height;
        }
        else
        {
            finalWindowWidth = ActualWidth;
            finalWindowHeight = ActualHeight;
        }

        // 直接按最终窗口内容区夹取一次 pane：不再用设置后尚未布局的旧 ActualWidth * 0.55。
        double contentWidth = Math.Max(1, finalWindowWidth - chrome.Width);
        double contentHeight = Math.Max(1, finalWindowHeight - chrome.Height);
        double paneLimit = plan.Side == OriginalPaneSide.Right ? contentWidth : contentHeight;
        double pane = Math.Clamp(plan.Pane, 1, Math.Max(1, paneLimit));
        SetPaneSide(plan.Side, pane);

        bool sameImage = PreviewPane.HasImage(_image, _scale);
        PreviewPane.SetImage(_image, _scale);
        if (!sameImage)
        {
            if (plan.OneToOne) PreviewPane.ShowOneToOne();
            else PreviewPane.FitToViewport();
        }
        else
        {
            PreviewPane.RefitIfFitted();
        }
    }

    /// <summary>把原文栏挪到右边或下边（列 / 行 + 分隔条方向 + 边框），两种形态共用一份内容区。</summary>
    private void SetPaneSide(OriginalPaneSide side, double size)
    {
        _setPaneSideCount++;
        size = Math.Max(1, size);
        bool sameSide = _paneConfigured && _paneSide == side;
        bool sameSize = sameSide && Math.Abs(size - _paneSize) < 0.5;
        if (sameSide && sameSize && PreviewHost.Visibility == Visibility.Visible) return;

        bool bottom = side == OriginalPaneSide.Bottom;
        if (!sameSide)
        {
            PreviewColumn.MinWidth = bottom ? 0 : 240;
            PreviewRow.MinHeight = bottom ? 160 : 0;
            Grid.SetRow(PreviewHost, bottom ? 2 : 0);
            Grid.SetColumn(PreviewHost, bottom ? 0 : 2);
            Grid.SetColumnSpan(PreviewHost, bottom ? 3 : 1);

            Grid.SetRow(PreviewSplitter, bottom ? 1 : 0);
            Grid.SetColumn(PreviewSplitter, bottom ? 0 : 1);
            Grid.SetColumnSpan(PreviewSplitter, bottom ? 3 : 1);

            PreviewSplitter.ResizeDirection = bottom ? GridResizeDirection.Rows : GridResizeDirection.Columns;
            PreviewSplitter.Width = bottom ? double.NaN : 7;
            PreviewSplitter.Height = bottom ? 7 : double.NaN;
            PreviewSplitter.HorizontalAlignment = bottom ? HorizontalAlignment.Stretch : HorizontalAlignment.Center;
            PreviewSplitter.VerticalAlignment = bottom ? VerticalAlignment.Center : VerticalAlignment.Stretch;

            // 栏在右边是竖线、在下边是横线
            PreviewHost.BorderThickness = bottom ? new Thickness(0, 1, 0, 0) : new Thickness(1, 0, 0, 0);
            _paneSide = side;
        }

        if (!sameSize)
        {
            PreviewColumn.Width = bottom ? new GridLength(0) : new GridLength(size);
            PreviewRow.Height = bottom ? new GridLength(size) : new GridLength(0);
            _paneSize = size;
        }

        _paneConfigured = true;
        PreviewSplitter.Visibility = Visibility.Visible;
        PreviewHost.Visibility = Visibility.Visible;
    }

    /// <summary>内容区里面真正能摆文字层 / 原文栏的尺寸（扣掉 ContentBorder 的边框）。</summary>
    private Size ContentAreaSize()
    {
        Thickness border = ContentBorder.BorderThickness;
        return new Size(
            Math.Max(0, ContentBorder.ActualWidth - border.Left - border.Right),
            Math.Max(0, ContentBorder.ActualHeight - border.Top - border.Bottom));
    }

    /// <summary>窗口里除内容区之外的固定开销（标题栏 / 页签 / 底栏 / 外边距 / 内容区边框）：量出来，没量过就按布局常量估。</summary>
    private Size Chrome()
    {
        Size content = ContentAreaSize();
        if (content.Width > 0 && content.Height > 0 &&
            ActualWidth > content.Width && ActualHeight > content.Height)
        {
            return new Size(ActualWidth - content.Width, ActualHeight - content.Height);
        }

        return new Size(28, 172);
    }

    /// <summary>最大化 / 还原之后按新的内容区重排一次（等这一帧布局量好再算；多次触发合并成一次）。</summary>
    private void ReplanPreview()
    {
        if (_closed || OriginalToggle.IsChecked != true || _previewDetached) return;
        if (_previewReplanQueued) return;
        _previewReplanQueued = true;
        _previewReplanQueuedCount++;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            _previewReplanQueued = false;
            if (_closed || OriginalToggle.IsChecked != true || _previewDetached) return;
            _previewReplanAppliedCount++;
            ApplyPreviewPlan(fitWindow: false);
        }), System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private void ShowPreviewPane()
    {
        if (_image == null) return;

        PreviewPane.CanPopOut = true;
        ApplyPreviewPlan(fitWindow: !_maximized);
    }

    private void HidePreviewPane()
    {
        if (PreviewHost.Visibility != Visibility.Visible) return;

        PreviewColumn.MinWidth = 0;
        PreviewRow.MinHeight = 0;
        PreviewColumn.Width = new GridLength(0);
        PreviewRow.Height = new GridLength(0);
        PreviewSplitter.Visibility = Visibility.Collapsed;
        PreviewHost.Visibility = Visibility.Collapsed;
        _paneConfigured = false;
        _paneSize = 0;

        // 为了 1:1 撑大过就把窗口收回去（最大化态由它自己管）
        if (!_maximized && _beforePreview.Width > 0)
        {
            Rect before = _beforePreview;
            _beforePreview = default;
            Left = before.Left;
            Top = before.Top;
            Width = Math.Max(MinWidth, before.Width);
            Height = Math.Max(MinHeight, before.Height);
        }
    }

    /// <summary>栏头「⧉」：把这一栏换成独立小窗（尺寸 / 摆位见 <see cref="OriginalPreviewPlacement"/>）。</summary>
    private void DetachPreview()
    {
        if (_image == null) return;

        _previewDetached = true;
        HidePreviewPane();
        ShowFloatingPreview();
    }

    private void ShowFloatingPreview()
    {
        if (_image == null) return;

        if (_floating == null)
        {
            _floating = new CaptureOriginalPreviewWindow(_image, _scale) { Owner = this };
            _floating.CloseRequested += () => OriginalToggle.IsChecked = false;
            _floating.Closed += (_, _) =>
            {
                _floating = null;
                if (!_previewDetached) return;

                // 小窗被直接关掉（不是点 ✕ / Esc）：退回内嵌那一栏，别把预览弄丢
                _previewDetached = false;
                if (OriginalToggle.IsChecked == true) ShowPreviewPane();
            };
            _floating.Show();
        }

        FollowOriginalPreview();
    }

    private void ClosePreview()
    {
        _previewDetached = false;

        CaptureOriginalPreviewWindow? floating = _floating;
        _floating = null;
        if (floating != null)
        {
            try { floating.Close(); }
            catch (InvalidOperationException) { /* 已经关掉 */ }
        }

        HidePreviewPane();
    }

    /// <summary>把原文小窗贴到识别窗旁边（右 → 左 → 上 → 下，四周都不够才贴内侧），并夹进工作区。</summary>
    private void FollowOriginalPreview()
    {
        if (_floating is not { IsVisible: true }) return;
        if (_floating.UserMoved) return;      // 用户自己挪过就别再拽回去

        Rect host = new(Left, Top, Math.Max(1, ActualWidth), Math.Max(1, ActualHeight));
        _floating.PlaceBeside(host, WorkArea());
    }

    /// <summary>识别窗所在显示器的工作区（DIP）。</summary>
    private Rect WorkArea()
    {
        ScreenGeometry? screen = CaptureRecordWindow.ScreenOf(_area);
        double scale = screen?.Scale ?? _scale;
        if (scale <= 0) scale = 1;
        if (screen == null)
        {
            ScreenGeometry? primary = Screens.Primary();
            if (primary == null) return Rect.Empty;
            return new Rect(primary.WorkLeft / scale, primary.WorkTop / scale,
                primary.WorkWidth / scale, primary.WorkHeight / scale);
        }

        return new Rect(screen.WorkLeft / scale, screen.WorkTop / scale,
            screen.WorkWidth / scale, screen.WorkHeight / scale);
    }

    private void Fill_Changed(object sender, RoutedEventArgs e)
    {
        if (OcrCanvas == null) return;
        OcrCanvas.SetFillBackground(FillToggle.IsChecked == true);
    }

    /// <summary>
    /// 「保存图片」：照上游 <c>text_recognition/save_recognition_result_as_image</c>——
    /// 打开时保存带上当前识别 / 译文结果的图，关掉时只存原图。
    /// </summary>
    private void SaveImage_Click(object sender, RoutedEventArgs e)
    {
        if (_translatedLines != null)
        {
            string blocked = TranslationImageBlockReason();
            if (blocked.Length > 0)
            {
                ToastService.Show(blocked, "保存图片", 3200, ToastKind.warning);
                return;
            }
        }

        BitmapSource? image = BuildSavableImage();
        if (image == null)
        {
            ToastService.Show("没有可保存的图片", "保存图片", 1600, ToastKind.warning);
            return;
        }

        CaptureSave.TrySave(this, image, CaptureSave.DefaultName, default,
            _area.Width > 0 && _area.Height > 0 ? _area : null);
    }

    /// <summary>保存 / 复制用的成品图（尊重「保存识别结果图片」开关）。</summary>
    /// <remarks>
    /// 识别结果图 = **原截图 + 原位替换的文字**（照上游 <c>renderScreenshotRecognitionImage</c>：
    /// 先把选区原图铺满，再按行把底色盖上去、把文字按原位置画回来）。所以这里必须
    /// <c>includeSource: true</c>——传 <c>false</c> 出来的是「只有文字、裁到文字外接框」的一张图，
    /// 保存下来根本不是截图（用户报过「保存的不是截图」）。
    /// </remarks>
    internal BitmapSource? BuildSavableImage()
    {
        if (_image == null) return null;

        // 译文视图：只有全部翻译单元完成才允许导出译文图片（未完成 / 部分失败返回 null，由调用方说明原因）
        if (_translatedLines != null)
        {
            if (!TranslationComplete) return null;
            if (!TextRecognitionStore.SaveResultAsImage) return _image;
            return RenderTranslationImage() ?? _image;
        }

        if (!TextRecognitionStore.SaveResultAsImage) return _image;

        if (_model == null || _layer.Count == 0) return _image;

        return OcrImageRenderer.Render(_image, _layer, _model.Lines, includeSource: true,
                   fillBackground: FillToggle.IsChecked == true,
                   fillStyle: TextRecognitionStore.FillStyle,
                   highlight: TextRecognitionStore.ShowTextHighlighting,
                   devicePixelRatio: VisualTreeHelper.GetDpi(this).DpiScaleX)
               ?? _image;
    }

}
