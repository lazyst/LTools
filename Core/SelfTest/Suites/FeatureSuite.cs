using System;
using System.Collections.Generic;
using System.Linq;
using LTools.Features.Builtin;

namespace LTools.Core.SelfTest;

/// <summary>
/// 内置功能目录的分组（<see cref="FeatureDef.Category"/>）：面板右键 / 「＋」添加菜单的层级全靠它，
/// 分类写漏了、写重了、或者同组内同一分类被拆成两段，菜单里立刻就能看出来。
/// </summary>
/// <remarks>真菜单结构由 <c>tests/PanelDragSmoke</c> 覆盖，这里只断言数据。</remarks>
internal static class FeatureSuite
{
    public static void Register(List<SelfTestCase> cases)
    {
        cases.Add(new("features", "目录：每条功能都有分类，同一分类连续写、一段不超过 12 条", Layout));
        cases.Add(new("features", "目录：LTools 功能按六个模块分（顺序固定）", LtoolsGroups));
        cases.Add(new("features", "菜单分组：按分类切出来，顺序就是目录顺序", Grouping));
        cases.Add(new("features", "面板「内置功能」页：九条入口、顺序固定、分类连续", FeaturesPage));
    }

    private static void Layout()
    {
        foreach (var group in new[] { FeatureGroup.Common, FeatureGroup.Ltools })
        {
            var defs = FeatureCatalog.InGroup(group).ToList();
            string label = FeatureCatalog.GroupName(group);
            Check.True(defs.Count > 0, $"{label} 有条目");

            foreach (var def in defs)
            {
                // 空分类会直接挂在父项上（等于没分），名字太长会把菜单撑得很宽
                Check.True(def.Category.Length > 0, $"{def.Id} 写了分类");
                Check.True(def.Category.Length <= 6, $"{def.Id} 的分类名要短（{def.Category}）");
            }

            // 同一分类必须连续：菜单顺序 = 目录顺序，中间插一条会让同一分类出现两次
            var seen = new HashSet<string>(StringComparer.Ordinal);
            string? current = null;
            foreach (var def in defs)
            {
                if (def.Category == current) continue;
                Check.False(seen.Contains(def.Category),
                    $"{label} 的「{def.Category}」只出现一段（{def.Id} 又回到了前面的分类）");
                seen.Add(def.Category);
                current = def.Category;
            }

            foreach (var byCategory in defs.GroupBy(d => d.Category))
            {
                Check.True(byCategory.Count() <= 12,
                    $"{label} 的「{byCategory.Key}」不超过 12 条（{byCategory.Count()}）");
            }
        }
    }

    private static void LtoolsGroups()
    {
        // 顺序就是菜单里的顺序：面板与窗口 → 截图 → 贴图 → 画布与历史 → 录制与指南 → 系统
        var expected = new[] { "面板与窗口", "截图", "贴图", "画布与历史", "录制与指南", "系统" };
        var actual = FeatureCatalog.InGroup(FeatureGroup.Ltools)
            .Select(d => d.Category)
            .Distinct()
            .ToList();

        Check.Equal(string.Join(",", expected), string.Join(",", actual), "六个模块且顺序固定");
    }

    private static void Grouping()
    {
        // 菜单与动作池选择器都按这个顺序走：分类第一次出现的顺序 = 菜单顺序
        var groups = FeatureCatalog.InGroup(FeatureGroup.Ltools)
            .GroupBy(d => d.Category)
            .Select(g => (g.Key, Names: string.Join(",", g.Select(d => d.Name))))
            .ToList();

        Check.Equal("面板与窗口", groups[0].Key, "第一组是面板与窗口");
        Check.Equal("打开超级面板,打开暂存区,打开速记,打开设置,局域网共享,键鼠宏,辅助工具",
            groups[0].Names, "面板与窗口里的顺序");

        Check.Equal("截图", groups[1].Key, "第二组是截图");
        Check.Equal(10, groups[1].Names.Split(',').Length, "截图一组 10 条（再多就该再拆了）");

        Check.Equal("贴图", groups[2].Key, "第三组是贴图");
        Check.Equal(4, groups[2].Names.Split(',').Length, "贴图一组 4 条");

        Check.Equal("画布与历史", groups[3].Key, "第四组是画布与历史");
        Check.Equal("录制与指南", groups[4].Key, "第五组是录制与指南");
        Check.Equal("录制键鼠宏,录制操作指南,操作指南", groups[4].Names, "录制与指南里的顺序");

        Check.Equal("系统", groups[5].Key, "第六组是系统");
        Check.Equal("停止当前动作,暂停 / 恢复全局快捷键,切换 CapsLock 修饰键,打开日志目录,退出 LTools",
            groups[5].Names, "系统里的顺序（停止在前）");

        // 常用功能那边照旧按自己的分类走，别被这次改动带跑
        var common = FeatureCatalog.InGroup(FeatureGroup.Common).Select(d => d.Category).Distinct().ToList();
        Check.True(common.Contains("工具") && common.Contains("屏幕"), "常用功能的分类还在");
    }

    /// <summary>
    /// 面板左栏「内置功能」页：只列会开窗口的那几条，顺序 = 页面顺序，分类必须连续
    /// （页面按分类插小标题，同一分类分成两段就会出两个标题）。
    /// </summary>
    private static void FeaturesPage()
    {
        var items = FeatureCatalog.OnFeaturesPage;
        Check.Equal("采集历史,贴图管理,打开速记,打开设置,局域网共享,键鼠宏,辅助工具,操作指南",
            string.Join(",", items.Select(d => d.Name)), "内置功能页的八条与顺序");

        var seen = new HashSet<string>(StringComparer.Ordinal);
        string? current = null;
        foreach (var def in items)
        {
            Check.True(def.Group == FeatureGroup.Ltools, $"{def.Id} 属于 LTools 功能");
            Check.True(FeatureCatalog.Find(def.Id) == def, $"{def.Id} 就在目录里（页面不另造条目）");
            if (def.Category == current) continue;
            Check.False(seen.Contains(def.Category), $"「{def.Category}」在页面上只有一段（{def.Id} 又绕回去了）");
            seen.Add(def.Category);
            current = def.Category;
        }

        // 一下就做完的动作不进这一页：截图 / 贴图 / 录制 / 停止 / 退出；
        // 「运行中的动作」的数据在提权执行器，宿主页里开出来是空的，也不进。
        var ids = items.Select(d => d.Id).ToList();
        foreach (string id in new[]
                 {
                     "common.capture", "ltools.captureCopy", "ltools.pinToggleAll",
                     "ltools.record", "ltools.exit", "ltools.runs",
                 })
            Check.False(ids.Contains(id), $"{id} 不该进内置功能页");
    }
}
