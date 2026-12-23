using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using LTools.Views.CapturePro;

namespace CaptureOverlaySmoke;

/// <summary>
/// 完成动作布局（P9-d4，照上游 <c>screenshot_toolbar/action_tools_layout</c>）：
/// 默认顺序 / 分组线、设置页编辑器改顺序与显隐、落盘往返、新覆盖层立刻照新布局排、
/// 图片编辑窗按可用集过滤、恢复默认。
/// </summary>
internal static partial class Program
{
    private static void ActionLayoutSection(BitmapSource shot)
    {
        const BindingFlags Stat = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        const BindingFlags Inst = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        var asm = typeof(CaptureOverlayWindow).Assembly;
        var configStoreType = asm.GetType("LTools.Features.ConfigStore")!;
        var storeType = asm.GetType("LTools.Features.CapturePro.CaptureActionLayoutStore")!;
        var layoutType = asm.GetType("LTools.Features.CapturePro.CaptureActionLayout")!;
        var windowType = asm.GetType("LTools.Views.CapturePro.CaptureActionLayoutWindow")!;
        var toolbarType = asm.GetType("LTools.Views.CapturePro.CaptureToolbar")!;
        var styleStoreType = asm.GetType("LTools.Features.CapturePro.CaptureStyleStore")!;
        var toolType = asm.GetType("LTools.Features.CapturePro.CaptureTool")!;
        var modeType = toolbarType.GetNestedType("ToolbarMode", BindingFlags.Public | BindingFlags.NonPublic)!;

        object CurrentLayout() => storeType.GetProperty("Current", Stat)!.GetValue(null)!;

        var configPathProp = configStoreType.GetProperty("ConfigPath")!;
        var configPathSet = configPathProp.GetSetMethod(true)!;
        string oldConfigPath = (string)configPathProp.GetValue(null)!;

        string configRoot = Path.Combine(_outDir, "actionlayout-config");
        if (Directory.Exists(configRoot)) Directory.Delete(configRoot, true);
        Directory.CreateDirectory(Path.Combine(configRoot, "configs"));
        string configPath = Path.Combine(configRoot, "LTools.json");
        string uiFile = Path.Combine(configRoot, "configs", "ui.json");

        configPathSet.Invoke(null, new object[] { configPath });
        storeType.GetMethod("Forget", Stat)!.Invoke(null, null);

        var overlays = new List<Window>();
        Window? editor = null;
        try
        {
            IReadOnlyList<string> OrderOf(object toolbar) =>
                ((System.Collections.IEnumerable)toolbarType.GetProperty("ActionOrder", Inst)!
                    .GetValue(toolbar)!)
                .Cast<object>().Select(o => o.ToString()!).ToList();

            object ToolbarOf(Window w) => Field(w, "Toolbar")!;

            // 分隔线按资源实例认（工具条的竖线与「选择」那一条是同一个 Style）；
            // 只数**最后一个工具格之后**的那些，才是「完成动作」的分组线。
            int GroupLines(Window w)
            {
                var toolbar = (FrameworkElement)ToolbarOf(w);
                var style = (Style)toolbar.FindResource("SeparatorBar");
                var row = ToolRow(w)!;
                int lastCell = row.Children.OfType<RadioButton>()
                    .Select(c => row.Children.IndexOf(c)).DefaultIfEmpty(-1).Max();

                int count = 0;
                for (int i = lastCell + 1; i < row.Children.Count; i++)
                    if (row.Children[i] is Border b && ReferenceEquals(b.Style, style)) count++;
                return count;
            }

            Window OpenOverlay()
            {
                var w = NewOverlay(shot, new System.Drawing.Rectangle(0, 0, shot.PixelWidth, shot.PixelHeight));
                overlays.Add(w);
                w.Show();
                Pump(w);
                return w;
            }

            Window OpenEditor()
            {
                var w = (Window)Activator.CreateInstance(windowType, Inst, null, Array.Empty<object>(), null)!;
                w.Show();
                Pump(w);
                return w;
            }

            StackPanel RowHost(Window w) => (StackPanel)w.FindName("RowHost")!;
            List<Border> Rows(Window w) => RowHost(w).Children.OfType<Border>().ToList();
            CheckBox VisibleBox(Border row) => ((Grid)row.Child).Children.OfType<CheckBox>().First();
            CheckBox GroupBox(Border row) => ((Grid)row.Child).Children.OfType<CheckBox>().Skip(1).First();
            List<Button> RowButtons(Border row) => ((Grid)row.Child).Children.OfType<Button>().ToList();

            var defaultOrder = new[]
            {
                "Record", "Live", "Pin",
                "Html", "Markdown", "Latex", "Barcode", "Document", "Table", "Recognize",
                "Translate", "Scroll",
                "Print", "QuickSave", "SaveAs", "More", "Cancel", "Copy",
            };

            // ============ ① 默认布局：录屏 → 贴图 / 实时 → 识别 → 识别并翻译 → 长截图 → … ============
            var first = OpenOverlay();
            var order = OrderOf(ToolbarOf(first));
            Check(order.SequenceEqual(defaultOrder),
                "默认顺序：录屏 │ 贴图 / 实时 │ 识别（文字 / 表格 / 文档 / 二维码 / Markdown / HTML）│ 识别并翻译 │ 长截图 │ 打印 / 快速保存 / 另存为 │ 更多 ｜ 取消 │ 复制："
                + string.Join(",", order));

            // 1 条（工具格与撤销 / 重做之间）+ 1 条（撤销 / 重做与完成动作之间）+ 1 条（布局里取消前面那条）
            Check(GroupLines(first) == 3, $"默认只有布局那一条竖线（共 3 条，实际 {GroupLines(first)}）");

            // 一叠动作 = 只露一个按钮 + 悬停弹出二级工具条（照上游 stackPresentation）
            var firstToolbar = ToolbarOf(first);
            var stacks = ((System.Collections.IEnumerable)Field(firstToolbar, "_actionPopups")!)
                .Cast<System.Windows.Controls.Primitives.Popup>().ToList();
            Check(stacks.Count == 3, $"默认有 3 叠（识别、贴图 / 实时、打印 / 快速保存 / 另存为），实际 {stacks.Count}");

            System.Windows.Controls.StackPanel StackRow(System.Windows.Controls.Primitives.Popup popup) =>
                (System.Windows.Controls.StackPanel)((Border)popup.Child).Child;

            var pinStack = stacks.First(p => StackRow(p).Children.OfType<Button>()
                .Any(b => (b.ToolTip?.ToString() ?? "").Contains("实时")));
            Check(!pinStack.IsOpen, "二级工具条默认收起");
            Check(StackRow(pinStack).Children.Count == 2, "贴图那一叠含入口一共两个（贴图到屏幕 / 实时贴图）");

            // 识别那一叠：入口 = 文本识别（点它就是文本识别），弹层按 position 倒排、入口在最左
            var recognizeStack = stacks.First(p => StackRow(p).Children.OfType<Button>()
                .Any(b => (b.ToolTip?.ToString() ?? "").Contains("文本识别")));
            var recognizeRow = StackRow(recognizeStack);
            Check(recognizeRow.Children.Count == 7,
                $"识别那一叠含入口一共七个（文本 / 表格 / 文档 / 二维码 / LaTeX / Markdown / HTML），实际 {recognizeRow.Children.Count}");
            var popupButtons = recognizeRow.Children.OfType<Button>().ToList();
            Check((popupButtons[0].ToolTip?.ToString() ?? "").Contains("文本识别"),
                "弹层最左边是入口「文本识别」（照上游 popoverItemIds）");
            Check((recognizeStack.PlacementTarget as Button)?.ToolTip?.ToString().Contains("文本识别") == true,
                "工具条上露出来的按钮就是「文本识别」");
            Check(popupButtons.Select(b => b.ToolTip?.ToString() ?? "").Any(t => t.Contains("表格识别"))
                  && popupButtons.Any(b => (b.ToolTip?.ToString() ?? "").Contains("LaTeX")),
                "弹层里有表格识别与 LaTeX 公式识别");

            ((FrameworkElement)pinStack.PlacementTarget!).RaiseEvent(new System.Windows.Input.MouseEventArgs(
                System.Windows.Input.Mouse.PrimaryDevice, 0)
            { RoutedEvent = UIElement.MouseEnterEvent });
            Pump(first);
            Check(pinStack.IsOpen, "鼠标停在一叠动作上就弹出二级工具条");
            Pump(first);   // 让弹层把窗口建出来，PointToScreen 才有 PresentationSource

            // 位置：与一级图标**水平居中**、整体在它上方并留出间距（用户报过「歪了、贴太近」）。
            // 直接调自定义摆位回调（弹层窗口还没建出来时 PointToScreen 拿不到 PresentationSource）
            var placements = pinStack.CustomPopupPlacementCallback!(
                new Size(120, 40), new Size(28, 28), new Point(0, 0));
            Check(placements.Length == 2, "给出上 / 下两个候选位置（贴边时自动翻）");
            Check(Math.Abs(placements[0].Point.X - (28 - 120) / 2.0) < 0.01,
                $"二级工具条与一级图标居中对齐（x={placements[0].Point.X:0.#}）");
            Check(placements[0].Point.Y <= -40, $"首选在一级图标上方并留出间距（y={placements[0].Point.Y:0.#}）");
            Check(placements[1].Point.Y >= 28 + 4, $"备选在下方并留出间距（y={placements[1].Point.Y:0.#}）");
            pinStack.IsOpen = false;

            // ============ ② 编辑器：行 = 目录默认顺序，第一行不能「另起一组」 ============
            editor = OpenEditor();
            var rows = Rows(editor);
            Check(rows.Count == 18, $"编辑器列出 18 个动作（实际 {rows.Count}）");
            Check(string.Join(",", rows.Select(r => r.Tag?.ToString())) ==
                  "record-screen,pin-live,pin-to-screen,"
                  + "convert-to-html,convert-to-markdown,latex-recognition,barcode-recognition,document-recognition,"
                  + "table-recognition,recognize,text-translation,scrolling-screenshot,"
                  + "print,quick-save,save-as-file,more,cancel,copy",
                "编辑器行顺序照默认布局（录屏 / 贴图 / 识别那一叠按 position 排）：" + string.Join(",", rows.Select(r => r.Tag)));
            Check(!GroupBox(rows[0]).IsEnabled, "第一行不能「另起一组」（前面没有东西）");
            Check(GroupBox(rows[1]).IsEnabled, "第二行可以「另起一组」");
            var pinIdx = rows.FindIndex(r => (string?)r.Tag == "pin-live");
            Check(GroupBox(rows[pinIdx]).IsChecked == true,
                "实时贴图默认就是新组的开头（录屏与贴图分开）");
            var recognizeIdx = rows.FindIndex(r => (string?)r.Tag == "convert-to-html");
            Check(GroupBox(rows[recognizeIdx]).IsChecked == true,
                "识别叠默认就是新组的开头（贴图与识别分开）");
            var translateIdx = rows.FindIndex(r => (string?)r.Tag == "text-translation");
            Check(recognizeIdx < translateIdx && translateIdx - recognizeIdx == 7,
                "编辑器里识别叠排在识别并翻译前面（紧邻）");
            Check(VisibleBox(rows[0]).IsChecked == true, "默认都显示");
            Check(RowButtons(rows[0]).Count == 2, "每行有上移 / 下移两个按钮");

            // ============ ③ 改：复制上移一格（排到取消前面）+ 收起录屏 ============
            var copyRow = rows.First(r => (string?)r.Tag == "copy");
            RowButtons(copyRow)[0].RaiseEvent(
                new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Pump(editor);

            rows = Rows(editor);
            Check((string?)rows[^2].Tag == "copy" && (string?)rows[^1].Tag == "cancel",
                "「上移」把复制挪到取消前面：" + string.Join(",", rows.Skip(rows.Count - 2).Select(r => r.Tag)));

            var recordRow = rows.First(r => (string?)r.Tag == "record-screen");
            VisibleBox(recordRow).IsChecked = false;
            Pump(editor);
            Check(Rows(editor).Count == 18, "收起不等于从清单里删掉（行还在，只是勾掉）");

            // 保存（Ok_Click 会设 DialogResult，Show 出来的窗口设不了，所以直接走 Save）
            windowType.GetMethod("Save", Inst)!.Invoke(editor, null);
            editor.Close();
            editor = null;

            Check((int)layoutType.GetProperty("VisibleCount", Inst)!.GetValue(CurrentLayout())! == 17,
                "收起录屏后可见 17 个");

            // ============ ④ 落盘：ui.json 两个字段 ============
            string json = File.ReadAllText(uiFile);
            using (var doc = JsonDocument.Parse(json))
            {
                var root = doc.RootElement;
                var groups = root.GetProperty("CaptureActionGroups").EnumerateArray()
                    .Select(e => e.GetString()).ToList();
                var hidden = root.GetProperty("CaptureActionHidden").EnumerateArray()
                    .Select(e => e.GetString()).ToList();

                Check(groups[^1] == "cancel", "落盘最后一组是「取消」：" + groups[^1]);
                Check(groups.Any(g => g!.Contains("copy")), "复制仍在某一组里（上移只是换位置）");
                Check(hidden.Count == 1 && hidden[0] == "record-screen", "落盘隐藏项是录屏");
                Check(!groups.Any(g => g!.Contains("record-screen")), "隐藏的动作不在任何一组里");
            }

            // ============ ⑤ 新覆盖层立刻照新布局排 ============
            var second = OpenOverlay();
            var order2 = OrderOf(ToolbarOf(second));
            Check(!order2.Contains("Record"), "新布局下工具条没有录屏");
            Check(order2[^2] == "Copy" && order2[^1] == "Cancel", "新布局下复制排在取消前面");
            Check(GroupLines(second) == 3, $"收起录屏后竖线不变（共 3 条，实际 {GroupLines(second)}）");

            // ============ ⑥ 图片编辑窗按可用集过滤（同一份布局） ============
            object styleSet = styleStoreType.GetProperty("Current", Stat)!.GetValue(null)!;
            object selectTool = Enum.Parse(toolType, "Select");
            object editMode = Enum.Parse(modeType, "Edit");

            var editToolbar = Activator.CreateInstance(toolbarType)!;
            // Init 的第四个参数是「参数框选模式」（可选），反射要给满
            toolbarType.GetMethod("Init", Inst)!
                .Invoke(editToolbar, new[] { styleSet, selectTool, editMode, Type.Missing });

            var editOrder = OrderOf(editToolbar);
            Check(editOrder.SequenceEqual(new[]
            {
                "Pin", "Recognize", "Print", "QuickSave", "SaveAs", "Copy",
            }), "编辑窗只排用得到的：贴图 / 识别 / 打印 / 快速保存 / 另存为 / 复制：" + string.Join(",", editOrder));

            // ============ ⑦ 恢复默认 ============
            editor = OpenEditor();
            windowType.GetMethod("Reset_Click", Inst)!
                .Invoke(editor, new object?[] { null, new RoutedEventArgs() });
            Pump(editor);
            windowType.GetMethod("Save", Inst)!.Invoke(editor, null);
            editor.Close();
            editor = null;

            var third = OpenOverlay();
            Check(OrderOf(ToolbarOf(third)).SequenceEqual(defaultOrder),
                "「恢复默认」把顺序与显隐一起还原");
            Check(GroupLines(third) == 3, "恢复默认后又是 3 条竖线（布局里那条 + 工具 / 撤销那两条）");

            // ============ ⑧ 上一版默认（识别叠在最左）读盘自动迁到当前默认顺序 ============
            var previousDefaultLines = new List<string>
            {
                "convert-to-html,convert-to-markdown,latex-recognition,barcode-recognition,"
                    + "document-recognition,table-recognition,recognize",
                "record-screen", "pin-live,pin-to-screen", "text-translation",
                "scrolling-screenshot", "print,quick-save,save-as-file", "more", "-", "cancel", "copy",
            };
            object previousLayout = layoutType.GetMethod("Parse", Stat)!
                .Invoke(null, new object?[] { previousDefaultLines, Array.Empty<string>() })!;
            storeType.GetMethod("Save", Stat)!.Invoke(null, new[] { previousLayout });
            storeType.GetMethod("Forget", Stat)!.Invoke(null, null);

            var migrated = OpenOverlay();
            Check(OrderOf(ToolbarOf(migrated)).SequenceEqual(defaultOrder),
                "上一版默认落盘（识别叠在最左）读盘仍按当前默认顺序排："
                + string.Join(",", OrderOf(ToolbarOf(migrated))));
            Check(GroupLines(migrated) == 3, "迁移后竖线仍是一条布局线（共 3 条）");
        }
        finally
        {
            try { editor?.Close(); } catch { /* 已经关了 */ }
            foreach (var w in overlays)
            {
                try { w.Close(); } catch { /* 已经关了 */ }
            }

            configPathSet.Invoke(null, new object[] { oldConfigPath });
            storeType.GetMethod("Forget", Stat)!.Invoke(null, null);
        }
    }
}
