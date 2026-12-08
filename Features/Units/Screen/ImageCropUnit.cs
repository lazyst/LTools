using System;
using System.Globalization;
using System.IO;
using LTools.Core.Actions;
using LTools.Features;
using LTools.Features.Units.Files;
using OpenCvSharp;

namespace LTools.Features.Units.Screen;

/// <summary>
/// 按比例裁剪图片（<c>image.crop</c>）：<c>crop</c> 写归一化矩形 <c>x,y,w,h</c>（0–1）。
/// </summary>
/// <remarks>
/// 和 <c>image.transform(crop)</c> 的区别：那个用像素，这个用比例——界面里的 <c>CropBox</c>
/// 输出的就是归一化坐标，直接接过来即可。填了大于 1 的值按像素处理。
/// </remarks>
public sealed class ImageCropUnit : IStepUnit
{
    public UnitSpec Spec { get; } = new()
    {
        Key = "image.crop",
        Name = "按比例裁剪",
        Category = "图片",
        Icon = "crop",
        Description = "按归一化矩形 x,y,w,h（0–1）裁剪图片；配合界面里的 CropBox 用",
        Inputs = new[]
        {
            new InputSpec("image", "图片", ValueKind.text, InputEditor.image, Required: true),
            new InputSpec("crop", "裁剪区域", ValueKind.text,
                Default: Value.FromText("0,0,1,1"),
                Description: "x,y,w,h；0–1 是比例，大于 1 按像素算"),
            new InputSpec("target", "输出文件", ValueKind.text, InputEditor.file,
                Description: "留空 = cache/screenshots"),
        },
        Outputs = new[]
        {
            new OutputSpec("file", "图片路径", ValueKind.text, "croppedImage"),
            new OutputSpec("width", "宽", ValueKind.number),
            new OutputSpec("height", "高", ValueKind.number),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
    {
        ctx.EnterIteration();
        string path = ImageLibrary.Resolve(args.Text("image"), ctx.ResourceRoot);
        if (!File.Exists(path)) throw ActionErrors.NotFound($"图片不存在：{path}");

        using Mat source = Load(path);
        if (source.Empty()) throw new ActionException("图片是空的：" + path);

        (int x, int y, int w, int h) = Parse(args.Text("crop"), source.Width, source.Height);
        if (w <= 0 || h <= 0) throw new ActionException("裁剪区域为空");

        using var roi = new Mat(source, new Rect(x, y, w, h));
        using Mat cropped = roi.Clone();

        string target = args.Text("target").Trim();
        string output = target.Length > 0 ? FileText.Resolve(target, "") : NextCapturePath();
        Directory.CreateDirectory(Path.GetDirectoryName(output) ?? ".");
        Write(cropped, output);

        ctx.SetOutput("file", Value.FromText(output));
        ctx.SetOutput("width", Value.FromNumber(w));
        ctx.SetOutput("height", Value.FromNumber(h));
    }

    private static (int X, int Y, int W, int H) Parse(string? text, int width, int height)
    {
        string[] parts = (text ?? "").Split(',', '，');
        if (parts.Length != 4
            || !double.TryParse(parts[0].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double x)
            || !double.TryParse(parts[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double y)
            || !double.TryParse(parts[2].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double w)
            || !double.TryParse(parts[3].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double h))
        {
            throw new ActionException("裁剪区域要写 x,y,w,h（例如 0,0,1,1）");
        }

        bool normalized = Math.Abs(x) <= 1 && Math.Abs(y) <= 1 && Math.Abs(w) <= 1 && Math.Abs(h) <= 1;
        if (normalized)
        {
            x *= width;
            y *= height;
            w *= width;
            h *= height;
        }

        int left = Math.Clamp((int)Math.Round(x), 0, width);
        int top = Math.Clamp((int)Math.Round(y), 0, height);
        int right = Math.Clamp((int)Math.Round(x + w), 0, width);
        int bottom = Math.Clamp((int)Math.Round(y + h), 0, height);
        return (left, top, Math.Max(0, right - left), Math.Max(0, bottom - top));
    }

    private static Mat Load(string path)
    {
        var mat = Cv2.ImRead(path, ImreadModes.Unchanged);
        if (!mat.Empty()) return mat;

        mat.Dispose();
        try { return Cv2.ImDecode(File.ReadAllBytes(path), ImreadModes.Unchanged); }
        catch (Exception ex) when (ex is IOException or OpenCVException)
        {
            throw new ActionException($"读不了这张图：{path}", ex);
        }
    }

    private static void Write(Mat mat, string path)
    {
        try
        {
            if (Cv2.ImWrite(path, mat)) return;
        }
        catch (OpenCVException)
        {
            // 中文路径下可能失手，落到按字节写。
        }

        Cv2.ImEncode(".png", mat, out byte[] buffer);
        File.WriteAllBytes(path, buffer);
    }

    private static string NextCapturePath()
    {
        Directory.CreateDirectory(ImageLibrary.CaptureDir);
        string stem = $"crop-{DateTime.Now:yyyyMMdd-HHmmss}";
        string path = Path.Combine(ImageLibrary.CaptureDir, stem + ".png");
        for (int n = 2; File.Exists(path); n++)
            path = Path.Combine(ImageLibrary.CaptureDir, $"{stem}-{n}.png");
        return path;
    }
}
