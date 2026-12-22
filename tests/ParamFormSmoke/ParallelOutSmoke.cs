using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LTools.Core.Actions;
using LTools.Features;
using LTools.Views;

namespace ParamFormSmoke;

/// <summary>
/// 并行分支输出（父变量 = 分支变量）编辑器冒烟：分支标记摘要、变量表自动登记父变量、
/// 改名同时改两端、引用计数按新方向统计。证据写到 %TEMP%\opencode\ocr-parity\parallel-out-b\。
/// </summary>
internal static partial class Program
{
    private const string ParallelOutEvidenceDirName = "parallel-out-b";

    private static void ParallelOutSection()
    {
        var program = new ActionProgram { Name = "并行输出冒烟" };
        Step parallel = Step.Of("flow.parallel").WithText("wait", "all");
        var login = new ParallelBranch { Name = "登录" };
        login.Steps.Add(Step.Of("flow.set").WithText("name", "token").WithText("value", "abc"));
        login.Out["savedToken"] = "token";
        parallel.Branches.Add(login);
        program.Steps.Add(parallel);

        var editor = new ActionEditorWindow("冒烟", new ActionDto { Name = "并行输出冒烟", Program = program });
        editor.Width = 1180;
        editor.Height = 760;
        editor.Show();
        editor.UpdateLayout();
        Call(editor, "ReloadRows", (object?)null, true);
        editor.UpdateLayout();

        var live = (ActionProgram?)Field(editor, "_program");
        Check(live != null, "编辑器步骤列表可用");
        if (live == null)
        {
            editor.Close();
            return;
        }

        Step liveParallel = live.Steps[0];
        ParallelBranch liveBranch = liveParallel.Branches[0];

        // --- 分支标记摘要：父变量 = 分支变量，不出现方向相反的箭头 ---
        StepRow? marker = RowsOf(editor).FirstOrDefault(r =>
            r.IsMarker && r.MarkerText.Contains("分支「登录」", StringComparison.Ordinal));
        Check(marker != null, "并行分支标记行存在");
        Check(marker?.MarkerText == "分支「登录」 · 输出 savedToken = token",
            $"分支标记摘要按父变量 = 分支变量（实际「{marker?.MarkerText}」）");
        Check(marker?.MarkerSegments.Any(s => s.Text == "savedToken = token") == true,
            "分支输出片段按父变量 = 分支变量显示");
        Check(marker != null && !marker.MarkerText.Contains("→", StringComparison.Ordinal)
              && !marker.MarkerText.Contains("->", StringComparison.Ordinal),
            "分支标记摘要不再出现箭头");

        // --- 变量表自动登记：分支 out 写出的是父变量（键），不是分支变量（值） ---
        Check(live.Variables.Any(v => v.Key == "savedToken"), "分支 out 的父变量自动登记进变量表");
        object? parentRow = FindVariableRow(editor, "savedToken");
        Check(parentRow != null, "变量表里有父变量 savedToken 一行");
        if (parentRow != null)
        {
            var origin = (TextBlock?)Field(parentRow, "OriginText");
            Check(origin?.Text.Contains("输出 token", StringComparison.Ordinal) == true,
                $"父变量来源写明来自分支输出 token（实际「{origin?.Text}」）");
            Check(origin?.ToolTip?.ToString()?.Contains("1 处写入", StringComparison.Ordinal) == true,
                $"父变量引用统计计 1 处写入（实际「{origin?.ToolTip}」）");
        }

        Check(live.Variables.Any(v => v.Key == "token"), "分支里 flow.set 写出的 token 也自动登记");
        object? sourceRow = FindVariableRow(editor, "token");
        Check(sourceRow != null, "变量表里有分支变量 token 一行");
        SaveParallelOutEvidence(editor, "01-branch-out-marker.png");

        // --- 改名：改父变量只改键，改分支变量只改值 ---
        var parentName = parentRow == null ? null : (TextBox?)Field(parentRow, "Name");
        if (parentName != null) parentName.Text = "resultToken";
        editor.UpdateLayout();
        Check(liveBranch.Out.Count == 1 && liveBranch.Out.TryGetValue("resultToken", out string? keptSource)
              && keptSource == "token",
            "父变量改名只改键：resultToken = token");

        var sourceName = sourceRow == null ? null : (TextBox?)Field(sourceRow, "Name");
        if (sourceName != null) sourceName.Text = "rawToken";
        editor.UpdateLayout();
        Check(liveBranch.Out.TryGetValue("resultToken", out string? renamedSource)
              && renamedSource == "rawToken",
            "分支变量改名只改值：resultToken = rawToken");
        Check(liveBranch.Steps[0].In.TryGetValue("name", out StepArg? setName)
              && setName.Literal.AsText() == "rawToken",
            "分支里的设置变量目标名一起改名");

        Call(editor, "ReloadRows", (object?)null, true);
        editor.UpdateLayout();
        marker = RowsOf(editor).FirstOrDefault(r =>
            r.IsMarker && r.MarkerText.Contains("分支「登录」", StringComparison.Ordinal));
        Check(marker?.MarkerText == "分支「登录」 · 输出 resultToken = rawToken",
            $"改名后分支标记摘要跟着变（实际「{marker?.MarkerText}」）");
        SaveParallelOutEvidence(editor, "02-branch-out-renamed.png");

        editor.GetType().GetField("_saved", Any)?.SetValue(editor, true);
        editor.Close();
    }

    private static object? FindVariableRow(ActionEditorWindow editor, string key)
    {
        if (Field(editor, "_variables") is not IEnumerable rows) return null;
        foreach (object? row in rows)
        {
            if (row == null) continue;
            if (Field(row, "Name") is TextBox box
                && string.Equals(box.Text.Trim(), key, StringComparison.OrdinalIgnoreCase))
                return row;
        }

        return null;
    }

    private static void SaveParallelOutEvidence(Window window, string name)
    {
        if (window.Content is not FrameworkElement content) return;
        content.UpdateLayout();
        double width = content.ActualWidth;
        double height = content.ActualHeight;
        if (width <= 0 || height <= 0) return;

        const double scale = 1.5;
        const double dpi = 96 * scale;
        int pixelWidth = (int)Math.Ceiling(width * scale);
        int pixelHeight = (int)Math.Ceiling(height * scale);
        var bitmap = new RenderTargetBitmap(pixelWidth, pixelHeight, dpi, dpi, PixelFormats.Pbgra32);
        bitmap.Render(content);

        string dir = Path.Combine(Path.GetTempPath(), "opencode", "ocr-parity", ParallelOutEvidenceDirName);
        Directory.CreateDirectory(dir);
        string file = Path.Combine(dir, name);
        using FileStream stream = File.Create(file);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        encoder.Save(stream);
        Console.WriteLine("    parallel-out-b evidence: " + file);
    }
}
