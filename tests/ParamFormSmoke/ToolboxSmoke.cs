using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using LTools.Config;
using LTools.Core.Actions;
using LTools.Features;
using LTools.Views;

namespace ParamFormSmoke;

internal static partial class Program
{
    /// <summary>
    /// 左栏工具箱模块列表：默认按分类列模块行、点击插默认操作+抽屉、Ctrl/拖拽、内联展开与持久化、
    /// 搜索直达操作、模块右键「选择操作…」、收藏/最近操作级行、折叠/展开。
    /// </summary>
    private static void ToolboxModuleSection()
    {
        string root = Path.Combine(Path.GetTempPath(), "ltools-paramform-toolbox-" + Guid.NewGuid().ToString("N")[..8]);
        string previousConfigPath = ConfigStore.ConfigPath;
        ActionEditorWindow? editor = null;
        try
        {
            ConfigStore.UsePathOnly(Path.Combine(root, "LTools.json"));
            ResetToolboxStaticPrefs();

            var program = new ActionProgram { Name = "工具箱模块冒烟" };
            var dto = new ActionDto { Name = "工具箱模块冒烟", Program = program };
            editor = new ActionEditorWindow("冒烟", dto);
            editor.Width = 1180;
            editor.Height = 760;
            editor.Show();
            editor.UpdateLayout();
            PumpFor(editor, 100);

            var live = (ActionProgram?)Field(editor, "_program");
            var toolbox = (StackPanel?)Field(editor, "Toolbox");
            var search = (TextBox?)Field(editor, "SearchBox");
            Check(live != null && toolbox != null && search != null, "工具箱模块冒烟：控件可用");
            if (live == null || toolbox == null || search == null)
            {
                editor.Close();
                return;
            }

            object rowStyle = editor.FindResource("ToolboxRowButton");
            object arrowStyle = editor.FindResource("ToolboxExpandButton");
            List<UnitSpec> units = StepRegistry.Default.StepUnits.Select(u => u.Spec).ToList();
            int moduleCount = units.Count(s => s.DeclaresOperations);
            int exceptionCount = units.Count - moduleCount;

            // --- 1）默认只列模块行（独立例外为叶子） ---
            List<Button> defaultRows = ToolboxRowButtons(toolbox, rowStyle);
            Check(defaultRows.Count == units.Count,
                $"默认工具箱只列单元行（期望 {units.Count}，实际 {defaultRows.Count}）");
            Check(defaultRows.Count(b => ToolboxArrowOf(b, arrowStyle) != null) == moduleCount,
                $"模块行带独立展开箭头 {moduleCount} 个");
            Check(defaultRows.Count(b => ToolboxArrowOf(b, arrowStyle) == null) == exceptionCount,
                $"例外单元是叶子行 {exceptionCount} 个");
            Check(defaultRows.All(b => !TextsIn(b.Content as DependencyObject).Any(t => t.Contains(" · "))),
                "默认模块/例外行不显示「模块 · 操作」操作行");
            Check(toolbox.Children.OfType<Button>()
                    .Where(b => !ReferenceEquals(b.Style, rowStyle))
                    .Any(b =>
                    {
                        List<string> headerTexts = TextsIn(b.Content as DependencyObject);
                        return headerTexts.Contains("屏幕与图片") && headerTexts.Contains("2");
                    }),
                "「屏幕与图片」分类标题计数为模块/例外行数 2（不是 14 个操作）");

            Button? imageRow = FindToolboxRow(toolbox, rowStyle, "图片");
            Check(imageRow != null, "默认列表有「图片」模块行");
            Check(imageRow != null && !defaultRows.Any(b => !ReferenceEquals(b, imageRow)
                    && TextsIn(b.Content as DependencyObject).Any(t => t.StartsWith("图片 · ", StringComparison.Ordinal))),
                "图片分类默认只有图片模块一行，不摊开 12 行操作");
            Check(imageRow != null && RowHasText(imageRow, "12"), "图片模块行右侧显示操作数 12");
            string imageTip = imageRow?.ToolTip?.ToString() ?? "";
            Check(imageTip.Contains("单击插入默认操作", StringComparison.Ordinal)
                  && imageTip.Contains("图片信息", StringComparison.Ordinal)
                  && imageTip.Contains("参数抽屉", StringComparison.Ordinal)
                  && imageTip.Contains("12 个操作", StringComparison.Ordinal)
                  && imageTip.Contains("image#info", StringComparison.Ordinal),
                "图片模块行 tooltip 含默认操作/参数抽屉/操作数/token");
            if (imageRow != null)
            {
                List<TextBlock> contentTexts = FindAll<TextBlock>(imageRow.Content as DependencyObject
                    ?? imageRow);
                Check(contentTexts.Any(t => t.FontFamily.Source == IconCatalog.GlyphFont.Source),
                    "图片模块行使用统一字形图标字体");
            }
            Button? browserRow = FindToolboxRow(toolbox, rowStyle, "浏览器");
            Check(browserRow != null && RowHasText(browserRow, "35"), "浏览器模块行显示操作数 35 且默认只占一行");
            Check(!defaultRows.Any(b => TextsIn(b.Content as DependencyObject).Any(t => t.StartsWith("浏览器 · ", StringComparison.Ordinal))),
                "浏览器模块默认不摊开 35 行操作");
            Check(toolbox.Children.OfType<Button>()
                    .Where(b => !ReferenceEquals(b.Style, rowStyle))
                    .Any(b => TextsIn(b.Content as DependencyObject).Contains("网络与浏览器")),
                "工具箱按新分类「网络与浏览器」分组");

            // --- 2）点击模块行：插默认操作并打开抽屉；记录最近使用 ---
            int before = live.Steps.Count;
            imageRow!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(live.Steps.Count == before + 1 && live.Steps[^1].Unit == "image"
                  && StepHasOperation(live.Steps[^1], "info"),
                "点击图片模块行插入默认操作 image#info");
            bool drawerOpened = PumpUntil(editor, () => Field(editor, "_frame") != null, 2500);
            Check(drawerOpened, "点击模块行后打开参数抽屉");
            Check(ReadUiStrings(root, "RecentUnits").Contains("image#info", StringComparer.OrdinalIgnoreCase),
                "点击模块行把实际默认操作 token image#info 记入最近使用");
            Call(editor, "CloseDrawer");
            editor.UpdateLayout();
            PumpFor(editor, 220);

            toolbox = (StackPanel?)Field(editor, "Toolbox")!;
            Check(toolbox.Children.OfType<TextBlock>().Any(t => t.Text.StartsWith("最近使用（", StringComparison.Ordinal)),
                "插入后顶部出现最近使用段");
            Button? recentRow = FindToolboxRow(toolbox, rowStyle, "图片 · 图片信息");
            Check(recentRow != null, "顶部最近使用显示操作级行「图片 · 图片信息」");
            if (recentRow != null)
            {
                int beforeRecentClick = live.Steps.Count;
                recentRow.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(live.Steps.Count == beforeRecentClick + 1 && live.Steps[^1].Unit == "image"
                      && StepHasOperation(live.Steps[^1], "info"),
                    "点顶部最近使用操作行直接插入 image#info");
                Check(PumpUntil(editor, () => Field(editor, "_frame") != null, 2500), "点最近使用行打开抽屉");
                Call(editor, "CloseDrawer");
                editor.UpdateLayout();
                PumpFor(editor, 240);
            }
            toolbox = (StackPanel?)Field(editor, "Toolbox")!;

            // --- 3）Ctrl+点击路径：只插入默认操作、不开抽屉 ---
            int beforeCtrl = live.Steps.Count;
            Call(editor, "ActivateToolboxEntry", StepRegistry.Default.Get("image").Spec, null, false);
            Check(live.Steps.Count == beforeCtrl + 1 && live.Steps[^1].Unit == "image"
                  && StepHasOperation(live.Steps[^1], "info"), "Ctrl+点击（openDrawer:false）插入默认操作");
            PumpFor(editor, 160);
            Check(Field(editor, "_frame") == null, "Ctrl+点击模块行不打开参数抽屉");

            // --- 4）例外叶子保持原行为 ---
            Button? delayRow = FindToolboxRow(toolbox, rowStyle, "等待");
            Check(delayRow != null && ToolboxArrowOf(delayRow, arrowStyle) == null, "例外单元「等待」是叶子行（无箭头）");
            if (delayRow != null)
            {
                int beforeDelay = live.Steps.Count;
                delayRow.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(live.Steps.Count == beforeDelay + 1 && live.Steps[^1].Unit == "flow.delay"
                      && !live.Steps[^1].In.ContainsKey("operation"),
                    "点击例外叶子插入 flow.delay 且无 operation 参数");
                Check(PumpUntil(editor, () => Field(editor, "_frame") != null, 2500), "例外叶子点击打开抽屉");
                Call(editor, "CloseDrawer");
                editor.UpdateLayout();
                PumpFor(editor, 40);
            }

            // --- 5）内联展开：箭头只展开，操作行可点；默认操作排第一标「默认」；持久化 ToolboxExpandedUnits ---
            toolbox = (StackPanel?)Field(editor, "Toolbox")!;
            imageRow = FindToolboxRow(toolbox, rowStyle, "图片");
            Button? imageArrow = imageRow == null ? null : ToolboxArrowOf(imageRow, arrowStyle);
            Check(imageArrow != null, "图片模块行有独立展开箭头");
            int beforeExpand = live.Steps.Count;
            imageArrow!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            PumpFor(editor, 60);
            toolbox = (StackPanel?)Field(editor, "Toolbox")!;
            Check(live.Steps.Count == beforeExpand, "点箭头展开不插入步骤");
            Check(ReadUiStrings(root, "ToolboxExpandedUnits").Contains("image", StringComparer.Ordinal),
                "展开状态持久化到 ui.json 的 ToolboxExpandedUnits");
            Check(FindToolboxRow(toolbox, rowStyle, "裁剪") != null, "展开后内联列出「裁剪」操作行");
            Button? defaultOpRow = FindToolboxRow(toolbox, rowStyle, "图片信息");
            Check(defaultOpRow != null && RowHasText(defaultOpRow, "默认"), "内联展开默认操作排第一并标「默认」");
            Button? cropRow = FindToolboxRow(toolbox, rowStyle, "裁剪");
            Check(cropRow != null && !ReferenceEquals(cropRow, imageRow), "内联操作行是独立行（不是模块主行）");
            if (cropRow != null)
            {
                int beforeCrop = live.Steps.Count;
                cropRow.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(live.Steps.Count == beforeCrop + 1 && live.Steps[^1].Unit == "image"
                      && StepHasOperation(live.Steps[^1], "crop"),
                    "点内联操作行「裁剪」只插 image#crop，不触发默认 image#info");
                Check(PumpUntil(editor, () => Field(editor, "_frame") != null, 2500), "点内联操作行打开抽屉");
                Call(editor, "CloseDrawer");
                editor.UpdateLayout();
                PumpFor(editor, 120);
            }

            // 重开编辑器（模拟重启：清空静态缓存，从 ui.json 读回展开态）
            editor.GetType().GetField("_saved", Any)?.SetValue(editor, true);
            editor.Close();
            PumpFor(editor, 40);
            ResetToolboxStaticPrefs();
            editor = new ActionEditorWindow("冒烟", new ActionDto { Name = "工具箱模块冒烟", Program = program });
            editor.Width = 1180;
            editor.Height = 760;
            editor.Show();
            editor.UpdateLayout();
            PumpFor(editor, 100);
            live = (ActionProgram?)Field(editor, "_program");
            toolbox = (StackPanel?)Field(editor, "Toolbox");
            search = (TextBox?)Field(editor, "SearchBox");
            Check(live != null && toolbox != null && search != null, "重开编辑器后工具箱可用");
            if (live == null || toolbox == null || search == null)
            {
                editor.Close();
                return;
            }
            rowStyle = editor.FindResource("ToolboxRowButton");
            arrowStyle = editor.FindResource("ToolboxExpandButton");
            Check(FindToolboxRow(toolbox, rowStyle, "裁剪") != null, "重开编辑器后从 ui.json 恢复图片模块展开态");
            imageRow = FindToolboxRow(toolbox, rowStyle, "图片");
            imageArrow = imageRow == null ? null : ToolboxArrowOf(imageRow, arrowStyle);
            imageArrow?.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            PumpFor(editor, 60);
            toolbox = (StackPanel?)Field(editor, "Toolbox")!;
            Check(FindToolboxRow(toolbox, rowStyle, "裁剪") == null, "点箭头收起后内联操作行消失");
            Check(!ReadUiStrings(root, "ToolboxExpandedUnits").Contains("image", StringComparer.Ordinal),
                "收起后从 ui.json 的 ToolboxExpandedUnits 移除");

            // --- 6）搜索直达操作行；搜索时隐藏收藏/最近；清空恢复模块列表与折叠态 ---
            Call(editor, "ToggleToolboxGroup", "屏幕与图片");
            PumpFor(editor, 40);
            toolbox = (StackPanel?)Field(editor, "Toolbox")!;
            Check(FindToolboxRow(toolbox, rowStyle, "图片") == null, "分类折叠后图片模块行隐藏");

            search.Text = "裁剪";
            PumpFor(editor, 320);
            toolbox = (StackPanel?)Field(editor, "Toolbox")!;
            Button? searchCrop = FindToolboxRow(toolbox, rowStyle, "图片 · 裁剪");
            Check(searchCrop != null, "搜索「裁剪」直达操作行「图片 · 裁剪」");
            Check(searchCrop != null && searchCrop.ToolTip?.ToString()?.Contains("image#crop", StringComparison.Ordinal) == true,
                "搜索结果操作行 tooltip 保留 image#crop");
            Check(!toolbox.Children.OfType<TextBlock>().Any(t => t.Text.StartsWith("收藏（", StringComparison.Ordinal)
                    || t.Text.StartsWith("最近使用（", StringComparison.Ordinal)),
                "搜索态隐藏收藏 / 最近使用段");
            if (searchCrop != null)
            {
                int beforeSearchInsert = live.Steps.Count;
                searchCrop.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(live.Steps.Count == beforeSearchInsert + 1 && live.Steps[^1].Unit == "image"
                      && StepHasOperation(live.Steps[^1], "crop"),
                    "搜索操作行点击插入 image#crop（不插默认 info）");
                Check(PumpUntil(editor, () => Field(editor, "_frame") != null, 2500), "搜索操作行点击打开抽屉");
                Call(editor, "CloseDrawer");
                editor.UpdateLayout();
                PumpFor(editor, 60);
            }

            search.Text = "jt";
            PumpFor(editor, 320);
            toolbox = (StackPanel?)Field(editor, "Toolbox")!;
            Check(ToolboxRowButtons(toolbox, rowStyle).Any(b => RowText(b).Contains("截图", StringComparison.Ordinal)),
                "搜索拼音首字母 jt 命中截图相关操作行");

            search.Text = "图片";
            PumpFor(editor, 320);
            toolbox = (StackPanel?)Field(editor, "Toolbox")!;
            Check(FindToolboxRow(toolbox, rowStyle, "图片 · 图片信息") != null
                  && FindToolboxRow(toolbox, rowStyle, "图片 · 裁剪") != null,
                "搜索模块名「图片」列出该模块操作行");

            search.Text = "";
            PumpFor(editor, 350);
            toolbox = (StackPanel?)Field(editor, "Toolbox")!;
            Check(FindToolboxRow(toolbox, rowStyle, "图片") == null,
                "清空搜索恢复默认集合且保留分类折叠状态");
            Call(editor, "ToggleToolboxGroup", "屏幕与图片");
            PumpFor(editor, 40);
            toolbox = (StackPanel?)Field(editor, "Toolbox")!;
            Check(FindToolboxRow(toolbox, rowStyle, "图片") != null, "重新展开屏幕与图片分类回到模块行");

            // --- 7）模块行右键：默认三项 +「选择操作…」子菜单 + 收藏默认操作 ---
            imageRow = FindToolboxRow(toolbox, rowStyle, "图片");
            ContextMenu? moduleMenu = imageRow?.ContextMenu;
            Check(moduleMenu != null, "模块行右键菜单存在");
            List<string> moduleMenuHeaders = moduleMenu?.Items.OfType<MenuItem>()
                .Select(i => i.Header as string ?? "").ToList() ?? new List<string>();
            Check(moduleMenuHeaders.Contains("插入并填参数（默认：图片信息）"),
                "模块右键含「插入并填参数（默认：图片信息）」");
            Check(moduleMenuHeaders.Contains("只插入（默认参数）"), "模块右键含「只插入（默认参数）」");
            Check(moduleMenuHeaders.Contains("添加到末尾并填参数"), "模块右键含「添加到末尾并填参数」");
            Check(moduleMenuHeaders.Any(h => h.StartsWith("收藏默认操作", StringComparison.Ordinal)),
                "模块右键含「收藏默认操作」");
            MenuItem? pickMenu = moduleMenu?.Items.OfType<MenuItem>()
                .FirstOrDefault(i => (i.Header as string) == "选择操作…");
            Check(pickMenu != null, "模块右键含「选择操作…」子菜单");
            List<MenuItem> pickOps = pickMenu?.Items.OfType<MenuItem>().ToList() ?? new List<MenuItem>();
            Check(pickOps.Count == 12, $"「选择操作…」列出 12 个操作（实际 {pickOps.Count}）");
            Check((string?)pickOps.FirstOrDefault()?.Header == "图片信息（默认）",
                "「选择操作…」默认操作第一并标默认");
            MenuItem? pickCrop = pickOps.FirstOrDefault(i => (string?)i.Header == "裁剪");
            Check(pickCrop != null && pickCrop.ToolTip as string == "image#crop",
                "「选择操作…」操作项 tooltip 保留 image#crop");
            if (pickCrop != null)
            {
                int beforePick = live.Steps.Count;
                pickCrop.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, pickCrop));
                bool pickRan = PumpUntil(editor, () => live.Steps.Count == beforePick + 1, 3000);
                Check(pickRan && live.Steps[^1].Unit == "image" && StepHasOperation(live.Steps[^1], "crop"),
                    "「选择操作…」点裁剪插入 image#crop");
                Check(PumpUntil(editor, () => Field(editor, "_frame") != null, 2500),
                    "「选择操作…」插入后打开抽屉");
                Call(editor, "CloseDrawer");
                editor.UpdateLayout();
                PumpFor(editor, 120);
            }

            // 模块右键默认操作项：插入并填参数（默认）→ 插默认操作并开抽屉
            toolbox = (StackPanel?)Field(editor, "Toolbox")!;
            imageRow = FindToolboxRow(toolbox, rowStyle, "图片");
            MenuItem? moduleDefaultItem = imageRow?.ContextMenu?.Items.OfType<MenuItem>()
                .FirstOrDefault(i => (i.Header as string ?? "").StartsWith("插入并填参数（默认", StringComparison.Ordinal));
            Check(moduleDefaultItem != null, "找到模块右键默认操作项");
            if (moduleDefaultItem != null)
            {
                int beforeMenuDefault = live.Steps.Count;
                moduleDefaultItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, moduleDefaultItem));
                bool menuDefaultRan = PumpUntil(editor, () => live.Steps.Count == beforeMenuDefault + 1, 3000);
                Check(menuDefaultRan && live.Steps[^1].Unit == "image" && StepHasOperation(live.Steps[^1], "info"),
                    "模块右键默认操作项插入 image#info");
                Check(PumpUntil(editor, () => Field(editor, "_frame") != null, 2500),
                    "模块右键默认操作项插入后打开抽屉");
                Call(editor, "CloseDrawer");
                editor.UpdateLayout();
                PumpFor(editor, 120);
            }

            // 收藏默认操作（模块右键）
            toolbox = (StackPanel?)Field(editor, "Toolbox")!;
            imageRow = FindToolboxRow(toolbox, rowStyle, "图片");
            MenuItem? favoriteDefault = imageRow?.ContextMenu?.Items.OfType<MenuItem>()
                .FirstOrDefault(i => (i.Header as string ?? "").StartsWith("收藏默认操作", StringComparison.Ordinal));
            Check(favoriteDefault != null, "找到模块右键「收藏默认操作」");
            favoriteDefault?.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, favoriteDefault));
            PumpFor(editor, 160);
            Check(ReadUiStrings(root, "FavoriteUnits").Contains("image#info", StringComparer.OrdinalIgnoreCase),
                "收藏默认操作把 image#info 写入 FavoriteUnits");
            toolbox = (StackPanel?)Field(editor, "Toolbox")!;
            Check(toolbox.Children.OfType<TextBlock>().Any(t => t.Text.StartsWith("收藏（1）", StringComparison.Ordinal)),
                "收藏区出现「收藏（1）」");
            Check(FindToolboxRow(toolbox, rowStyle, "图片 · 图片信息") != null,
                "收藏区显示操作级行「图片 · 图片信息」");
            imageRow = FindToolboxRow(toolbox, rowStyle, "图片");
            Check(imageRow != null && RowHasText(imageRow, "★"), "模块行 ★ 表示默认操作已收藏");

            // 收藏具体操作（搜索操作行右键「收藏（置顶）」）
            search.Text = "裁剪";
            PumpFor(editor, 320);
            toolbox = (StackPanel?)Field(editor, "Toolbox")!;
            searchCrop = FindToolboxRow(toolbox, rowStyle, "图片 · 裁剪");
            MenuItem? favCrop = searchCrop?.ContextMenu?.Items.OfType<MenuItem>()
                .FirstOrDefault(i => (string?)i.Header == "收藏（置顶）");
            Check(favCrop != null, "具体操作行右键有「收藏（置顶）」");
            favCrop?.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, favCrop));
            PumpFor(editor, 160);
            Check(ReadUiStrings(root, "FavoriteUnits").Contains("image#crop", StringComparer.OrdinalIgnoreCase),
                "收藏具体操作写入 image#crop");
            search.Text = "";
            PumpFor(editor, 350);
            toolbox = (StackPanel?)Field(editor, "Toolbox")!;
            Check(FindToolboxRow(toolbox, rowStyle, "图片 · 裁剪") != null
                  && FindToolboxRow(toolbox, rowStyle, "图片 · 图片信息") != null,
                "清空搜索后收藏区同时显示操作级的两条收藏行");
            Button? favCropRow = FindToolboxRow(toolbox, rowStyle, "图片 · 裁剪");
            if (favCropRow != null)
            {
                int beforeFavClick = live.Steps.Count;
                favCropRow.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(live.Steps.Count == beforeFavClick + 1 && live.Steps[^1].Unit == "image"
                      && StepHasOperation(live.Steps[^1], "crop"),
                    "点顶部收藏行直接插入对应操作 image#crop");
                Check(PumpUntil(editor, () => Field(editor, "_frame") != null, 2500), "点收藏行打开抽屉");
                Call(editor, "CloseDrawer");
                editor.UpdateLayout();
                PumpFor(editor, 60);
            }

            // 取消收藏具体操作
            toolbox = (StackPanel?)Field(editor, "Toolbox")!;
            favCropRow = FindToolboxRow(toolbox, rowStyle, "图片 · 裁剪");
            MenuItem? unfavCrop = favCropRow?.ContextMenu?.Items.OfType<MenuItem>()
                .FirstOrDefault(i => (string?)i.Header == "取消收藏");
            Check(unfavCrop != null, "收藏行右键有「取消收藏」");
            unfavCrop?.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, unfavCrop));
            PumpFor(editor, 160);
            Check(!ReadUiStrings(root, "FavoriteUnits").Contains("image#crop", StringComparer.OrdinalIgnoreCase),
                "取消收藏移除 image#crop");
            toolbox = (StackPanel?)Field(editor, "Toolbox")!;
            Check(toolbox.Children.OfType<TextBlock>().Any(t => t.Text.StartsWith("收藏（1）", StringComparison.Ordinal)),
                "取消收藏后收藏区只剩默认操作一条（最近使用仍可显示该操作行）");
            Button? stillFavoriteCrop = FindToolboxRow(toolbox, rowStyle, "图片 · 裁剪");
            Check(stillFavoriteCrop == null
                  || stillFavoriteCrop.ContextMenu?.Items.OfType<MenuItem>()
                      .All(i => (string?)i.Header != "取消收藏") != false,
                "取消收藏后该行不再是收藏项（若仍在最近使用则菜单无「取消收藏」）");

            // --- 8）拖拽：模块行拖入默认操作（不开抽屉）+ suppress click 不双插；内联操作行拖拽对应操作 ---
            toolbox = (StackPanel?)Field(editor, "Toolbox")!;
            imageRow = FindToolboxRow(toolbox, rowStyle, "图片");
            Check(imageRow != null, "拖拽测试找到图片模块行");
            if (imageRow != null)
            {
                int beforeDrag = live.Steps.Count;
                DropToolboxRowToEnd(editor, imageRow, live);
                Check(live.Steps.Count == beforeDrag + 1 && live.Steps[^1].Unit == "image"
                      && StepHasOperation(live.Steps[^1], "info"),
                    "拖拽模块行到末尾插入默认操作 image#info");
                Check(Field(editor, "_frame") == null, "拖拽模块行不开参数抽屉");
                imageRow.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(live.Steps.Count == beforeDrag + 1, "拖拽后补发 Click 被 _suppressUnitClick 吞掉，不双插");
                PumpFor(editor, 220);
                Check(live.Steps.Count == beforeDrag + 1 && Field(editor, "_frame") == null,
                    "拖拽 suppress 清除后仍只有一步、无抽屉");
            }

            // 展开后具体操作行拖拽目标 entry 是 image#crop（不是默认操作）
            toolbox = (StackPanel?)Field(editor, "Toolbox")!;
            imageRow = FindToolboxRow(toolbox, rowStyle, "图片");
            Button? reopenArrow = imageRow == null ? null : ToolboxArrowOf(imageRow, arrowStyle);
            reopenArrow?.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            PumpFor(editor, 60);
            toolbox = (StackPanel?)Field(editor, "Toolbox")!;
            cropRow = FindToolboxRow(toolbox, rowStyle, "裁剪");
            Check(cropRow != null, "展开后找到内联操作行「裁剪」");
            if (cropRow != null)
            {
                cropRow.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
                {
                    RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent,
                    Source = cropRow,
                });
                object? dragEntry = Field(editor, "_unitEntry");
                string dragToken = dragEntry == null ? "" : Prop(dragEntry, "Token") as string ?? "";
                Check(dragToken == "image#crop", $"内联操作行拖拽绑定具体 token（实际「{dragToken}」）");
                Call(editor, "CancelUnitDrag");
                int beforeCropDrag = live.Steps.Count;
                DropToolboxRowToEnd(editor, cropRow, live);
                Check(live.Steps.Count == beforeCropDrag + 1 && live.Steps[^1].Unit == "image"
                      && StepHasOperation(live.Steps[^1], "crop") && Field(editor, "_frame") == null,
                    "拖拽内联操作行到末尾插入具体操作 image#crop（不开抽屉）");
                PumpFor(editor, 220);
            }

            // --- 9）分类折叠 / 全部展开收起 / 分类导航控件 ---
            toolbox = (StackPanel?)Field(editor, "Toolbox")!;
            imageRow = FindToolboxRow(toolbox, rowStyle, "图片");
            Button? collapseArrow = imageRow == null ? null : ToolboxArrowOf(imageRow, arrowStyle);
            collapseArrow?.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            PumpFor(editor, 60);
            var collapseAll = (Button?)Field(editor, "CollapseAllButton");
            var expandAll = (Button?)Field(editor, "ExpandAllButton");
            collapseAll?.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            PumpFor(editor, 40);
            toolbox = (StackPanel?)Field(editor, "Toolbox")!;
            Check(FindToolboxRow(toolbox, rowStyle, "图片") == null
                  && FindToolboxRow(toolbox, rowStyle, "浏览器") == null,
                "「全部收起」折叠所有分类后分类模块行全部隐藏");
            expandAll?.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            PumpFor(editor, 80);
            toolbox = (StackPanel?)Field(editor, "Toolbox")!;
            Check(FindToolboxRow(toolbox, rowStyle, "图片") != null
                  && FindToolboxRow(toolbox, rowStyle, "浏览器") != null
                  && FindToolboxRow(toolbox, rowStyle, "等待") != null,
                "「全部展开」恢复各分类模块/例外行");
            var navHost = (StackPanel?)Field(editor, "CategoryNavHost");
            Check(navHost != null && navHost.Children.OfType<Button>().Count() >= 2,
                "分类导航条仍生成分类定位按钮");
            Button? imageNav = navHost?.Children.OfType<Button>()
                .FirstOrDefault(b => b.ToolTip?.ToString()?.Contains("屏幕与图片", StringComparison.Ordinal) == true);
            if (imageNav != null)
            {
                imageNav.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                PumpFor(editor, 40);
                Check(true, "点分类导航按钮不报错（只定位不筛选）");
            }
        }
        finally
        {
            if (editor != null)
            {
                editor.GetType().GetField("_saved", Any)?.SetValue(editor, true);
                try { editor.Close(); } catch { /* 已关闭不影响收尾 */ }
            }
            ConfigStore.UsePathOnly(previousConfigPath);
            ResetToolboxStaticPrefs();
            try { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); }
            catch { /* 临时目录清理失败不影响断言 */ }
        }
    }

    private static void ResetToolboxStaticPrefs()
    {
        BindingFlags flags = Any | BindingFlags.Static;
        Type type = typeof(ActionEditorWindow);
        foreach (string name in new[]
                 {
                     "_toolboxPrefs", "_toolboxCollapsed", "_favoriteUnits", "_recentUnits",
                     "_toolboxExpandedUnits",
                 })
            type.GetField(name, flags)?.SetValue(null, null);
    }

    private static List<Button> ToolboxRowButtons(StackPanel toolbox, object style)
    {
        var rows = new List<Button>();
        foreach (UIElement child in toolbox.Children)
        {
            if (child is Button button && ReferenceEquals(button.Style, style))
            {
                rows.Add(button);
            }
            else if (child is Grid grid)
            {
                foreach (Button nested in grid.Children.OfType<Button>())
                    if (ReferenceEquals(nested.Style, style)) rows.Add(nested);
            }
        }
        return rows;
    }

    private static Button? ToolboxArrowOf(Button main, object arrowStyle)
    {
        if (main.Parent is not Grid grid) return null;
        return grid.Children.OfType<Button>()
            .FirstOrDefault(b => !ReferenceEquals(b, main) && ReferenceEquals(b.Style, arrowStyle));
    }

    private static Button? FindToolboxRow(StackPanel toolbox, object style, string exactText) =>
        ToolboxRowButtons(toolbox, style)
            .FirstOrDefault(b => TextsIn(b.Content as DependencyObject).Contains(exactText));

    private static bool RowHasText(Button row, string text) =>
        TextsIn(row.Content as DependencyObject).Contains(text);

    private static string RowText(Button row) =>
        string.Join(" ", TextsIn(row.Content as DependencyObject));

    private static List<string> TextsIn(DependencyObject? node)
    {
        var texts = new List<string>();
        Collect(node, texts);
        return texts;

        static void Collect(DependencyObject? current, List<string> acc)
        {
            switch (current)
            {
                case null:
                    return;
                case TextBlock tb:
                    acc.Add(tb.Text);
                    return;
                case Panel panel:
                    foreach (UIElement child in panel.Children) Collect(child, acc);
                    return;
                case Decorator decorator:
                    Collect(decorator.Child, acc);
                    return;
                case ContentControl { Content: DependencyObject content }:
                    Collect(content, acc);
                    return;
                case ContentControl { Content: string text }:
                    acc.Add(text);
                    return;
            }
        }
    }

    private static bool StepHasOperation(Step step, string operation) =>
        step.In.TryGetValue("operation", out StepArg? arg)
        && string.Equals(arg.Literal.AsText(), operation, StringComparison.Ordinal);

    private static string[] ReadUiStrings(string root, string property)
    {
        string path = Path.Combine(root, "configs", "ui.json");
        if (!File.Exists(path)) return Array.Empty<string>();
        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(path));
        if (!doc.RootElement.TryGetProperty(property, out JsonElement element)
            || element.ValueKind != JsonValueKind.Array)
            return Array.Empty<string>();
        return element.EnumerateArray().Select(e => e.GetString() ?? "").ToArray();
    }

    /// <summary>模拟一次工具箱行拖拽松手：预览按下记录默认/操作 entry，直接放到根列表末尾（openDrawer:false）。</summary>
    private static void DropToolboxRowToEnd(ActionEditorWindow editor, Button source, ActionProgram live)
    {
        source.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
        {
            RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent,
            Source = source,
        });
        Type spotType = typeof(ActionEditorWindow).GetNestedType("DropSpot", BindingFlags.NonPublic)
                        ?? throw new InvalidOperationException("找不到 DropSpot");
        object spot = Activator.CreateInstance(spotType,
            new object?[] { live.Steps, live.Steps.Count, 0, null, true })!;
        editor.GetType().GetField("_unitDrop", Any)?.SetValue(editor, spot);
        editor.GetType().GetField("_unitDragging", Any)?.SetValue(editor, true);
        var up = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
        {
            RoutedEvent = UIElement.PreviewMouseLeftButtonUpEvent,
            Source = source,
        };
        Call(editor, "OnUnitDragUp", editor, up);
    }
}
