using LTools.Core;

namespace LTools.Core.SelfTest;

/// <summary>
/// 设置左栏的分组表（<see cref="SettingsNav"/>）：归属、组内顺序、守卫与改名后的搜索词。
/// 不碰 WPF——真机左栏与页面可见性由 <c>tests/CaptureOverlaySmoke</c> 的 nav 段断言。
/// </summary>
internal static class SettingsNavSuite
{
    public static void Register(List<SelfTestCase> cases)
    {
        cases.Add(new("settings", "设置分组：每个设置项恰好归属一个分组（无孤项 / 无重复）", EveryPageOnce));
        cases.Add(new("settings", "设置分组：左栏叶名可区分（除各组默认页外不重名）", UniqueLeafLabels));
        cases.Add(new("settings", "设置分组：搬动后的归属与组内顺序", Placement));
        cases.Add(new("settings", "设置分组：父项 tag 与页面 tag 不撞车", GroupTags));
        cases.Add(new("settings", "设置分组：改名后旧词搜不到、新词搜得到", RenamedKeywords));
    }

    /// <summary>守卫：注册表自洽（分组非空、页唯一、子页键唯一），且每页恰好出现一次。</summary>
    private static void EveryPageOnce()
    {
        IReadOnlyList<string> errors = SettingsNav.Validate();
        Check.True(errors.Count == 0, "分组表守卫通过：" + (errors.Count == 0 ? "" : string.Join("；", errors)));

        foreach (SettingsNavPage page in SettingsNav.Pages)
        {
            int owners = SettingsNav.Groups.Count(g => g.Pages.Any(p => p.Tag == page.Tag));
            Check.Equal(1, owners, "「" + page.Label + "」恰好归属一个分组");
            Check.True(SettingsNav.GroupOfPage(page.Tag) != null, "「" + page.Label + "」能找到所属分组");
        }

        // 分组标题不能重复
        var labels = SettingsNav.Groups.Select(g => g.Label).ToList();
        Check.Equal(labels.Count, labels.Distinct(StringComparer.Ordinal).Count(), "分组标题不重复");
    }

    /// <summary>
    /// 左栏叶名要能区分。各组默认页的「常规 / 设置」是同一含义（这一组的常规设置），允许重复；
    /// 其它同名（「键鼠回放」就踩过：录制与回放的全局默认 vs 热键里的录制 / 停止键）会让人分不清。
    /// </summary>
    private static void UniqueLeafLabels()
    {
        foreach (var dup in SettingsNav.Pages.GroupBy(p => p.Label, StringComparer.Ordinal)
                     .Where(g => g.Count() > 1))
        {
            string where = string.Join(" / ", dup.Select(p => SettingsNav.TitleOf(p.Tag)));
            Check.True(dup.All(IsGenericDefaultPage),
                "左栏叶名「" + dup.Key + "」重名（" + where + "）只允许出现在各组默认页");
        }
    }

    /// <summary>各组默认页的通用叫法：同一名字只在「这一组的常规设置」这一个含义上重复。</summary>
    private static bool IsGenericDefaultPage(SettingsNavPage page)
    {
        if (page.Label is not ("常规" or "设置")) return false;
        SettingsNavGroup? group = SettingsNav.GroupOfPage(page.Tag);
        return group != null && group.DefaultPage.Tag == page.Tag;
    }

    /// <summary>用户定的归属与组内顺序：改动这张表时先看这里。</summary>
    private static void Placement()
    {
        // 动作 → 动作管理 / 动作组 / 子动作库 / 暂存区
        Check.Equal(SettingsNav.FamilyAction, SettingsNav.FamilyOf("actions"), "动作管理归「动作」");
        Check.Equal(SettingsNav.FamilyAction, SettingsNav.FamilyOf("actiongroups"), "动作组归「动作」");
        Check.Equal(SettingsNav.FamilyAction, SettingsNav.FamilyOf("subactions"), "子动作库归「动作」");
        Check.Equal(SettingsNav.FamilyAction, SettingsNav.FamilyOf("stash"), "暂存区归「动作」");
        Check.Equal("actions,actiongroups,subactions,stash", Tags(SettingsNav.FamilyAction), "「动作」组内顺序按重要性");

        // 录制与回放 → 操作指南 / 键鼠回放
        Check.Equal(SettingsNav.FamilyReplay, SettingsNav.FamilyOf("guides"), "操作指南归「录制与回放」");
        Check.Equal(SettingsNav.FamilyReplay, SettingsNav.FamilyOf("macros"), "键鼠回放归「录制与回放」");
        Check.Equal("guides,macros", Tags(SettingsNav.FamilyReplay), "「录制与回放」组内顺序按重要性");

        // 通用 → 常规 / 托盘菜单 / 终端路径 / 快速搜索/打开
        Check.Equal(SettingsNav.FamilyCommon, SettingsNav.FamilyOf("general"), "常规页归「通用」");
        Check.Equal(SettingsNav.FamilyCommon, SettingsNav.FamilyOf("tray"), "托盘菜单归「通用」");
        Check.Equal(SettingsNav.FamilyCommon, SettingsNav.FamilyOf("terminals"), "终端路径归「通用」");
        Check.Equal(SettingsNav.FamilyCommon, SettingsNav.FamilyOf("quicksearch"), "快速搜索/打开归「通用」");
        Check.Equal("general,tray,terminals,quicksearch", Tags(SettingsNav.FamilyCommon), "「通用」组内顺序按重要性");

        // 连接 → AI 助手 / 本地接口 / 审计 / 翻译配置 / 浏览器连接
        Check.Equal(SettingsNav.FamilyLink, SettingsNav.FamilyOf("link-translation"), "翻译配置归「连接」");
        Check.Equal(SettingsNav.FamilyLink, SettingsNav.FamilyOf("browser"), "浏览器连接归「连接」");
        Check.Equal("link-mcp,link-api,link-audit,link-translation,browser", Tags(SettingsNav.FamilyLink),
            "「连接」组内顺序按重要性");

        // 旧位置不再有它们：父项 / 其它分组里都找不到
        Check.False(SettingsNav.Groups.Any(g => g.Key != SettingsNav.FamilyCommon
                                                 && g.Pages.Any(p => p.Tag is "tray" or "terminals" or "quicksearch")),
            "托盘菜单 / 终端路径 / 快速搜索/打开不在别处");
        Check.False(SettingsNav.Groups.Any(g => g.Key != SettingsNav.FamilyAction
                                                 && g.Pages.Any(p => p.Tag is "actions" or "actiongroups" or "subactions" or "stash")),
            "动作管理 / 动作组 / 子动作库 / 暂存区不在别处");
        Check.False(SettingsNav.Groups.Any(g => g.Key != SettingsNav.FamilyReplay
                                                 && g.Pages.Any(p => p.Tag is "guides" or "macros")),
            "操作指南 / 键鼠回放不在别处");
        Check.False(SettingsNav.Groups.Any(g => g.Key != SettingsNav.FamilyLink
                                                 && g.Pages.Any(p => p.Tag is "browser" or "link-translation")),
            "翻译配置 / 浏览器连接不在别处");

        // 单项分组仍是一级页（没有二级下拉）
        foreach (string tag in new[] { "ocr", "triggers", "backup", "trash", "about" })
        {
            Check.False(SettingsNav.IsGroupTag(tag), "「" + SettingsNav.TitleOf(tag) + "」不是父项");
            Check.True(SettingsNav.FamilyOf(tag) == null, "「" + SettingsNav.TitleOf(tag) + "」仍是一级页");
        }
    }

    /// <summary>父项 tag 只属于分组、不与任何页面 tag 相同；父项点进去一定有个默认子页。</summary>
    private static void GroupTags()
    {
        foreach (SettingsNavGroup group in SettingsNav.Families)
        {
            Check.True(SettingsNav.IsGroupTag(group.Key), "「" + group.Label + "」的父项 tag 能识别");
            Check.False(SettingsNav.PageOf(group.Key) != null, "「" + group.Label + "」父项 tag 不是页面 tag");
            Check.True(SettingsNav.DefaultSubPage(group.Key) is { Length: > 0 },
                "「" + group.Label + "」有默认子页");
            Check.Equal(group.Pages[0].Tag, SettingsNav.TagOf(group.Key, group.Pages[0].SubPage),
                "「" + group.Label + "」默认子页能反向找到 tag");
        }

        // 每个组内页都能从分组键 + 子页键回到自己的 tag
        foreach (SettingsNavGroup group in SettingsNav.Families)
        {
            foreach (SettingsNavPage page in group.Pages)
            {
                Check.Equal(page.Tag, SettingsNav.TagOf(group.Key, page.SubPage),
                    "「" + group.Label + " · " + page.Label + "」tag 往返一致");
                Check.Equal(page.SubPage, SettingsNav.SubPageOf(page.Tag),
                    "「" + group.Label + " · " + page.Label + "」子页键往返一致");
            }
        }
    }

    /// <summary>「浏览器自动化」改名为「浏览器连接」：旧词不再命中，新词命中导航名。</summary>
    private static void RenamedKeywords()
    {
        int order = 0;
        var entries = SettingsNav.Pages
            .Select(p => new SettingsEntry(p.Tag, SettingsNav.TitleOf(p.Tag), "", p.Label, order++))
            .ToList();

        Check.Equal(0, SettingsSearch.Match(entries, "浏览器自动化").Count, "旧名「浏览器自动化」搜不到");
        Check.Equal(0, SettingsSearch.Match(entries, "自动化").Count, "旧名的词根也不留");
        var hits = SettingsSearch.Match(entries, "浏览器连接");
        Check.Equal(1, hits.Count, "新名「浏览器连接」搜得到一项");
        Check.Equal("browser", hits.Count > 0 ? hits[0].Entry.Tag : "", "命中的是浏览器连接页");
        Check.Equal("连接 · 浏览器连接", SettingsNav.TitleOf("browser"), "页面名带分组前缀");

        // 翻译配置同样是新页，名字与分组都能搜到
        Check.Equal("连接 · 翻译配置", SettingsNav.TitleOf("link-translation"), "翻译配置的页面名");
        Check.True(SettingsSearch.Match(entries, "翻译配置").Count == 1, "「翻译配置」搜得到");

        // 动作组页：标题带「动作 ·」前缀，搜「动作组」能落到这一页
        Check.Equal("动作 · 动作组", SettingsNav.TitleOf("actiongroups"), "动作组的页面名");
        Check.True(SettingsSearch.Match(entries, "动作组").Any(h => h.Entry.Tag == "actiongroups"),
            "「动作组」搜得到动作页里的入口");

        // 暂存区页：标题带「动作 ·」前缀，搜「暂存区」能落到这一页
        Check.Equal("动作 · 暂存区", SettingsNav.TitleOf("stash"), "暂存区的页面名");
        Check.True(SettingsSearch.Match(entries, "暂存区").Any(h => h.Entry.Tag == "stash"),
            "「暂存区」搜得到动作页里的入口");
        Check.True(SettingsSearch.Match(entries, "动作 暂存区").Any(h => h.Entry.Tag == "stash"),
            "「动作 暂存区」按多词也能落到这一页");
    }

    private static string Tags(string family)
    {
        SettingsNavGroup? group = SettingsNav.Groups.FirstOrDefault(g => g.Key == family);
        return group == null ? "" : string.Join(",", group.Pages.Select(p => p.Tag));
    }
}
