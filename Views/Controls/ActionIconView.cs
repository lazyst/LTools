using System;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using LTools.Core.Apps;
using LTools.Features;

namespace LTools.Views.Controls;

/// <summary>
/// 动作图标控件：内置键绘制 Phosphor Bold / Regular 矢量（256 网格，等比居中，字重由 <see cref="Weight"/> 选择）；目标类简单动作的
/// <c>"target"</c> 先画回退内置图标（按当前字重），后台 shell 图标就绪后替换为位图，失败保持回退并标记缺失；
/// <c>custom:&lt;sha16&gt;</c> 加载 <c>icons/</c> 里的冻结位图（原色不染色），缺失 / 损坏回退内置矢量。
/// </summary>
/// <remarks>
/// <para>
/// 尺寸由调用方给整数 <c>Width</c> / <c>Height</c>（面板常规 24 Regular、紧凑 15 Bold、选择器 20 Regular、
/// 编辑器 / 简单动作预览 22 Regular；其余列表 / 托盘 / 悬浮 / 暂存 / 头部等保持原尺寸 Bold）。悬停 / 选中 /
/// 禁用状态仍由外层容器背景、边框、Opacity 表达；位图（shell 图标 / 自定义图标）保留自身颜色，矢量填充跟随
/// <see cref="Foreground"/>。默认字重为 Bold，避免未显式设置的小图标误切细线。
/// </para>
/// <para>
/// shell 提取只在控件进入可视树并可见后发起，不阻塞首帧；同一目标由 <see cref="AppIcons"/> 的
/// STA 队列与缓存去重，控件切换 <see cref="IconRef"/> / 卸载后旧回调自动失效。
/// </para>
/// </remarks>
public sealed class ActionIconView : FrameworkElement
{
    private const double GridSize = 256.0;

    public static readonly DependencyProperty IconRefProperty = DependencyProperty.Register(
        nameof(IconRef), typeof(ActionIconRef), typeof(ActionIconView),
        new FrameworkPropertyMetadata(ActionIconRef.FromKey(IconCatalog.Default),
            FrameworkPropertyMetadataOptions.AffectsRender, OnIconRefChanged));

    public static readonly DependencyProperty ForegroundProperty = TextElement.ForegroundProperty.AddOwner(
        typeof(ActionIconView),
        new FrameworkPropertyMetadata(Brushes.Black,
            FrameworkPropertyMetadataOptions.Inherits | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty WeightProperty = DependencyProperty.Register(
        nameof(Weight), typeof(ActionIconWeight), typeof(ActionIconView),
        new FrameworkPropertyMetadata(ActionIconWeight.Bold, FrameworkPropertyMetadataOptions.AffectsRender));

    private ActionIconTargetPlan _plan;
    private ImageSource? _bitmap;
    private bool _targetMissing;
    private int _version;
    private int _requestedVersion = -1;

    public ActionIconView()
    {
        Focusable = false;
        IsHitTestVisible = false;
        SnapsToDevicePixels = true;
        UseLayoutRounding = true;
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
        Loaded += (_, _) => EnsureRequested();
        Unloaded += (_, _) => _requestedVersion = -1;
        IsVisibleChanged += (_, _) => { if (IsVisible) EnsureRequested(); };
    }

    /// <summary>图标引用：内置键 / 目标键 + 目标上下文（未知 / 空值回退 app）。</summary>
    public ActionIconRef IconRef
    {
        get => (ActionIconRef)GetValue(IconRefProperty);
        set => SetValue(IconRefProperty, value);
    }

    /// <summary>填充色（继承父级 Foreground，可在 XAML 用 TemplateBinding / Binding 覆盖）；位图图标不受它着色。</summary>
    public Brush Foreground
    {
        get => (Brush)GetValue(ForegroundProperty);
        set => SetValue(ForegroundProperty, value);
    }

    /// <summary>内置矢量字重；默认 Bold。大尺寸点显式设 Regular，位图路径不受影响。</summary>
    public ActionIconWeight Weight
    {
        get => (ActionIconWeight)GetValue(WeightProperty);
        set => SetValue(WeightProperty, value);
    }

    /// <summary>
    /// 当前目标类简单动作的目标是否存在且能取出 shell 图标；只有目标键请求失败 / 目标不存在时为 true。
    /// 简单动作编辑表单据此显示「未找到目标，使用默认图标」。
    /// </summary>
    public bool TargetMissing => _targetMissing;

    /// <summary>目标缺失状态变化（后台解析完成 / 切换目标后）。</summary>
    public event EventHandler? TargetStateChanged;

    private static void OnIconRefChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((ActionIconView)d).ApplyIconRef();

    private void ApplyIconRef()
    {
        _plan = ActionIconResolver.Plan(IconRef);
        _version++;
        _requestedVersion = -1;
        _bitmap = null;

        bool missing = _plan.TargetRequested && _plan.Query == null;
        if (_plan.Query is { } query && AppIcons.TryGetCached(query, out ImageSource? cached))
        {
            _bitmap = cached;
            missing = _plan.TargetRequested && cached == null;
            _requestedVersion = _version;
        }
        else if (_plan.CustomPath is { } customPath)
        {
            // 自定义图标是本地已规范化 PNG：命中缓存立即冻结位图；缺失 / 坏图保持回退内置矢量。
            _bitmap = CustomIconCache.Load(customPath);
        }

        SetTargetMissing(missing);
        InvalidateVisual();
        if (IsLoaded && IsVisible) EnsureRequested();
    }

    private void EnsureRequested()
    {
        if (_plan.Query is not { } query) return;
        if (_requestedVersion == _version) return;

        if (AppIcons.TryGetCached(query, out ImageSource? cached))
        {
            _requestedVersion = _version;
            ApplyShellResult(cached);
            return;
        }

        _requestedVersion = _version;
        int version = _version;
        AppIcons.Request(query, icon =>
        {
            if (version != _version) return;
            ApplyShellResult(icon);
        });
    }

    private void ApplyShellResult(ImageSource? icon)
    {
        _bitmap = icon;
        SetTargetMissing(_plan.TargetRequested && icon == null);
        InvalidateVisual();
    }

    private void SetTargetMissing(bool missing)
    {
        if (_targetMissing == missing) return;
        _targetMissing = missing;
        TargetStateChanged?.Invoke(this, EventArgs.Empty);
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        base.OnRender(drawingContext);
        double width = ActualWidth;
        double height = ActualHeight;
        if (width <= 0 || height <= 0) return;

        double side = Math.Min(width, height);
        double offsetX = (width - side) / 2.0;
        double offsetY = (height - side) / 2.0;

        if (_bitmap is { } bitmap)
        {
            double drawWidth = side;
            double drawHeight = side;
            double bitmapWidth = bitmap.Width;
            double bitmapHeight = bitmap.Height;
            if (bitmapWidth > 0 && bitmapHeight > 0)
            {
                double scale = Math.Min(side / bitmapWidth, side / bitmapHeight);
                drawWidth = bitmapWidth * scale;
                drawHeight = bitmapHeight * scale;
            }

            drawingContext.DrawImage(bitmap,
                new Rect(offsetX + (side - drawWidth) / 2.0, offsetY + (side - drawHeight) / 2.0,
                    drawWidth, drawHeight));
            return;
        }

        double geometryScale = side / GridSize;
        drawingContext.PushTransform(new MatrixTransform(geometryScale, 0, 0, geometryScale, offsetX, offsetY));
        drawingContext.DrawGeometry(Foreground ?? Brushes.Black, null, ActionIconResolver.Resolve(IconRef, Weight));
        drawingContext.Pop();
    }
}
