using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Drawing.Printing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows.Media.Imaging;
using LTools.Core;
using LTools.Core.Actions;
using LTools.Features;
using LTools.Features.Units.Files;
using OpenCvSharp;
using Point = OpenCvSharp.Point;
using Size = OpenCvSharp.Size;

namespace LTools.Features.Units.Screen;

/// <summary>
/// 图片模块（<c>image</c>）：裁剪 / 缩放 / 旋转 / 灰度 / 翻转 / 转格式 / 按比例裁剪 /
/// 拼图 / 打印 / 生成二维码 / 识别二维码 / 图片信息。
/// </summary>
public sealed class ImageModuleUnit : IStepUnit
{
    private static readonly ActionErrorKind[] ImageFailures =
    {
        ActionErrorKind.unknown, ActionErrorKind.notFound, ActionErrorKind.precondition,
    };

    private static OperationSpec Op(string key, string label, string[] inputs, string[] outputs,
        UnitKind kind, bool probeable, string description, string example, params string[] keywords) => new(
        key, label, inputs, outputs, kind, RequiresHuman: false, ImageFailures, probeable,
        keywords.Length > 0 ? keywords : new[] { label, key }, description, example);

    public UnitSpec Spec { get; } = new()
    {
        Key = "image",
        Name = "图片",
        Category = "屏幕与图片",
        Icon = "image",
        Description = "裁剪 / 缩放 / 旋转 / 灰度 / 翻转 / 转格式 / 按比例裁剪 / 拼图 / 打印 / " +
                      "生成与识别二维码 / 图片信息；留空目标路径时输出到运行期缓存",
        Kind = UnitKind.action,
        DefaultOperation = "info",
        Operations = new[]
        {
            Op("crop", "裁剪",
                new[] { "image", "region", "target" },
                new[] { "file", "width", "height" },
                UnitKind.action, false,
                "按像素区域 x,y,w,h 裁剪图片；超出图片的部分会被裁掉，留空 = 整张",
                "{\"name\":\"裁剪图片\",\"steps\":[{\"unit\":\"image\",\"in\":{\"operation\":\"crop\",\"image\":\"files/photo.png\",\"region\":\"0,0,200,200\"}}]}",
                "裁剪", "像素裁剪", "crop image"),
            Op("resize", "缩放",
                new[] { "image", "width", "height", "target" },
                new[] { "file", "width", "height" },
                UnitKind.action, false,
                "按目标宽高缩放图片；只填一个时按比例，都填 0 会报错",
                "{\"name\":\"缩小一半\",\"steps\":[{\"unit\":\"image\",\"in\":{\"operation\":\"resize\",\"image\":\"files/photo.png\",\"width\":400}}]}",
                "缩放", "resize image", "改尺寸"),
            Op("rotate", "旋转",
                new[] { "image", "angle", "target" },
                new[] { "file", "width", "height" },
                UnitKind.action, false,
                "旋转图片：90 / 180 / 270 走快路径；其它角度按中心旋转，画布大小不变",
                "{\"name\":\"顺时针旋转90度\",\"steps\":[{\"unit\":\"image\",\"in\":{\"operation\":\"rotate\",\"image\":\"files/photo.png\",\"angle\":90}}]}",
                "旋转", "rotate image"),
            Op("grayscale", "转灰度",
                new[] { "image", "target" },
                new[] { "file", "width", "height" },
                UnitKind.action, false,
                "把图片转成灰度图",
                "{\"name\":\"转灰度\",\"steps\":[{\"unit\":\"image\",\"in\":{\"operation\":\"grayscale\",\"image\":\"files/photo.png\"}}]}",
                "转灰度", "灰度", "grayscale"),
            Op("flip", "翻转",
                new[] { "image", "direction", "target" },
                new[] { "file", "width", "height" },
                UnitKind.action, false,
                "左右镜像或上下翻转图片",
                "{\"name\":\"左右镜像\",\"steps\":[{\"unit\":\"image\",\"in\":{\"operation\":\"flip\",\"image\":\"files/photo.png\",\"direction\":\"horizontal\"}}]}",
                "翻转", "镜像", "flip image"),
            Op("convert", "转格式",
                new[] { "image", "format", "quality", "target" },
                new[] { "file", "width", "height" },
                UnitKind.action, false,
                "把图片转成 png / jpg / bmp / webp；jpg 不支持透明，透明区域会变黑",
                "{\"name\":\"转成JPG\",\"steps\":[{\"unit\":\"image\",\"in\":{\"operation\":\"convert\",\"image\":\"files/photo.png\",\"format\":\"jpg\"}}]}",
                "转格式", "convert image", "png", "jpg"),
            Op("cropRatio", "按比例裁剪",
                new[] { "image", "crop", "target" },
                new[] { "file", "width", "height" },
                UnitKind.action, false,
                "按归一化矩形 x,y,w,h（0–1）裁剪图片；配合界面里的 CropBox 用（大于 1 按像素算）",
                "{\"name\":\"按比例裁剪\",\"steps\":[{\"unit\":\"image\",\"in\":{\"operation\":\"cropRatio\",\"image\":\"files/photo.png\",\"crop\":\"0.1,0.1,0.8,0.8\"}}]}",
                "按比例裁剪", "归一化裁剪", "cropRatio"),
            Op("compose", "拼图",
                new[] { "images", "layout", "columns", "gap", "background", "target" },
                new[] { "file", "width", "height" },
                UnitKind.action, false,
                "把多张图片按纵向 / 横向 / 网格拼成一张；不缩放原图，空白处填背景色",
                "{\"name\":\"纵向拼图\",\"steps\":[{\"unit\":\"image\",\"in\":{\"operation\":\"compose\",\"images\":[\"files/a.png\",\"files/b.png\"],\"layout\":\"vertical\",\"gap\":8}}]}",
                "拼图", "拼接图片", "compose image"),
            Op("print", "打印图片",
                new[] { "images", "printer", "copies", "landscape", "marginMm" },
                new[] { "ok", "pages" },
                UnitKind.action, false,
                "把一张或多张图片发给打印机（一张一页，等比缩放；不弹对话框）",
                "{\"name\":\"打印图片\",\"steps\":[{\"unit\":\"image\",\"in\":{\"operation\":\"print\",\"images\":[\"files/photo.png\"]}}]}",
                "打印图片", "print image"),
            Op("qrcodeGen", "生成二维码",
                new[] { "text", "size", "margin", "level", "target" },
                new[] { "file", "width", "height", "text" },
                UnitKind.action, false,
                "把文本编成二维码 png；留空目标路径时输出到运行期缓存（下次运行清空）",
                "{\"name\":\"生成二维码\",\"steps\":[{\"unit\":\"image\",\"in\":{\"operation\":\"qrcodeGen\",\"text\":\"https://example.com\",\"size\":320}}]}",
                "生成二维码", "qrcode gen", "二维码"),
            Op("qrcodeRead", "识别二维码",
                new[] { "image" },
                new[] { "value", "text", "list", "count", "type", "found" },
                UnitKind.pure, true,
                "读图片里的二维码；找不到 found = false，不报错（本地识别，不联网）",
                "{\"name\":\"识别二维码\",\"steps\":[{\"unit\":\"image\",\"in\":{\"operation\":\"qrcodeRead\",\"image\":\"files/qr.png\"}}]}",
                "识别二维码", "qrcode read", "扫码"),
            Op("info", "图片信息",
                new[] { "path" },
                new[] { "width", "height", "format", "orientation", "exifDate", "found" },
                UnitKind.pure, true,
                "读取图片的宽高、格式与 EXIF 方向 / 拍摄时间",
                "{\"name\":\"读图片信息\",\"steps\":[{\"unit\":\"image\",\"in\":{\"operation\":\"info\",\"path\":\"files/photo.png\"}}]}",
                "图片信息", "图片宽高", "image info", "EXIF"),
        },
        Inputs = ImageInputs.All(),
        Outputs = new[]
        {
            new OutputSpec("file", "图片路径", ValueKind.text, "imageFile",
                Description: "处理后的图片文件（绝对路径），可以直接给 OCR / 找图 / 剪贴板用"),
            new OutputSpec("width", "宽", ValueKind.number, Description: "处理后图片的像素宽"),
            new OutputSpec("height", "高", ValueKind.number, Description: "处理后图片的像素高"),
            new OutputSpec("ok", "已发送", ValueKind.@bool, Description: "打印任务是否已交给打印机"),
            new OutputSpec("pages", "页数", ValueKind.number, Description: "发送的页数（图片张数）"),
            new OutputSpec("text", "文本", ValueKind.text, "imageText", Description: "写进二维码的原文 / 识别到的文本（同 value）"),
            new OutputSpec("value", "内容", ValueKind.text, "qrText",
                Description: "识别到的文本；没识别到为空"),
            new OutputSpec("list", "全部", ValueKind.list, "imageList", Description: "识别到的码文本列表（本批最多 1 项）"),
            new OutputSpec("count", "数量", ValueKind.number, "qrCount", Description: "识别到的码数量（0 / 1）"),
            new OutputSpec("type", "码制", ValueKind.text, Description: "如 QR_CODE；没识别到为空"),
            new OutputSpec("found", "找到了", ValueKind.@bool, "imageFound",
                Description: "二维码是否识别到 / 图片文件存在且能解码；没识别到不报错"),
            new OutputSpec("format", "格式", ValueKind.text, Description: "png / jpeg / bmp / gif / tiff / ico"),
            new OutputSpec("orientation", "EXIF 方向", ValueKind.number,
                Description: "1 = 正常；3 = 旋转 180°；6 = 顺时针 90°；8 = 逆时针 90°"),
            new OutputSpec("exifDate", "拍摄时间", ValueKind.text, Description: "EXIF 里的原始时间，没有就是空"),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
    {
        string raw = args.Text("operation").Trim();
        string op = Spec.Operation(raw)?.Key ?? raw;
        switch (op)
        {
            case "crop":
            case "resize":
            case "rotate":
            case "grayscale":
            case "flip":
            case "convert":
                ExecuteTransform(ctx, args, op);
                break;
            case "cropRatio": ExecuteCropRatio(ctx, args); break;
            case "compose": ExecuteCompose(ctx, args); break;
            case "print": ExecutePrint(ctx, args); break;
            case "qrcodeGen": ExecuteQrCodeGen(ctx, args); break;
            case "qrcodeRead": ExecuteQrCodeRead(ctx, args); break;
            case "info": ExecuteInfo(ctx, args); break;
            default: throw new ActionException($"未知图片操作：{raw}");
        }
    }

    // ============ 改图：裁剪 / 缩放 / 旋转 / 灰度 / 翻转 / 转格式 ============

    private static void ExecuteTransform(StepContext ctx, StepArgs args, string op)
    {
        ctx.EnterIteration();
        string path = ImageLibrary.Resolve(ScreenArgs.ImagePath(args), ctx.ResourceRoot);
        if (!File.Exists(path)) throw ActionErrors.NotFound($"图片不存在：{path}");

        using Mat source = LoadMat(path);
        using Mat result = TransformMat(source, op, args);
        if (result.Empty()) throw new ActionException($"处理后是空图（{op}）");

        string target = args.Text("target").Trim();
        string output = target.Length > 0
            ? FileText.Resolve(target, "")
            : NextEditPath(op == "convert" ? args.Text("format") : "png");

        Directory.CreateDirectory(Path.GetDirectoryName(output) ?? ".");
        SaveTransformMat(result, output, (int)Math.Clamp(args.Number("quality"), 1, 100));

        ctx.SetOutput("file", Value.FromText(output));
        ctx.SetOutput("width", Value.FromNumber(result.Width));
        ctx.SetOutput("height", Value.FromNumber(result.Height));
    }

    private static Mat TransformMat(Mat source, string op, StepArgs args)
    {
        switch (op)
        {
            case "crop":
            {
                int[]? rect = UnitValues.ParseRect(Value.FromText(args.Text("region")));
                if (rect == null) return source.Clone();

                var (x, y, w, h) = ClampCrop(rect, source.Width, source.Height);
                if (w <= 0 || h <= 0) throw new ActionException("裁剪区域和图片没有交集");
                return new Mat(source, new Rect(x, y, w, h)).Clone();
            }

            case "resize":
            {
                // width / height 没有默认值：没填就是 Value.Empty，不能直接 Number（会报「」不是数字）。
                int width = args.Has("width") ? (int)Math.Round(args.Number("width")) : 0;
                int height = args.Has("height") ? (int)Math.Round(args.Number("height")) : 0;
                if (width <= 0 && height <= 0)
                    throw new ActionException("宽和高至少要填一个（另一个留 0 表示按比例）");

                if (width <= 0) width = (int)Math.Round(source.Width * (double)height / source.Height);
                if (height <= 0) height = (int)Math.Round(source.Height * (double)width / source.Width);
                width = Math.Max(1, width);
                height = Math.Max(1, height);

                var dst = new Mat();
                // 缩小用 Area（不产生摩尔纹），放大用 Cubic（边缘不糊）。
                var flags = width * height < source.Width * source.Height
                    ? InterpolationFlags.Area
                    : InterpolationFlags.Cubic;
                Cv2.Resize(source, dst, new Size(width, height), 0, 0, flags);
                return dst;
            }

            case "rotate":
            {
                double angle = args.Number("angle");
                int normalized = ((int)Math.Round(angle) % 360 + 360) % 360;
                var dst = new Mat();

                if (normalized is 90 or 180 or 270)
                {
                    Cv2.Rotate(source, dst, normalized switch
                    {
                        90 => RotateFlags.Rotate90Clockwise,
                        180 => RotateFlags.Rotate180,
                        _ => RotateFlags.Rotate90Counterclockwise,
                    });
                    return dst;
                }

                var center = new Point2f(source.Width / 2f, source.Height / 2f);
                using Mat matrix = Cv2.GetRotationMatrix2D(center, angle, 1.0);
                Cv2.WarpAffine(source, dst, matrix, source.Size(),
                    InterpolationFlags.Linear, BorderTypes.Constant, Scalar.All(0));
                return dst;
            }

            case "grayscale":
            {
                var dst = new Mat();
                Cv2.CvtColor(source, dst, source.Channels() == 4
                    ? ColorConversionCodes.BGRA2GRAY
                    : ColorConversionCodes.BGR2GRAY);
                return dst;
            }

            case "flip":
            {
                var dst = new Mat();
                bool vertical = args.Text("direction").Trim().Equals("vertical", StringComparison.OrdinalIgnoreCase);
                Cv2.Flip(source, dst, vertical ? FlipMode.X : FlipMode.Y);
                return dst;
            }

            case "convert":
                return source.Clone();

            default:
                throw new ActionException($"未知操作：{op}");
        }
    }

    /// <summary>把裁剪矩形夹进图片范围（截图边缘框选常见差一两个像素）。</summary>
    private static (int X, int Y, int W, int H) ClampCrop(int[] rect, int width, int height)
    {
        int x = Math.Clamp(rect[0], 0, width);
        int y = Math.Clamp(rect[1], 0, height);
        int w = Math.Min(rect[2], width - x);
        int h = Math.Min(rect[3], height - y);
        return (x, y, Math.Max(0, w), Math.Max(0, h));
    }

    private static string NextEditPath(string format)
    {
        Directory.CreateDirectory(ImageLibrary.CaptureDir);
        string ext = format.ToLowerInvariant() is "jpg" or "bmp" or "webp" ? format.ToLowerInvariant() : "png";
        return NextCapturePath("edit", ext);
    }

    private static string NextCapturePath(string prefix, string ext)
    {
        Directory.CreateDirectory(ImageLibrary.CaptureDir);
        string stem = $"{prefix}-{DateTime.Now:yyyyMMdd-HHmmss}";
        string path = Path.Combine(ImageLibrary.CaptureDir, $"{stem}.{ext}");
        for (int n = 2; File.Exists(path); n++)
            path = Path.Combine(ImageLibrary.CaptureDir, $"{stem}-{n}.{ext}");
        return path;
    }

    /// <summary>读图：优先 <c>ImRead</c>，失败再按字节解码（中文路径下 OpenCV 的 ANSI 读法会失手）。</summary>
    private static Mat LoadMat(string path)
    {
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

    private static void SaveTransformMat(Mat mat, string path, int quality)
    {
        string ext = Path.GetExtension(path).ToLowerInvariant();
        bool lossy = ext is ".jpg" or ".jpeg";

        Mat? converted = null;
        Mat output = mat;
        if (lossy && mat.Channels() == 4)
        {
            converted = new Mat();
            Cv2.CvtColor(mat, converted, ColorConversionCodes.BGRA2BGR);
            output = converted;
        }

        try
        {
            int[] parameters = lossy
                ? new[] { (int)ImwriteFlags.JpegQuality, quality }
                : ext == ".webp" ? new[] { (int)ImwriteFlags.WebPQuality, quality } : Array.Empty<int>();

            try
            {
                if (Cv2.ImWrite(path, output, parameters)) return;
            }
            catch (OpenCVException)
            {
                // 落到下面的按字节写（中文路径同样可能让 ImWrite 失手）。
            }

            Cv2.ImEncode(ext.Length > 1 ? ext : ".png", output, out byte[] buffer, parameters);
            File.WriteAllBytes(path, buffer);
        }
        finally
        {
            converted?.Dispose();
        }
    }

    // ============ 按比例裁剪 ============

    private static void ExecuteCropRatio(StepContext ctx, StepArgs args)
    {
        ctx.EnterIteration();
        string path = ImageLibrary.Resolve(ScreenArgs.ImagePath(args), ctx.ResourceRoot);
        if (!File.Exists(path)) throw ActionErrors.NotFound($"图片不存在：{path}");

        using Mat source = LoadMat(path);
        if (source.Empty()) throw new ActionException("图片是空的：" + path);

        (int x, int y, int w, int h) = ParseRatioCrop(args.Text("crop"), source.Width, source.Height);
        if (w <= 0 || h <= 0) throw new ActionException("裁剪区域为空");

        using var roi = new Mat(source, new Rect(x, y, w, h));
        using Mat cropped = roi.Clone();

        string target = args.Text("target").Trim();
        string output = target.Length > 0 ? FileText.Resolve(target, "") : NextCapturePath("crop", "png");
        Directory.CreateDirectory(Path.GetDirectoryName(output) ?? ".");
        WritePlainMat(cropped, output);

        ctx.SetOutput("file", Value.FromText(output));
        ctx.SetOutput("width", Value.FromNumber(w));
        ctx.SetOutput("height", Value.FromNumber(h));
    }

    private static (int X, int Y, int W, int H) ParseRatioCrop(string? text, int width, int height)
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

    private static void WritePlainMat(Mat mat, string path)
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

    // ============ 拼图 ============

    private static void ExecuteCompose(StepContext ctx, StepArgs args)
    {
        var images = ImageList(args.List("images"), ctx.ResourceRoot);
        if (images.Count == 0) throw ActionErrors.NotFound("拼图没有图片");

        string layout = args.Text("layout").Trim().ToLowerInvariant();
        if (layout is not ("vertical" or "horizontal" or "grid")) layout = "vertical";

        int gap = (int)Math.Clamp(args.Number("gap"), 0, 200);
        Scalar background = ParseBackground(args.Text("background"));

        var mats = new List<Mat>(images.Count);
        try
        {
            foreach (string path in images)
            {
                ctx.EnterIteration();
                mats.Add(LoadComposeMat(path));
            }

            int columns = (int)Math.Clamp(args.Has("columns") ? args.Number("columns") : 0, 0, 100);
            if (columns <= 0) columns = (int)Math.Ceiling(Math.Sqrt(mats.Count));

            (int width, int height, Point[] positions) = LayoutCompose(mats, layout, columns, gap, ctx);

            using var canvas = new Mat(height, width, MatType.CV_8UC3, background);
            for (int i = 0; i < mats.Count; i++)
            {
                ctx.EnterIteration();
                Point at = positions[i];
                using var bgr = ToBgr(mats[i]);
                using var roi = new Mat(canvas, new Rect(at.X, at.Y, bgr.Width, bgr.Height));
                bgr.CopyTo(roi);
            }

            string output = WriteCompose(canvas, args.Text("target").Trim());
            ctx.SetOutput("file", Value.FromText(output));
            ctx.SetOutput("width", Value.FromNumber(width));
            ctx.SetOutput("height", Value.FromNumber(height));
        }
        finally
        {
            foreach (Mat mat in mats) mat.Dispose();
        }
    }

    private static (int Width, int Height, Point[] Positions) LayoutCompose(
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

    private static string WriteCompose(Mat canvas, string target)
    {
        string output = target.Length > 0
            ? FileText.Resolve(target, "")
            : NextCapturePath("compose", "png");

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

    private static Mat LoadComposeMat(string path)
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

    private static Scalar ParseBackground(string? text)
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

    // ============ 打印图片 ============

    private static void ExecutePrint(StepContext ctx, StepArgs args)
    {
        var images = PrintPaths(args.List("images"), ctx.ResourceRoot);
        if (images.Count == 0) throw ActionErrors.NotFound("打印没有图片");

        string printer = args.Text("printer").Trim();
        int copies = (int)Math.Clamp(args.TryGet("copies")?.AsNumber() ?? 1, 1, 99);
        bool landscape = args.Bool("landscape");
        double marginMm = Math.Clamp(args.TryGet("marginMm")?.AsNumber() ?? 10, 0, 50);

        using var document = new PrintDocument
        {
            DocumentName = "LTools 图片打印",
            PrintController = new StandardPrintController(),
        };

        if (printer.Length > 0) document.PrinterSettings.PrinterName = printer;
        if (!document.PrinterSettings.IsValid)
        {
            string available = string.Join("、",
                PrinterSettings.InstalledPrinters.Cast<string>().Take(6));
            throw ActionErrors.Precondition(
                printer.Length > 0
                    ? $"找不到打印机「{printer}」。可用：{available}"
                    : "系统没有可用的默认打印机");
        }

        if (document.PrinterSettings.IsValid && document.PrinterSettings.CanDuplex)
            document.PrinterSettings.Copies = (short)copies;

        document.DefaultPageSettings.Landscape = landscape;
        if (marginMm > 0)
        {
            int hundredths = (int)Math.Round(marginMm / 25.4 * 100);
            document.DefaultPageSettings.Margins = new Margins(hundredths, hundredths, hundredths, hundredths);
        }

        int index = 0;
        document.PrintPage += (_, e) =>
        {
            if (index >= images.Count)
            {
                e.HasMorePages = false;
                return;
            }

            string path = images[index++];
            using FileStream stream = File.OpenRead(path);
            using System.Drawing.Image image = System.Drawing.Image.FromStream(stream);

            Rectangle bounds = e.MarginBounds;
            double scale = Math.Min((double)bounds.Width / image.Width, (double)bounds.Height / image.Height);
            int width = Math.Max(1, (int)Math.Round(image.Width * scale));
            int height = Math.Max(1, (int)Math.Round(image.Height * scale));
            int x = bounds.X + (bounds.Width - width) / 2;
            int y = bounds.Y + (bounds.Height - height) / 2;

            e.Graphics!.DrawImage(image, new Rectangle(x, y, width, height),
                new Rectangle(0, 0, image.Width, image.Height), GraphicsUnit.Pixel);
            e.HasMorePages = index < images.Count;
        };

        try
        {
            document.Print();
        }
        catch (Exception ex) when (ex is InvalidPrinterException or System.ComponentModel.Win32Exception)
        {
            throw ActionErrors.Precondition("打印失败：" + ex.Message, ex);
        }

        ctx.SetOutput("ok", Value.FromBool(true));
        ctx.SetOutput("pages", Value.FromNumber(images.Count));
    }

    private static List<string> PrintPaths(IReadOnlyList<Value> values, string? resourceRoot)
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
            string resolved = ImageLibrary.Resolve(raw, resourceRoot);
            if (!File.Exists(resolved)) throw ActionErrors.NotFound($"图片不存在：{resolved}");
            paths.Add(resolved);
        }

        return paths;
    }

    // ============ 生成 / 识别二维码 ============

    private static void ExecuteQrCodeGen(StepContext ctx, StepArgs args)
    {
        string text = args.Text("text");
        if (text.Length == 0) throw ActionErrors.Precondition("二维码内容不能为空");

        using Bitmap bitmap = QrCodeAlgorithms.Generate(
            text, (int)args.Number("size"), (int)args.Number("margin"), args.Text("level"), ctx.EnterIteration);

        string target = args.Text("target").Trim();
        string path;
        if (target.Length == 0)
        {
            path = ImageLibrary.SaveCapture(bitmap);
        }
        else
        {
            path = FileText.Resolve(target, "");
            Directory.CreateDirectory(Path.GetDirectoryName(path) ?? ".");
            bitmap.Save(path, ImageFormat.Png);
        }

        ctx.SetOutput("file", Value.FromText(path));
        ctx.SetOutput("width", Value.FromNumber(bitmap.Width));
        ctx.SetOutput("height", Value.FromNumber(bitmap.Height));
        ctx.SetOutput("text", Value.FromText(text));
    }

    private static void ExecuteQrCodeRead(StepContext ctx, StepArgs args)
    {
        string path = ImageLibrary.Resolve(ScreenArgs.ImagePath(args), ctx.ResourceRoot);
        if (!File.Exists(path)) throw ActionErrors.NotFound($"图片不存在：{path}");

        // 按字节读，避开中文路径下 GDI+ 的路径解码差异（与 image 的 Load 同一条弯路）。
        using var stream = File.OpenRead(path);
        using var bitmap = new Bitmap(stream);

        QrCodeAlgorithms.DecodeResult result = QrCodeAlgorithms.Read(bitmap, ctx.EnterIteration);
        string text = result.Text ?? "";
        bool found = result.Text != null;

        ctx.SetOutput("value", Value.FromText(text));
        ctx.SetOutput("text", Value.FromText(text));
        ctx.SetOutput("list", Value.FromList(
            found ? new[] { Value.FromText(text) } : Array.Empty<Value>()));
        ctx.SetOutput("count", Value.FromNumber(found ? 1 : 0));
        ctx.SetOutput("type", Value.FromText(result.Type));
        ctx.SetOutput("found", Value.FromBool(found));
    }

    // ============ 图片信息 ============

    private static void ExecuteInfo(StepContext ctx, StepArgs args)
    {
        string path = ImageLibrary.Resolve(args.Text("path"), ctx.ResourceRoot);

        int width = 0, height = 0, orientation = 1;
        string format = "", exifDate = "";
        bool found = false;

        if (path.Length > 0 && File.Exists(path))
        {
            try
            {
                using var stream = File.OpenRead(path);
                var decoder = BitmapDecoder.Create(stream,
                    BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);

                var frame = decoder.Frames[0];
                width = frame.PixelWidth;
                height = frame.PixelHeight;
                found = true;

                if (frame.Metadata is BitmapMetadata metadata)
                {
                    object? tag = QueryMetadata(metadata, "/app1/ifd/{ushort=274}");
                    if (tag is ushort us) orientation = us;
                    else if (tag is int value) orientation = value;

                    object? taken = QueryMetadata(metadata, "/app1/ifd/exif/{ushort=36867}")
                                    ?? QueryMetadata(metadata, "/app1/ifd/{ushort=306}");
                    exifDate = taken as string ?? "";
                }
            }
            catch (Exception ex)
            {
                AppLog.Warn("Image", $"读图片信息失败（{path}）：{ex.Message}");
                found = false;
            }
        }

        if (format.Length == 0)
            format = Path.GetExtension(path).TrimStart('.').ToLowerInvariant();

        ctx.SetOutput("width", Value.FromNumber(width));
        ctx.SetOutput("height", Value.FromNumber(height));
        ctx.SetOutput("format", Value.FromText(format));
        ctx.SetOutput("orientation", Value.FromNumber(orientation));
        ctx.SetOutput("exifDate", Value.FromText(exifDate));
        ctx.SetOutput("found", Value.FromBool(found));
    }

    private static object? QueryMetadata(BitmapMetadata metadata, string query)
    {
        try { return metadata.GetQuery(query); }
        catch { return null; }
    }
}
