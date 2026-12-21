using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LTools.Core;
using LTools.Features;
using LTools.Features.Units.Screen;

namespace LTools.Features.CapturePro;

/// <summary>一次识别的结果：文字、词框、近似表格、二维码。</summary>
internal sealed class RecognizeResult
{
    public string Text { get; init; } = "";
    public IReadOnlyList<OcrLineBox> Lines { get; init; } = Array.Empty<OcrLineBox>();

    /// <summary>文字层（行框 + 从像素估出的字色 / 底色）：识别结果窗的文字页画它。</summary>
    public IReadOnlyList<OcrTextLine> TextLayer { get; init; } = Array.Empty<OcrTextLine>();
    public TableGrid Table { get; init; } = TableGrid.Empty;

    /// <summary>二维码内容；没找到为空串（不是错误）。</summary>
    public string QrText { get; init; } = "";

    /// <summary>二维码格式（`QR_CODE`）；没找到为空串。</summary>
    public string QrType { get; init; } = "";

    /// <summary>用到的 OCR 引擎（给人看的名字）。</summary>
    public string Engine { get; init; } = "";

    public long ElapsedMs { get; init; }

    /// <summary>识别失败的原因（如系统没装 OCR 语言包）；成功为空串。</summary>
    public string Error { get; init; } = "";

    public bool Ok => Error.Length == 0;
}

/// <summary>
/// 截图 Pro 的识别管线：文字（OCR）+ 二维码 + 近似表格，一次跑完。
/// </summary>
/// <remarks>
/// <para>
/// 与「文字识别」取值共用同一套底层（<see cref="OcrLayout"/> / <see cref="QrCodeAlgorithms"/>），
/// 不另写识别实现；这里的差别只有「一次要三样结果」和「失败要能显示在窗口里」。
/// </para>
/// <para>
/// **绝不抛异常**：调用方是后台任务（识别要一两秒），出错要变成窗口里的一行提示，
/// 而不是把任务线程炸掉。二维码找不到只是空文本；OCR 真挂了才写 <see cref="RecognizeResult.Error"/>。
/// </para>
/// </remarks>
internal static class CaptureRecognize
{
    /// <summary>识别一张图（<paramref name="engine"/> 同「文字识别」的引擎参数；null = 系统 OCR）。</summary>
    public static RecognizeResult Run(BitmapSource image, string? engine, CancellationToken token = default) =>
        RunCore(image, engine, source => ToBitmap(source, token),
            (bitmap, selected) => OcrLayout.Read(bitmap, selected),
            (lines, bitmap) => OcrTextLayer.Build(lines, OcrImage.From(bitmap), token),
            ReadQr, token);

    /// <summary>
    /// 测试接缝：解码只发生一次，OCR / 估色 / 二维码共用同一张 GDI+ 位图。
    /// </summary>
    internal static RecognizeResult RunCore(BitmapSource image, string? engine,
        Func<BitmapSource, Bitmap> decode,
        Func<Bitmap, string?, IReadOnlyList<OcrLineBox>> readOcr,
        Func<IReadOnlyList<OcrLineBox>, Bitmap, IReadOnlyList<OcrTextLine>> buildLayer,
        Func<Bitmap, (string Text, string Type)> readQr,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var watch = Stopwatch.StartNew();

        IReadOnlyList<OcrLineBox> lines = Array.Empty<OcrLineBox>();
        IReadOnlyList<OcrTextLine> layer = Array.Empty<OcrTextLine>();
        string error = "";

        // 一张 GDI+ 位图跑三样：OCR、文字层估色、二维码（共享同一次解码）
        using (Bitmap bitmap = decode(image))
        {
            token.ThrowIfCancellationRequested();
            try
            {
                lines = readOcr(bitmap, engine);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                AppLog.Warn("CapturePro.Recognize", "识别失败：" + ex.Message);
                error = ex.Message;
            }

            token.ThrowIfCancellationRequested();
            try
            {
                // 估色要逐像素采样，放到后台（本方法本来就在后台线程），失败只影响颜色
                layer = buildLayer(lines, bitmap);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                AppLog.Warn("CapturePro.Recognize", "文字层估色失败：" + ex.Message);
            }

            token.ThrowIfCancellationRequested();
            string qrText = "", qrType = "";
            try
            {
                (qrText, qrType) = readQr(bitmap);
                qrText ??= "";
                qrType ??= "";
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                // 二维码识别失败从来不算错误（截图里没有码是常态）
                AppLog.Warn("CapturePro.Recognize", "二维码识别失败：" + ex.Message);
            }

            token.ThrowIfCancellationRequested();
            return new RecognizeResult
            {
                Text = string.Join("\n", lines.Select(l => l.Text)),
                Lines = lines,
                TextLayer = layer,
                Table = OcrTable.Build(lines),
                QrText = qrText,
                QrType = qrType,
                Engine = EngineLabel(engine),
                ElapsedMs = watch.ElapsedMilliseconds,
                Error = error,
            };
        }
    }

    private static (string Text, string Type) ReadQr(Bitmap bitmap)
    {
        var qr = QrCodeAlgorithms.Read(bitmap);
        return (qr.Text ?? "", qr.Text == null ? "" : qr.Type);
    }

    /// <summary>引擎参数 → 界面上的名字（与设置页、步骤下拉共用 <see cref="OcrEngines.Label"/>）。</summary>
    public static string EngineLabel(string? engine) => OcrEngines.Label(engine);

    /// <summary>
    /// 把成品位图转成 GDI+ 位图（OCR 与二维码两套底层都吃 <see cref="Bitmap"/>）。
    /// 直接把 WPF 像素按 BGRA32 拷进 GDI+ 位图，不再走 PNG 编解码。
    /// </summary>
    public static Bitmap ToBitmap(BitmapSource image, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        int width = image.PixelWidth;
        int height = image.PixelHeight;
        if (width <= 0 || height <= 0) throw new ArgumentException("图像尺寸无效。", nameof(image));

        int stride = checked(width * 4);
        var pixels = new byte[checked(stride * height)];
        BitmapSource source = image.Format == PixelFormats.Bgra32
            ? image
            : new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
        source.CopyPixels(pixels, stride, 0);
        token.ThrowIfCancellationRequested();

        var bitmap = new Bitmap(width, height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        try
        {
            BitmapData data = bitmap.LockBits(new Rectangle(0, 0, width, height),
                ImageLockMode.WriteOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            try
            {
                for (int y = 0; y < height; y++)
                {
                    if ((y & 63) == 0) token.ThrowIfCancellationRequested();
                    Marshal.Copy(pixels, y * stride, IntPtr.Add(data.Scan0, y * data.Stride), stride);
                }
            }
            finally
            {
                bitmap.UnlockBits(data);
            }

            token.ThrowIfCancellationRequested();
            return bitmap;
        }
        catch
        {
            bitmap.Dispose();
            throw;
        }
    }
}
