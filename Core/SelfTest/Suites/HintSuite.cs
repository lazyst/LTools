using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using LTools.Views;

namespace LTools.Core.SelfTest;

/// <summary>
/// 轻提示的统一口径：登记在册的提示都是白底深色字（深色例外必须写清理由），
/// 跟随鼠标的落点在屏幕中部 / 右侧贴边 / 底部贴边三种情况下都在屏幕内且偏移一致。
/// </summary>
/// <remarks>
/// <para>
/// 样式断言真的把窗口建出来（只读模板值、不 Show）：卡片必须走
/// <see cref="HintRegistry.CardStyleKey"/>、正文必须走 <see cref="HintRegistry.BodyStyleKey"/>，
/// 底色就是主题的 Surface、字色就是主题的 Text。谁在窗口里另写一套深色底，这条会红。
/// </para>
/// <para>
/// 深色例外（取点 / 取色 / 挑窗口 / 挑控件的遮罩提示）不建窗口：它们会抓屏 / 装遮罩，
/// 只断言「登记为例外且写清了理由」。理由见 <c>docs/wpf.md</c>。
/// </para>
/// </remarks>
internal static class HintSuite
{
    public static void Register(List<SelfTestCase> cases)
    {
        cases.Add(new("toast", "登记表：轻提示都有唯一标识、深色例外都写清理由", Registry));
        cases.Add(new("toast", "样式：登记在册的轻提示是白底深色字，卡片 / 正文用同一份样式键", Styles));
        cases.Add(new("toast", "位置：中部 / 右侧贴边 / 底部贴边都在屏幕内且偏移一致", Placement));
    }

    private static void Registry()
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (HintRegistration entry in HintRegistry.All)
        {
            Check.True(ids.Add(entry.Id), "标识不重复：" + entry.Id);
            Check.True(typeof(Window).IsAssignableFrom(entry.WindowType), entry.Id + " 登记的是窗口类型");
            Check.True(entry.Summary.Length > 0, entry.Id + " 写清了是什么提示");

            if (entry.DarkOverlay)
                Check.True(entry.Reason.Length >= 10, entry.Id + " 是深色例外，必须在登记表里写清理由");
            else
                Check.Equal("", entry.Reason, entry.Id + " 不是例外，不该有例外理由");
        }

        Check.True(HintRegistry.All.Any(e => !e.DarkOverlay), "至少登记了一条白底轻提示");
    }

    private static void Styles()
    {
        var app = Application.Current;
        Check.True(app != null, "自测跑在 WPF 应用里，能读主题资源");
        if (app == null) return;

        var cardStyle = app.TryFindResource(HintRegistry.CardStyleKey) as Style;
        var bodyStyle = app.TryFindResource(HintRegistry.BodyStyleKey) as Style;
        var titleStyle = app.TryFindResource(HintRegistry.TitleStyleKey) as Style;
        Check.True(cardStyle != null, "主题里有 " + HintRegistry.CardStyleKey);
        Check.True(bodyStyle != null, "主题里有 " + HintRegistry.BodyStyleKey);
        Check.True(titleStyle != null, "主题里有 " + HintRegistry.TitleStyleKey);
        if (cardStyle == null || bodyStyle == null || titleStyle == null) return;

        Color surface = BrushColor(app.TryFindResource("SurfaceBrush"));
        Color text = BrushColor(app.TryFindResource("TextBrush"));
        Check.True(Luma(surface) > 0.9, "卡片底色是白（Surface）");
        Check.True(Luma(text) < 0.25, "正文色接近黑（Text）");

        var cardStyles = new HashSet<Style>();
        var bodyStyles = new HashSet<Style>();

        foreach (HintRegistration entry in HintRegistry.All.Where(e => !e.DarkOverlay))
        {
            Window? window = null;
            try
            {
                window = Create(entry.WindowType);
                if (window == null) continue;

                var card = window.FindName(entry.CardName) as Border;
                var body = window.FindName(entry.TextName) as TextBlock;
                Check.True(card != null, entry.Id + " 能找到卡片 " + entry.CardName);
                Check.True(body != null, entry.Id + " 能找到正文 " + entry.TextName);
                if (card == null || body == null) continue;

                Check.True(ReferenceEquals(card.Style, cardStyle), entry.Id + " 卡片用 " + HintRegistry.CardStyleKey);
                Check.Equal(surface, BrushColor(card.Background), entry.Id + " 卡片底色是白");
                Check.True(card.CornerRadius == ToCornerRadius(app.TryFindResource("CornerLg")),
                    entry.Id + " 卡片圆角取 CornerLg");
                Check.True(card.Effect is DropShadowEffect shadow && shadow.Opacity <= 0.2,
                    entry.Id + " 只有克制的阴影（不透明度 ≤ 0.2）");
                Check.True(card.Margin.Left > 0, entry.Id + " 卡片给阴影留了透明外扩");

                Check.True(ReferenceEquals(body.Style, bodyStyle), entry.Id + " 正文用 " + HintRegistry.BodyStyleKey);
                Check.Equal(text, BrushColor(body.Foreground), entry.Id + " 正文是深色字");
                Check.Equal(13d, body.FontSize, entry.Id + " 正文字号 13");

                if (entry.TitleName is { Length: > 0 } titleName)
                {
                    var title = window.FindName(titleName) as TextBlock;
                    Check.True(title != null, entry.Id + " 能找到标题 " + titleName);
                    if (title != null)
                    {
                        Check.True(ReferenceEquals(title.Style, titleStyle),
                            entry.Id + " 标题用 " + HintRegistry.TitleStyleKey);
                        Check.Equal(text, BrushColor(title.Foreground), entry.Id + " 标题也是深色字");
                    }
                }

                cardStyles.Add(card.Style);
                bodyStyles.Add(body.Style);
            }
            finally
            {
                try { window?.Close(); } catch { /* 只是量一下模板值 */ }
            }
        }

        // 样式键唯一：所有白底轻提示共用同一份卡片 / 正文样式，不存在「新旧两套」。
        Check.Equal(1, cardStyles.Count, "白底轻提示共用一份卡片样式键");
        Check.Equal(1, bodyStyles.Count, "白底轻提示共用一份正文样式键");
    }

    private static void Placement()
    {
        var work = new Rect(0, 0, 1920, 1040);
        var size = new Size(240, 60);

        Rect middle = HintPlacement.Place(new Point(900, 500), size, work);
        Check.Equal(HintPlacement.Gap, middle.X - 900, "屏幕中部：向右偏移 Gap");
        Check.Equal(HintPlacement.Gap, middle.Y - 500, "屏幕中部：向下偏移 Gap");
        Check.True(work.Contains(middle), "屏幕中部：矩形在屏幕内");

        Rect right = HintPlacement.Place(new Point(work.Right - 4, 500), size, work);
        Check.True(work.Contains(right), "右侧贴边：矩形在屏幕内");
        Check.True(right.Right <= work.Right - HintPlacement.EdgePad, "右侧贴边：不越过留白");
        Check.Equal(HintPlacement.Gap, (work.Right - 4) - right.Right, "右侧贴边：翻到光标左侧，间距仍是 Gap");
        Check.Equal(HintPlacement.Gap, right.Y - 500, "右侧贴边：纵向偏移不变");

        Rect bottom = HintPlacement.Place(new Point(900, work.Bottom - 4), size, work);
        Check.True(work.Contains(bottom), "底部贴边：矩形在屏幕内");
        Check.True(bottom.Bottom <= work.Bottom - HintPlacement.EdgePad, "底部贴边：不越过留白");
        Check.Equal(HintPlacement.Gap, (work.Bottom - 4) - bottom.Bottom, "底部贴边：翻到光标上方，间距仍是 Gap");
        Check.Equal(HintPlacement.Gap, bottom.X - 900, "底部贴边：横向偏移不变");

        // 右下角同时贴边：两个方向都翻，矩形照样整块在屏幕内。
        Rect corner = HintPlacement.Place(new Point(work.Right - 4, work.Bottom - 4), size, work);
        Check.True(work.Contains(corner), "右下角同时贴边：矩形在屏幕内");
        Check.True(corner.Right <= work.Right - HintPlacement.EdgePad
                   && corner.Bottom <= work.Bottom - HintPlacement.EdgePad, "右下角同时贴边：两边都留白");

        // 工作区不在 (0,0)（多显示器 / 任务栏在左）：同样只在工作区内翻边。
        var offsetWork = new Rect(1920, 0, 1280, 1000);
        Rect offset = HintPlacement.Place(new Point(1920 + 1276, 500), size, offsetWork);
        Check.True(offsetWork.Contains(offset), "副屏右侧贴边：矩形留在本屏工作区");
        Check.Equal(HintPlacement.Gap, 1920 + 1276 - offset.Right, "副屏右侧贴边：间距仍是 Gap");
    }

    /// <summary>建一个提示窗口（只取模板值，不 Show）。角落卡片要构造参数，其余都无参。</summary>
    private static Window? Create(Type windowType)
    {
        if (windowType == typeof(ToastWindow))
            return new ToastWindow("提示", "这是一条轻提示", ToastKind.info);

        return Activator.CreateInstance(windowType) as Window;
    }

    private static Color BrushColor(object? brush) =>
        brush is SolidColorBrush solid ? solid.Color : Colors.Transparent;

    private static CornerRadius ToCornerRadius(object? value) =>
        value is CornerRadius radius ? radius : default;

    /// <summary>相对亮度（0 黑 / 1 白）：只用来断言「白底」「深色字」，不追求色彩科学精度。</summary>
    private static double Luma(Color color) =>
        (0.2126 * color.R + 0.7152 * color.G + 0.0722 * color.B) / 255.0;
}
