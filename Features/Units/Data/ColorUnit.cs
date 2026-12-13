using LTools.Core.Actions;
using LTools.Features.Units;

namespace LTools.Features.Units.Data;

/// <summary>颜色换算：一种颜色 → hex / RGB / HSL 几种表示。</summary>
/// <remarks>
/// 只做**表示换算**：不改颜色本身（不混合、不调亮 / 调暗、不取反、不生成调色板）。
/// 要改像素颜色请用图片处理单元；这里只回答「同一种颜色换几种写法长什么样」。
/// </remarks>
public sealed class ColorUnit : IStepUnit
{
    public UnitSpec Spec { get; } = new()
    {
        Key = "data.color",
        Name = "颜色换算",
        Category = "文本与数据",
        Icon = "color",
        Description = "把一种颜色换算成 #RRGGBB、RGB 与 HSL 表示；只换算，不混合、不调亮、不取反",
        Kind = UnitKind.pure,
        Inputs = new[]
        {
            new InputSpec("color", "颜色", ValueKind.text, Required: true,
                Pickers: PickerKind.variable | PickerKind.color | PickerKind.clear,
                Description: "支持 #RRGGBB / RRGGBB / #RRGGBBAA / rgb(255,136,0) / rgba(255,136,0,128)"),
        },
        Outputs = new[]
        {
            new OutputSpec("hex", "十六进制", ValueKind.text, "colorHex",
                Description: "统一成 #RRGGBB；透明通道单列在 alpha，不拼进 hex"),
            new OutputSpec("r", "红", ValueKind.number, Description: "红色通道 0–255"),
            new OutputSpec("g", "绿", ValueKind.number, Description: "绿色通道 0–255"),
            new OutputSpec("b", "蓝", ValueKind.number, Description: "蓝色通道 0–255"),
            new OutputSpec("h", "色相", ValueKind.number, "colorH",
                Description: "HSL 色相 0–360 度，保留一位小数；灰色是 0"),
            new OutputSpec("s", "饱和度", ValueKind.number, "colorS",
                Description: "HSL 饱和度 0–100（百分比），保留一位小数"),
            new OutputSpec("l", "亮度", ValueKind.number, "colorL",
                Description: "HSL 亮度 0–100（百分比），保留一位小数"),
            new OutputSpec("alpha", "不透明度", ValueKind.number, "colorAlpha",
                Description: "0–255；输入不带透明通道时是 255"),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
    {
        RgbColor color = ColorText.Parse(args.Text("color"));
        var (h, s, l) = ColorText.ToHsl(color);

        ctx.SetOutput("hex", Value.FromText(color.Hex));
        ctx.SetOutput("r", Value.FromNumber(color.R));
        ctx.SetOutput("g", Value.FromNumber(color.G));
        ctx.SetOutput("b", Value.FromNumber(color.B));
        ctx.SetOutput("h", Value.FromNumber(h));
        ctx.SetOutput("s", Value.FromNumber(s));
        ctx.SetOutput("l", Value.FromNumber(l));
        ctx.SetOutput("alpha", Value.FromNumber(color.A));
    }
}
