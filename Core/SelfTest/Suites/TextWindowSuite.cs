using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using LTools.Config;
using LTools.Core.Actions;
using LTools.Features;

namespace LTools.Core.SelfTest;

/// <summary>
/// 文本编辑器（动作单元 <c>ui.textWindow</c>）的窗口偏好：**默认不置顶**，置顶走标题栏图钉并记进
/// <c>configs/ui.json</c> 的 <c>TextWindowTopmost</c>；正文字号默认 16，记在
/// <c>TextWindowFontSize</c>（见 <c>Features/TextWindowFont</c> 与 <c>Views/TextViewWindow</c> 的类注释）。
/// </summary>
/// <remarks>
/// 只断言纯数据（默认值 / 阶梯归一 / 写盘形状）；「默认 16、滚轮缩放写盘并重开沿用」是 Win32 / WPF 行为，
/// 靠 <c>tests/TextWindowSmoke</c>（真窗口 + 真 ui.json）守。
/// </remarks>
internal static class TextWindowSuite
{
    public static void Register(List<SelfTestCase> cases)
    {
        cases.Add(new("textWindow", "文本编辑器默认不置顶", DefaultNotTopmost));
        cases.Add(new("textWindow", "置顶偏好写进 ui.json 并与速记互不影响", RoundTrip));
        cases.Add(new("textWindow", "正文字号默认 16、阶梯归一与步进", FontLadder));
        cases.Add(new("textWindow", "正文字号写进 ui.json（校验 / 归一 / 往返）", FontPersistence));
        cases.Add(new("textWindow", "文本编辑器显示名与默认标题说明", DisplayName));
        cases.Add(new("textWindow", "文本编辑器单元声明 Markdown 开关（只在显示方式）", SpecHasMarkdown));
        cases.Add(new("textWindow", "长文本框依赖的 WinForms 程序集能加载", WinFormsLoadable));
    }

    private static void DefaultNotTopmost()
    {
        Check.False(new AppConfig().TextWindowTopmost, "整份配置的默认值是「不置顶」");
        Check.False(new UiStateFile().TextWindowTopmost, "ui.json 缺字段时也是「不置顶」");
    }

    private static void RoundTrip()
    {
        var cfg = new AppConfig { TextWindowTopmost = true, QuickNoteTopmost = false };
        UiStateFile ui = ConfigBundle.ToUi(cfg);

        Check.True(ui.TextWindowTopmost, "ToUi 带上文本编辑器置顶偏好");
        Check.False(ui.QuickNoteTopmost, "速记的置顶不被带过来（两个偏好各自独立）");

        var pinnedNote = new AppConfig { QuickNoteTopmost = true };
        Check.False(pinnedNote.TextWindowTopmost, "速记钉住不等于文本编辑器钉住");
    }

    private static void FontLadder()
    {
        Check.Equal(16d, TextWindowFont.Default, "默认字号 16（明显大于旧的 13）");
        Check.Equal(16d, TextWindowFont.Normalize(0), "0 / 缺省回落默认 16");
        Check.Equal(16d, TextWindowFont.Normalize(double.NaN), "NaN 回落默认 16");
        Check.Equal(12d, TextWindowFont.Normalize(-5), "负数钳到最小 12");
        Check.Equal(32d, TextWindowFont.Normalize(99), "超大钳到最大 32");
        Check.Equal(13d, TextWindowFont.Normalize(12.6), "不在阶梯上的值取最近档（12.6 → 13）");
        Check.Equal(18d, TextWindowFont.Normalize(17.4), "不在阶梯上的值取最近档（17.4 → 18）");
        Check.Equal(16d, TextWindowFont.Normalize(17), "正中间的值向前一档（17 → 16）");
        Check.Equal(12d, TextWindowFont.Sizes[0], "阶梯从 12 起");
        Check.Equal(32d, TextWindowFont.Sizes[^1], "阶梯到 32 止");
        Check.True(TextWindowFont.Sizes.Contains(16d), "阶梯含默认 16");
        for (int i = 1; i < TextWindowFont.Sizes.Count; i++)
            Check.True(TextWindowFont.Sizes[i] > TextWindowFont.Sizes[i - 1], "阶梯严格递增");
        Check.Equal(18d, TextWindowFont.Step(16, 1), "上一档 16 → 18");
        Check.Equal(16d, TextWindowFont.Step(18, -1), "下一档 18 → 16");
        Check.Equal(32d, TextWindowFont.Step(32, 1), "最大档不再加");
        Check.Equal(12d, TextWindowFont.Step(12, -1), "最小档不再减");
        Check.Equal(24d, TextWindowFont.Step(23, 1), "非阶梯值先归一再步进（23 → 22 → 24）");
    }

    private static void FontPersistence()
    {
        Check.Equal(0d, new AppConfig().TextWindowFontSize, "整份配置缺省是 0（= 默认 16）");
        Check.Equal(0d, new UiStateFile().TextWindowFontSize, "ui.json 缺字段是 0（= 默认 16）");

        var cfg = new AppConfig { TextWindowFontSize = 20, ScriptEditorFontSize = 14 };
        UiStateFile ui = ConfigBundle.ToUi(cfg);
        Check.Equal(20d, ui.TextWindowFontSize, "ToUi 带上文本编辑器正文字号");
        Check.Equal(14d, ui.ScriptEditorFontSize, "脚本字号各自独立");
        Check.Equal(20d, new AppConfig { TextWindowFontSize = cfg.TextWindowFontSize }.TextWindowFontSize,
            "AppConfig 保留正文字号");

        var loose = new UiStateFile { TextWindowFontSize = 17.4 };
        ConfigFieldRules.NormalizeUi(loose);
        Check.Equal(18d, loose.TextWindowFontSize, "NormalizeUi 把非法值归到最近档");
        Check.Equal(0, ConfigFieldRules.ValidateUi(new UiStateFile()).Count(i => i.Path == "/textWindowFontSize"),
            "0 = 默认合法");
        Check.Equal(0, ConfigFieldRules.ValidateUi(new UiStateFile { TextWindowFontSize = 20 })
            .Count(i => i.Path == "/textWindowFontSize"), "阶梯内的值合法");
        Check.True(ConfigFieldRules.ValidateUi(new UiStateFile { TextWindowFontSize = 40 })
            .Any(i => i.Path == "/textWindowFontSize"), "超出 12–32 的值校验拒绝");

        string root = Path.Combine(Path.GetTempPath(), "ltools-textwindow-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(Path.Combine(root, "configs"));
        try
        {
            string anchor = Path.Combine(root, "LTools.json");
            ConfigBundle.WriteUi(anchor, ui);
            UiStateFile disk = ConfigBundle.ReadUi(anchor);
            Check.Equal(20d, disk.TextWindowFontSize, "ui.json 写入后读回同一字号");
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { /* 临时目录留给系统 */ }
        }
    }

    /// <summary>
    /// AvalonEdit 的 TextArea 在鼠标移动 / 输入文字路径里调 <c>System.Windows.Forms.Cursor.Show/Hide</c>。
    /// 开发构建走共享框架，发布包则要靠自包含目录里的程序集——v2.6.35 的发布清理把它删了，
    /// 长文本框拖选、输入、点击全部静默失效。这里按名字加载一次，给发布目录里的自测当门禁。
    /// </summary>
    private static void WinFormsLoadable()
    {
        bool loadable;
        try { loadable = Type.GetType("System.Windows.Forms.Cursor, System.Windows.Forms") != null; }
        catch { loadable = false; }
        Check.True(loadable, "System.Windows.Forms.Cursor 能加载（自包含包别删这个程序集）");
    }

    private static void DisplayName()
    {
        UnitSpec spec = StepRegistry.Default.Get("ui.textWindow").Spec;
        Check.Equal("ui.textWindow", spec.Key, "动作单元键保持不变");
        Check.Equal("文本编辑器", spec.Name, "单元显示名统一为「文本编辑器」");
        InputSpec title = spec.Inputs.Single(i => i.Key == "title");
        Check.Contains(title.Description, "文本编辑器", "只读空标题兜底称「文本编辑器」");
        Check.Contains(title.Description, "输入文本", "读写空标题兜底仍称「输入文本」");
    }

    private static void SpecHasMarkdown()
    {
        UnitSpec spec = StepRegistry.Default.Get("ui.textWindow").Spec;

        InputSpec language = spec.Inputs.Single(i => i.Key == "language");
        Check.Equal(InputEditor.enumList, language.Editor, "内容格式是枚举下拉");
        Check.True(language.Options != null && language.Options.Contains("markdown"),
            "内容格式里有 Markdown");
        Check.True(language.Labels != null && language.Labels["markdown"] == "Markdown",
            "Markdown 的显示文案");

        InputSpec mode = spec.Inputs.Single(i => i.Key == "mode");
        IReadOnlyDictionary<string, IReadOnlyList<string>>? visible = mode.OptionParams;
        Check.True(visible != null && visible["show"].Contains("language"),
            "只读方式能选内容格式");
        Check.True(visible != null && visible["read"].Contains("language"),
            "读写方式也能选内容格式");
    }
}
