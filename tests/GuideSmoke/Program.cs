using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using LTools.Core.Actions;

namespace GuideSmoke;

/// <summary>
/// 操作指南冒烟：真抓一块屏幕、真画红圈、真跑录制器、真写一份指南、真渲染结果窗。
/// </summary>
/// <remarks>
/// <para>
/// 不装钩子：直接调 <c>GuideRecorder.ObserveMouse/ObserveKey</c>（和真钩子走同一条路），
/// 所以不会因为「HookDispatcher 没起」而跳过任何归类逻辑。
/// </para>
/// <para>
/// 抓的是真屏幕：请在一台有桌面的机器上跑。数据根是冒烟自己的 bin 目录，跑完整体清掉。
/// </para>
/// </remarks>
internal static class Program
{
    private static int _pass, _fail;
    private static readonly Assembly Ltools = typeof(ActionProgram).Assembly;
    private const BindingFlags Any =
        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

    // 与 Win32 同一套消息号
    private const int WmMouseMove = 0x0200;
    private const int WmLButtonDown = 0x0201;
    private const int WmLButtonUp = 0x0202;
    private const int WmMouseWheel = 0x020A;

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
        var window = new Window
        {
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = 180,
            Top = 160,
            Width = 700,
            Height = 460,
            Topmost = true,
            ShowInTaskbar = false,
            Title = "GuideSmoke 目标窗口",
            Background = System.Windows.Media.Brushes.White,
        };
        window.Show();
        window.Activate();
        Pump(400);

        RECT rect = WindowRect(window);
        Check(rect.Width > 300 && rect.Height > 200, $"测试窗口摆出来了（{rect.Width}×{rect.Height}）");

        string root = GuidesRoot();
        try
        {
            ShotSection(rect);
            string? recorded = RecordSection(rect, root, window.Title);
            DoubleClickSection(rect, root);
            string? dragged = DragSection(rect, root);
            WindowSection(recorded);
            LibrarySection(dragged == null ? null : Path.GetFileName(dragged));
            SettingsSection();
            PillSection();
            EmptySection(root);
        }
        finally
        {
            window.Close();
            Pump(200);
            try { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); } catch { }
        }

        return _fail == 0 ? 0 : 1;
    }

    // ============ 抓图 + 红圈 ============

    private static void ShotSection(RECT rect)
    {
        Console.WriteLine("-- 抓图与红圈");

        var shot = Ltools.GetType("LTools.Features.Guide.GuideShot")!;
        int x = rect.Left + 140;
        int y = rect.Top + 110;

        object? frame = Call(shot, "Capture", x, y, true);
        Check(frame != null, "抓到了一帧");
        if (frame == null) return;

        int left = (int)Prop(frame, "Left")!;
        int top = (int)Prop(frame, "Top")!;
        int width = ((Bitmap)Prop(frame, "Image")!).Width;
        Check(width > 200, $"抓的是一整块显示器（宽 {width}）");
        Check(x >= left && y >= top, "点击点落在这一块里");

        string png = Path.Combine(Path.GetTempPath(), "opencode", "guide-smoke", "shot.png");
        Directory.CreateDirectory(Path.GetDirectoryName(png)!);
        Call(shot, "Save", frame, png);
        Check(File.Exists(png), "png 落了盘");

        using var bmp = new Bitmap(png);
        int cx = x - left;
        int cy = y - top;
        Check(RedPixelsAround(bmp, cx, cy, 60) > 30, "红圈画在点击位置附近（60px 内有一圈红）");
        Check(RedPixelsAround(bmp, cx + 13, cy, 3) == 0, "圈里是空的（半径一半处没有红）");

        // 输入那一步用的是「打完字之后」那一帧，不画红圈（没有可点的目标）
        string plain = Path.Combine(Path.GetTempPath(), "opencode", "guide-smoke", "shot-plain.png");
        object? unmarked = Call(shot, "Capture", x, y, false);
        Check(unmarked != null, "不画圈也能抓");
        if (unmarked != null)
        {
            Call(shot, "Save", unmarked, plain);
            using var plainBmp = new Bitmap(plain);
            Check(RedPixelsAround(plainBmp, cx, cy, 60) == 0, "mark=false 时没有红圈");
        }

        Console.WriteLine("    png: " + png);

        // 同步抓一帧的真实开销（钩子里只做这一步，别让用户点一下等上几百毫秒）
        var watch = System.Diagnostics.Stopwatch.StartNew();
        for (int i = 0; i < 5; i++)
        {
            object? probe = Call(shot, "Capture", x + i, y, true);
            if (probe != null && Prop(probe, "Image") is Bitmap bitmap) bitmap.Dispose();
        }
        watch.Stop();
        Console.WriteLine($"    抓一帧平均 {watch.Elapsed.TotalMilliseconds / 5:F1} ms");
    }

    // ============ 录制：点击 → 打字 → 点击 ============

    private static string? RecordSection(RECT rect, string root, string expectedTitle)
    {
        Console.WriteLine("-- 录制三段操作");

        var before = GuideIds(root);
        var recorder = Ltools.GetType("LTools.Features.Guide.GuideRecorder")!;

        int x = rect.Left + 120;
        int y = rect.Top + 90;

        Call(recorder, "Start");
        Pump(120);

        // ① 点一下：按下 + 抬起同一点
        Call(recorder, "ObserveMouse", WmLButtonDown, x, y, 0);
        Call(recorder, "ObserveMouse", WmLButtonUp, x, y, 0);
        Pump(80);

        // ② 打两个字（同一次输入）
        Call(recorder, "ObserveKey", (ushort)0x41, true);
        Call(recorder, "ObserveKey", (ushort)0x41, false);
        Call(recorder, "ObserveKey", (ushort)0x42, true);
        Call(recorder, "ObserveKey", (ushort)0x42, false);
        Pump(80);

        // ③ 换个位置再点一下
        Call(recorder, "ObserveMouse", WmLButtonDown, x + 80, y + 50, 0);
        Call(recorder, "ObserveMouse", WmLButtonUp, x + 80, y + 50, 0);
        Pump(80);

        // ④ 点完把鼠标移开很远——不能把刚才那一下改判成拖动（用户报过）
        Call(recorder, "ObserveMouse", WmMouseMove, x + 400, y + 300, 0);
        Call(recorder, "ObserveMouse", WmMouseMove, x + 420, y + 320, 0);
        Pump(80);

        // ⑤ 往下滚两格（一格 -120，落在高 16 位）
        Call(recorder, "ObserveMouse", WmMouseWheel, x, y, unchecked((int)0xFF880000));
        Call(recorder, "ObserveMouse", WmMouseWheel, x, y, unchecked((int)0xFF880000));
        Pump(80);

        Call(recorder, "Stop");

        string? dir = WaitForGuide(root, before, 25000);
        Check(dir != null, "生成了一份指南");
        if (dir == null) return null;

        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "guide.json")));
        var steps = doc.RootElement.GetProperty("steps");
        Check(steps.GetArrayLength() == 4, $"四步（实际 {steps.GetArrayLength()}）");

        Check(Kind(steps, 0) == "click", "第一步是点击");
        Check(Kind(steps, 1) == "typing", "第二步是输入");
        Check(Kind(steps, 2) == "click", "第三步是点击（点完把鼠标移开也没被改判成拖动）");
        Check(Kind(steps, 3) == "wheel", "第四步是滚动");
        Check(steps[3].GetProperty("delta").GetInt32() == -2, "两格并成一步、方向记成向下（-2）");
        Check(steps[1].GetProperty("chars").GetInt32() == 2, "两个字都算在这一步里");

        Check(steps[0].GetProperty("x").GetInt32() == x, "第一步记下了点击坐标");
        Check(steps[0].GetProperty("window").GetProperty("title").GetString() == expectedTitle,
            "记下了当时的窗口标题");

        for (int i = 1; i <= 4; i++)
        {
            Check(File.Exists(Path.Combine(dir, "images", $"{i:000}.png")), $"第 {i} 步有截图");
        }

        string md = File.ReadAllText(Path.Combine(dir, "guide.md"));
        Check(md.Contains("## 步骤 1") && md.Contains("## 步骤 4"), "Markdown 有步骤标题");
        Check(md.Contains("![](images/001.png)"), "Markdown 引用了相对路径的图");
        Check(File.Exists(Path.Combine(dir, "guide.html")), "HTML 也生成了");

        return dir;
    }

    // ============ 双击合并 ============

    private static void DoubleClickSection(RECT rect, string root)
    {
        Console.WriteLine("-- 同点连按两次");

        var before = GuideIds(root);
        var recorder = Ltools.GetType("LTools.Features.Guide.GuideRecorder")!;

        int x = rect.Left + 220;
        int y = rect.Top + 160;

        Call(recorder, "Start");
        Pump(100);

        Call(recorder, "ObserveMouse", WmLButtonDown, x, y, 0);
        Call(recorder, "ObserveMouse", WmLButtonUp, x, y, 0);
        Call(recorder, "ObserveMouse", WmLButtonDown, x, y, 0);
        Call(recorder, "ObserveMouse", WmLButtonUp, x, y, 0);
        Pump(80);

        Call(recorder, "Stop");

        string? dir = WaitForGuide(root, before, 25000);
        Check(dir != null, "双击也生成了一份指南");
        if (dir == null) return;

        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "guide.json")));
        var steps = doc.RootElement.GetProperty("steps");
        Check(steps.GetArrayLength() == 1, $"连按两次还是一步（实际 {steps.GetArrayLength()}）");
        Check(Kind(steps, 0) == "doubleClick", "而且认成双击");
        Check(File.Exists(Path.Combine(dir, "images", "001.png")), "双击只留一张图（第一下的）");
    }

    // ============ 拖动：起点圈 + 到终点的箭头 ============

    private static string? DragSection(RECT rect, string root)
    {
        Console.WriteLine("-- 拖动");

        var before = GuideIds(root);
        var recorder = Ltools.GetType("LTools.Features.Guide.GuideRecorder")!;

        int x = rect.Left + 120;
        int y = rect.Top + 90;
        int toX = x + 220;
        int toY = y + 140;

        Call(recorder, "Start");
        Pump(100);

        // 按下 → 拖开（超过阈值才算拖动）→ 停在终点抬起
        Call(recorder, "ObserveMouse", WmLButtonDown, x, y, 0);
        Call(recorder, "ObserveMouse", WmMouseMove, x + 60, y + 40, 0);
        Call(recorder, "ObserveMouse", WmMouseMove, toX, toY, 0);
        Call(recorder, "ObserveMouse", WmLButtonUp, toX, toY, 0);
        Pump(80);

        Call(recorder, "Stop");

        string? dir = WaitForGuide(root, before, 25000);
        Check(dir != null, "拖动也生成了一份指南");
        if (dir == null) return null;

        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "guide.json")));
        var steps = doc.RootElement.GetProperty("steps");
        Check(steps.GetArrayLength() == 1, $"一整段拖动是一步（实际 {steps.GetArrayLength()}）");
        Check(Kind(steps, 0) == "drag", "认成拖动");
        Check(steps[0].GetProperty("toX").GetInt32() == toX
              && steps[0].GetProperty("toY").GetInt32() == toY, "记下了终点");

        // 图是「按下那一刻」的，但终点已经补进去了：起点一圈、中间一条到终点的红线
        string png = Path.Combine(dir, "images", "001.png");
        Check(File.Exists(png), "拖动也有截图");
        if (!File.Exists(png)) return null;

        var shot = Ltools.GetType("LTools.Features.Guide.GuideShot")!;
        object? probe = Call(shot, "Capture", x, y, false);
        if (probe == null) return dir;
        int left = (int)Prop(probe, "Left")!;
        int top = (int)Prop(probe, "Top")!;
        ((Bitmap)Prop(probe, "Image")!).Dispose();

        using var bmp = new Bitmap(png);
        int cx = x - left, cy = y - top;
        int midX = (cx + (toX - left)) / 2;
        int midY = (cy + (toY - top)) / 2;

        Check(RedPixelsAround(bmp, cx, cy, 60) > 30, "起点还是那一圈红");
        Check(RedPixelsAround(bmp, midX, midY, 10) > 3, "起点与终点中间连了线（线上有红）");
        Check(RedPixelsAround(bmp, midX + 21, midY - 34, 8) == 0, "线是线不是面（旁边是空的）");

        // 留一份给人眼看（冒烟结束时整个 guides/ 会被删掉）
        string keep = Path.Combine(Path.GetTempPath(), "opencode", "guide-smoke", "drag.png");
        Directory.CreateDirectory(Path.GetDirectoryName(keep)!);
        File.Copy(png, keep, overwrite: true);

        Console.WriteLine("    png: " + png);
        return dir;
    }

    // ============ 设置里的「操作指南」页 ============

    private static void LibrarySection(string? newestId)
    {
        Console.WriteLine("-- 设置里的操作指南页");

        var type = Ltools.GetType("LTools.Views.Controls.GuideLibraryView")!;
        var view = (System.Windows.Controls.UserControl)Activator.CreateInstance(type)!;

        var window = new Window
        {
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize,
            Width = 900,
            Height = 620,
            Left = 120,
            Top = 80,
            Content = view,
            Background = System.Windows.Media.Brushes.White,
        };
        window.Show();
        Pump(400);
        type.GetMethod("Reload", Any)!.Invoke(view, null);
        Pump(200);

        var list = view.FindName("GuideList") as System.Windows.Controls.ListBox;
        var count = view.FindName("CountText") as System.Windows.Controls.TextBlock;
        var empty = view.FindName("EmptyHint") as System.Windows.Controls.TextBlock;
        var record = view.FindName("RecordButton") as System.Windows.Controls.Button;

        Check(record != null, "有「● 录制操作指南」按钮");
        Check(list != null && list.Items.Count >= 2, $"列出了录过的指南（{list?.Items.Count ?? 0} 份）");
        Check(count?.Text.Contains("共") == true, $"写了份数（实际「{count?.Text}」）");
        Check(empty?.Visibility == Visibility.Collapsed, "有指南时不显示空态");

        if (list != null && list.Items.Count > 0)
        {
            object row = list.Items[0]!;
            string? title = Prop(row, "Title") as string;
            string? meta = Prop(row, "Meta") as string;
            Check(!string.IsNullOrWhiteSpace(title), $"第一行有名字（「{title}」）");
            Check(meta?.Contains("步") == true, $"第一行有摘要（「{meta}」）");
            Check((bool)Prop(row, "HasThumb")!, "第一行有封面缩略图");
            Check(newestId != null && (string?)Prop(row, "Id") == newestId, "最新录的那份排在最前面");
        }

        string png = Path.Combine(Path.GetTempPath(), "opencode", "guide-smoke", "library.png");
        Directory.CreateDirectory(Path.GetDirectoryName(png)!);
        view.UpdateLayout();
        var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(
            Math.Max(1, (int)view.ActualWidth), Math.Max(1, (int)view.ActualHeight),
            96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        bitmap.Render(view);
        using (FileStream stream = File.Create(png))
        {
            var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
            encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
            encoder.Save(stream);
        }
        Console.WriteLine("    png: " + png);

        window.Close();
        Pump(200);
    }

    // ============ 设置里的「操作指南」页：导航真的接上了 ============

    private static void SettingsSection()
    {
        Console.WriteLine("-- 设置窗口里的接线");

        var storeType = Ltools.GetType("LTools.Features.ConfigStore")!;
        var pathProp = storeType.GetProperty("ConfigPath")!;
        var pathSet = pathProp.GetSetMethod(true)!;
        string oldPath = (string)pathProp.GetValue(null)!;

        string root = Path.Combine(Path.GetTempPath(), "opencode", "guide-smoke", "settings");
        try { if (Directory.Exists(root)) Directory.Delete(root, true); } catch { }
        Directory.CreateDirectory(Path.Combine(root, "configs"));
        string configPath = Path.Combine(root, "LTools.json");

        pathSet.Invoke(null, new object?[] { configPath });

        Window? settings = null;
        try
        {
            var type = Ltools.GetType("LTools.Views.ConfigHelperWindow")!;
            settings = (Window)Activator.CreateInstance(type, configPath)!;
            settings.Show();
            Pump(600);
            Pump(300);

            type.GetMethod("ApplyNavPage", Any)!.Invoke(settings, new object?[] { "guides" });
            Pump(400);

            var navList = settings.FindName("NavList") as System.Windows.Controls.StackPanel;
            Check(navList?.Children.OfType<System.Windows.Controls.RadioButton>()
                      .Any(rb => Equals(rb.Tag, "guides")) == true, "左栏有一级项「操作指南」");

            var host = settings.FindName("Host_Guides") as System.Windows.Controls.ContentControl;
            Check(host is { Visibility: Visibility.Visible }, "「操作指南」页切出来、看得见");

            var page = host?.Content as FrameworkElement;
            Check(page?.GetType().Name == "GuideLibraryView",
                $"宿主里装的是操作指南页（{page?.GetType().Name ?? "空"}）");

            var list = page?.FindName("GuideList") as System.Windows.Controls.ListBox;
            Check(list != null && list.Items.Count >= 1, $"页里列出了录过的指南（{list?.Items.Count ?? 0} 份）");
        }
        finally
        {
            settings?.Close();
            Pump(300);
            pathSet.Invoke(null, new object?[] { oldPath });
            try { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); } catch { }
        }
    }

    // ============ 结果窗 ============

    private static void WindowSection(string? dir)
    {
        Console.WriteLine("-- 结果窗");

        Check(dir != null, "有录好的三步骤指南可以打开");
        if (dir == null) return;

        string id = Path.GetFileName(dir);
        var type = Ltools.GetType("LTools.Views.Guide.GuideWindow")!;
        var window = (Window)Activator.CreateInstance(type)!;
        bool loaded = (bool)type.GetMethod("Load", Any)!.Invoke(window, new object?[] { id })!;
        Check(loaded, "窗口读到了这份指南");

        window.Show();
        Pump(500);

        var list = window.FindName("StepList") as System.Windows.Controls.ItemsControl;
        var title = window.FindName("TitleBox") as System.Windows.Controls.TextBox;
        var meta = window.FindName("MetaText") as System.Windows.Controls.TextBlock;

        Check(list != null && list.Items.Count == 4, $"步骤卡片都画出来了（{list?.Items.Count ?? 0} 张）");
        Check(RowText(list!, 3) == "向下滚动 2 格", $"滚动那一步写着方向（实际「{RowText(list!, 3)}」）");
        Check(RowText(list!, 1) == "输入 2 个字符", "输入那一步写着字符数");
        Check(title != null && title.Text.Trim().Length > 0, "标题框里是这份指南的名字");
        Check(meta?.Text.Contains("共") == true, "摘要写了步数");

        Check(window.FindName("ExportBtn") is System.Windows.Controls.Button, "有「导出到…」");
        Check(window.FindName("CopyAiBtn") is System.Windows.Controls.Button, "有「复制给 AI」");
        Check(window.FindName("DeleteBtn") is System.Windows.Controls.Button, "有「删除这份指南」");
        Check((window.FindName("FooterHint") as System.Windows.Controls.TextBlock)?.Text.Contains("操作指南") == true,
            "底栏写着关掉后从「设置 → 操作指南」再打开");

        // 滚动：步骤列表向上只有「外壳那一层」滚动容器（自己再套一层会让滚轮被内层吃掉）
        int scrollAncestors = 0;
        for (var node = System.Windows.Media.VisualTreeHelper.GetParent(list!);
             node != null;
             node = System.Windows.Media.VisualTreeHelper.GetParent(node))
        {
            if (node is System.Windows.Controls.ScrollViewer) scrollAncestors++;
        }
        Check(scrollAncestors == 1, $"步骤列表只有一层滚动容器（实际 {scrollAncestors} 层）");

        var host = Ancestors(list!).OfType<System.Windows.Controls.ScrollViewer>().FirstOrDefault();
        Check(host != null && host.ScrollableHeight > 0,
            $"内容比窗口高，滚得动（可滚动高度 {host?.ScrollableHeight:F0}）");
        host?.ScrollToVerticalOffset(host.ScrollableHeight);
        Pump(150);
        Check(host == null || host.VerticalOffset > 0, "滚到底之后确实滚下去了");

        // 结果窗在宿主里开；冒烟里自带 Application，能正常显示
        string png = Path.Combine(Path.GetTempPath(), "opencode", "guide-smoke", "window.png");
        Directory.CreateDirectory(Path.GetDirectoryName(png)!);
        if (window.Content is FrameworkElement content)
        {
            window.UpdateLayout();
            var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(
                Math.Max(1, (int)content.ActualWidth), Math.Max(1, (int)content.ActualHeight),
                96, 96, System.Windows.Media.PixelFormats.Pbgra32);
            bitmap.Render(content);
            using FileStream stream = File.Create(png);
            var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
            encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
            encoder.Save(stream);
            Console.WriteLine("    png: " + png);
        }

        window.Close();
        Pump(200);
    }

    // ============ 录制浮条 ============

    private static void PillSection()
    {
        Console.WriteLine("-- 录制浮条");

        var type = Ltools.GetType("LTools.Views.GuidePill")!;
        Call(type, "ShowPill");
        Pump(400);

        var pill = Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.GetType() == type);
        Check(pill != null && pill.IsVisible, "浮条显示出来了");
        if (pill == null) return;

        RECT rect = WindowRect(pill);
        var contains = type.GetMethod("ContainsPoint", Any)!;
        Check((bool)contains.Invoke(null,
            new object?[] { rect.Left + rect.Width / 2, rect.Top + rect.Height / 2 })!,
            "浮条认得出「点在它自己身上」（钩子按这个跳过那一下）");
        Check(!(bool)contains.Invoke(null, new object?[] { rect.Left - 60, rect.Top - 60 })!,
            "浮条外面不算");

        string png = Path.Combine(Path.GetTempPath(), "opencode", "guide-smoke", "pill.png");
        if (pill.Content is FrameworkElement content)
        {
            pill.UpdateLayout();
            var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(
                Math.Max(1, (int)content.ActualWidth), Math.Max(1, (int)content.ActualHeight),
                96, 96, System.Windows.Media.PixelFormats.Pbgra32);
            bitmap.Render(content);
            using FileStream stream = File.Create(png);
            var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
            encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
            encoder.Save(stream);
            Console.WriteLine("    png: " + png);
        }

        Call(type, "HidePill");
        Pump(250);
        Check(!pill.IsVisible, "收起后浮条不可见");
    }

    // ============ 空录制不落盘 ============

    private static void EmptySection(string root)
    {
        Console.WriteLine("-- 什么都没做就结束");

        var before = GuideIds(root);
        var recorder = Ltools.GetType("LTools.Features.Guide.GuideRecorder")!;

        Call(recorder, "Start");
        Pump(100);
        Call(recorder, "Stop");

        // 目录先建后删（后台任务），等它清干净
        long end = Environment.TickCount64 + 6000;
        while (Environment.TickCount64 < end)
        {
            Pump(100);
            if (GuideIds(root).SetEquals(before)) break;
        }

        Check(GuideIds(root).SetEquals(before), "空录制不留下指南");

        bool leftover = false;
        if (Directory.Exists(root))
        {
            foreach (string dir in Directory.EnumerateDirectories(root))
            {
                if (before.Contains(Path.GetFileName(dir))) continue;
                if (File.Exists(Path.Combine(dir, "guide.json"))) leftover = true;
            }
        }
        Check(!leftover, "也没有半份 guide.json 留在磁盘上");
    }

    // ============ 辅助 ============

    private static string GuidesRoot() =>
        (string)Prop(null, "GuidesDir", Ltools.GetType("LTools.Core.AppPaths")!)!;

    private static HashSet<string> GuideIds(string root)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!Directory.Exists(root)) return set;
        foreach (string dir in Directory.EnumerateDirectories(root))
            set.Add(Path.GetFileName(dir));
        return set;
    }

    private static string? WaitForGuide(string root, HashSet<string> before, int timeoutMs)
    {
        long end = Environment.TickCount64 + timeoutMs;
        while (Environment.TickCount64 < end)
        {
            Pump(150);
            if (!Directory.Exists(root)) continue;

            foreach (string dir in Directory.EnumerateDirectories(root))
            {
                if (before.Contains(Path.GetFileName(dir))) continue;
                if (File.Exists(Path.Combine(dir, "guide.json"))) return dir;
            }
        }
        return null;
    }

    private static string Kind(JsonElement steps, int index) =>
        steps[index].GetProperty("kind").GetString() ?? "";

    private static int RedPixelsAround(Bitmap bmp, int cx, int cy, int radius)
    {
        int hits = 0;
        for (int y = Math.Max(0, cy - radius); y <= Math.Min(bmp.Height - 1, cy + radius); y++)
        {
            for (int x = Math.Max(0, cx - radius); x <= Math.Min(bmp.Width - 1, cx + radius); x++)
            {
                System.Drawing.Color c = bmp.GetPixel(x, y);
                if (c.R > 170 && c.G < 110 && c.B < 110) hits++;
            }
        }
        return hits;
    }

    private static object? Call(Type type, string name, params object?[] args) =>
        type.GetMethod(name, Any)?.Invoke(null, args);

    private static object? Call(object target, string name, params object?[] args) =>
        Call(target.GetType(), name, args);

    private static object? Prop(object? target, string name, Type? type = null) =>
        (type ?? target!.GetType()).GetProperty(name, Any)?.GetValue(target);

    private static IEnumerable<DependencyObject> Ancestors(DependencyObject node)
    {
        for (var parent = System.Windows.Media.VisualTreeHelper.GetParent(node);
             parent != null;
             parent = System.Windows.Media.VisualTreeHelper.GetParent(parent))
        {
            yield return parent;
        }
    }

    /// <summary>结果窗某一行标题旁边那句短说明（<c>GuideStepRow.KindText</c>）。</summary>
    private static string? RowText(System.Windows.Controls.ItemsControl list, int index)
    {
        if (index >= list.Items.Count) return null;
        object row = list.Items[index]!;
        return row.GetType().GetProperty("KindText", Any)?.GetValue(row) as string;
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

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left, Top, Right, Bottom;
        public readonly int Width => Right - Left;
        public readonly int Height => Bottom - Top;
    }

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);

    private static RECT WindowRect(Window window)
    {
        GetWindowRect(new WindowInteropHelper(window).Handle, out RECT rect);
        return rect;
    }
}
