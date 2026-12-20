using LTools.Features.CapturePro;

namespace LTools.Core.SelfTest;

/// <summary>
/// 贴图「显示文字识别结果」（P4-j，照上游 <c>show_text_recognition_results</c> / 
/// <c>screenshotOcrImageWithinPixelLimit</c>）：尺寸门槛、阶段推导、菜单文案。
/// </summary>
/// <remarks>
/// 真窗口那一段（识别 → 铺文字层 → 拖动选择 → 复制、OCR 模式里禁用拖动 / 滚轮）在仓库外
/// <c>capture-overlay-smoke</c> 的 <c>pinocr</c> 段；这里只碰纯逻辑。
/// </remarks>
internal static partial class CaptureProSuite
{
    private static void PinOcrCases()
    {
        // 尺寸门槛：上游 kScreenshotOcrMaximumPixels = 3840 × 2160
        Check.Equal(3840L * 2160L, PinOcr.MaxPixels, "识别上限就是 3840×2160");
        Check.True(PinOcr.WithinPixelLimit(1, 1), "1×1 能识别");
        Check.True(PinOcr.WithinPixelLimit(1920, 1080), "1080p 能识别");
        Check.True(PinOcr.WithinPixelLimit(3840, 2160), "正好 4K 能识别（含等号）");
        Check.False(PinOcr.WithinPixelLimit(3841, 2160), "超一个像素就不行");
        Check.False(PinOcr.WithinPixelLimit(2160, 3841), "竖过来超了也不行");
        Check.False(PinOcr.WithinPixelLimit(0, 100), "宽 0 不行");
        Check.False(PinOcr.WithinPixelLimit(100, 0), "高 0 不行");
        Check.False(PinOcr.WithinPixelLimit(-1, 10), "负宽不行");

        // 阶段：尺寸优先，然后识别中，然后结果
        Check.Equal(PinOcrPhase.TooLarge, PinOcr.PhaseOf(false, false, false), "超限 = 尺寸过大");
        Check.Equal(PinOcrPhase.TooLarge, PinOcr.PhaseOf(false, true, true), "超限压过识别中 / 结果");
        Check.Equal(PinOcrPhase.Busy, PinOcr.PhaseOf(true, true, false), "识别中");
        Check.Equal(PinOcrPhase.Busy, PinOcr.PhaseOf(true, true, true), "识别中压过旧结果");
        Check.Equal(PinOcrPhase.Ready, PinOcr.PhaseOf(true, false, true), "有结果");
        Check.Equal(PinOcrPhase.Idle, PinOcr.PhaseOf(true, false, false), "还没识别");

        // 菜单文案 / 可用性只看识别阶段；勾选另看文字层是否真的开着
        Check.Equal(PinOcr.ShowLabel, PinOcr.MenuLabel(PinOcrPhase.Idle), "空闲写「显示文字」");
        Check.Equal(PinOcr.ShowLabel, PinOcr.MenuLabel(PinOcrPhase.Ready), "有结果仍写「显示文字」");
        Check.Equal(PinOcr.BusyLabel, PinOcr.MenuLabel(PinOcrPhase.Busy), "识别中写「正在识别…」");
        Check.Equal(PinOcr.TooLargeLabel, PinOcr.MenuLabel(PinOcrPhase.TooLarge), "超限写「图片尺寸过大」");

        Check.True(PinOcr.MenuEnabled(PinOcrPhase.Idle), "空闲可点（开始识别）");
        Check.True(PinOcr.MenuEnabled(PinOcrPhase.Ready), "有结果可点（开 / 关文字层）");
        Check.True(PinOcr.MenuEnabled(PinOcrPhase.Empty), "没找到也可点（重试）");
        Check.False(PinOcr.MenuEnabled(PinOcrPhase.Busy), "识别中不可点");
        Check.False(PinOcr.MenuEnabled(PinOcrPhase.TooLarge), "超限不可点");

        // 识别缓存 Ready 但文字层关着：菜单不勾；铺着才勾；开关可反复
        var closed = PinOcr.Menu(PinOcrPhase.Ready, active: false);
        var opened = PinOcr.Menu(PinOcrPhase.Ready, active: true);
        Check.False(closed.Checked, "缓存 Ready 但文字层关闭：菜单不勾");
        Check.True(closed.Enabled, "缓存 Ready 但文字层关闭：菜单仍可点（再开）");
        Check.Equal(PinOcr.ShowLabel, closed.Label, "缓存 Ready 但文字层关闭：文案仍是「显示文字」");
        Check.True(opened.Checked, "文字层开着：菜单勾上");
        Check.Equal(PinOcr.ShowLabel, opened.Label, "文字层开着：文案仍是「显示文字」");
        Check.True(PinOcr.Menu(PinOcrPhase.Ready, active: true).Checked, "开启后勾");
        Check.False(PinOcr.Menu(PinOcrPhase.Ready, active: false).Checked, "关闭后不勾");
        Check.True(PinOcr.Menu(PinOcrPhase.Ready, active: true).Checked, "再开启又勾");
        Check.False(PinOcr.Menu(PinOcrPhase.Idle, active: true).Checked, "没结果不勾（即使误传开着）");
        Check.False(PinOcr.Menu(PinOcrPhase.Empty, active: true).Checked, "没找到不勾");
        Check.False(PinOcr.Menu(PinOcrPhase.TooLarge, active: true).Checked, "超限不勾");
        Check.Equal(PinOcr.BusyLabel, PinOcr.Menu(PinOcrPhase.Busy, active: true).Label, "识别中仍写「正在识别…」");
        Check.False(PinOcr.Menu(PinOcrPhase.Busy, active: true).Checked, "识别中未铺出结果不勾");
        Check.False(PinOcr.Menu(PinOcrPhase.Busy, active: true).Enabled, "识别中不可点");

        // 关闭态：只允许在已有注记时铺「只画标注」覆盖层；任何状态都不铺可划选文字层
        Check.True(PinOcr.AnnotationOverlayEnabled(true, false, false, false, false, true, true),
            "关闭文字层 + 有注记 + 有缓存结果：铺只画标注的覆盖层");
        Check.False(PinOcr.AnnotationOverlayEnabled(false, false, false, false, false, true, true),
            "没有注记：关闭态画布完全收起");
        Check.False(PinOcr.AnnotationOverlayEnabled(true, true, false, false, false, true, true),
            "文字层开着时由文字层自己画注记，不铺关闭态覆盖层");
        Check.False(PinOcr.AnnotationOverlayEnabled(true, false, true, false, false, true, true),
            "缩略图里不铺标注覆盖层");
        Check.False(PinOcr.AnnotationOverlayEnabled(true, false, false, true, false, true, true),
            "实时贴图不铺标注覆盖层");
        Check.False(PinOcr.AnnotationOverlayEnabled(true, false, false, false, true, true, true),
            "取景框里不铺标注覆盖层");
        Check.False(PinOcr.AnnotationOverlayEnabled(true, false, false, false, false, false, true),
            "窗口藏着不铺标注覆盖层");
        Check.False(PinOcr.AnnotationOverlayEnabled(true, false, false, false, false, true, false),
            "还没识别结果不铺标注覆盖层");

        // 选区工具条只在「显示文字」里真的有选区时出现；关闭态即使模型残留选区也收起
        Check.True(PinOcr.SelectionBarEnabled(true, true), "文字层里有选区：显示复制 / 标注工具条");
        Check.False(PinOcr.SelectionBarEnabled(true, false), "文字层里没选区：不显示工具条");
        Check.False(PinOcr.SelectionBarEnabled(false, true), "关闭态即使残留选区也不显示工具条");
        Check.False(PinOcr.SelectionBarEnabled(false, false), "关闭态不显示工具条");
    }
}
