using LTools.Core.Actions;
using LTools.Native;

namespace LTools.Features.Units.Screen;

/// <summary>
/// 显示器事实：每块屏的物理矩形、工作区与有效 DPI。
/// </summary>
/// <remarks>
/// 坐标一律**物理像素**，与截图 / 找图 / 鼠标注入同一套虚拟桌面坐标系（见
/// <c>fields/screen-region</c>）。多屏时左侧副屏的 <c>x</c> 可能是负数，别假设从 0 开始。
/// 数据源是 <see cref="Screens.All"/>（与健康信息同一份枚举），不另算一遍。
/// </remarks>
public sealed class ScreenInfoUnit : IStepUnit
{
    public UnitSpec Spec { get; } = new()
    {
        Key = "screen.info",
        Name = "显示器",
        Category = "屏幕",
        Icon = "window",
        Description = "列出每块显示器的边界、工作区与 DPI（物理像素）；给点击 / 截图算坐标用",
        Kind = UnitKind.pure,
        Inputs = new[]
        {
            new InputSpec("index", "第几块", ValueKind.number, InputEditor.number,
                Description: "从 1 起；留空 = 全部显示器，填了只回那一块（越界会失败）"),
        },
        Outputs = new[]
        {
            new OutputSpec("list", "显示器列表", ValueKind.list, "monitors",
                Description: "每项含 index / primary / x / y / width / height / workX / workY / workWidth / workHeight / dpi / scale"),
            new OutputSpec("count", "数量", ValueKind.number, Description: "这一回给了几块（填 index 时是 1）"),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
    {
        List<ScreenGeometry> all = Screens.All();
        if (all.Count == 0)
            throw ActionErrors.Precondition("没有读到显示器信息（EnumDisplayMonitors 返回空）");

        int wanted = 0;
        if (args.Has("index"))
        {
            wanted = (int)Math.Round(args.Number("index"));
            if (wanted < 1 || wanted > all.Count)
                throw ActionErrors.Precondition($"显示器序号越界：{wanted}（当前共 {all.Count} 块，从 1 起）");
        }

        var list = new List<Value>();
        for (int i = 0; i < all.Count; i++)
        {
            if (wanted > 0 && i != wanted - 1) continue;
            ScreenGeometry screen = all[i];
            list.Add(Value.Object(
                ("index", Value.FromNumber(i + 1)),
                ("primary", Value.FromBool(screen.Primary)),
                ("x", Value.FromNumber(screen.Left)),
                ("y", Value.FromNumber(screen.Top)),
                ("width", Value.FromNumber(screen.Width)),
                ("height", Value.FromNumber(screen.Height)),
                ("workX", Value.FromNumber(screen.WorkLeft)),
                ("workY", Value.FromNumber(screen.WorkTop)),
                ("workWidth", Value.FromNumber(screen.WorkWidth)),
                ("workHeight", Value.FromNumber(screen.WorkHeight)),
                ("dpi", Value.FromNumber(screen.Dpi)),
                ("scale", Value.FromNumber(screen.Scale))));
        }

        ctx.SetOutput("list", Value.FromList(list));
        ctx.SetOutput("count", Value.FromNumber(list.Count));
    }
}
