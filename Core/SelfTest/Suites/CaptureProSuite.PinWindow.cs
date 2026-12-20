using System;
using System.Windows;
using System.Windows.Media;
using LTools.Features.CapturePro;
using LTools.Views.CapturePro;

namespace LTools.Core.SelfTest;

/// <summary>
/// 贴图窗口设置（上游 <c>pin_to_screen/*</c> 的外观 / 滚轮那十二项）的纯逻辑断言：
/// 归一化 / 色值解析 / 滚轮步长与档位 / 六种缩放锚点 / 阴影带宽。
/// </summary>
/// <remarks>
/// 全部不读盘、不建窗口；窗口层的接线（边框显隐、阴影窗口跟随、右键菜单、设置页控件）
/// 在 <c>capture-overlay-smoke</c> 的 <c>pinsettings</c> 段。
/// </remarks>
internal static partial class CaptureProSuite
{
    private static void PinWindowCases()
    {
        PinSettingsNormalize();
        PinWheelSteps();
        PinScaleAnchors();
        PinZoomFrameCases();
        PinShadowGeometry();
        PinRecordDefaults();
        PinRecognitionSettings();
        PinPlacementAutoResize();
        PinContentIdentityCases();
        PinAttentionShake();
    }

    /// <summary>
    /// P9-d2 的四项设置：划选模式两个键、重复内容四个键、自动缩小 / 自动识别默认值。
    /// </summary>
    private static void PinRecognitionSettings()
    {
        // 划选：只认两个键，其余（含空）= 「始终」（与上游默认一致）
        Check.Equal(PinSettings.TextSelectionAlways, PinSettings.NormalizeTextSelection("always"),
            "always 认得出");
        Check.Equal(PinSettings.TextSelectionOnlyWhenDisplayed,
            PinSettings.NormalizeTextSelection(" ONLY_WHEN_DISPLAYED "), "大小写 / 空格都能认");
        Check.Equal(PinSettings.TextSelectionAlways, PinSettings.NormalizeTextSelection(null),
            "空 = 始终");
        Check.Equal(PinSettings.TextSelectionAlways, PinSettings.NormalizeTextSelection("sometimes"),
            "乱写 = 始终");
        Check.Equal(2, PinSettings.TextSelectionModes.Length, "两个划选模式");
        Check.Equal("始终（在图片上直接划选）",
            PinSettings.TextSelectionLabel(PinSettings.TextSelectionAlways), "划选显示名");

        // 重复内容：四个键，其余 = 抖一下
        Check.Equal(PinSettings.DuplicateNone, PinSettings.NormalizeDuplicateAction("none"), "none");
        Check.Equal(PinSettings.DuplicateShakeWindow,
            PinSettings.NormalizeDuplicateAction("SHAKE_WINDOW"), "shake_window");
        Check.Equal(PinSettings.DuplicateRestoreLastClosed,
            PinSettings.NormalizeDuplicateAction("restore_last_closed_window"), "贴回最近关闭");
        Check.Equal(PinSettings.DuplicateRepeatAction,
            PinSettings.NormalizeDuplicateAction("repeat_action"), "照常再贴");
        Check.Equal(PinSettings.DuplicateShakeWindow, PinSettings.NormalizeDuplicateAction(null),
            "空 = 抖一下");
        Check.Equal(PinSettings.DuplicateShakeWindow, PinSettings.NormalizeDuplicateAction("other"),
            "乱写 = 抖一下");
        Check.Equal(4, PinSettings.DuplicateActions.Length, "四个重复动作");
        Check.Equal("抖一下已有的那张",
            PinSettings.DuplicateLabel(PinSettings.DuplicateShakeWindow), "重复动作显示名");

        // 枚举映射（窗口按它分派）
        Check.Equal(PinDuplicateAction.None,
            PinSettings.DuplicateActionOf(PinSettings.DuplicateNone), "none → None");
        Check.Equal(PinDuplicateAction.RestoreLastClosedWindow,
            PinSettings.DuplicateActionOf(PinSettings.DuplicateRestoreLastClosed), "恢复最近关闭");
        Check.Equal(PinDuplicateAction.RepeatAction,
            PinSettings.DuplicateActionOf(PinSettings.DuplicateRepeatAction), "照常再贴");
        Check.Equal(PinDuplicateAction.ShakeWindow,
            PinSettings.DuplicateActionOf("garbage"), "兜底 = 抖一下");
    }

    /// <summary>自动缩小（<c>pin_to_screen/auto_resize_window</c>）：关掉按 100% 贴出，允许越界。</summary>
    private static void PinPlacementAutoResize()
    {
        var logical = new Size(4000, 3000);
        var work = new Rect(0, 0, 1920, 1020);

        var (shrunk, shrinkZoom) = PinPlacement.Center(logical, work);
        Check.True(shrinkZoom < 1, "装不下要缩小");
        Check.True(shrunk.Width <= work.Width, "缩小后不超宽");
        Check.True(shrunk.Height <= work.Height, "缩小后不超高");

        var (raw, rawZoom) = PinPlacement.Center(logical, work, PinPlacement.Margin, autoResize: false);
        Check.Equal(1.0, rawZoom, "关掉自动缩小 = 100%");
        Check.Equal(4000.0, raw.Width, "宽度按原始尺寸");
        Check.Equal(3000.0, raw.Height, "高度按原始尺寸");
        Check.Equal(-1040.0, raw.Left, "居中摆，允许超出左边");
        Check.Equal(-990.0, raw.Top, "居中摆，允许超出上边");

        var (small, smallZoom) = PinPlacement.Center(new Size(400, 300), work, PinPlacement.Margin, false);
        Check.Equal(1.0, smallZoom, "装得下也是 100%");
        Check.Equal(760.0, small.Left, "装得下就居中（横向）");
        Check.Equal(360.0, small.Top, "装得下就居中（纵向）");
    }

    /// <summary>内容身份（照上游 <c>PinnedSourceIdentity</c>）：文件路径 / 剪贴板序号。</summary>
    private static void PinContentIdentityCases()
    {
        string file = PinContentIdentity.FileKey(@"C:\Temp\Shot.PNG");
        Check.True(PinContentIdentity.IsFileKey(file), "文件身份带前缀");
        Check.Equal(file, PinContentIdentity.FileKey(@"c:/temp/shot.png"), "大小写 / 斜杠归一后同一条身份");
        Check.True(PinContentIdentity.IsValid(file), "有身份");
        Check.Equal("", PinContentIdentity.FileKey(""), "空路径没有身份");
        Check.Equal("", PinContentIdentity.FileKey(null), "null 没有身份");
        Check.False(PinContentIdentity.IsValid(""), "空串不算身份");

        string clipboard = PinContentIdentity.ClipboardKey(42);
        Check.True(PinContentIdentity.IsClipboardKey(clipboard), "剪贴板身份带前缀");
        Check.True(clipboard.EndsWith(":42", StringComparison.Ordinal), "带上剪贴板序号");
        Check.Equal(clipboard, PinContentIdentity.ClipboardKey(42), "同一次复制 = 同一条身份");
        Check.NotEqual(clipboard, PinContentIdentity.ClipboardKey(43), "又复制一次就是新身份");
        Check.False(PinContentIdentity.IsFileKey(clipboard), "剪贴板身份不是文件身份");
    }

    /// <summary>抖动提醒的曲线（照上游 shakeForAttention 的 300ms / 6 DIP 关键帧）。</summary>
    private static void PinAttentionShake()
    {
        Check.Equal(300, PinMath.ShakeDurationMs, "抖动 300ms");
        Check.Equal(6.0, PinMath.ShakeAmplitude, "幅度 6 DIP");

        Check.Equal(0.0, PinMath.ShakeOffset(0), "起点 0");
        Check.Equal(-6.0, PinMath.ShakeOffset(1.0 / 6.0), "1/6 拍 = −1");
        Check.Equal(6.0, PinMath.ShakeOffset(2.0 / 6.0), "2/6 拍 = +1");
        Check.Equal(-4.5, PinMath.ShakeOffset(3.0 / 6.0), "3/6 拍 = −0.75");
        Check.Equal(3.0, PinMath.ShakeOffset(4.0 / 6.0), "4/6 拍 = +0.5");
        Check.Equal(-1.5, PinMath.ShakeOffset(5.0 / 6.0), "5/6 拍 = −0.25");
        Check.Equal(0.0, PinMath.ShakeOffset(1), "终点 0");
        Check.Equal(0.0, PinMath.ShakeOffset(2), "超出范围按 0");
        Check.Equal(0.0, PinMath.ShakeOffset(double.NaN), "NaN 按 0");

        // 两拍之间线性插值：1/12 在 0 与 −1 之间 = −3 DIP
        Check.Equal(-3.0, PinMath.ShakeOffset(1.0 / 12.0), "两拍之间线性");
        Check.True(PinMath.ShakeOffset(1.0 / 12.0) > PinMath.ShakeOffset(1.0 / 6.0),
            "1/12 还没到最低点");
    }

    /// <summary>六个锚点键、步长夹取、色值解析、显示名。</summary>
    private static void PinSettingsNormalize()
    {
        // 锚点：六个键一字不差，其余落回光标位置
        Check.Equal(PinSettings.ZoomTopLeft, PinSettings.NormalizeZoomMode("top_left"), "左上角认得出");
        Check.Equal(PinSettings.ZoomTopRight, PinSettings.NormalizeZoomMode(" TOP_RIGHT "), "大小写 / 空格都能认");
        Check.Equal(PinSettings.ZoomBottomLeft, PinSettings.NormalizeZoomMode("bottom_left"), "左下角认得出");
        Check.Equal(PinSettings.ZoomBottomRight, PinSettings.NormalizeZoomMode("bottom_right"), "右下角认得出");
        Check.Equal(PinSettings.ZoomCenter, PinSettings.NormalizeZoomMode("center"), "中心认得出");
        Check.Equal(PinSettings.ZoomMousePosition, PinSettings.NormalizeZoomMode("mouse_position"), "光标位置认得出");
        Check.Equal(PinSettings.ZoomMousePosition, PinSettings.NormalizeZoomMode(null), "空 = 光标位置");
        Check.Equal(PinSettings.ZoomMousePosition, PinSettings.NormalizeZoomMode("corner"), "乱写 = 光标位置");

        // 步长：1–50，没填 / 负数 / 0 用缺省值
        Check.Equal(10, PinSettings.NormalizeStep(null, 10), "缺项 = 缺省");
        Check.Equal(10, PinSettings.NormalizeStep(0, 10), "0 = 缺省");
        Check.Equal(10, PinSettings.NormalizeStep(-5, 10), "负数 = 缺省");
        Check.Equal(1, PinSettings.NormalizeStep(1, 10), "下限保留");
        Check.Equal(50, PinSettings.NormalizeStep(50, 10), "上限保留");
        Check.Equal(50, PinSettings.NormalizeStep(90, 10), "超出夹到 50");
        Check.Equal(7, PinSettings.NormalizeStep(7, 10), "手填的 7 原样保留");

        // 色值：#RRGGBBAA（Qt 写法），6 位简写补 FF
        Color border = PinSettings.ParseColor("#DBDBDBFF", Colors.Black);
        Check.Equal(Color.FromArgb(0xFF, 0xDB, 0xDB, 0xDB), border, "8 位色值解析");
        Check.Equal(Color.FromArgb(0xFF, 0x69, 0xB1, 0xFF),
            PinSettings.ParseColor("#69B1FF", Colors.Black), "6 位补成不透明");
        Check.Equal(Colors.Black, PinSettings.ParseColor("not-a-color", Colors.Black), "坏值回落");
        Check.Equal(Colors.Black, PinSettings.ParseColor(null, Colors.Black), "空值回落");

        // 默认色与上游 configurationschema.cpp 一致
        Check.Equal(Color.FromArgb(0xFF, 0xDB, 0xDB, 0xDB), PinSettings.DefaultBorderColor, "默认边框 #DBDBDB");
        Check.Equal(Color.FromArgb(0xFF, 0x69, 0xB1, 0xFF), PinSettings.DefaultBorderActiveColor,
            "默认活动边框 #69B1FF");
        Check.Equal(Color.FromArgb(0xFF, 0xFA, 0xAD, 0x14), PinSettings.DefaultLockedBorderColor,
            "默认锁定边框 #FAAD14");
        Check.Equal(Color.FromArgb(0xFF, 0xBF, 0xBF, 0xBF), PinSettings.DefaultShadowColor,
            "默认阴影 #BFBFBF");
        Check.Equal(Color.FromArgb(0xFF, 0x69, 0xB1, 0xFF), PinSettings.DefaultShadowActiveColor,
            "默认活动阴影 #69B1FF");
        Check.Equal(Color.FromArgb(0xFF, 0xFA, 0xAD, 0x14), PinSettings.DefaultLockedShadowColor,
            "默认锁定阴影 #FAAD14");

        // 下拉显示名
        Check.Equal("窗口中心", PinSettings.ZoomModeLabel(PinSettings.ZoomCenter), "中心显示名");
        Check.Equal("光标位置", PinSettings.ZoomModeLabel("whatever"), "未知键按缺省显示");
        Check.Equal(6, PinSettings.ZoomModes.Length, "六个锚点");
    }

    /// <summary>滚轮步长：缩放走「档位」（上游 applyWheelScaleSteps），不透明度直接加减。</summary>
    private static void PinWheelSteps()
    {
        // 缩放默认 10%：整档 +10 / -10，上下限停住
        Check.Equal(1.1, PinMath.NextZoom(1.0, 120), "放大一档 = 110%");
        Check.Equal(0.9, PinMath.NextZoom(1.0, -120), "缩小一档 = 90%");
        Check.Equal(PinMath.ZoomMin, PinMath.NextZoom(0.1, -120), "缩放下限停住");
        Check.Equal(PinMath.ZoomMax, PinMath.NextZoom(4.0, 120), "缩放上限停住");
        Check.Equal(1.0, PinMath.NextZoom(1.0, 0), "没有滚动就不变");

        // 非整档（拖边框得到的 137%）：向上取到 140%，向下取到 130%
        Check.Equal(1.4, PinMath.NextZoom(1.37, 120), "137% 向上 = 140%");
        Check.Equal(1.3, PinMath.NextZoom(1.37, -120), "137% 向下 = 130%");

        // 改步长：25% 一档
        Check.Equal(1.25, PinMath.NextZoom(1.0, 120, 25), "25% 档放大 = 125%");
        Check.Equal(1.5, PinMath.NextZoom(1.3, 120, 25), "130% 向上 = 150%");
        Check.Equal(1.25, PinMath.NextZoom(1.3, -120, 25), "130% 向下 = 125%");
        Check.Equal(1.05, PinMath.NextZoom(1.0, 120, 5), "5% 档放大 = 105%");

        // 不透明度默认 5%：直接加减
        Check.Equal(0.5, PinMath.NextOpacity(0.45, 120), "不透明度一档 = 50%");
        Check.Equal(PinMath.OpacityMin, PinMath.NextOpacity(0.2, -120), "不透明度下限停住");
        Check.Equal(PinMath.OpacityMax, PinMath.NextOpacity(1.0, 120), "不透明度上限停住");
        Check.Equal(1.0, PinMath.NextOpacity(1.0, 0), "没有滚动就不变");

        // 改步长：10%
        Check.Equal(0.57, PinMath.NextOpacity(0.47, 120, 10), "10% 档 = 57%");
        Check.Equal(0.85, PinMath.NextOpacity(0.95, -120, 10), "95% 向下 = 85%");
    }

    /// <summary>六种缩放锚点：固定角 / 中心不动，光标位置按比例。</summary>
    private static void PinScaleAnchors()
    {
        var origin = new Point(100, 100);
        var oldSize = new Size(200, 100);
        var newSize = new Size(100, 50);
        var at = new Point(50, 50);

        Check.Equal(new Point(100, 100),
            PinMath.AnchoredOrigin(origin, oldSize, newSize, at, PinSettings.ZoomTopLeft), "左上角不动");
        Check.Equal(new Point(200, 100),
            PinMath.AnchoredOrigin(origin, oldSize, newSize, at, PinSettings.ZoomTopRight), "右上角不动");
        Check.Equal(new Point(100, 150),
            PinMath.AnchoredOrigin(origin, oldSize, newSize, at, PinSettings.ZoomBottomLeft), "左下角不动");
        Check.Equal(new Point(200, 150),
            PinMath.AnchoredOrigin(origin, oldSize, newSize, at, PinSettings.ZoomBottomRight), "右下角不动");
        Check.Equal(new Point(150, 125),
            PinMath.AnchoredOrigin(origin, oldSize, newSize, at, PinSettings.ZoomCenter), "中心不动");

        // 光标位置：按光标在旧窗口里的比例（50/200 = 25%，50/100 = 50%）
        Check.Equal(new Point(125, 125),
            PinMath.AnchoredOrigin(origin, oldSize, newSize, at, PinSettings.ZoomMousePosition),
            "光标下的点不动");
        Check.Equal(new Point(125, 125),
            PinMath.AnchoredOrigin(origin, oldSize, newSize, at), "缺省 = 光标位置");

        // 锚点本身（取景框里当缩放锚点用）
        Check.Equal(new Point(0, 0), PinMath.AnchorPoint(oldSize, PinSettings.ZoomTopLeft, at), "左上角锚点");
        Check.Equal(new Point(200, 100), PinMath.AnchorPoint(oldSize, PinSettings.ZoomBottomRight, at),
            "右下角锚点");
        Check.Equal(new Point(100, 50), PinMath.AnchorPoint(oldSize, PinSettings.ZoomCenter, at), "中心锚点");
        Check.Equal(new Point(50, 50), PinMath.AnchorPoint(oldSize, PinSettings.ZoomMousePosition, at),
            "光标锚点就是光标所在的位置");

        // 窗口还没量出尺寸时按中心算，不除零
        Check.Equal(new Point(0, 0),
            PinMath.AnchorPoint(new Size(0, 0), PinSettings.ZoomMousePosition, new Point(30, 40)),
            "零尺寸按中心");

        // 锚点比例：光标位置给 NaN（由调用方算）
        var (rx, ry) = PinSettings.AnchorRatio(PinSettings.ZoomMousePosition);
        Check.True(double.IsNaN(rx) && double.IsNaN(ry), "光标位置不是固定比例");
        Check.Equal((1.0, 0.0), PinSettings.AnchorRatio(PinSettings.ZoomTopRight), "右上角比例");
        Check.Equal((0.5, 0.5), PinSettings.AnchorRatio(PinSettings.ZoomCenter), "中心比例");
        Check.True(PinSettings.IsMouseAnchor("mouse_position"), "认得出光标锚点");
        Check.False(PinSettings.IsMouseAnchor("center"), "中心不是光标锚点");
    }

    /// <summary>
    /// 贴图缩放 / 平移的完整几何（<see cref="PinMath.ZoomTo"/> / FitView / FitZoom / PlaceWindow）：
    /// 光标锚点不漂、放大后窗口夹在工作区且可平移看全四边、缩小居中、局部显示取景框不变。
    /// </summary>
    private static void PinZoomFrameCases()
    {
        // ============ 适配：窗口尺寸 / 缩放比例 ============
        Check.Equal(new Size(400, 300),
            PinMath.FitView(new Size(400, 300), new Size(1000, 800)), "装得下按内容尺寸");
        Check.Equal(new Size(1000, 800),
            PinMath.FitView(new Size(2000, 1500), new Size(1000, 800)), "装不下夹到工作区");
        Check.Equal(new Size(1, 1),
            PinMath.FitView(new Size(0, 0), new Size(1000, 800)), "空内容保底 1");
        Check.Equal(1.0, PinMath.FitZoom(new Size(400, 300), new Size(1000, 800)),
            "适应窗口：小图不放大（100%）");
        Check.Equal(0.5, PinMath.FitZoom(new Size(2000, 400), new Size(1000, 1000)),
            "适应窗口：大图按比例缩");
        Check.Equal(0.1, PinMath.FitZoom(new Size(100000, 10000), new Size(1000, 1000)),
            "适应窗口：不越过 10% 下限");
        Check.Equal(110, PinMath.ZoomPercent(1.1), "缩放百分比按四舍五入显示");
        Check.Equal(400, PinMath.ZoomPercent(99), "百分比也夹在上限内");

        Check.Equal(new Point(40, 30),
            PinMath.PlaceWindow(new Point(40, 30), new Size(200, 100), new Rect(0, 0, 1000, 800)),
            "窗口在工作区里不动");
        Check.Equal(new Point(800, 700),
            PinMath.PlaceWindow(new Point(2000, 2000), new Size(200, 100), new Rect(0, 0, 1000, 800)),
            "窗口右下越界夹回工作区");
        Check.Equal(new Point(-100, -50),
            PinMath.PlaceWindow(new Point(-500, -500), new Size(200, 100), new Rect(-100, -50, 1000, 800)),
            "多屏负坐标工作区也按左上角夹");

        // ============ 普通贴图放大：窗口长到工作区上限，超出部分靠平移 ============
        var origin = new Point(100, 100);
        var baseSmall = new Size(100, 50);
        var f = PinMath.ZoomTo(origin, default, baseSmall, 1, 2, baseSmall,
            new Point(25, 25), PinSettings.ZoomMousePosition, new Size(1000, 1000), false);
        Check.Equal(2.0, f.Zoom, "普通放大：缩放到位");
        Check.Equal(new Size(200, 100), f.View, "普通放大：窗口跟内容长");
        Check.Equal(new Point(75, 75), f.Origin, "普通放大：窗口左上按光标比例让位");
        Check.Equal(new Vector(0, 0), f.Pan, "普通放大：还没超窗口不用平移");
        Check.Equal(f.Origin.X + 25 * 2, origin.X + 25, "普通放大：窗口挪完光标下的屏幕点不动（X）");
        Check.Equal(f.Origin.Y + 25 * 2, origin.Y + 25, "普通放大：屏幕点不动（Y）");

        // 内容超过工作区上限后窗口不再变大，只换平移；光标下的图像点仍钉在屏幕同一处
        var baseBig = new Size(1000, 500);
        var capped = PinMath.ZoomTo(origin, default, baseBig, 1, 2, baseBig,
            new Point(250, 250), PinSettings.ZoomMousePosition, new Size(1500, 1000), false);
        Check.Equal(new Size(1500, 1000), capped.View, "放大超屏幕：窗口夹在工作区上限");
        Check.Equal(new Point(-25, -150), capped.Origin, "放大超屏幕：窗口按锚点左上移");
        Check.Equal(new Vector(-125, 0), capped.Pan, "放大超屏幕：内容平移补偿锚点");
        Check.Equal(capped.Origin.X + capped.Pan.X + 250 * 2, origin.X + 250,
            "放大超屏幕：光标下的内容点屏幕 X 不动");
        Check.Equal(capped.Origin.Y + capped.Pan.Y + 250 * 2, origin.Y + 250,
            "放大超屏幕：光标下的内容点屏幕 Y 不动");

        // 窗口被工作区边缘夹住时，用平移补偿（内容超出窗口时锚点仍精确不漂）
        var edge = PinMath.ZoomTo(new Point(10, 10), default, new Size(400, 400), 1, 1.5,
            new Size(400, 400), new Point(200, 200), PinSettings.ZoomMousePosition,
            new Size(500, 500), false, new Rect(0, 0, 500, 500));
        Check.Equal(new Size(500, 500), edge.View, "贴边放大：窗口按上限");
        Check.Equal(new Point(0, 0), edge.Origin, "贴边放大：窗口夹进工作区不出去");
        Check.Equal(new Vector(-90, -90), edge.Pan, "贴边放大：平移补回锚点");
        Check.Equal(edge.Origin.X + edge.Pan.X + 200 * 1.5, 10 + 200,
            "贴边放大：光标下的内容点仍在原屏幕位置（X）");
        Check.Equal(edge.Origin.Y + edge.Pan.Y + 200 * 1.5, 10 + 200,
            "贴边放大：光标下的内容点仍在原屏幕位置（Y）");

        // 放大后平移夹取的四个边界都能到（左上 / 右下不困在角落）
        var content = PinMath.ContentSize(new Size(1000, 500), 4);
        var view = PinMath.FitView(content, new Size(1500, 1000));
        Check.Equal(new Vector(0, 0), PinMath.ClampPan(new Vector(999, 999), content, view),
            "放大后可拖到左上看到左边 / 上边");
        Check.Equal(new Vector(view.Width - content.Width, view.Height - content.Height),
            PinMath.ClampPan(new Vector(-99999, -99999), content, view),
            "放大后可拖到右下看到右边 / 下边");
        Check.Equal(new Vector(-500, -400),
            PinMath.ClampPan(new Vector(-500, -400), content, view),
            "放大后中间区域随便停");

        // 缩小：窗口缩回内容尺寸，居中；取景框缩小时内容也居中
        var shrunk = PinMath.ZoomTo(new Point(50, 50), new Vector(-125, 0), new Size(1500, 1000), 2, 0.25,
            baseBig, new Point(750, 500), PinSettings.ZoomMousePosition,
            new Size(1500, 1000), false, new Rect(0, 0, 1920, 1080));
        Check.Equal(new Size(250, 125), shrunk.View, "缩小：窗口缩回内容尺寸");
        Check.Equal(new Vector(0, 0), shrunk.Pan, "缩小：内容贴合窗口不偏移");

        var viewportShrink = PinMath.ZoomTo(new Point(200, 200), new Vector(-200, -200),
            new Size(500, 500), 2, 1, new Size(400, 400), new Point(250, 250),
            PinSettings.ZoomCenter, new Size(1000, 1000), true);
        Check.Equal(new Size(500, 500), viewportShrink.View, "局部显示：缩小后取景框尺寸不变");
        Check.Equal(new Point(200, 200), viewportShrink.Origin, "局部显示：窗口位置不动");
        Check.Equal(new Vector(50, 50), viewportShrink.Pan, "局部显示：内容比取景框小就居中");

        // 局部显示放大：取景框尺寸不变，只换平移
        var viewportZoom = PinMath.ZoomTo(new Point(200, 200), new Vector(50, 50),
            new Size(500, 500), 1, 2, new Size(400, 400), new Point(100, 100),
            PinSettings.ZoomMousePosition, new Size(1000, 1000), true);
        Check.Equal(new Size(500, 500), viewportZoom.View, "局部显示：放大不改取景框尺寸");
        Check.Equal(new Point(200, 200), viewportZoom.Origin, "局部显示：放大窗口位置不动");
        Check.Equal(viewportZoom.Origin.X + viewportZoom.Pan.X + 50 * 2, 200 + 100,
            "局部显示：放大后光标下内容不动（X）");
        Check.Equal(viewportZoom.Origin.Y + viewportZoom.Pan.Y + 50 * 2, 200 + 100,
            "局部显示：放大后光标下内容不动（Y）");

        // 最大缩放夹到 400%，光标锚点仍按 4 倍算
        var maxed = PinMath.ZoomTo(origin, default, baseSmall, 1, 99, baseSmall,
            new Point(50, 25), PinSettings.ZoomCenter, new Size(1000, 1000), false);
        Check.Equal(4.0, maxed.Zoom, "放大到上限 400%");
        Check.Equal(new Size(400, 200), maxed.View, "上限下窗口按内容尺寸");
        Check.Equal(new Point(-50, 25), maxed.Origin, "中心锚点放大：窗口中心屏幕位置不动");

        // 锚点设置：固定角按自己的比例挪窗口（与 AnchoredOrigin 同一口径）
        var corner = PinMath.ZoomTo(origin, default, baseSmall, 1, 2, baseSmall,
            new Point(0, 0), PinSettings.ZoomTopRight, new Size(1000, 1000), false);
        Check.Equal(new Point(0, 100), corner.Origin, "右上角锚点：右上角屏幕位置不动");
        Check.Equal(new Vector(0, 0), corner.Pan, "右上角锚点：内容平铺不改偏移");

        // ============ 允许尺寸：工作区与系统最大跟踪尺寸取小 ============
        Check.Equal(new Size(100, 80),
            PinMath.AllowedView(new Size(200, 150), new Size(100, 80)),
            "系统上限比工作区小时按系统上限");
        Check.Equal(new Size(200, 150),
            PinMath.AllowedView(new Size(200, 150), new Size(double.PositiveInfinity, double.PositiveInfinity)),
            "系统上限未知时只按工作区夹");

        // ============ 真实 view 小于名义 view：旧平移按真实 view 重夹 ============
        // 名义窗口 600×800 装得下 500×700，居中偏移 (50,50)；真实窗口缩到 480×600 后内容溢出，偏移必须重夹到 0。
        var nominalContent = new Size(500, 700);
        var nominalCentered = PinMath.CenterPan(nominalContent, new Size(600, 800));
        Check.Equal(new Vector(50, 50), nominalCentered, "名义窗口装得下时内容居中");
        Check.Equal(new Vector(0, 0),
            PinMath.ClampPan(nominalCentered, nominalContent, new Size(480, 600)),
            "真实 view 小于名义 view：按真实 view 重夹，不留空白");
        // 内容比真实 view 大很多时，越界的旧偏移也要夹回可覆盖窗口的范围。
        var overflowContent = new Size(616.8, 1348.75);
        var smallView = new Size(480, 600);
        Check.Equal(new Vector(smallView.Width - overflowContent.Width, smallView.Height - overflowContent.Height),
            PinMath.ClampPan(new Vector(-9999, -9999), overflowContent, smallView),
            "真实 view 更小：旧偏移过小夹到右下边界");
        Check.Equal(new Vector(0, 0),
            PinMath.ClampPan(new Vector(9999, 9999), overflowContent, smallView),
            "真实 view 更小：旧偏移过大夹到左上边界");

        // ============ 内容小于窗口：无论旧偏移是什么都居中 ============
        Check.Equal(new Vector(100, 100),
            PinMath.ClampPan(new Vector(-40, 30), new Size(300, 200), new Size(500, 400)),
            "内容小于窗口：强制居中（不受旧平移影响）");

        // ============ 历史恢复：按关闭时的窗口尺寸反推缩放 / 窗口 / 落点 / 平移 ============
        var restoreBase = new Size(855 / 1.25, 1869 / 1.25);       // 684 × 1495.2 DIP
        var restoreWork = new Rect(0, 0, 1536, 816);
        var restoredFrame = PinMath.RestoreFrame(restoreBase, 616.8, 816,
            new Point(443.2, 0), restoreWork, new Size(3840, 2160));
        Check.True(Math.Abs(restoredFrame.Zoom - 616.8 / restoreBase.Width) < 0.0001,
            "恢复尺寸：未被夹的宽轴反推出缩放");
        Check.True(Math.Abs(restoredFrame.View.Width - 616.8) < 0.01 &&
                   Math.Abs(restoredFrame.View.Height - 816) < 0.01,
            "恢复尺寸：窗口尺寸回到记录值（高按工作区上限）");
        Check.True(Math.Abs(restoredFrame.Origin.X - 443.2) < 0.01 && restoredFrame.Origin.Y == 0,
            "恢复尺寸：落点在工作区内");
        var restoredContent = PinMath.ContentSize(restoreBase, restoredFrame.Zoom);
        Check.True(restoredContent.Width >= restoredFrame.View.Width - 0.01 &&
                   restoredContent.Height > restoredFrame.View.Height,
            "恢复尺寸：内容覆盖整个窗口，不留黑条");
        Check.Equal(PinMath.CenterPan(restoredContent, restoredFrame.View), restoredFrame.Pan,
            "恢复尺寸：平移按重算后的内容与窗口居中夹取");

        var restoreHuge = PinMath.RestoreFrame(restoreBase, 2000, 2000,
            new Point(3000, 3000), restoreWork, new Size(3840, 2160));
        Check.True(restoreHuge.View.Width <= restoreWork.Width + 0.01 &&
                   restoreHuge.View.Height <= restoreWork.Height + 0.01,
            "恢复旧记录：窗口请求不超过工作区");
        Check.True(restoreHuge.Origin.X >= restoreWork.Left &&
                   restoreHuge.Origin.X + restoreHuge.View.Width <= restoreWork.Right + 0.01 &&
                   restoreHuge.Origin.Y >= restoreWork.Top &&
                   restoreHuge.Origin.Y + restoreHuge.View.Height <= restoreWork.Bottom + 0.01,
            "恢复旧记录：落点夹回工作区");

        var restoreNoSize = PinMath.RestoreFrame(restoreBase, 0, 0,
            new Point(0, 0), restoreWork, new Size(3840, 2160));
        Check.Equal(1.0, restoreNoSize.Zoom, "恢复记录没尺寸：按 100%");
        Check.True(restoreNoSize.View.Width <= restoreBase.Width + 0.01 &&
                   restoreNoSize.View.Height <= restoreBase.Height + 0.01,
            "恢复记录没尺寸：窗口按内容适配");

        // 两个轴都被工作区夹住时，取能撑满两个方向的最小缩放，窗口不回缩。
        var bothCapped = PinMath.RestoreFrame(new Size(125, 125), 500, 500,
            new Point(0, 0), new Rect(0, 0, 500, 500), new Size(1920, 1080));
        Check.Equal(new Size(500, 500), bothCapped.View, "恢复记录双轴被夹：窗口保持上限");
        Check.Equal(4.0, bothCapped.Zoom, "恢复记录双轴被夹：反推最小撑满缩放");
    }

    /// <summary>阴影带宽：16 物理像素换 DIP（缩放 125% = 12.8），太小兜底 6，峰值 0.36。</summary>
    private static void PinShadowGeometry()
    {
        Check.Equal(16.0, PinShadowWindow.MarginPhysical, "上游 pinnedShadowMargin = 16 物理像素");
        Check.Equal(16.0, PinShadowWindow.MarginDip(1), "100% = 16 DIP");
        Check.Equal(12.8, PinShadowWindow.MarginDip(1.25), "125% = 12.8 DIP");
        Check.Equal(8.0, PinShadowWindow.MarginDip(2), "200% = 8 DIP");
        Check.Equal(6.0, PinShadowWindow.MarginDip(10), "极小带宽兜底 6 DIP");
        Check.Equal(16.0, PinShadowWindow.MarginDip(0), "缩放未知按 100%");
        Check.Equal(0.36, PinShadowWindow.PeakAlpha, "上游 peakAlphaScale = 0.36");
    }

    /// <summary>贴图记录的边框 / 阴影默认值：老记录（缺字段）按「显示边框、不显示阴影」。</summary>
    private static void PinRecordDefaults()
    {
        var record = new PinRecord();
        Check.True(record.ShowBorder, "缺字段 = 显示边框");
        Check.False(record.ShowShadow, "缺字段 = 不显示阴影");
    }
}
