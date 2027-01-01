using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using LTools.Config;
using LTools.Core.Actions;
using LTools.Views;

namespace LTools.Core.SelfTest;

/// <summary>
/// 编辑器试运行面板的显示逻辑：变量快照的空值占位、「上次」对比、面板高度边界。
/// </summary>
/// <remarks>
/// 只测纯函数（<see cref="SnapshotRow.Build"/> / <see cref="RunPanelSize"/>），
/// 不建窗口、不碰 Dispatcher。
/// </remarks>
internal static class EditorDisplaySuite
{
    public static void Register(List<SelfTestCase> cases)
    {
        cases.Add(new("editorDisplay", "变量快照：空值按类型占位，不显示空白", SnapshotPlaceholders));
        cases.Add(new("editorDisplay", "变量快照：上次为空也算变化", SnapshotPrevious));
        cases.Add(new("editorDisplay", "变量快照：长值截断显示、复制仍是全文", SnapshotClip));
        cases.Add(new("editorDisplay", "变量快照：表头 / 空白行双击不复制", SnapshotCopyGate));
        cases.Add(new("editorDisplay", "试运行面板：高度默认 220，拖动夹在 140–460", RunPanelHeight));
        cases.Add(new("editorDisplay", "试运行面板：高度写进 ui.json", RunPanelHeightPersist));
        cases.Add(new("editorDisplay", "左右栏收起状态写进 ui.json", PaneCollapsePersist));
        cases.Add(new("editorDisplay", "切走自动保存开关：默认开启、写进 ui.json 可往返", AutoSaveOnLeavePersist));
        cases.Add(new("editorDisplay", "工具箱展开模块：ui.json 字段默认值 / 校验 / 往返", ToolboxExpandedUnitsPersist));
        cases.Add(new("editorDisplay", "动作 / 子动作名称：空白拦保存，文案区分两者", ActionNameValidation));
    }

    private static void SnapshotPlaceholders()
    {
        var variables = new Dictionary<string, Value>
        {
            ["emptyText"] = Value.Empty,
            ["emptyList"] = Value.FromList(),
            ["emptyObject"] = Value.FromObject(),
            ["zero"] = Value.FromNumber(0),
            ["flag"] = Value.FromBool(false),
            ["text"] = Value.FromText("你好"),
        };

        List<SnapshotRow> rows = SnapshotRow.Build(variables, null);
        SnapshotRow Row(string name) => rows.First(r => r.Name == name);

        Check.Equal("（空）", Row("emptyText").Value, "空文本显示「（空）」");
        Check.True(Row("emptyText").IsPlaceholder, "空文本标记为占位");
        Check.Equal("", Row("emptyText").CopyValue, "复制仍是空原文，不是占位符");
        Check.Equal("（空列表）", Row("emptyList").Value, "空列表显示「（空列表）」");
        Check.Equal("（空对象）", Row("emptyObject").Value, "空对象显示「（空对象）」");
        Check.Equal("0", Row("zero").Value, "数字 0 是真实值");
        Check.False(Row("zero").IsPlaceholder, "数字 0 不算空");
        Check.Equal("false", Row("flag").Value, "布尔 false 是真实值");
        Check.False(Row("flag").IsPlaceholder, "布尔 false 不算空");
        Check.Equal("你好", Row("text").Value, "非空文本原样显示");
        Check.Equal("你好", Row("text").CopyValue, "双击复制用完整原文");
        Check.Equal("", Row("text").PreviousLine, "没变化时不显示「上次」");
    }

    private static void SnapshotPrevious()
    {
        var variables = new Dictionary<string, Value>
        {
            ["a"] = Value.Empty,
            ["b"] = Value.FromText("新"),
        };
        var previous = new Dictionary<string, string> { ["a"] = "", ["b"] = "旧" };
        List<SnapshotRow> rows = SnapshotRow.Build(variables, previous);

        SnapshotRow a = rows.First(r => r.Name == "a");
        Check.False(a.Changed, "上次也是空，不算变化");
        Check.Equal("（空）", a.Value, "空值仍然有占位");

        SnapshotRow b = rows.First(r => r.Name == "b");
        Check.True(b.Changed, "值变了");
        Check.True(b.ShowPrevious, "变化时多显示一行「上次」");
        Check.Equal("上次：旧", b.PreviousLine, "上次值可读");
        Check.Contains(b.ValueTip, "本次：新", "悬停提示带本次值");
        Check.Contains(b.ValueTip, "上次：旧", "悬停提示带上次值");
    }

    private static void SnapshotClip()
    {
        string longText = new string('x', 400);
        var variables = new Dictionary<string, Value> { ["path"] = Value.FromText(longText) };
        SnapshotRow row = SnapshotRow.Build(variables, null).Single();

        Check.True(row.Value.Length <= 301, "显示值不超过 301 字（300 + 省略号）");
        Check.True(row.Value.EndsWith("…", System.StringComparison.Ordinal), "截断时以省略号结尾");
        Check.Equal(longText, row.CopyValue, "双击复制用完整原文");
    }

    private static void SnapshotCopyGate()
    {
        var row = new SnapshotRow("a", "值", "", false, false, "值");

        Check.Equal("值", SnapshotRow.CopyValueOf(row), "数据行取原文");
        Check.Equal(null, SnapshotRow.CopyValueOf(null), "空白处返回 null");
        Check.Equal(null, SnapshotRow.CopyValueOf("表头"), "表头（字符串）返回 null");
    }

    private static void RunPanelHeight()
    {
        Check.Equal(220d, RunPanelSize.Default, "默认高度 220");
        Check.Equal(RunPanelSize.Min, RunPanelSize.Clamp(10), "拖得太小夹到下限");
        Check.Equal(RunPanelSize.Max, RunPanelSize.Clamp(9999), "拖得太大夹到上限");
        Check.Equal(300d, RunPanelSize.Clamp(300), "范围内原样返回");

        // 比例 ↔ 像素：没记过（0）或量不出中栏高度都回默认值。
        Check.Equal(220d, RunPanelSize.Pixels(0, 700), "没拖过用默认 220");
        Check.Equal(220d, RunPanelSize.Pixels(0.3, 0), "量不出高度也用默认 220");
        Check.Equal(210d, RunPanelSize.Pixels(0.3, 700), "0.3 × 700 = 210");
        Check.Equal(RunPanelSize.Max, RunPanelSize.Pixels(0.9, 700), "比例算出来超过 460 就夹住");
        Check.Equal(RunPanelSize.Min, RunPanelSize.Pixels(0.01, 700), "比例算出来不足 140 就抬到 140");
        Check.Equal(0.3, RunPanelSize.Ratio(210, 700), "210 / 700 存成 0.3");
        Check.Equal(0d, RunPanelSize.Ratio(210, 0), "量不出高度就不记");

        Check.False(RunPanelSize.InRangeRatio(0), "0 = 没记过，不能用");
        Check.True(RunPanelSize.InRangeRatio(0.3), "正常比例能用");
        Check.False(RunPanelSize.InRangeRatio(1.5), "超过整栏的比例不能用");
    }

    private static void RunPanelHeightPersist()
    {
        var cfg = new Config.AppConfig { EditorRunPanelRatio = 0.3 };
        Check.Equal(0.3, Config.ConfigBundle.ToUi(cfg).EditorRunPanelRatio,
            "ToUi 带着面板比例（别被别的界面写入冲掉）");
        Check.Equal(0d, Config.ConfigBundle.ToUi(new Config.AppConfig()).EditorRunPanelRatio,
            "没拖过写 0 = 用默认值");
    }

    private static void PaneCollapsePersist()
    {
        var cfg = new Config.AppConfig { EditorLeftCollapsed = true, EditorRightCollapsed = true };
        Config.UiStateFile ui = Config.ConfigBundle.ToUi(cfg);
        Check.True(ui.EditorLeftCollapsed && ui.EditorRightCollapsed,
            "ToUi 带着左右栏收起状态（别被别的界面写入冲掉）");

        var empty = new Config.UiStateFile();
        Check.False(empty.EditorLeftCollapsed, "ui.json 缺字段时左栏默认展开");
        Check.False(empty.EditorRightCollapsed, "ui.json 缺字段时右栏默认展开");
    }

    private static void AutoSaveOnLeavePersist()
    {
        Check.True(new AppConfig().EditorAutoSaveOnLeave, "配置默认开启切走自动保存");
        Check.True(new UiStateFile().EditorAutoSaveOnLeave, "ui.json 缺字段默认开启切走自动保存");
        Check.True(ConfigBundle.ToUi(new AppConfig()).EditorAutoSaveOnLeave,
            "ToUi 默认带着开启状态（别被别的界面写入冲掉）");
        Check.False(ConfigBundle.ToUi(new AppConfig { EditorAutoSaveOnLeave = false }).EditorAutoSaveOnLeave,
            "ToUi 透传关闭状态");

        string root = Path.Combine(Path.GetTempPath(), "ltools-selftest-editor-autosave-" + Guid.NewGuid().ToString("N")[..8]);
        string anchor = Path.Combine(root, "LTools.json");
        try
        {
            Check.True(UiStore.Read(anchor).EditorAutoSaveOnLeave, "缺 ui.json 时读出来默认开启");
            UiStore.Modify(anchor, ui => ui.EditorAutoSaveOnLeave = false);
            Check.False(UiStore.Read(anchor).EditorAutoSaveOnLeave, "关闭开关写入 ui.json 后读回 false");
            string uiPath = Path.Combine(root, "configs", "ui.json");
            Check.True(File.Exists(uiPath) && File.ReadAllText(uiPath).Contains("\"EditorAutoSaveOnLeave\": false", StringComparison.Ordinal),
                "ui.json 落盘字段为 false");
            UiStore.Modify(anchor, ui => ui.EditorAutoSaveOnLeave = true);
            Check.True(UiStore.Read(anchor).EditorAutoSaveOnLeave, "重新开启写入 ui.json 后读回 true");
        }
        finally
        {
            try { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); }
            catch { /* 临时目录清理失败不影响断言 */ }
        }
    }

    private static void ToolboxExpandedUnitsPersist()
    {
        Check.Equal(0, new UiStateFile().ToolboxExpandedUnits.Count, "ui.json 缺字段时模块展开列表默认空");
        Check.Equal(0, new AppConfig().ToolboxExpandedUnits.Count, "配置默认模块展开列表为空");
        Check.Equal(0, ConfigFieldRules.ValidateUi(new UiStateFile()).Count(i => i.Path == "/toolboxExpandedUnits"),
            "ui.json 默认值通过校验");
        Check.True(ConfigFieldRules.ValidateUi(new UiStateFile { ToolboxExpandedUnits = new List<string> { " " } })
                .Any(i => i.Path.StartsWith("/toolboxExpandedUnits", StringComparison.Ordinal)),
            "ui.json 展开项空白字符串被校验拦下");
        Check.True(ConfigFieldRules.ValidateUi(new UiStateFile { ToolboxExpandedUnits = new List<string> { "image", "browser" } })
                .All(i => i.Path != "/toolboxExpandedUnits"),
            "ui.json 正常模块键通过校验");

        var cfg = new AppConfig { ToolboxExpandedUnits = new List<string> { "image", "browser" } };
        Check.Equal("image,browser", string.Join(",", ConfigBundle.ToUi(cfg).ToolboxExpandedUnits),
            "ToUi 带着模块展开状态（别被别的界面写入冲掉）");

        string root = Path.Combine(Path.GetTempPath(), "ltools-selftest-editor-toolbox-" + Guid.NewGuid().ToString("N")[..8]);
        string anchor = Path.Combine(root, "LTools.json");
        try
        {
            UiStore.Modify(anchor, ui => ui.ToolboxExpandedUnits = new List<string> { "image", "browser" });
            Check.Equal("image,browser", string.Join(",", UiStore.Read(anchor).ToolboxExpandedUnits),
                "模块展开状态写入 ui.json 后读回一致");
            string uiPath = Path.Combine(root, "configs", "ui.json");
            Check.True(File.Exists(uiPath) && File.ReadAllText(uiPath).Contains("\"ToolboxExpandedUnits\"", StringComparison.Ordinal),
                "ui.json 落盘 ToolboxExpandedUnits 字段");
        }
        finally
        {
            try { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); }
            catch { /* 临时目录清理失败不影响断言 */ }
        }
    }

    private static void ActionNameValidation()
    {
        Check.Equal("", ActionNameRules.Normalize(null), "null 名称规范化为空串");
        Check.Equal("", ActionNameRules.Normalize("   \t "), "纯空白名称规范化为空串");
        Check.Equal("财务报表", ActionNameRules.Normalize("  财务报表  "), "名称去首尾空白");

        Check.Equal("给动作起一个名字。", ActionNameRules.Problem(null, isSubAction: false), "动作空名称提示");
        Check.Equal("给动作起一个名字。", ActionNameRules.Problem("   ", isSubAction: false), "动作纯空白提示");
        Check.Equal("给子动作起一个名字。", ActionNameRules.Problem("", isSubAction: true), "子动作空名称提示");
        Check.Equal("给子动作起一个名字。", ActionNameRules.Problem("\t\n", isSubAction: true), "子动作纯空白提示");
        Check.Equal(null, ActionNameRules.Problem("  动作  ", isSubAction: false), "非空动作名称通过");
        Check.Equal(null, ActionNameRules.Problem("子动作", isSubAction: true), "非空子动作名称通过");
    }
}
