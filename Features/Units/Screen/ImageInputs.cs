using System.Collections.Generic;
using LTools.Core.Actions;

namespace LTools.Features.Units.Screen;

/// <summary>图片模块（<c>image</c>）的共享参数；每个操作只在自己列出的参数下可见。</summary>
internal static class ImageInputs
{
    private static readonly string[] Layouts = { "vertical", "horizontal", "grid" };

    private static readonly IReadOnlyDictionary<string, string> LayoutLabels =
        new Dictionary<string, string>(System.StringComparer.Ordinal)
        {
            ["vertical"] = "纵向排列",
            ["horizontal"] = "横向排列",
            ["grid"] = "网格",
        };

    private static readonly string[] Formats = { "png", "jpg", "bmp", "webp" };

    private static readonly string[] Directions = { "horizontal", "vertical" };

    private static readonly IReadOnlyDictionary<string, string> DirectionLabels =
        new Dictionary<string, string>(System.StringComparer.Ordinal)
        {
            ["horizontal"] = "左右镜像",
            ["vertical"] = "上下翻转",
        };

    private static readonly IReadOnlyDictionary<string, string> LevelLabels =
        new Dictionary<string, string>(System.StringComparer.OrdinalIgnoreCase)
        {
            ["L"] = "L · 约 7% 纠错",
            ["M"] = "M · 约 15% 纠错（默认）",
            ["Q"] = "Q · 约 25% 纠错",
            ["H"] = "H · 约 30% 纠错",
        };

    public static IReadOnlyList<InputSpec> All() => new[]
    {
        new InputSpec("image", "图片", ValueKind.text, InputEditor.image, Required: true,
            Description: "要处理的图片（截图步骤的输出、图片文件都行）"),
        new InputSpec("region", "裁剪区域", ValueKind.text, InputEditor.region,
            Description: "像素坐标 x,y,w,h；超出图片的部分会被裁掉，留空 = 整张",
            SpecialValues: SpecialValueList.Of(("整张图片", "", null))),
        new InputSpec("width", "宽", ValueKind.number, InputEditor.number,
            Description: "目标宽度；宽高只填一个时按比例缩放，都填 0 会报错"),
        new InputSpec("height", "高", ValueKind.number, InputEditor.number,
            Description: "目标高度"),
        new InputSpec("angle", "角度", ValueKind.number, InputEditor.number,
            Default: Value.FromNumber(90),
            Description: "90 / 180 / 270 走快路径；其它角度按中心旋转，画布大小不变"),
        new InputSpec("direction", "方向", ValueKind.text, InputEditor.enumList,
            Default: Value.FromText("horizontal"), Options: Directions, Labels: DirectionLabels),
        new InputSpec("format", "格式", ValueKind.text, InputEditor.enumList,
            Default: Value.FromText("png"), Options: Formats,
            Description: "jpg 不支持透明，透明区域会变黑"),
        new InputSpec("quality", "质量", ValueKind.number, InputEditor.number,
            Default: Value.FromNumber(90), Advanced: true,
            Description: "只对 jpg / webp 有意义（1～100）"),
        new InputSpec("target", "输出文件", ValueKind.text, InputEditor.file,
            Description: "写到哪里；留空 = cache/screenshots（下次运行开始清空）"),
        new InputSpec("crop", "裁剪区域", ValueKind.text,
            Default: Value.FromText("0,0,1,1"),
            Description: "归一化矩形 x,y,w,h：0–1 是比例（配合 CropBox），大于 1 按像素算"),
        new InputSpec("images", "图片列表", ValueKind.list, InputEditor.multiline, Required: true,
            Description: "每行一个图片路径；也可以传列表变量"),
        new InputSpec("layout", "排版", ValueKind.text, InputEditor.enumList,
            Default: Value.FromText("vertical"), Options: Layouts, Labels: LayoutLabels),
        new InputSpec("columns", "网格列数", ValueKind.number, InputEditor.number,
            VisibleWhen: "layout == 'grid'",
            Description: "留空 / 0 = 自动（约为图片数的平方根）",
            SpecialValues: SpecialValueList.Of(("自动", "0", "约为图片数的平方根"))),
        new InputSpec("gap", "间距", ValueKind.number, InputEditor.number,
            Default: Value.FromNumber(0), Description: "图片之间留多少像素"),
        new InputSpec("background", "背景色", ValueKind.text,
            Default: Value.FromText("#FFFFFF"),
            Description: "网格空白处 / 透明区域的颜色：#RRGGBB，或 white / black / transparent"),
        new InputSpec("printer", "打印机", ValueKind.text,
            Description: "留空 = 系统默认打印机；填打印机名字",
            SpecialValues: SpecialValueList.Of(("系统默认打印机", "", null))),
        new InputSpec("copies", "份数", ValueKind.number, InputEditor.number,
            Default: Value.FromNumber(1), Advanced: true,
            Description: "1～99"),
        new InputSpec("landscape", "横向", ValueKind.@bool, InputEditor.boolean,
            Default: Value.FromBool(false)),
        new InputSpec("marginMm", "页边距（毫米）", ValueKind.number, InputEditor.number,
            Default: Value.FromNumber(10), Advanced: true,
            Description: "四边统一页边距；0 = 打印机默认",
            SpecialValues: SpecialValueList.Of(("打印机默认", "0", null))),
        new InputSpec("text", "内容", ValueKind.text, InputEditor.multiline, Required: true,
            Description: "网址 / 文本；可写 ${变量}，支持中文（按 UTF-8 编码）"),
        new InputSpec("size", "边长", ValueKind.number, InputEditor.number,
            Default: Value.FromNumber(256), Description: "图片边长（像素）：64–2048；内容越长越要调大"),
        new InputSpec("margin", "安静区", ValueKind.number, InputEditor.number,
            Default: Value.FromNumber(4), Advanced: true,
            Description: "四周留白的模块数：0–32；扫码器一般要求 ≥ 4"),
        new InputSpec("level", "纠错等级", ValueKind.text, InputEditor.enumList,
            Default: Value.FromText("M"), Options: QrCodeAlgorithms.Levels,
            Labels: LevelLabels, Advanced: true,
            Description: "越高越抗遮挡，但同样内容会编出更密的码"),
        new InputSpec("path", "图片文件", ValueKind.text, Editor: InputEditor.image, Required: true,
            Description: "png / jpg / bmp / gif / tiff；可写 ${变量}"),
    };
}
