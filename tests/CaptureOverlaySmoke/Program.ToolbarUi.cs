using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LTools.Views.CapturePro;

namespace CaptureOverlaySmoke;

/// <summary>
/// 工具条外观（照 Snow Shot）：拖动把手、覆盖层的「移动 + 选择元素」两格、
/// 参数条尺寸（26 的样式行、色板、分组竖线）。
/// </summary>
internal static partial class Program
{
    private static void ToolbarUiSection()
    {
        var assembly = typeof(CaptureOverlayWindow).Assembly;
        var toolType = assembly.GetType("LTools.Features.CapturePro.CaptureTool")!;
        object Tool(string name) => Enum.Parse(toolType, name);

        // ============ ① 覆盖层：把手 + 移动 +（竖线）+ 选择元素 ============
        var shot = BuildShot(2400, 1000);
        var window = NewOverlay(shot, new System.Drawing.Rectangle(0, 0, 2400, 1000));
        window.Show();
        Pump(window);
        SetSelection(window, new Rect(200, 150, 1600, 700));
        Pump(window);

        bool MoveMode() => (bool)typeof(CaptureOverlayWindow).GetField("_moveMode", Private)!.GetValue(window)!;
        Check(MoveMode(), "打开覆盖层就停在「移动」（默认工具）");

        var toolbar = (FrameworkElement)Field(window, "Toolbar")!;
        var row = (WrapPanel)Field(toolbar, "ToolRow")!;
        var grip = Field(toolbar, "_dragGrip") as Border;
        var moveBtn = Field(toolbar, "_moveBtn") as RadioButton;

        Check(grip != null && ReferenceEquals(row.Children[0], grip), "工具条最前面是拖动把手（六点图标）");
        Check(grip?.Cursor == System.Windows.Input.Cursors.SizeAll, "把手的光标是「可拖动」");
        Check(moveBtn != null && ReferenceEquals(row.Children[1], moveBtn), "把手后面是「移动」");
        Check(moveBtn?.Tag == null && row.Children[2] is RadioButton { Tag: not null },
            "「移动」后面直接是工具格（选择元素）");
        Check(row.Children.Count > 3 && row.Children[3] is Border { } sep &&
              ReferenceEquals(sep.Style, toolbar.FindResource("SeparatorBar")),
            "选择元素后面才分一条竖线（照上游 select-separator）");

        // 完成动作图标走同一套 24×24 Uniform Path；「识别并翻译」的墨迹要跟同排图标同高同量级
        // （A → 字形不是靠单独放大 Viewbox，而是几何本身占满 1024 画布）。
        Button ActionButtonByTip(string part) => row.Children.OfType<Button>()
            .First(b => (b.ToolTip?.ToString() ?? "").Contains(part));
        var translateIcon = (System.Windows.Shapes.Path)ActionButtonByTip("识别并翻译").Content;
        var recognizeIcon = (System.Windows.Shapes.Path)ActionButtonByTip("文本识别").Content;
        var pinIcon = (System.Windows.Shapes.Path)ActionButtonByTip("贴图到屏幕").Content;
        Check(Math.Abs(translateIcon.Width - 24) < 0.01
              && Math.Abs(translateIcon.Width - recognizeIcon.Width) < 0.01
              && translateIcon.Stretch == Stretch.Uniform,
            "识别并翻译图标与同排一样是 24 格 Uniform（不靠单独放大）");
        var translateInk = MeasureIconInk(translateIcon.Data);
        var recognizeInk = MeasureIconInk(recognizeIcon.Data);
        var pinInk = MeasureIconInk(pinIcon.Data);
        Check(translateInk.Width >= 820 && translateInk.Width <= 900
              && translateInk.Height >= 700 && translateInk.Height <= 820,
            $"识别并翻译图标实际墨迹约 820~900 × 700~820（实际 {translateInk.Width:0} × {translateInk.Height:0}）");
        Check(translateInk.Width >= recognizeInk.Width * 0.9
              && translateInk.Height >= recognizeInk.Height * 0.8
              && translateInk.Height >= pinInk.Height * 0.8,
            $"识别并翻译图标与同排图标同量级（翻译 {translateInk.Width:0}×{translateInk.Height:0}，"
            + $"识别 {recognizeInk.Width:0}×{recognizeInk.Height:0}，贴图 {pinInk.Width:0}×{pinInk.Height:0}）");
        Check(translateInk.Area >= recognizeInk.Area * 0.85 && translateInk.Area >= pinInk.Area * 0.85,
            $"识别并翻译图标墨迹面积与同排同量级（翻译 {translateInk.Area:0}，识别 {recognizeInk.Area:0}，贴图 {pinInk.Area:0}）");
        Check(Math.Abs(translateInk.CenterX - 512) <= 16 && Math.Abs(translateInk.CenterY - 512) <= 16,
            $"识别并翻译图标墨迹居中（中心 {translateInk.CenterX:0.#}, {translateInk.CenterY:0.#}）");

        // 点「移动」：进移动模式，样式参数条收起、移动参数条出现，工具仍停在「选择」
        moveBtn!.IsChecked = true;
        moveBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Pump(window);
        Check(MoveMode(), "点「移动」进入移动模式");
        Check(((FrameworkElement)Field(toolbar, "ParamBar")!).Visibility == Visibility.Collapsed,
            "移动模式没有样式参数条");
        var moveBar = (FrameworkElement)Field(toolbar, "MoveBar")!;
        Check(moveBar.Visibility == Visibility.Visible, "移动模式露出移动参数条");
        Check(toolbar.GetType().GetProperty("CurrentTool", Private)!.GetValue(toolbar)!.ToString() == "Select",
            "移动模式下的手势仍走「选择」那一套");

        // ============ ①b 移动参数条：11 项、尺寸、分组（照上游 createMoveActionFamily） ============
        var moveRow = (WrapPanel)Field(toolbar, "MoveRow")!;
        var regionButtons = moveRow.Children.OfType<RadioButton>()
            .Where(b => b.GroupName == "captureRegionType").ToList();
        var unitButtons = moveRow.Children.OfType<RadioButton>()
            .Where(b => b.GroupName == "captureDisplayUnit").ToList();
        Check(regionButtons.Count == 4, $"区域形状四档（实际 {regionButtons.Count}）");
        Check(unitButtons.Count == 2, $"显示单位两档（实际 {unitButtons.Count}）");
        Check(regionButtons.All(b => Math.Abs(b.Width - 28) < 0.01 && Math.Abs(b.Height - 28) < 0.01),
            "形状 / 单位格是 28×28（STYLE_BUTTON_SIZE 那一档）");
        Check(moveRow.Children.OfType<Border>().Count(b => Math.Abs(b.Width - 1) < 0.01) == 2,
            "移动参数条有两条分组竖线（形状后 / 二维码后）");

        var moveButtons = moveRow.Children.OfType<ButtonBase>().ToList();
        Check(moveButtons.Count == 15, $"移动参数条一共 15 个可点项（实际 {moveButtons.Count}）");
        Check(moveButtons.All(b => !string.IsNullOrWhiteSpace(b.ToolTip?.ToString())),
            "移动参数条每一项都有提示");

        // 加区：按一下 = 武装「下一次拖 / 画就是加区」
        var addRegion = moveButtons[0];
        addRegion.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Pump(window);
        object? Armed() => typeof(CaptureOverlayWindow).GetField("_armedRegion", Private)!.GetValue(window);
        Check(Armed()?.ToString() == "Add", "点「加选区」武装加区（实际 " + Armed() + "）");
        Check(addRegion is ToggleButton { IsChecked: true }, "「加选区」点亮（看得出已经武装）");
        addRegion.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Pump(window);
        Check(Armed() == null && addRegion is ToggleButton { IsChecked: false }, "再点一次取消武装，格子也灭");

        // 紧凑布局 / 间距 / 背景不透明度都落在文档与配置上
        var compaction = moveRow.Children.OfType<ToggleButton>()
            .First(b => b.ToolTip?.ToString()!.Contains("紧凑布局") == true);
        compaction.IsChecked = true;
        compaction.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Pump(window);
        var docObject = Field(window, "_doc")!;
        Check((bool)docObject.GetType().GetProperty("CompactLayout")!.GetValue(docObject)!,
            "紧凑布局写进文档（导出用）");
        compaction.IsChecked = false;
        compaction.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Pump(window);

        // 逻辑像素：信息条单位跟着换（单选按钮走 Checked，不是 Click）
        var posUnit = (TextBlock)Field(window, "SelPosUnit")!;
        unitButtons[1].IsChecked = true;
        Pump(window);
        Check(posUnit.Text == "dp", $"选逻辑像素后信息条单位变 dp（实际 {posUnit.Text}）");
        unitButtons[0].IsChecked = true;
        Pump(window);
        Check(posUnit.Text == "px", $"切回物理像素（实际 {posUnit.Text}）");

        Save(CropElement(window, toolbar), Path.Combine(_outDir, "toolbar-ui-movebar.png"));

        // 再点任一工具 = 退出移动模式
        var shapeCell = row.Children.OfType<RadioButton>()
            .First(b => b.Tag?.GetType().GetProperty("Tools")?.GetValue(b.Tag) is System.Collections.IEnumerable tools &&
                        tools.Cast<object>().Any(t => t.ToString() == "Shape"));
        shapeCell.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Pump(window);
        Check(!MoveMode(), "选工具就退出移动模式");
        Check(moveBar.Visibility == Visibility.Collapsed, "离开移动模式收起移动参数条");
        Check(((FrameworkElement)Field(toolbar, "ParamBar")!).Visibility == Visibility.Visible,
            "切到形状后参数条回来");

        // ============ ② 参数条：样式行尺寸（照上游 STYLE_BUTTON_SIZE = 28 那一档） ============
        var paramRow = (WrapPanel)Field(toolbar, "ParamRow")!;
        var chips = paramRow.Children.OfType<Panel>()
            .SelectMany(p => p.Children.OfType<RadioButton>())
            .Where(b => b.Content is string).ToList();
        var rectChip = chips.FirstOrDefault(b => (string)b.Content == "矩形");
        // 形状 / 描边 / 笔触 / 填充的选项现在是图标格（照 Snow Shot 的样式行）
        var iconChip = paramRow.Children.OfType<Panel>()
            .SelectMany(p => p.Children.OfType<RadioButton>())
            .FirstOrDefault(b => b.Content is System.Windows.Shapes.Path);
        Check(iconChip != null && Math.Abs(iconChip.Width - 26) < 0.01 && Math.Abs(iconChip.Height - 26) < 0.01,
            $"参数图标格 26×26（实际 {iconChip?.Width:0}×{iconChip?.Height:0}）");
        Check(rectChip == null, "形状选项不再是文字胶囊（改成图标）");

        var swatches = paramRow.Children.OfType<Panel>()
            .SelectMany(p => p.Children.OfType<RadioButton>())
            .Where(b => b.Tag is Color).ToList();
        Check(swatches.Count >= 5 && Math.Abs(swatches[0].Width - 18) < 0.01,
            $"色板 18 号（{swatches.Count} 个，实际宽 {swatches.FirstOrDefault()?.Width:0}）");

        var paramBar = (FrameworkElement)Field(toolbar, "ParamBar")!;
        Check(paramBar.ActualHeight >= 26, $"参数条高度跟着变大（{paramBar.ActualHeight:0}）");

        // 分组竖线：形状工具下至少有一条可见
        Check(paramRow.Children.OfType<Border>().Any(b => b.Visibility == Visibility.Visible),
            "参数条有可见的分组竖线");

        // 留对照图（形状 / 箭头 / 文字 / 放大镜 / 橡皮），出问题时直接看
        Save(CropElement(window, toolbar), Path.Combine(_outDir, "toolbar-ui-shape.png"));
        InvokeWith(window, "SetTool", Tool("Arrow"));
        Pump(window);
        Save(CropElement(window, toolbar), Path.Combine(_outDir, "toolbar-ui-arrow.png"));
        InvokeWith(window, "SetTool", Tool("Text"));
        Pump(window);
        Save(CropElement(window, toolbar), Path.Combine(_outDir, "toolbar-ui-text.png"));
        Save(Render(window), Path.Combine(_outDir, "toolbar-ui-text-screen.png"));

        // 三行都靠右对齐：参数条比工具条宽时向右对齐、多出来的宽度往左长，
        // 上排工具条按内容收宽，不会拖出一条空白（照上游每行 AlignRight）。
        var chromeBar = (Border)Field(toolbar, "Chrome")!;
        var paramPanel = (Border)Field(toolbar, "ParamBar")!;
        double RightEdge(Border bar) => bar.TranslatePoint(new Point(bar.ActualWidth, 0), (UIElement)toolbar).X;
        double chromeRight = RightEdge(chromeBar);
        Check(Math.Abs(chromeRight - RightEdge(paramPanel)) < 0.6,
            $"参数条与工具条右边缘对齐（{RightEdge(paramPanel):0.#} / {chromeRight:0.#}）");
        Check(Math.Abs(toolbar.ActualWidth - paramPanel.ActualWidth) < 0.6,
            $"整条宽度 = 最宽那排（{toolbar.ActualWidth:0.#} / {paramPanel.ActualWidth:0.#}）");
        Check(chromeBar.ActualWidth < toolbar.ActualWidth - 1,
            $"工具条按内容收宽，右边没有空白条（{chromeBar.ActualWidth:0.#} / {toolbar.ActualWidth:0.#}）");

        // 参数条更宽时向左伸：工具条（上排）仍居中在选区下方，不被整条宽度带偏
        var selectionNow = (Rect?)typeof(CaptureOverlayWindow)
            .GetField("_sel", Private)!.GetValue(window);
        if (selectionNow is { } selNow && selNow.Width > 0)
        {
            double chromeCenter = chromeBar.TranslatePoint(
                new Point(chromeBar.ActualWidth / 2, 0), (UIElement)window).X;
            double selCenter = selNow.Left + selNow.Width / 2;
            Check(Math.Abs(chromeCenter - selCenter) <= 2,
                $"工具条仍居中在选区下方（{chromeCenter:0.#} / {selCenter:0.#}）");
        }

        // 末尾不能留悬空的分组竖线（参数条的最后一格后面不该再有一条线）
        var paramChildren = paramRow.Children.Cast<FrameworkElement>().ToList();
        int lastParam = paramChildren.FindLastIndex(child =>
            child.Visibility == Visibility.Visible && child.Tag as string != "param-sep");
        Check(lastParam >= 0 && paramChildren.Skip(lastParam + 1)
                .All(child => child.Visibility != Visibility.Visible),
            "参数条末尾没有悬空的分组竖线");
        InvokeWith(window, "SetTool", Tool("Arrow"));
        Pump(window);
        Check(Math.Abs(RightEdge(chromeBar) - RightEdge(paramPanel)) < 0.6,
            $"参数条换排后仍与工具条右对齐（{RightEdge(paramPanel):0.#} / {RightEdge(chromeBar):0.#}）");
        InvokeWith(window, "SetTool", Tool("Magnifier"));
        Pump(window);
        Save(CropElement(window, toolbar), Path.Combine(_outDir, "toolbar-ui-magnifier.png"));
        InvokeWith(window, "SetTool", Tool("Eraser"));
        Pump(window);
        Save(CropElement(window, toolbar), Path.Combine(_outDir, "toolbar-ui-eraser.png"));

        // 十字准星是自绘的：系统 `Cursors.Cross` 是纯黑细十字，压在 50% 的压暗蒙层上就看不见
        // （用户报的「选区后鼠标移到蒙层上不见了」）。走真实那条取光标的路：RefreshCursor。
        var crossType = typeof(CaptureOverlayWindow).Assembly
            .GetType("LTools.Views.CapturePro.CaptureCrossCursor")!;
        bool IsCustomCursor() => (bool)crossType
            .GetMethod("IsCustom", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)!
            .Invoke(null, new object?[] { window.Cursor })!;

        InvokeWith(window, "SetTool", Tool("Shape"));
        Pump(window);
        InvokeWith(window, "RefreshCursor", new Point(-50, -50));     // 选区外（蒙层）那一点
        Check(IsCustomCursor(), "蒙层上的十字是自绘准星（白线 + 黑描边），不是系统纯黑十字");
        window.Close();

        // ============ ③ 图片编辑窗：把手 + 移动画布 + 选择元素 ============
        var edit = new ImageEditWindow();
        edit.Show();
        Pump(edit);
        edit.PresentImage(NewTexturedPage(800, 600, seed: 5), "toolbar-ui", null);
        Pump(edit);

        var editToolbar = (FrameworkElement)Field(edit, "Toolbar")!;
        var editRow = (WrapPanel)Field(editToolbar, "ToolRow")!;
        Check(editRow.Children[0] == Field(editToolbar, "_dragGrip"), "编辑窗最前面也是拖动把手");
        Check(editRow.Children.Count > 2 && editRow.Children[1] is RadioButton &&
              editRow.Children[2] is RadioButton,
            "编辑窗把手后面是「移动画布」+「选择元素」两格");
        Save(CropElement(edit, editToolbar), Path.Combine(_outDir, "toolbar-ui-edit.png"));
        edit.Close();
    }

    /// <summary>
    /// 量一个 1024 画布图标的实际墨迹（忽略零面积对角线与透明像素）：
    /// 墨迹宽高、中心与覆盖面积（按 alpha 累加，抗锯齿也算覆盖率）。
    /// </summary>
    private static (double Width, double Height, double CenterX, double CenterY, double Area)
        MeasureIconInk(Geometry geometry)
    {
        const int Size = 1024;
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
            dc.DrawGeometry(Brushes.Black, null, geometry);

        var bitmap = new RenderTargetBitmap(Size, Size, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        int stride = Size * 4;
        var pixels = new byte[stride * Size];
        bitmap.CopyPixels(pixels, stride, 0);

        int minX = Size, minY = Size, maxX = -1, maxY = -1;
        double area = 0;
        for (int y = 0; y < Size; y++)
        {
            int row = y * stride;
            for (int x = 0; x < Size; x++)
            {
                byte alpha = pixels[row + x * 4 + 3];
                if (alpha == 0) continue;
                area += alpha / 255.0;
                if (x < minX) minX = x;
                if (x > maxX) maxX = x;
                if (y < minY) minY = y;
                if (y > maxY) maxY = y;
            }
        }

        if (maxX < 0) return (0, 0, 0, 0, 0);
        return (maxX - minX + 1, maxY - minY + 1,
            (minX + maxX + 1) / 2.0, (minY + maxY + 1) / 2.0, area);
    }
}
