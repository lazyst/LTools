using System;
using System.IO;
using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LTools.Core.Actions;

namespace NotePreviewSmoke;

/// <summary>
/// 速记冒烟：编辑 ↔ 预览（Ctrl+P）切换时**滚动位置要跟着走**，不再跳回顶部。
/// </summary>
/// <remarks>
/// <para>
/// 两边只靠「行号」对齐：源码取 AvalonEdit 视口顶部那一行，预览取视口顶部那一块的 <c>Tag</c>
/// （渲染时每块都打了源码行号）。比例换算在标题 / 代码块 / 图片高度差很大的笔记里越切越偏，所以不按比例。
/// </para>
/// <para>
/// 滚动位置只能靠真布局量：所以这里开的是真的 <c>QuickNoteWindow</c>（真 AvalonEdit + 真 RichTextBox）。
/// 数据根是本冒烟自己的临时目录，跑完删掉。
/// </para>
/// </remarks>
internal static class Program
{
    private static int _pass, _fail;
    private static readonly Assembly Ltools = typeof(ActionProgram).Assembly;
    private const BindingFlags Any =
        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

    [STAThread]
    private static int Main()
    {
        Console.OutputEncoding = Encoding.UTF8;

        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/LTools;component/Themes/Modern.xaml", UriKind.Absolute),
        });

        int code = 1;
        app.Startup += (_, _) =>
        {
            try { code = Run(); }
            catch (Exception ex) { Console.Error.WriteLine(ex); code = 1; }
            app.Shutdown(code);
        };
        app.Run();

        Console.WriteLine();
        Console.WriteLine($"通过 {_pass} · 失败 {_fail}");
        return code;
    }

    private static int Run()
    {
        string root = Path.Combine(Path.GetTempPath(), "opencode", "note-preview-smoke");
        try { if (Directory.Exists(root)) Directory.Delete(root, true); } catch { }
        Directory.CreateDirectory(root);

        Window? window = null;
        try
        {
            window = OpenNoteWindow(root);
            Exercise(window);
        }
        finally
        {
            // 这是临时笔记：别让「未保存」确认弹窗挡住无人值守的冒烟（它真的会一直等人点）。
            DiscardPendingChanges(window);
            window?.Close();
            Pump(300);
            try { Directory.Delete(root, recursive: true); } catch { }
        }

        return _fail == 0 ? 0 : 1;
    }

    private static Window OpenNoteWindow(string root)
    {
        var repoType = Ltools.GetType("LTools.Features.NoteRepository")!;
        object repo = Activator.CreateInstance(repoType, Any, null, new object?[] { root }, null)!;

        var winType = Ltools.GetType("LTools.Views.QuickNoteWindow")!;
        var window = (Window)Activator.CreateInstance(winType, Any, null, new object?[] { repo }, null)!;
        window.Show();
        Pump(600);
        return window;
    }

    private static void Exercise(Window window)
    {
        var winType = window.GetType();
        var body = window.FindName("BodyBox") ?? throw new InvalidOperationException("找不到 BodyBox");
        var preview = (RichTextBox?)window.FindName("PreviewBox")
                      ?? throw new InvalidOperationException("找不到 PreviewBox");

        Console.WriteLine("-- 撑一篇要滚动的笔记");
        SetText(body, LongBody(60));
        Pump(300);

        // 编辑区滚到中间：这是「我正看到的地方」
        body.GetType().GetMethod("ScrollToLine")!.Invoke(body, new object[] { 90 });
        Pump(250);

        int editorTop = TopSourceLine(window);
        Check(editorTop > 20, $"编辑区确实滚下去了（顶部第 {editorTop} 行）");

        int caret = (int)body.GetType().GetProperty("CaretOffset")!.GetValue(body)!;

        Console.WriteLine("-- 编辑 → 预览");
        Invoke(window, "EnterPreview");
        Pump(400);

        Check(preview.VerticalOffset > 0, $"预览没回到顶部（offset {preview.VerticalOffset:F0}）");

        int previewLine = TopPreviewLine(window);
        Check(previewLine > 0, $"预览顶部那一块带源码行号（{previewLine}）");
        Check(previewLine <= editorTop && editorTop - previewLine <= 4,
            $"预览停在源码同一个位置（源码第 {editorTop} 行 / 预览块第 {previewLine} 行）");

        Shot(preview, "preview.png");

        Console.WriteLine("-- 预览里往下滚，再切回编辑");
        preview.ScrollToVerticalOffset(preview.VerticalOffset + 700);
        Pump(250);

        int scrolled = TopPreviewLine(window);
        Check(scrolled > previewLine, $"预览滚动了（{previewLine} → {scrolled}）");

        Invoke(window, "ExitPreview");
        Pump(300);

        int editorTop2 = TopSourceLine(window);
        Check(editorTop2 > editorTop, $"回到源码也跟着滚下去（{editorTop} → {editorTop2}）");
        Check(Math.Abs(editorTop2 - scrolled) <= 4,
            $"源码停在预览刚才那个位置（预览第 {scrolled} 行 / 源码顶部第 {editorTop2} 行）");
        Check((int)body.GetType().GetProperty("CaretOffset")!.GetValue(body)! == caret,
            "切回来没有搬走插入点（只是滚了视线）");

        Console.WriteLine("-- 再切回预览：还停在同一处");
        int before = TopSourceLine(window);
        Invoke(window, "EnterPreview");
        Pump(400);
        int again = TopPreviewLine(window);
        Check(Math.Abs(again - before) <= 4, $"再切回预览也对得上（{before} / {again}）");
        Invoke(window, "ExitPreview");
        Pump(250);

        Console.WriteLine("-- 在顶部来回切：不许莫名其妙滚下去");
        body.GetType().GetMethod("ScrollToHome")!.Invoke(body, null);
        Pump(200);
        Invoke(window, "EnterPreview");
        Pump(400);
        Check(preview.VerticalOffset < 1, $"从顶部切过去还在顶部（offset {preview.VerticalOffset:F0}）");
        Invoke(window, "ExitPreview");
        Pump(200);
        Check(TopSourceLine(window) <= 1, "从顶部切回来还在顶部");

        Console.WriteLine("-- 空笔记 ");
        SetText(body, "");
        Pump(200);
        Invoke(window, "EnterPreview");
        Pump(300);
        Check(preview.Visibility == Visibility.Visible, "空笔记也能进预览（显示「还没有内容」占位）");
        Check(preview.VerticalOffset < 1, "空笔记没有可滚的东西");
        Invoke(window, "ExitPreview");
        Pump(200);
    }

    // ============ 辅助 ============

    /// <summary>清掉「有未保存改动」标记：冒烟驱动窗口改过正文，直接关会弹确认框。</summary>
    private static void DiscardPendingChanges(Window? window) =>
        window?.GetType().GetField("_dirty", Any)?.SetValue(window, false);

    private static string LongBody(int blocks)
    {
        var sb = new StringBuilder();
        for (int i = 1; i <= blocks; i++)
        {
            sb.Append("## 小节 ").Append(i).Append('\n');
            sb.Append("正文第 ").Append(i).Append(" 段，用来把这篇笔记撑到需要滚动的高度。\n\n");
        }
        return sb.ToString();
    }

    private static void SetText(object body, string text) =>
        body.GetType().GetProperty("Text")!.SetValue(body, text);

    private static int TopSourceLine(Window window) =>
        (int)Invoke(window, "TopSourceLine")!;

    private static int TopPreviewLine(Window window) =>
        (int)Invoke(window, "TopPreviewLine")!;

    private static object? Invoke(Window window, string name) =>
        window.GetType().GetMethod(name, Any)!.Invoke(window, null);

    private static void Shot(FrameworkElement element, string fileName)
    {
        string path = Path.Combine(Path.GetTempPath(), "opencode", "note-preview-shots", fileName);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        element.UpdateLayout();
        if (element.ActualWidth < 10 || element.ActualHeight < 10) return;

        var bitmap = new RenderTargetBitmap(
            (int)element.ActualWidth, (int)element.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(element);
        using FileStream stream = File.Create(path);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        encoder.Save(stream);
        Console.WriteLine("    png: " + path);
    }

    private static void Check(bool ok, string what)
    {
        if (ok) { _pass++; Console.WriteLine("  ok   " + what); }
        else { _fail++; Console.WriteLine("  FAIL " + what); }
    }

    private static void Pump(int ms)
    {
        long end = Environment.TickCount64 + ms;
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(20), DispatcherPriority.Background,
            (_, _) =>
            {
                if (Environment.TickCount64 >= end) frame.Continue = false;
            }, Dispatcher.CurrentDispatcher);
        timer.Start();
        Dispatcher.PushFrame(frame);
        timer.Stop();
    }
}
