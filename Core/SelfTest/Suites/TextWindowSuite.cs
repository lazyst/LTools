using System.Collections.Generic;
using System.Linq;
using LTools.Config;
using LTools.Core.Actions;

namespace LTools.Core.SelfTest;

/// <summary>
/// 文本编辑器（动作单元 <c>ui.textWindow</c>）的窗口偏好：**默认不置顶**，置顶走标题栏图钉并记进
/// <c>configs/ui.json</c> 的 <c>TextWindowTopmost</c>。见 <c>Views/TextViewWindow</c> 的类注释。
/// </summary>
/// <remarks>
/// 只断言纯数据（默认值 / 写盘形状）；「最小化进任务栏、不在左下角留一条小标题栏」是 Win32 / DWM 行为，
/// 靠 <c>tests/TextWindowSmoke</c>（真窗口 + 真最小化）守。
/// </remarks>
internal static class TextWindowSuite
{
    public static void Register(List<SelfTestCase> cases)
    {
        cases.Add(new("textWindow", "文本编辑器默认不置顶", DefaultNotTopmost));
        cases.Add(new("textWindow", "置顶偏好写进 ui.json 并与速记互不影响", RoundTrip));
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
