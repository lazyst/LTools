using System.Collections.Generic;
using LTools.Features.Guide;
using LTools.Native;

namespace LTools.Core.SelfTest;

/// <summary>
/// 操作指南的纯逻辑：事件 → 步骤的归类（<see cref="GuideCluster"/>）与三种输出
/// （<see cref="GuideDocument"/>）。真抓图 / 真落盘由 <c>tests/GuideSmoke</c> 覆盖。
/// </summary>
internal static class GuideSuite
{
    public static void Register(List<SelfTestCase> cases)
    {
        cases.Add(new("guide", "归类：单击一步、抬起不结束、空白前不拆步", SingleClick));
        cases.Add(new("guide", "归类：同点连按两次算双击（复用第一张图）", DoubleClick));
        cases.Add(new("guide", "归类：间隔够远的两下点击是两步", TwoClicks));
        cases.Add(new("guide", "归类：按下拖开就是拖动，终点跟到最后", Drag));
        cases.Add(new("guide", "归类：点完把鼠标移开不会改判成拖动", ClickThenMove));
        cases.Add(new("guide", "归类：同一窗口的连续滚轮合并成一步", Wheel));
        cases.Add(new("guide", "归类：连续字符合并成输入，停顿后另起一步", Typing));
        cases.Add(new("guide", "归类：Ctrl+字母 / 功能键是快捷键，Shift+字母仍是输入", Shortcuts));
        cases.Add(new("guide", "归类：换了前台窗口就结束上一步", WindowChange));
        cases.Add(new("guide", "正文：Markdown / HTML / 给 AI 的明细", Documents));
        cases.Add(new("guide", "步骤重编号、导出文件夹名、明细文案", Helpers));
    }

    private static void SingleClick()
    {
        var c = new GuideCluster();

        Check.True(c.MouseDown(0, 100, 200, 1, 111, out var closed), "按下开始一步");
        Check.True(closed == null, "第一下没有「上一步」可结束");
        Check.True(c.MouseUp(80, 100, 200, 1) == null, "抬起先不结束（还要等双击判定）");
        Check.True(c.HasPending, "这一步还挂着");

        var step = c.Flush();
        Check.True(step != null, "结束录制时才落成一步");
        Check.Equal(GuideStepKind.Click, step!.Kind, "是点击");
        Check.Equal(0, step.AtMs, "时刻取按下的那一拍");
        Check.Equal(100, step.X, "X");
        Check.Equal(200, step.Y, "Y");
    }

    private static void DoubleClick()
    {
        var c = new GuideCluster();

        Check.True(c.MouseDown(0, 50, 60, 1, 111, out _), "第一下开始一步");
        Check.True(c.MouseUp(60, 50, 60, 1) == null, "第一下抬起");
        Check.False(c.MouseDown(300, 52, 61, 1, 111, out var closed), "第二下并进同一步（不另抓图）");
        Check.True(closed == null, "没有结束上一步");
        c.MouseUp(360, 52, 61, 1);

        var step = c.Flush();
        Check.Equal(GuideStepKind.DoubleClick, step!.Kind, "合成双击");
        Check.Equal(50, step.X, "位置取第一下");
    }

    private static void TwoClicks()
    {
        var c = new GuideCluster();

        Check.True(c.MouseDown(0, 10, 10, 1, 111, out _), "第一下");
        c.MouseUp(40, 10, 10, 1);

        Check.True(c.MouseDown(1000, 400, 300, 1, 111, out var closed), "隔得够远的第二下是新一步");
        Check.True(closed is { Kind: GuideStepKind.Click }, "第一下在这里结束");
        Check.Equal(10, closed!.X, "结束的是第一下");

        var last = c.Flush();
        Check.Equal(400, last!.X, "最后一步是第二下");
    }

    private static void Drag()
    {
        var c = new GuideCluster();

        Check.True(c.MouseDown(0, 10, 10, 1, 111, out _), "按下");
        c.MouseMove(20, 12, 12);           // 没超阈值：仍是点击
        Check.True(c.HasPending, "抖动不算拖动");

        c.MouseMove(60, 120, 90);
        c.MouseMove(90, 200, 160);
        var step = c.MouseUp(120, 200, 160, 1);

        Check.True(step != null, "松动就结束");
        Check.Equal(GuideStepKind.Drag, step!.Kind, "升级成拖动");
        Check.Equal(200, step.ToX, "终点 X 跟到最后");
        Check.Equal(160, step.ToY, "终点 Y 跟到最后");
        Check.Equal(10, step.X, "起点仍是按下的位置");
    }

    private static void ClickThenMove()
    {
        // 用户点完就把鼠标移开是很常见的：松开之后的移动不能把点击改判成拖动。
        var c = new GuideCluster();

        Check.True(c.MouseDown(0, 100, 100, 1, 111, out _), "按下");
        Check.True(c.MouseUp(60, 100, 100, 1) == null, "抬起");
        c.MouseMove(120, 400, 380);
        c.MouseMove(160, 600, 500);

        var step = c.Flush();
        Check.Equal(GuideStepKind.Click, step!.Kind, "还是一步点击");
        Check.Equal(0, step.ToX, "没有被写成拖动（终点保持 0）");

        // 按住期间的抖动（没超过阈值）也还是点击
        var d = new GuideCluster();
        d.MouseDown(0, 200, 200, 1, 111, out _);
        d.MouseMove(40, 206, 205);
        d.MouseUp(70, 206, 205, 1);
        Check.Equal(GuideStepKind.Click, d.Flush()!.Kind, "按住时的小抖动不算拖动");
    }

    private static void Wheel()
    {        var c = new GuideCluster();

        Check.True(c.Wheel(0, 30, 30, 1, 111, out _), "第一格开始一步");
        Check.False(c.Wheel(300, 30, 30, 1, 111, out var closed), "同窗口 800ms 内合并");
        Check.True(closed == null, "没有结束");

        var step = c.Flush();
        Check.Equal(GuideStepKind.Wheel, step!.Kind, "是滚动");
        Check.Equal(2, step.Delta, "两格并成 2");

        // 换窗口就断
        Check.True(c.Wheel(0, 30, 30, 1, 111, out _), "窗口 A");
        Check.True(c.Wheel(100, 30, 30, 1, 222, out var moved), "窗口 B 另起一步");
        Check.True(moved is { Kind: GuideStepKind.Wheel, Delta: 1 }, "窗口 A 那一步带着 1 格结束");
    }

    private static void Typing()
    {
        var c = new GuideCluster();

        Check.True(c.Key(0, 5, 5, 0x41, true, KeyMods.None, 111, out _), "第一个字符开始一步");
        Check.False(c.Key(100, 5, 5, 0x42, true, KeyMods.None, 111, out _), "2s 内继续并进这一步");
        Check.False(c.Key(200, 5, 5, 0x43, true, KeyMods.None, 111, out _), "第三个");

        var step = c.Flush();
        Check.Equal(GuideStepKind.Typing, step!.Kind, "是输入");
        Check.Equal(3, step.Chars, "三个字符");

        // 停顿超过 2s：另起一步
        var d = new GuideCluster();
        Check.True(d.Key(0, 5, 5, 0x41, true, KeyMods.None, 111, out _), "第一段");
        Check.True(d.Key(2500, 5, 5, 0x42, true, KeyMods.None, 111, out var closed), "隔太久了");
        Check.True(closed is { Kind: GuideStepKind.Typing, Chars: 1 }, "上一段带着 1 个字符结束");

        // 退格仍算在这段输入里（不是「一个快捷键」）
        var e = new GuideCluster();
        Check.True(e.Key(0, 5, 5, 0x41, true, KeyMods.None, 111, out _), "打字");
        Check.False(e.Key(100, 5, 5, 0x08, true, KeyMods.None, 111, out _), "退格不另起一步");
        Check.Equal(2, e.Flush()!.Chars, "退格也计一个字符");
    }

    private static void Shortcuts()
    {
        var c = new GuideCluster();

        Check.True(c.Key(0, 5, 5, 0x53, true, KeyMods.Ctrl, 111, out _), "Ctrl+S 开始一步");
        var step = c.Flush();
        Check.Equal(GuideStepKind.Shortcut, step!.Kind, "是快捷键");
        Check.Equal("Ctrl+S", step.Keys, "键名");

        var d = new GuideCluster();
        Check.True(d.Key(0, 5, 5, 0x0D, true, KeyMods.None, 111, out _), "Enter 单独一步");
        Check.Equal("Enter", d.Flush()!.Keys, "回车键名");

        var e = new GuideCluster();
        Check.True(e.Key(0, 5, 5, 0x41, true, KeyMods.Shift, 111, out _), "Shift+字母仍是输入");
        Check.Equal(GuideStepKind.Typing, e.Flush()!.Kind, "大写字母不是快捷键");

        var f = new GuideCluster();
        Check.True(f.Key(0, 5, 5, 0x73, true, KeyMods.Alt | KeyMods.Shift, 111, out _), "Shift+Alt 组合");
        Check.Equal("Shift+Alt+F4", f.Flush()!.Keys, "修饰键按固定顺序排（Ctrl → Shift → Alt → Win）");
    }

    private static void WindowChange()
    {
        var c = new GuideCluster();

        Check.True(c.MouseDown(0, 10, 10, 1, 111, out _), "窗口 A 里点一下");
        c.MouseUp(50, 10, 10, 1);

        Check.True(c.Key(200, 5, 5, 0x41, true, KeyMods.None, 222, out var closed),
            "窗口 B 里打字：开始新的一步");
        Check.True(closed is { Kind: GuideStepKind.Click }, "窗口 A 那一步在换窗口时结束");

        var last = c.Flush();
        Check.Equal(GuideStepKind.Typing, last!.Kind, "新一步是输入");
    }

    private static void Documents()
    {
        var dto = new GuideDto
        {
            Id = "demo",
            Title = "测试指南",
            CreatedAt = "2026-12-01T10:00:00+08:00",
            DurationMs = 90_000,
            Steps =
            {
                new GuideStep
                {
                    Index = 1, Kind = GuideStepKind.Click, X = 1, Y = 2,
                    Text = "点这里", Image = "images/001.png",
                },
                new GuideStep { Index = 2, Kind = GuideStepKind.Shortcut, Keys = "Ctrl+S" },
            },
        };

        string md = GuideDocument.Markdown(dto);
        Check.Contains(md, "# 测试指南", "Markdown 标题");
        Check.Contains(md, "## 步骤 1", "第一步标题");
        Check.Contains(md, "## 步骤 2", "第二步标题");
        Check.Contains(md, "点这里", "说明写进正文");
        Check.Contains(md, "![](images/001.png)", "图片走相对路径");
        Check.Contains(md, "共 2 步", "步数摘要");

        Check.Equal("1 分 30 秒", GuideDocument.Duration(90_000), "时长文案");
        Check.Equal("45 秒", GuideDocument.Duration(45_000), "不到一分钟");
        Check.Equal("不到 1 秒", GuideDocument.Duration(200), "半秒的录制别写成「0 秒」");
        Check.Equal("", GuideDocument.Duration(0), "没录到时长为空");

        // 导出到别处时图片前缀跟着换
        Check.Contains(GuideDocument.Markdown(dto, "C:/out/guide"), "![](C:/out/guide/images/001.png)",
            "导出用绝对目录");

        string html = GuideDocument.Html(dto);
        Check.Contains(html, "<h1>测试指南</h1>", "HTML 标题");
        Check.Contains(html, "点这里", "HTML 说明");
        Check.Contains(html, "images/001.png", "HTML 图片");

        var escaped = new GuideDto
        {
            Title = "<b>标题</b>",
            Steps = { new GuideStep { Index = 1, Kind = GuideStepKind.Click, Text = "a<b" } },
        };
        string esc = GuideDocument.Html(escaped);
        Check.Contains(esc, "&lt;b&gt;标题&lt;/b&gt;", "标题转义");
        Check.Contains(esc, "a&lt;b", "说明转义");

        string ai = GuideDocument.AiText(dto, "C:/guides/demo");
        Check.Contains(ai, "## 操作明细（供 AI）", "AI 附录标题");
        Check.Contains(ai, "| 步骤 | 操作 | 窗口 | 图片 |", "AI 表格表头");
        Check.Contains(ai, "C:/guides/demo/images/001.png", "AI 附录用绝对路径");
        Check.Contains(ai, "点击 (1, 2)", "AI 附录写清坐标");
        Check.Contains(ai, "按键 Ctrl+S", "AI 附录写清快捷键");
    }

    private static void Helpers()
    {
        var dto = new GuideDto
        {
            Steps =
            {
                new GuideStep { Index = 7, Kind = GuideStepKind.Click },
                new GuideStep { Index = 9, Kind = GuideStepKind.Drag },
            },
        };
        GuideStore.Renumber(dto);
        Check.Equal(1, dto.Steps[0].Index, "删步骤后重新从 1 编号");
        Check.Equal(2, dto.Steps[1].Index, "编号连续");

        Check.Equal("操作指南", GuideStore.SafeFolderName("  "), "空标题有兜底");
        Check.Equal("a_b", GuideStore.SafeFolderName("a:b"), "非法字符换掉");

        Check.Equal("点击", GuideStepKinds.Label(GuideStepKind.Click), "点击的中文名");
        Check.Equal("快捷键", GuideStepKinds.Label(GuideStepKind.Shortcut), "快捷键的中文名");
        Check.Equal("从 (1, 2) 拖到 (3, 4)",
            GuideStepKinds.Describe(new GuideStep { Kind = GuideStepKind.Drag, X = 1, Y = 2, ToX = 3, ToY = 4 }),
            "拖动明细");
        Check.Equal("向下滚动 2 格",
            GuideStepKinds.Describe(new GuideStep { Kind = GuideStepKind.Wheel, Delta = -2 }),
            "滚轮明细（负数是向下）");
        Check.Equal("输入 5 个字符（未记录内容）",
            GuideStepKinds.Describe(new GuideStep { Kind = GuideStepKind.Typing, Chars = 5 }),
            "输入明细不写内容");

        // 结果窗那行短说明：方向 / 数量要写清楚（用户报过「只写滚动不够」）
        Check.Equal("向上滚动 3 格",
            GuideStepKinds.Summary(new GuideStep { Kind = GuideStepKind.Wheel, Delta = 3 }),
            "向上滚动的短说明");
        Check.Equal("向下滚动 2 格",
            GuideStepKinds.Summary(new GuideStep { Kind = GuideStepKind.Wheel, Delta = -2 }),
            "向下滚动的短说明");
        Check.Equal("滚动",
            GuideStepKinds.Summary(new GuideStep { Kind = GuideStepKind.Wheel, Delta = 0 }),
            "一上一下抵消就只写滚动");
        Check.Equal("输入 8 个字符",
            GuideStepKinds.Summary(new GuideStep { Kind = GuideStepKind.Typing, Chars = 8 }),
            "输入的短说明");
        Check.Equal("快捷键 Ctrl+S",
            GuideStepKinds.Summary(new GuideStep { Kind = GuideStepKind.Shortcut, Keys = "Ctrl+S" }),
            "快捷键的短说明");
        Check.Equal("点击",
            GuideStepKinds.Summary(new GuideStep { Kind = GuideStepKind.Click, X = 9, Y = 9 }),
            "点击的短说明不带坐标");
    }
}
