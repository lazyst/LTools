using System;
using System.Collections.Generic;
using System.Linq;
using LTools.Config;
using LTools.Core.Storage;
using LTools.Features;
using LTools.Features.Panel;
using LTools.Features.Tray;

namespace LTools.Core.SelfTest;

/// <summary>
/// 托盘菜单的纯逻辑：默认条目、归一化（失效引用 / 分隔线 / 上限）、标题、配置往返，
/// 以及删除动作时清掉托盘引用。真菜单的条目与鼠标悬停靠 <c>tests/CaptureOverlaySmoke</c> 的 <c>tray</c> 段。
/// </summary>
internal static class TrayMenuSuite
{
    public static void Register(List<SelfTestCase> cases)
    {
        cases.Add(new("tray", "默认菜单：录制操作指南在列、退出不写进配置", Defaults));
        cases.Add(new("tray", "归一化：null / 空列表 / 失效引用 / 分隔线 / 上限", Normalize));
        cases.Add(new("tray", "条目标题：功能带参数摘要、动作名、命令名", Titles));
        cases.Add(new("tray", "ui.json 往返：TrayMenu 原样带走", ConfigRoundTrip));
        cases.Add(new("tray", "删除动作：托盘菜单里的动作条目一起清掉", RemoveActionReference));
        cases.Add(new("tray", "面板默认分组名是「开始」", PanelDefaultGroupName));
        cases.Add(new("tray", "录制动态标题：纯文字无双点前缀", RecordDynamicTitles));
    }

    private static void RecordDynamicTitles()
    {
        string[] titles =
        {
            TrayMenu.DynamicFeatureTitle("ltools.record", false)!,
            TrayMenu.DynamicFeatureTitle("ltools.record", true)!,
            TrayMenu.DynamicFeatureTitle("ltools.guide", false)!,
            TrayMenu.DynamicFeatureTitle("ltools.guide", true)!,
        };
        Check.Equal("开始录制键鼠回放", titles[0], "未录制键鼠回放标题");
        Check.Equal("停止录制键鼠回放", titles[1], "录制中键鼠回放标题");
        Check.Equal("开始录制操作指南", titles[2], "未录制操作指南标题");
        Check.Equal("停止录制操作指南", titles[3], "录制中操作指南标题");
        Check.True(titles.All(t => !t.Contains('●') && !t.Contains('■')),
            "动态标题不带 ● / ■（图标槽已保留，避免双点）");
        Check.True(TrayMenu.DynamicFeatureTitle("ltools.note", false) == null, "非录制功能没有动态标题");
    }

    private static void Defaults()
    {
        var defaults = TrayMenuCatalog.Defaults();
        Check.True(defaults.Count > 10, "默认菜单不是空壳");
        Check.True(defaults.Any(i => i.Kind == TrayMenuKinds.Feature && i.Ref == "ltools.guide"),
            "默认菜单包含「录制操作指南」");
        Check.True(defaults.Any(i => i.Kind == TrayMenuKinds.Feature && i.Ref == "ltools.record"),
            "默认菜单保留「录制键鼠回放」");
        Check.True(defaults.Any(i => i.Kind == TrayMenuKinds.Command && i.Ref == TrayMenuCatalog.Screenshot),
            "默认菜单保留「截图」子菜单");
        Check.False(defaults.Any(i => i.Ref.Contains("exit", StringComparison.OrdinalIgnoreCase)),
            "「退出 LTools」固定在菜单最后，不写进 TrayMenu");
        Check.False(defaults[0].Kind == TrayMenuKinds.Separator, "默认菜单不以分隔线开头");
        Check.False(defaults[^1].Kind == TrayMenuKinds.Separator, "默认菜单不以分隔线结尾");
        Check.True(defaults.All(TrayMenuCatalog.IsLive), "默认菜单的每一项都能解析（没有写错的引用 / 命令键）");

        // 每次都是新对象：调用方修改不能污染下一次的默认值
        var copy = TrayMenuCatalog.Defaults();
        copy.Clear();
        Check.True(TrayMenuCatalog.Defaults().Count > 10, "清掉一份默认列表不影响下一次生成");
    }

    private static void Normalize()
    {
        Check.Equal(TrayMenuCatalog.Defaults().Count, TrayMenuCatalog.Normalize(null).Count,
            "null = 默认菜单");

        var empty = TrayMenuCatalog.Normalize(new List<TrayMenuItemFile>());
        Check.Equal(0, empty.Count, "空列表是合法菜单（只剩固定的退出）");

        var raw = new List<TrayMenuItemFile>
        {
            Sep(), Sep(), // 开头的分隔线 / 连续分隔线都不要
            new() { Kind = TrayMenuKinds.Feature, Ref = "  ltools.note  " },
            new() { Kind = TrayMenuKinds.Feature, Ref = "ltools.notARealFeature" },
            new() { Kind = TrayMenuKinds.Command, Ref = TrayMenuCatalog.Screenshot },
            new() { Kind = TrayMenuKinds.Command, Ref = "notARealCommand" },
            new() { Kind = TrayMenuKinds.Action, Ref = "missing-action" },
            Sep(),
            new() { Kind = TrayMenuKinds.Feature, Ref = "ltools.guide" },
            Sep(), Sep(),
        };

        var normalized = TrayMenuCatalog.Normalize(raw);
        Check.Equal(4, normalized.Count, "归一化保留 4 项（功能 / 截图 / 分隔线 / 功能）");
        Check.Equal("ltools.note", normalized[0].Ref, "功能引用去掉首尾空白");
        Check.Equal(TrayMenuKinds.Separator, normalized[2].Kind, "中间的分隔线保留一条");
        Check.Equal("ltools.guide", normalized[3].Ref, "末尾分隔线被去掉");

        var many = Enumerable.Range(0, TrayMenuCatalog.MaxItems + 20)
            .Select(_ => new TrayMenuItemFile { Kind = TrayMenuKinds.Feature, Ref = "ltools.note" })
            .ToList();
        Check.Equal(TrayMenuCatalog.MaxItems, TrayMenuCatalog.Normalize(many).Count,
            "病态长列表截到上限");
    }

    private static void Titles()
    {
        string guide = TrayMenuCatalog.TitleOf(new TrayMenuItemFile
        {
            Kind = TrayMenuKinds.Feature,
            Ref = "ltools.guide",
        });
        Check.Equal("录制操作指南", guide, "功能标题用目录名");

        string capture = TrayMenuCatalog.TitleOf(new TrayMenuItemFile
        {
            Kind = TrayMenuKinds.Feature,
            Ref = "common.capture#source=window",
        });
        Check.Contains(capture, "前台窗口", "带参数的功能标题带参数摘要");

        string command = TrayMenuCatalog.TitleOf(new TrayMenuItemFile
        {
            Kind = TrayMenuKinds.Command,
            Ref = TrayMenuCatalog.Running,
        });
        Check.Equal("运行中的动作", command, "命令标题用命令名");

        string separator = TrayMenuCatalog.TitleOf(Sep());
        Check.Equal("——", separator, "分隔线的展示文本");
    }

    private static void ConfigRoundTrip()
    {
        var cfg = new AppConfig
        {
            TrayMenu = new TrayMenuFile
            {
                Items = new List<TrayMenuItemFile>
                {
                    new() { Kind = TrayMenuKinds.Feature, Ref = "ltools.guide" },
                    new() { Kind = TrayMenuKinds.Separator },
                    new() { Kind = TrayMenuKinds.Action, Ref = "a-test" },
                },
            },
        };

        var ui = ConfigBundle.ToUi(cfg);
        Check.True(ui.TrayMenu != null, "ToUi 带出 TrayMenu");
        Check.Equal(3, ui.TrayMenu?.Items.Count ?? 0, "条目数原样带走");
        Check.Equal("ltools.guide", ui.TrayMenu?.Items[0].Ref, "功能引用原样带走");
        Check.Equal(TrayMenuKinds.Action, ui.TrayMenu?.Items[2].Kind, "动作种类原样带走");

        var empty = ConfigBundle.ToUi(new AppConfig());
        Check.True(empty.TrayMenu == null, "没改过的配置保持 null（走默认菜单）");
    }

    private static void RemoveActionReference()
    {
        const string id = "selftest-tray-action";
        ActionRegistry.Register(new ActionDto { Id = id, Name = "测试动作" });
        try
        {
            Check.True(TrayMenuCatalog.Normalize(new List<TrayMenuItemFile>
            {
                new() { Kind = TrayMenuKinds.Action, Ref = id },
            }).Count == 1, "已注册动作的托盘条目算活项");

            var file = new UiStateFile
            {
                TrayMenu = new TrayMenuFile
                {
                    Items = new List<TrayMenuItemFile>
                    {
                        new() { Kind = TrayMenuKinds.Action, Ref = id },
                        new() { Kind = TrayMenuKinds.Feature, Ref = "ltools.guide" },
                        new() { Kind = TrayMenuKinds.Command, Ref = TrayMenuCatalog.Running },
                        new() { Kind = TrayMenuKinds.Separator },
                    },
                },
            };
            ActionRemoval.RemoveFromTrayMenu(file, id);
            Check.Equal(3, file.TrayMenu?.Items.Count ?? 0, "只删动作条目，功能 / 命令 / 分隔线不碰");
            Check.False(file.TrayMenu!.Items.Any(i => i.Ref == id), "动作条目确实没了");
        }
        finally
        {
            ActionRegistry.Remove(id);
        }

        Check.True(TrayMenuCatalog.Normalize(new List<TrayMenuItemFile>
        {
            new() { Kind = TrayMenuKinds.Action, Ref = id },
        }).Count == 0, "动作没了，托盘条目在归一化时被丢掉");
    }

    private static void PanelDefaultGroupName()
    {
        Check.Equal("开始", PanelLibrary.NewGroup().Name, "新建分组的默认名");

        var panel = new PanelConfig();
        panel.Global.Scenes.Add(new PanelSceneDto
        {
            Id = "scene",
            Name = "默认",
            Groups = new List<PanelGroupDto> { new() { Id = "group", Name = " " } },
        });
        PanelLibrary.Normalize(panel);
        Check.Equal("开始", panel.Global.Scenes[0].Groups[0].Name, "空白分组名补成「开始」");
    }

    private static TrayMenuItemFile Sep() => new() { Kind = TrayMenuKinds.Separator };
}
