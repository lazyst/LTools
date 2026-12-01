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
        // 顺序就是菜单里的顺序：面板与窗口 → 截图 → 贴图 → 图片工具 → 画布与历史 → 录制与指南 → 系统
        var expected = new[] { "面板与窗口", "截图", "贴图", "图片工具", "画布与历史", "录制与指南", "系统" };
        var actual = FeatureCatalog.InGroup(FeatureGroup.Ltools)
            .Select(d => d.Category)
            .Distinct()
            .ToList();

        Check.Equal(string.Join(",", expected), string.Join(",", actual), "七个模块且顺序固定");
    }

    private static void Grouping()
    {
        // 菜单与动作池选择器都按这个顺序走：分类第一次出现的顺序 = 菜单顺序
        var groups = FeatureCatalog.InGroup(FeatureGroup.Ltools)
            .GroupBy(d => d.Category)
            .Select(g => (g.Key, Names: string.Join(",", g.Select(d => d.Name))))
            .ToList();

        Check.Equal("面板与窗口", groups[0].Key, "第一组是面板与窗口");
        Check.Equal("打开超级面板,打开暂存区,打开速记,打开设置,局域网共享,键鼠回放,辅助工具",
            groups[0].Names, "面板与窗口里的顺序");

        Check.Equal("截图", groups[1].Key, "第二组是截图");
        Check.Equal(10, groups[1].Names.Split(',').Length, "截图一组 10 条（再多就该再拆了）");

        Check.Equal("贴图", groups[2].Key, "第三组是贴图");
        Check.Equal(4, groups[2].Names.Split(',').Length, "贴图一组 4 条");

        Check.Equal("图片工具", groups[3].Key, "第四组是图片工具");
        Check.Equal("图片编辑,切图,拼图", groups[3].Names, "图片工具里的顺序（编辑 → 切图 → 拼图）");

        Check.Equal("画布与历史", groups[4].Key, "第五组是画布与历史");
        Check.Equal("录制与指南", groups[5].Key, "第六组是录制与指南");
        Check.Equal("录制键鼠回放,录制操作指南,操作指南", groups[5].Names, "录制与指南里的顺序");

        Check.Equal("系统", groups[6].Key, "第七组是系统");
        Check.Equal("停止当前动作,暂停 / 恢复全局快捷键,切换 CapsLock 修饰键,打开日志目录,退出 LTools",
            groups[6].Names, "系统里的顺序（停止在前）");

        // 常用功能那边照旧按自己的分类走，别被这次改动带跑
        var common = FeatureCatalog.InGroup(FeatureGroup.Common).Select(d => d.Category).Distinct().ToList();
        Check.True(common.Contains("工具") && common.Contains("屏幕"), "常用功能的分类还在");
    }

    /// <summary>
    /// 面板左栏「内置功能」页：分组标题写死在页面清单里，条目都来自目录，
    /// 只收会开窗口的那几条（一下就做完的动作留在磁贴 / 快捷键上）。
    /// </summary>
    private static void FeaturesPage()
    {
        var sections = FeatureCatalog.FeaturesPageSections;

        string Names(IReadOnlyList<string> ids) =>
            string.Join(",", ids.Select(id => FeatureCatalog.Find(id)?.Name ?? "（缺 " + id + "）"));

        Check.Equal(
            "画布与历史:采集历史,全屏画布|贴图:贴图管理|图片工具:图片编辑,切图,拼图|录屏:录屏|"
            + "面板与窗口:打开速记,打开设置,局域网共享,键鼠回放,辅助工具|录制与指南:操作指南",
            string.Join("|", sections.Select(s => s.Title + ":" + Names(s.Ids))),
            "内置功能页的分组标题与条目");

        var ids = sections.SelectMany(s => s.Ids).ToList();
        Check.Equal(ids.Count, ids.Distinct().Count(), "同一功能不会在两节里各出现一次");

        foreach (string id in ids)
        {
            var def = FeatureCatalog.Find(id);
            Check.True(def != null, $"{id} 就在目录里（页面不另造条目）");
            Check.True(FeatureCatalog.OnFeaturesPage.Contains(def!), $"{id} 也在平铺清单里");
        }

        // 一下就做完的动作不进这一页：截图 / 贴图 / 录制宏 / 停止 / 退出；
        // 「运行中的动作」的数据在提权执行器，宿主页里开出来是空的，也不进。
        foreach (string id in new[]
                 {
                     "common.capture", "ltools.captureCopy", "ltools.pinToggleAll",
                     "ltools.record", "ltools.exit", "ltools.runs",
                 })
            Check.False(ids.Contains(id), $"{id} 不该进内置功能页");

        // 2026-12-02：图片编辑 / 切图 / 拼图 / 全屏画布 / 录屏以前面板里根本没有入口
        foreach (string id in new[]
                 {
                     "ltools.imageEdit", "ltools.split", "ltools.collage",
                     "ltools.globalCanvas", "common.record",
                 })
            Check.True(ids.Contains(id), $"{id} 面板里能直接找到");

        // 托盘「截图」子菜单与页面的入口是同一份目录，别再出现「托盘有、面板没有」
        var tray = FeatureCatalog.CaptureMenuOrder.Where(id => id != null).Select(id => id!).ToList();
        Check.True(tray.Contains("ltools.imageEdit") && tray.Contains("ltools.split") && tray.Contains("ltools.collage"),
            "托盘「截图」子菜单也列出图片编辑 / 切图 / 拼图");
        Check.True(tray.All(id => FeatureCatalog.Find(id) != null), "托盘清单里的 Id 全在目录里");
    }
}
