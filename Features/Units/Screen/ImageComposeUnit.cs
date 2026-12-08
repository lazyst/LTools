using System;
using System.Collections.Generic;
using System.IO;
using LTools.Core.Actions;
using LTools.Features;
using LTools.Features.Units.Files;
using OpenCvSharp;

namespace LTools.Features.Units.Screen;

/// <summary>
/// 拼图：把多张图按纵向 / 横向 / 网格拼成一张（<c>image.compose</c>）。
/// </summary>
/// <remarks>
/// 用于「拍了几页 → 拼成一张再打印 / 发送」这类流程。原图不缩放（网格按最大宽高对齐），
/// 背景只填空白处；要缩放先用 <c>image.transform</c>。
/// </remarks>
public sealed class ImageComposeUnit : IStepUnit
{
    private static readonly string[] Layouts = { "vertical", "horizontal", "grid" };

    public UnitSpec Spec { get; } = new()
    {
        Key = "image.compose",
        Name = "拼图",
        Category = "图片",
        Icon = "image",
        Description = "把多张图片按纵向 / 横向 / 网格拼成一张；不缩放原图，空白处填背景色",
        Inputs = new[]
        {
            new InputSpec("images", "图片列表", ValueKind.list, InputEditor.multiline, Required: true,
                Description: "每行一个图片路径；也可以传列表变量"),

            new InputSpec("layout", "排版", ValueKind.text, InputEditor.enumList,
                Default: Value.FromText("vertical"), Options: Layouts,
                Labels: new Dictionary<string, string>
                {
                    ["vertical"] = "纵向排列",
                    ["horizontal"] = "横向排列",
                    ["grid"] = "网格",
                }),

            new InputSpec("columns", "网格列数", ValueKind.number, InputEditor.number,
                VisibleWhen: "layout == 'grid'",
                Description: "留空 / 0 = 自动（约为图片数的平方根）",
                SpecialValues: SpecialValueList.Of(("自动", "0", "约为图片数的平方根"))),

            new InputSpec("gap", "间距", ValueKind.number, InputEditor.number,
                Default: Value.FromNumber(0), Description: "图片之间留多少像素"),

            new InputSpec("background", "背景色", ValueKind.text,
                Default: Value.FromText("#FFFFFF"),
                Description: "网格空白处 / 透明区域的颜色：#RRGGBB，或 white / black / transparent"),

            new InputSpec("target", "输出文件", ValueKind.text, InputEditor.file,
                Description: "写到哪里；留空 = cache/screenshots（下次运行开始清空）"),
        },
        Outputs = new[]
        {
            new OutputSpec("file", "图片路径", ValueKind.text, "composedImage",
                Description: "拼好的图片文件（绝对路径）"),
            new OutputSpec("width", "宽", ValueKind.number, Description: "输出图片的像素宽"),
            new OutputSpec("height", "高", ValueKind.number, Description: "输出图片的像素高"),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
    {
        var images = ImageList(args.List("images"), ctx.ResourceRoot);
        if (images.Count == 0) throw ActionErrors.NotFound("拼图没有图片");

        string layout = args.Text("layout").Trim().ToLowerInvariant();
        if (layout is not ("vertical" or "horizontal" or "grid")) layout = "vertical";

        int gap = (int)Math.Clamp(args.Number("gap"), 0, 200);
        Scalar background = ParseColor(args.Text("background"));

        var mats = new List<Mat>(images.Count);
        try
        {
            foreach (string path in images)
            {
                ctx.EnterIteration();
                mats.Add(Load(path));
            }

            int columns = (int)Math.Clamp(args.Has("columns") ? args.Number("columns") : 0, 0, 100);
            if (columns <= 0) columns = (int)Math.Ceiling(Math.Sqrt(mats.Count));

            (int width, int height, Point[] positions) = Layout(mats, layout, columns, gap, ctx);

            using var canvas = new Mat(height, width, MatType.CV_8UC3, background);
            for (int i = 0; i < mats.Count; i++)
            {
                ctx.EnterIteration();
                Point at = positions[i];
                using var bgr = ToBgr(mats[i]);
                using var roi = new Mat(canvas, new Rect(at.X, at.Y, bgr.Width, bgr.Height));
                bgr.CopyTo(roi);
            }

            string output = Write(canvas, args.Text("target").Trim());
            ctx.SetOutput("file", Value.FromText(output));
            ctx.SetOutput("width", Value.FromNumber(width));
            ctx.SetOutput("height", Value.FromNumber(height));
        }
        finally
        {
            foreach (Mat mat in mats) mat.Dispose();
        }
    }

    private static (int Width, int Height, Point[] Positions) Layout(
        List<Mat> mats, string layout, int columns, int gap, StepContext ctx)
    {
        var positions = new Point[mats.Count];

        if (layout == "horizontal")
        {
            int width = mats.Sum(m => m.Width) + gap * Math.Max(0, mats.Count - 1);
            int height = mats.Max(m => m.Height);
            int x = 0;
            for (int i = 0; i < mats.Count; i++)
            {
                ctx.EnterIteration();
                positions[i] = new Point(x, 0);
                x += mats[i].Width + gap;
            }

            return (Math.Max(1, width), Math.Max(1, height), positions);
        }

        if (layout == "vertical")
        {
            int width = mats.Max(m => m.Width);
            int height = mats.Sum(m => m.Height) + gap * Math.Max(0, mats.Count - 1);
            int y = 0;
            for (int i = 0; i < mats.Count; i++)
            {
                ctx.EnterIteration();
                positions[i] = new Point(0, y);
                y += mats[i].Height + gap;
            }

            return (Math.Max(1, width), Math.Max(1, height), positions);
        }

        int rows = (int)Math.Ceiling((double)mats.Count / columns);
        int cellWidth = mats.Max(m => m.Width);
        int cellHeight = mats.Max(m => m.Height);
        int gridWidth = columns * cellWidth + gap * Math.Max(0, columns - 1);
        int gridHeight = rows * cellHeight + gap * Math.Max(0, rows - 1);

        for (int i = 0; i < mats.Count; i++)
        {
            ctx.EnterIteration();
            int col = i % columns;
            int row = i / columns;
            positions[i] = new Point(col * (cellWidth + gap), row * (cellHeight + gap));
        }

        return (Math.Max(1, gridWidth), Math.Max(1, gridHeight), positions);
    }

    private static Mat ToBgr(Mat source)
    {
        var output = new Mat();
        switch (source.Channels())
        {
            case 4:
                Cv2.CvtColor(source, output, ColorConversionCodes.BGRA2BGR);
                break;
            case 1:
                Cv2.CvtColor(source, output, ColorConversionCodes.GRAY2BGR);
                break;
            default:
                return source.Clone();
        }

        return output;
    }

    private static string Write(Mat canvas, string target)
    {
        string output = target.Length > 0
            ? FileText.Resolve(target, "")
            : NextCapturePath();

        Directory.CreateDirectory(Path.GetDirectoryName(output) ?? ".");
        try
        {
            if (Cv2.ImWrite(output, canvas)) return output;
        }
        catch (OpenCVException)
        {
            // 中文路径下 ImWrite 可能失手，落到按字节写。
        }

        Cv2.ImEncode(".png", canvas, out byte[] buffer);
        File.WriteAllBytes(output, buffer);
        return output;
    }

    private static string NextCapturePath()
    {
        Directory.CreateDirectory(ImageLibrary.CaptureDir);
        string stem = $"compose-{DateTime.Now:yyyyMMdd-HHmmss}";
        string path = Path.Combine(ImageLibrary.CaptureDir, stem + ".png");
        for (int n = 2; File.Exists(path); n++)
            path = Path.Combine(ImageLibrary.CaptureDir, $"{stem}-{n}.png");
        return path;
    }

    private static List<string> ImageList(IReadOnlyList<Value> values, string? resourceRoot)
    {
        var paths = new List<string>();
        foreach (Value value in values)
        {
            string raw = value.Kind switch
            {
                ValueKind.@object when value.Members.TryGetValue("path", out Value? path) => path.AsText(),
                ValueKind.@object when value.Members.TryGetValue("file", out Value? file) => file.AsText(),
                _ => value.AsText(),
            };

            if (raw.Trim().Length == 0) continue;
            paths.Add(ImageLibrary.Resolve(raw, resourceRoot));
        }

        return paths;
    }

    private static Mat Load(string path)
    {
        if (!File.Exists(path)) throw ActionErrors.NotFound($"图片不存在：{path}");

        var mat = Cv2.ImRead(path, ImreadModes.Unchanged);
        if (!mat.Empty()) return mat;

        mat.Dispose();
        try
        {
            return Cv2.ImDecode(File.ReadAllBytes(path), ImreadModes.Unchanged);
        }
        catch (Exception ex) when (ex is IOException or OpenCVException)
        {
            throw new ActionException($"读不了这张图：{path}", ex);
        }
    }

    private static Scalar ParseColor(string? text)
    {
        text = (text ?? "").Trim();
        if (text.Length == 0) return new Scalar(255, 255, 255);

        if (text.Equals("white", StringComparison.OrdinalIgnoreCase)) return new Scalar(255, 255, 255);
        if (text.Equals("black", StringComparison.OrdinalIgnoreCase)) return new Scalar(0, 0, 0);

        if (text.StartsWith('#') && text.Length is 7 or 9)
        {
            try
            {
                int r = Convert.ToInt32(text.Substring(1, 2), 16);
                int g = Convert.ToInt32(text.Substring(3, 2), 16);
                int b = Convert.ToInt32(text.Substring(5, 2), 16);
                return new Scalar(b, g, r);
            }
            catch (FormatException)
            {
                // 落到白色
            }
        }

        return new Scalar(255, 255, 255);
    }
}
