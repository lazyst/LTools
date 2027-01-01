using System;
using System.IO;
using LTools.Core.Actions;
using LTools.Core.Link;
using LTools.Features.CapturePro;

namespace LTools.Features.Units.Tools;

/// <summary>
/// 贴图模块（<c>ltools.pins</c>）：把一张图片贴到屏幕上；贴图窗口由宿主创建，动作只负责给图与落点。
/// </summary>
/// <remarks>
/// <para>
/// 路径按动作资源根解析：动作里的 <c>files/x.png</c> 与裸文件名 <c>x.png</c> 都认，
/// 也允许用户资源目录（<c>resources/</c>）与绝对路径。贴图窗口关掉就没了，不进配置、不进动作数据。
/// </para>
/// <para>
/// 引用关系进 <c>OrphanFiles</c>：这一步引用着这张图时不会被当成孤儿回收，删掉这一步之后
/// 才会随回收流程移进 trash（见 <c>docs/storage.md</c>）。
/// </para>
/// </remarks>
public sealed class PinsModuleUnit : IStepUnit
{
    private static readonly ActionErrorKind[] Failures =
    {
        ActionErrorKind.unknown, ActionErrorKind.notFound, ActionErrorKind.precondition,
    };

    public UnitSpec Spec { get; } = new()
    {
        Key = "ltools.pins",
        Name = "贴图",
        Category = "LTools 功能",
        Icon = "pin",
        Description = "把一张图片贴到屏幕上（贴图窗口在界面宿主里创建）；贴出后流程继续，窗口关不关都不影响后续步骤",
        Kind = UnitKind.action,
        DefaultOperation = "pin",
        Operations = new[]
        {
            new OperationSpec("pin", "贴图片到屏幕", new[] { "path", "x", "y", "scale" },
                new[] { "shown", "x", "y", "w", "h" },
                UnitKind.action, false, Failures, false,
                new[] { "贴图", "贴图片", "pin image", "pin" },
                "把一张图片贴到屏幕上（窗口在宿主建）；给了 X / Y 就贴在那里，都留空 = 居中到光标所在显示器；" +
                "图片不存在是 notFound，非图片 / 只给一半坐标 / 宿主未连接是 precondition",
                "{\"name\":\"把图片贴到屏幕\",\"steps\":[{\"unit\":\"ltools.pins\",\"in\":{\"operation\":\"pin\",\"path\":\"files/pin.png\"}}]}"),
        },
        Inputs = new[]
        {
            new InputSpec("path", "图片", ValueKind.text, InputEditor.image, Required: true,
                Description: "按动作资源根解析：files/x.png 与 x.png 都认；也认用户资源目录与绝对路径"),
            new InputSpec("x", "X", ValueKind.number, InputEditor.number,
                Pickers: PickerKind.variable | PickerKind.point | PickerKind.clear,
                Description: "贴图左上角的屏幕物理像素 X；与 Y 一起留空 = 居中到光标所在显示器"),
            new InputSpec("y", "Y", ValueKind.number, InputEditor.number,
                Pickers: PickerKind.variable | PickerKind.point | PickerKind.clear,
                Description: "贴图左上角的屏幕物理像素 Y；与 X 一起留空 = 居中到光标所在显示器"),
            new InputSpec("scale", "缩放比例", ValueKind.number, InputEditor.number,
                Description: "留空 = 原尺寸（居中且装不下时自动缩小）；给了就按它显示，范围 0.1–4"),
        },
        Outputs = new[]
        {
            new OutputSpec("shown", "已贴出", ValueKind.@bool, Description: "贴图窗口是否已经出现在屏幕上"),
            new OutputSpec("x", "X", ValueKind.number, Description: "贴图窗口左上角的屏幕物理像素 X"),
            new OutputSpec("y", "Y", ValueKind.number, Description: "贴图窗口左上角的屏幕物理像素 Y"),
            new OutputSpec("w", "宽", ValueKind.number, Description: "贴图窗口的屏幕物理像素宽"),
            new OutputSpec("h", "高", ValueKind.number, Description: "贴图窗口的屏幕物理像素高"),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
    {
        string raw = args.Text("operation").Trim();
        string op = raw.Length == 0 ? Spec.DefaultOperation ?? "" : Spec.Operation(raw)?.Key ?? raw;
        if (op != "pin") throw new ActionException($"未知贴图操作：{raw}");

        string pathArg = args.Text("path").Trim();
        if (pathArg.Length == 0) throw ActionErrors.Precondition("没有选择要贴的图片");

        string path = ImageLibrary.Resolve(pathArg, ctx.ResourceRoot);
        if (!File.Exists(path)) throw ActionErrors.NotFound("图片不存在：" + path);
        if (!PinFiles.IsImage(path))
            throw ActionErrors.Precondition("贴图只认图片格式，这个文件不是：" + Path.GetFileName(path));

        bool hasX = args.Has("x");
        bool hasY = args.Has("y");
        if (hasX != hasY)
            throw ActionErrors.Precondition("X / Y 要么都填，要么都留空（留空 = 居中到光标所在显示器）");

        int? x = hasX ? (int)Math.Round(args.Number("x")) : null;
        int? y = hasY ? (int)Math.Round(args.Number("y")) : null;
        double? scale = args.Has("scale") ? Math.Clamp(args.Number("scale"), 0.1, 4) : null;

        PinImageReply? reply = PinBridge.TryPin(path, x, y, scale, ctx.Token);
        if (reply == null)
            throw ActionErrors.Precondition("界面宿主没连上，贴图窗口打不开");

        if (!reply.Ok)
            throw new ActionException(reply.Error ?? "贴图失败");

        ctx.SetOutput("shown", Value.FromBool(true));
        ctx.SetOutput("x", Value.FromNumber(reply.X));
        ctx.SetOutput("y", Value.FromNumber(reply.Y));
        ctx.SetOutput("w", Value.FromNumber(reply.W));
        ctx.SetOutput("h", Value.FromNumber(reply.H));
    }
}
