using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Printing;
using System.IO;
using LTools.Core.Actions;
using LTools.Features;

namespace LTools.Features.Units.Screen;

/// <summary>
/// 打印图片（<c>image.print</c>）：一张图一页，按纸张可用区域等比缩放。
/// </summary>
/// <remarks>
/// 不弹打印对话框：动作要能无人值守地跑。打印机留空 = 系统默认打印机；
/// 要选打印机就填名字（<c>printer</c>）。从提权进程打印用的是同一个用户配置，
/// 但驱动异常会在这一步直接报出来，不静默失败。
/// </remarks>
public sealed class ImagePrintUnit : IStepUnit
{
    public UnitSpec Spec { get; } = new()
    {
        Key = "image.print",
        Name = "打印图片",
        Category = "屏幕",
        Icon = "print",
        Description = "把一张或多张图片发给打印机（一张一页，等比缩放；不弹对话框）",
        Inputs = new[]
        {
            new InputSpec("images", "图片列表", ValueKind.list, InputEditor.multiline, Required: true,
                Description: "每行一个图片路径；也可以传列表变量"),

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
        },
        Outputs = new[]
        {
            new OutputSpec("ok", "已发送", ValueKind.@bool, Description: "打印任务是否已交给打印机"),
            new OutputSpec("pages", "页数", ValueKind.number, Description: "发送的页数（图片张数）"),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
    {
        var images = Paths(args.List("images"), ctx.ResourceRoot);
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
            using Image image = Image.FromStream(stream);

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

    private static List<string> Paths(IReadOnlyList<Value> values, string? resourceRoot)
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
}
