using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using LTools.Core.Actions;
using LTools.Features.Script;
using LTools.Views.Controls;

namespace LTools.Views;

/// <summary>
/// 代码参数（<see cref="InputEditor.code"/>）：等宽多行编辑器 + 「检查语法」。
/// 内容原样交给动作单元（声明里配 <see cref="InputSpec.Raw"/>，不走 <c>${变量}</c> 模板）。
/// </summary>
/// <remarks>
/// 「检查语法」**按动作单元键分流**（<see cref="CodeCheck.KindOf"/>，实现在 <c>Features/Script/ScriptCheck.cs</c>）：
/// C# 走进程内 Roslyn（含 DLL 引用）、C# 文件应用剥掉 <c>#:</c> 指令后走同一套检查、AHK 起 <c>/validate</c>、
/// Python 起 <c>ast.parse</c>、PowerShell 起 <c>Parser::ParseInput</c>。
/// **别把「不是 C# 就当 AHK」**留在默认分支：Python 动作单元曾被拿去按 AHK 解析，一贴就报语法错，
/// 而运行是对的（用户报过）。没有检查器的单元直接**不显示**这枚按钮。
/// </remarks>
internal sealed class CodeArgEditor : IArgEditor
{
    public CodeArgEditor(ArgEditorContext context)
    {
        FrameworkElement owner = context.Owner;
        CodeCheckKind kind = CodeCheck.KindOf(context.UnitKey);
        CodeLanguage language = CodeCheck.LanguageOf(kind);

        var editor = new SyntaxEditor
        {
            SyntaxLanguage = language,
            Text = context.Current?.Literal.AsText() ?? "",
            MinHeight = 260,
            MaxHeight = LongTextInput.MaxHeight,
            WordWrap = false,
            ShowCheck = kind != CodeCheckKind.none,
            EditorTitle = "编辑 " + CodeLanguages.NameOf(language),
            ToolTip = kind switch
            {
                CodeCheckKind.csharp => "C# 代码。lt.Vars.Text(\"名\") 读变量、lt.Vars.SetText(\"名\", 值) 写回、lt.Vars.Print 输出、lt.Stop.Check 响应停止热键；lt.State / lt.Actions / lt.Log 提供状态 / 子动作 / 日志。",
                CodeCheckKind.csharpFile => "C# 文件应用（dotnet run）：支持 #:package / #:property / WPF；代码在独立进程里运行。",
                CodeCheckKind.ahk => "AHK v2 代码。LT_Var 读变量、LT_Set 写回变量、LT_Print 写标准输出。",
                CodeCheckKind.python => "Python 代码（原样执行，不解析 ${变量}）。"
                    + "读变量读 LTOOLS_VARS_IN 指向的 JSON，写回写到 LTOOLS_VARS_OUT。",
                CodeCheckKind.powershell => "PowerShell 代码（原样执行，不解析 ${变量}）。"
                    + "读变量读 LTOOLS_VARS_IN 指向的 JSON，写回写到 LTOOLS_VARS_OUT。",
                _ => "代码原样交给动作单元（不解析 ${变量}）。",
            },
        };

        var status = new TextBlock
        {
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
        };

        if (kind != CodeCheckKind.none)
        {
            // 放到后台：python / pwsh 起进程要几百毫秒，检查期间不能把编辑器线程顶住。
            editor.CheckRequested += async (_, _) =>
            {
                status.Foreground = (Brush)owner.FindResource("SecondaryTextBrush");
                status.Text = "检查中…";
                editor.IsCheckEnabled = false;
                string text = editor.Text;
                try
                {
                    // 引用里的 ${…} 运行期才求值，编辑器拿不到真实路径：这些行不参与检查，
                    // 否则一个合法的动态引用会被误报成「引用不存在」。
                    string references = string.Join("\n",
                        (context.StepArg?.Invoke("references")?.Literal.AsText() ?? "")
                        .Split('\n')
                        .Where(line => !line.Contains("${", StringComparison.Ordinal)));
                    bool uiThread = string.Equals(
                        context.StepArg?.Invoke("thread")?.Literal.AsText(), "ui",
                        StringComparison.OrdinalIgnoreCase);
                    string? powerShellVersion = context.StepArg?.Invoke("version")?.Literal.AsText();
                    var options = new CodeCheckOptions(references, context.ResourceRoot, uiThread, powerShellVersion);
                    ScriptCheckResult result = await Task.Run(() => CodeCheck.Run(kind, text, options));
                    Status(status, result.Ok, result.Message);
                }
                catch (Exception ex)
                {
                    Status(status, false, ex.Message);
                }
                finally
                {
                    editor.IsCheckEnabled = true;
                }
            };

            var panel = new Grid();
            panel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            panel.Children.Add(editor);

            var bar = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(0, 6, 0, 0),
            };
            bar.Children.Add(status);
            Grid.SetRow(bar, 1);
            panel.Children.Add(bar);

            Element = panel;
        }
        else
        {
            Element = editor;
        }

        _editor = editor;
        editor.TextChanged += (_, _) => context.Edited();
    }

    /// <summary>检查算法在 <see cref="CodeCheck.Run"/>（按语言挑解析器）；这里只留界面。</summary>
    public FrameworkElement Element { get; }

    // 代码是原样文本：没有变量 / 取值三态，也不需要冻结。
    public StepArg? Read() => StepArg.FromText(_editor.Text ?? "");

    public ValueField? Field => null;

    private readonly SyntaxEditor _editor;

    /// <summary>检查结果显示：成功用次要色，失败用与其它表单错误一致的危险色。</summary>
    private static void Status(TextBlock label, bool ok, string text)
    {
        label.Foreground = (Brush)label.FindResource(ok ? "SecondaryTextBrush" : "DangerBrush");
        label.Text = text;
    }
}
