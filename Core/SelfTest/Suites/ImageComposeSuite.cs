using System;
using System.Collections.Generic;
using System.IO;
using LTools.Core.Actions;
using OpenCvSharp;

namespace LTools.Core.SelfTest;

/// <summary>图片拼合（<c>image</c> 的 compose 操作）：不真打印，只验尺寸与输出文件。</summary>
internal static class ImageComposeSuite
{
    public static void Register(List<SelfTestCase> cases)
    {
        cases.Add(new SelfTestCase("image", "拼图：纵向 / 网格尺寸", ComposeVertical));
        cases.Add(new SelfTestCase("image", "裁剪：归一化矩形", CropNormalized));
    }

    private static void CropNormalized()
    {
        string dir = Path.Combine(Path.GetTempPath(), "ltools-crop-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);

        try
        {
            string source = Path.Combine(dir, "a.png");
            using (var mat = new Mat(20, 40, MatType.CV_8UC3, new Scalar(0, 0, 255))) Cv2.ImWrite(source, mat);

            string output = Path.Combine(dir, "out.png");
            var program = new ActionProgram { Id = "crop-test", Name = "裁剪测试" };
            program.Steps.Add(Step.Of("image")
                .WithText("operation", "cropRatio")
                .WithText("image", source)
                .WithText("crop", "0.5,0,0.5,1")
                .WithText("target", output)
                .Output("file", "file")
                .Output("width", "width")
                .Output("height", "height"));

            ActionRunResult result = new ActionEngine(StepRegistry.Default).Run(program);

            Check.True(result.Completed, "裁剪应成功：" + result.Error + " / " + result.Exception);
            Check.True(File.Exists(output), "输出文件应存在");
            Check.Equal(20d, result.Variables["width"].AsNumber(), "右半宽");
            Check.Equal(20d, result.Variables["height"].AsNumber(), "高度不变");
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { /* 测试临时目录 */ }
        }
    }

    private static void ComposeVertical()
    {
        string dir = Path.Combine(Path.GetTempPath(), "ltools-compose-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);

        try
        {
            string a = Path.Combine(dir, "a.png");
            string b = Path.Combine(dir, "b.png");
            using (var first = new Mat(20, 30, MatType.CV_8UC3, new Scalar(0, 0, 255))) Cv2.ImWrite(a, first);
            using (var second = new Mat(40, 10, MatType.CV_8UC3, new Scalar(255, 0, 0))) Cv2.ImWrite(b, second);

            string output = Path.Combine(dir, "out.png");
            var program = new ActionProgram { Id = "compose-test", Name = "拼图测试" };
            program.Steps.Add(Step.Of("image")
                .WithText("operation", "compose")
                .With("images", StepArg.FromValue(Value.FromList(new[]
                {
                    Value.FromText(a), Value.FromText(b),
                })))
                .WithText("layout", "vertical")
                .WithText("gap", "0")
                .WithText("target", output)
                .Output("file", "file")
                .Output("width", "width")
                .Output("height", "height"));

            ActionRunResult result = new ActionEngine(StepRegistry.Default).Run(program);

            Check.True(result.Completed, "拼图应成功：" + result.Error + " / " + result.Exception);
            Check.True(File.Exists(output), "输出文件应存在");
            Check.Equal(30d, result.Variables["width"].AsNumber(), "纵向拼图宽度取最大宽");
            Check.Equal(60d, result.Variables["height"].AsNumber(), "纵向拼图高度求和");
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { /* 测试临时目录 */ }
        }
    }
}
