using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace TrashSmoke;

/// <summary>
/// 回收站冒烟：真设置页 + 真列表 + 执行器侧恢复 / 删除 / 清空。
/// </summary>
/// <remarks>
/// <para>
/// 直接从 bin\Debug 引用 LTools.dll，用反射碰 internal 的 <c>TrashStore</c> / <c>TrashHost</c>。
/// 临时数据根在 <c>%TEMP%\opencode\trash-smoke\</c> 下，跑完清掉。
/// </para>
/// <para>
/// 链路不在这里起：设置页在「主程序没连上」时只让看和打开目录，这一条正好要验；
/// 恢复 / 删除 / 清空直接调 <c>TrashHost.Handle</c>（和链路处理器同一份实现）。
/// </para>
/// </remarks>
internal static class Program
{
    private const BindingFlags Any =
        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

    private static readonly Assembly Ltools = typeof(LTools.Views.ConfigHelperWindow).Assembly;

    private static readonly string Out = Path.Combine(Path.GetTempPath(), "opencode", "trash-smoke");

    private const string Batch1 = "20261210-013859";
    private const string Batch2 = "20261210-020000";

    private const string ActionId = "01j0trashsmokeaction000";
    private const string Action2Id = "01j0trashsmokeaction001";
    private const string ShellId = "01j0trashsmokeshell000";
    private const string GuideId = "01j0trashsmokeguide0000";

    private static int _pass, _fail;

    [STAThread]
    private static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;

        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/LTools;component/Themes/Modern.xaml", UriKind.Absolute),
        });

        try
        {
            string root = Path.Combine(Out, "data");
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
            Directory.CreateDirectory(root);

            string pageRoot = Path.Combine(root, "page");
            BuildFixture(pageRoot);
            PageSection(pageRoot);

            string hostRoot = Path.Combine(root, "host");
            BuildFixture(hostRoot);
            HostSection(hostRoot);
        }
        catch (Exception ex)
        {
            Check(false, "没有抛未处理异常", ex.ToString());
        }

        Console.WriteLine();
        Console.WriteLine($"通过 {_pass} · 失败 {_fail}");
        return _fail == 0 ? 0 : 1;
    }

    // ============ 设置页 ============

    private static void PageSection(string root)
    {
        Console.WriteLine("-- 设置 → 回收站（真窗口 / 真列表）");

        string anchor = Path.Combine(root, "LTools.json");
        PointConfigStoreAt(anchor);

        var window = new LTools.Views.ConfigHelperWindow(anchor);
        window.Show();
        Pump(300);
        Pump(200);

        try
        {
            var applyNav = typeof(LTools.Views.ConfigHelperWindow).GetMethod("ApplyNavPage", Any)!;
            applyNav.Invoke(window, new object[] { "trash" });
            Pump(400);
            Pump(200);

            var navList = (StackPanel)window.FindName("NavList")!;
            var navTrash = navList.Children.OfType<RadioButton>()
                .FirstOrDefault(rb => Equals(rb.Tag, "trash"));
            Check(navTrash != null, "左栏有「回收站」一级项");
            Check(navTrash?.Content?.ToString() == "回收站", "导航文字是「回收站」");

            var host = (ContentControl)window.FindName("Host_Trash")!;
            Check(host.Visibility == Visibility.Visible, "切到「回收站」后 Host_Trash 可见");
            Check(host.Content is LTools.Views.Controls.TrashView, "Host_Trash 里挂的是 TrashView");

            var view = (FrameworkElement)host.Content!;
            var trashSearchBox = (TextBox)view.FindName("SearchBox")!;
            Check(Math.Abs(trashSearchBox.Padding.Right - 8) < 0.01,
                $"回收站搜索框不再额外预留 26px 右内边距（实际 {trashSearchBox.Padding.Right}）");
            var list = (ListBox)view.FindName("TrashList")!;
            var countText = (TextBlock)view.FindName("CountText")!;
            var emptyHint = (TextBlock)view.FindName("EmptyHint")!;
            var offline = (TextBlock)view.FindName("OfflineText")!;
            var emptyButton = (Button)view.FindName("EmptyButton")!;

            Check(list.Items.Count == 6, $"列表 6 行（实际 {list.Items.Count}）");
            Check(countText.Text.Contains("共 6 项"), "汇总写清总项数：" + countText.Text);
            Check(emptyHint.Visibility == Visibility.Collapsed, "有内容时不出「回收站是空的」");
            Check(offline.Visibility == Visibility.Visible, "主程序没连上时显示离线提示");
            Check(!emptyButton.IsEnabled, "主程序没连上时「清空回收站」禁用");

            var rows = list.Items.Cast<object>().ToList();
            Check(RowTitle(rows[0]) == "第二个动作", "新批次的动作排在最前：" + RowTitle(rows[0]));
            Check(RowKind(rows[0]) == "动作" && RowKey(rows[0]) == "action", "第 1 行是动作");
            Check(RowTitle(rows[1]) == "被删的截图", "同批次的动作：" + RowTitle(rows[1]));
            Check(RowKind(rows[2]) == "操作指南" && RowKey(rows[2]) == "guide", "第 3 行是操作指南");
            Check(RowKind(rows[3]) == "孤儿图" && RowKey(rows[3]) == "orphan", "第 4 行是孤儿图");
            Check(RowKind(rows[4]) == "空壳" && RowKey(rows[4]) == "shell", "第 5 行是空壳");
            Check(RowKind(rows[5]) == "速记图片" && RowKey(rows[5]) == "note", "第 6 行是速记图片（聚合）");

            Check(RowRestoreVisible(rows[0]) && RowRestoreVisible(rows[1]) && RowRestoreVisible(rows[2]),
                "动作 / 操作指南有「恢复」");
            Check(!RowRestoreVisible(rows[3]) && !RowRestoreVisible(rows[4]) && !RowRestoreVisible(rows[5]),
                "孤儿图 / 空壳 / 速记图片没有「恢复」");
            Check(rows.All(r => !RowCanOperate(r)), "离线时行内操作全部禁用");
            Check(RowMeta(rows[0]).Contains("删除于") && RowMeta(rows[0]).Contains("剩 "),
                "行里写清删除时间与剩余天数：" + RowMeta(rows[0]));
            Check(RowSize(rows[5]).Contains("2 个文件"), "聚合行写清文件数：" + RowSize(rows[5]));

            // 分类胶囊：计数 + 选中态 + 真的收窄列表
            var chips = (ItemsControl)view.FindName("KindChips")!;
            var chipButtons = chips.Items.Cast<Button>().ToList();
            Check(chipButtons.Count == 7, $"分类胶囊 7 颗（实际 {chipButtons.Count}）");
            Check(chipButtons.Any(c => (c.Content as string) == "全部 6"), "「全部」带计数 6");
            var actionChip = chipButtons.First(c => Equals(c.CommandParameter, "action"));
            Check((actionChip.Content as string) == "动作 2", "「动作」带计数 2：" + actionChip.Content);
            var guideChip = chipButtons.First(c => Equals(c.CommandParameter, "guide"));
            var allChip = chipButtons.First(c => Equals(c.CommandParameter, "all"));

            actionChip.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(list.Items.Count == 2, $"点「动作」后只剩 2 行（实际 {list.Items.Count}）");
            Check(actionChip.Tag as string == "Selected", "点中的胶囊是选中态");
            Check(countText.Text.Contains("显示 2 / 6"), "汇总改成「显示 2 / 6」：" + countText.Text);

            // 搜索：真输入框（TextChanged + 150ms 防抖）
            var search = (TextBox)view.FindName("SearchBox")!;
            search.Text = "第二个";
            Pump(300);
            Check(list.Items.Count == 1, $"搜索「第二个」后 1 行（实际 {list.Items.Count}）");
            Check(RowTitle(list.Items[0]!) == "第二个动作", "搜到的是那个动作");

            guideChip.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(list.Items.Count == 0, "「动作」+「第二个」与「操作指南」分类没有交集");
            Check(emptyHint.Visibility == Visibility.Visible && emptyHint.Text.Contains("没有匹配"),
                "没有匹配时给「换个分类 / 清空搜索」的提示");

            search.Text = "";
            Pump(300);
            Check(list.Items.Count == 1 && RowTitle(list.Items[0]!) == "录的操作指南",
                "清空搜索后回到「操作指南 1」");

            allChip.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(list.Items.Count == 6, $"点回「全部」恢复 6 行（实际 {list.Items.Count}）");
            Check(countText.Text.Contains("共 6 项"), "汇总回到总项数：" + countText.Text);

            // 设置搜索：这一页的按钮能被索引到，搜「清空」能落到回收站。
            typeof(LTools.Views.ConfigHelperWindow).GetMethod("EnsureSearchIndex", Any)!.Invoke(window, null);
            var searchEntries = (System.Collections.IEnumerable)typeof(LTools.Views.ConfigHelperWindow)
                .GetField("_searchEntries", Any)!.GetValue(window)!;
            bool indexed = false;
            foreach (object entry in searchEntries)
            {
                Type type = entry.GetType();
                if (Equals(type.GetProperty("Tag")!.GetValue(entry), "trash")
                    && (string?)type.GetProperty("Label")!.GetValue(entry) == "清空回收站")
                {
                    indexed = true;
                    break;
                }
            }
            Check(indexed, "设置搜索索引里有「回收站 / 清空回收站」");

            Render(window, Path.Combine(Out, "page.png"));
            Check(File.Exists(Path.Combine(Out, "page.png")), "渲染一张设置页截图（page.png）");
        }
        finally
        {
            window.Close();
            Pump(200);
        }
    }

    // ============ 执行器侧 ============

    private static void HostSection(string root)
    {
        Console.WriteLine("-- 执行器：trash.restore / delete / empty");

        string anchor = Path.Combine(root, "LTools.json");
        PointConfigStoreAt(anchor);
        Ltools.GetType("LTools.Core.Storage.ActionStore", true)!
            .GetProperty("Anchor", Any)!.SetValue(null, anchor);

        var linkType = Ltools.GetType("LTools.Core.Link.LinkMessage", true)!;
        var replyType = Ltools.GetType("LTools.Core.Link.TrashReply", true)!;
        var requestType = Ltools.GetType("LTools.Core.Link.TrashEntryRequest", true)!;
        var trashHost = Ltools.GetType("LTools.Core.Link.TrashHost", true)!;

        object Request(string method, object? payload)
        {
            object request = linkType.GetMethod("Request", Any)!
                .Invoke(null, new object?[] { 1, method, payload })!;
            return trashHost.GetMethod("Handle", Any, null, new[] { linkType }, null)!
                .Invoke(null, new[] { request })!;
        }

        bool ReplyOk(object reply, out string? error, out int count)
        {
            object? payload = linkType.GetMethods(Any)
                .First(m => m.Name == "Read" && m.IsGenericMethodDefinition)
                .MakeGenericMethod(replyType)
                .Invoke(reply, null);
            error = (string?)replyType.GetProperty("Error")!.GetValue(payload);
            count = (int)replyType.GetProperty("Count")!.GetValue(payload)!;
            return (bool)replyType.GetProperty("Ok")!.GetValue(payload)!;
        }

        object Entry(string batch, string relative) =>
            Activator.CreateInstance(requestType, batch, relative)!;

        object reply = Request("trash.restore", Entry(Batch1, ActionId));
        Check(ReplyOk(reply, out string? error, out _), "恢复动作：" + (error ?? "成功"));
        Check(File.Exists(Path.Combine(root, "actions", ActionId, "action.json")), "动作目录回到 actions/<id>/");

        Type? registry = Ltools.GetType("LTools.Features.ActionRegistry", true);
        object? loaded = registry?.GetMethod("FindById", Any)!.Invoke(null, new object[] { ActionId });
        Check(loaded != null, "恢复后执行器的内存动作清单已经重读（FindById 找得到）");
        Check(loaded?.GetType().GetProperty("Name")?.GetValue(loaded)?.ToString() == "被删的截图",
            "重读出来的是刚恢复的那个动作（下一次 saveAll 不会再把它搬回 trash）");

        reply = Request("trash.restore", Entry(Batch1, ActionId));
        Check(!ReplyOk(reply, out error, out _), "同一项再恢复一次：报「已经不在了」");
        Check((error ?? "").Contains("不在了"), "错误说明：" + error);

        reply = Request("trash.restore", Entry(Batch1, ShellId));
        Check(!ReplyOk(reply, out error, out _), "空壳不能恢复");
        Check((error ?? "").Contains("不能恢复"), "错误说明：" + error);

        reply = Request("trash.restore", Entry("..", ActionId));
        Check(!ReplyOk(reply, out error, out _), "批次名 .. 被拒绝");
        Check((error ?? "").Contains("不合法"), "错误说明：" + error);

        reply = Request("trash.delete", Entry(Batch1, "note-images"));
        Check(ReplyOk(reply, out error, out _), "彻底删除速记图片聚合行：" + (error ?? "成功"));
        Check(!Directory.Exists(Path.Combine(root, "trash", Batch1, "note-images")), "聚合目录没了");

        reply = Request("trash.restore", Entry(Batch1, "guides/" + GuideId));
        Check(ReplyOk(reply, out error, out _), "恢复操作指南：" + (error ?? "成功"));
        Check(File.Exists(Path.Combine(root, "guides", GuideId, "guide.json")), "指南目录回到 guides/<id>/");

        reply = Request("trash.empty", null);
        Check(ReplyOk(reply, out error, out int batches), "清空回收站：" + (error ?? "成功"));
        Check(batches == 2, $"清掉剩下的 2 个批次（实际 {batches}）");
        Check(Directory.Exists(Path.Combine(root, "trash")), "trash 根目录保留");
        Check(Directory.GetFileSystemEntries(Path.Combine(root, "trash")).Length == 0, "回收站空了");
    }

    // ============ 夹具 ============

    private static void BuildFixture(string root)
    {
        Directory.CreateDirectory(Path.Combine(root, "configs"));
        Directory.CreateDirectory(Path.Combine(root, "actions"));
        Directory.CreateDirectory(Path.Combine(root, "guides"));

        string batch = Path.Combine(root, "trash", Batch1);

        string action = Path.Combine(batch, ActionId);
        WriteFile(Path.Combine(action, "action.json"),
            $"{{\"Id\":\"{ActionId}\",\"Name\":\"被删的截图\",\"Icon\":\"app\"}}");
        WriteFile(Path.Combine(action, "files", "a.png"), new string('a', 300));

        WriteFile(Path.Combine(batch, ShellId, "files", "b.png"), new string('c', 50));

        WriteFile(Path.Combine(batch, "guides", GuideId, "guide.json"),
            $"{{\"id\":\"{GuideId}\",\"title\":\"录的操作指南\"}}");
        WriteFile(Path.Combine(batch, "guides", GuideId, "images", "001.png"), new string('d', 70));

        WriteFile(Path.Combine(batch, "orphans", ActionId, "old.png"), new string('e', 30));
        WriteFile(Path.Combine(batch, "note-images", "d.png"), new string('g', 10));
        WriteFile(Path.Combine(batch, "note-images", "e.png"), new string('h', 15));

        WriteFile(Path.Combine(root, "trash", Batch2, Action2Id, "action.json"),
            $"{{\"Id\":\"{Action2Id}\",\"Name\":\"第二个动作\"}}");
    }

    private static void WriteFile(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    // ============ 反射小工具 ============

    private static void PointConfigStoreAt(string anchor)
    {
        Type type = Ltools.GetType("LTools.Features.ConfigStore", true)!;
        type.GetProperty("ConfigPath", Any)!.GetSetMethod(true)!.Invoke(null, new object[] { anchor });
    }

    private static string RowTitle(object row) => (string)Row(row, "Title");
    private static string RowKind(object row) => (string)Row(row, "KindText");
    private static string RowKey(object row) => (string)Row(row, "KindKey");
    private static string RowMeta(object row) => (string)Row(row, "Meta");
    private static string RowSize(object row) => (string)Row(row, "SizeText");
    private static bool RowCanOperate(object row) => (bool)Row(row, "CanOperate");
    private static bool RowRestoreVisible(object row) =>
        (Visibility)Row(row, "RestoreVisibility") == Visibility.Visible;

    private static object Row(object row, string property) =>
        row.GetType().GetProperty(property, Any)!.GetValue(row)!;

    private static void Render(Window window, string path)
    {
        window.UpdateLayout();
        var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(
            (int)window.ActualWidth, (int)window.ActualHeight, 96, 96,
            System.Windows.Media.PixelFormats.Pbgra32);
        bitmap.Render(window);

        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using FileStream stream = File.Create(path);
        encoder.Save(stream);
        Console.WriteLine("写出 " + path);
    }

    // ============ 输出 ============

    private static void Check(bool ok, string what, string? detail = null)
    {
        if (ok) _pass++;
        else _fail++;
        Console.WriteLine((ok ? "ok   " : "FAIL ") + what + (ok || detail == null ? "" : "：" + detail));
    }

    private static void Pump(int ms)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(ms), DispatcherPriority.Background,
            (_, _) => frame.Continue = false, Dispatcher.CurrentDispatcher);
        timer.Start();
        Dispatcher.PushFrame(frame);
        timer.Stop();
    }
}
