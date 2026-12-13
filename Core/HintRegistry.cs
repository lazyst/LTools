using LTools.Views;

namespace LTools.Core;

/// <summary>
/// 登记在册的「轻提示」窗口：哪几处会往鼠标右下角 / 屏幕角落弹一条提示，只认这一张表。
/// </summary>
/// <remarks>
/// <para>
/// 新增一条轻提示：优先复用 <see cref="ToastService"/>（角落卡片）或 <see cref="TrayService.Notify"/>
/// （跟随鼠标），那就已经在这张表里了，什么都不用登记。真要做新的提示窗口，**必须**在这里加一行，
/// 并在 <c>Core/SelfTest/Suites/HintSuite.cs</c> 的断言下过一遍：白底深色字、样式键取自主题
/// <see cref="CardStyleKey"/> / <see cref="BodyStyleKey"/>，窗口里不许就地写颜色与字号。
/// </para>
/// <para>
/// 深色只在一种情况下允许：提示压在实时屏幕画面 / 遮罩上方（取点、取色、挑窗口、挑控件），
/// 白底遇到浅色画面会失去对比。这类必须在 <see cref="HintRegistration.DarkOverlay"/> 标 true
/// 并写清 <see cref="HintRegistration.Reason"/>，同时登记到 <c>docs/wpf.md</c>。
/// 除此之外（角落卡片、跟随鼠标的提示）一律白底深色字。
/// </para>
/// </remarks>
internal sealed record HintRegistration(
    string Id,
    string Summary,
    Type WindowType,
    string CardName,
    string TextName,
    string? TitleName,
    bool DarkOverlay,
    string Reason);

/// <summary>轻提示的登记表与共用样式键（自测从这里遍历，别在别处再写一份清单）。</summary>
internal static class HintRegistry
{
    /// <summary>卡片底板样式键（主题 Modern.xaml）：白底 + 1px 浅灰描边 + CornerLg + 克制阴影。</summary>
    public const string CardStyleKey = "TipCard";

    /// <summary>标题样式键：深色正文色 + SemiBold。</summary>
    public const string TitleStyleKey = "TipTitle";

    /// <summary>正文样式键：深色正文色 + 13 号字 + 19 行高。</summary>
    public const string BodyStyleKey = "TipBody";

    public static IReadOnlyList<HintRegistration> All { get; } = new HintRegistration[]
    {
        new("toast", "屏幕角落的提示卡片（ToastService / ui.toast）：标题 + 正文 + 可选操作按钮",
            typeof(ToastWindow), "Card", "MessageText", "TitleText", DarkOverlay: false, Reason: ""),

        new("mouse-tip", "跟随鼠标右下角的轻提示（TrayService.Notify）",
            typeof(MouseTipWindow), "Card", "TipText", TitleName: null, DarkOverlay: false, Reason: ""),

        // —— 已登记的深色例外：压在实时画面 / 遮罩上，白底会看不清 ——

        new("screen-picker-hint", "屏幕取点 / 取色的顶部说明卡片",
            typeof(ScreenPickerWindow), "HintBox", "HintText", TitleName: null, DarkOverlay: true,
            Reason: "这张卡片压在实时屏幕画面上（取点 / 取色没有自己的底），白底遇到浅色画面就失去对比；深底 + 浅字才在任何画面上都读得清"),

        new("window-pick-hint", "窗口点选的顶部说明卡片",
            typeof(WindowPickOverlay), "HintBar", "HintText", TitleName: null, DarkOverlay: true,
            Reason: "压在任意窗口画面上、只做了很轻的暗化，白底会在浅色窗口上糊掉；深底保证任何画面前都读得清"),

        new("control-pick-hint", "控件点选的顶部说明卡片",
            typeof(ControlPickOverlay), "TopBar", "HintText", TitleName: null, DarkOverlay: true,
            Reason: "压在实时窗口画面上（遮罩比窗口点选更轻），白底会在浅色窗口上糊掉；深底保证任何画面前都读得清"),
    };
}
