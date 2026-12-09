using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using LTools.Core.Actions;
using LTools.Core.Scripting;
using LTools.Features.Script;

namespace LTools.Views;

/// <summary>
/// 脚本动作的源码视图：动作只有一个 <c>script.action</c> 步骤时，中栏直接给源码，
/// 参数从 <c>Main</c> 签名同步（代码是唯一真相）。
/// </summary>
/// <remarks>
/// 不是第二种动作模型：仍然是「变量表 + 步骤」，这里只换作者视图。
/// 源码写回的是同一步的 <c>source</c> 参数；<c>sourceFile</c> 指了文件时编辑器只读
/// （文件优先，运行期读文件）。
/// </remarks>
public partial class ActionEditorWindow
{
    private const string ScriptDefaultHint =
        "源码是唯一真相：Main 的参数就是动作参数，return 的值就是结果；[ActionMenu] 方法挂到磁贴 / 悬浮的右键菜单。";

    private const string ScriptFileHint =
        "源码在「源码文件」里：这里只读（文件优先）。改代码请打开那个文件。";

    private bool _scriptView = true;
    private ActionProgram? _scriptLoaded;

    /// <summary>中栏这块程序是不是「只有一个脚本步骤」——源码视图只对这种情况出现。</summary>
    private static bool IsScriptOnly(ActionProgram? program) =>
        program is { Steps.Count: 1 }
        && program.Steps[0].Unit.Equals("script.action", StringComparison.OrdinalIgnoreCase);

    /// <summary>重建目标两栏时顺带刷新源码视图（切动作 / 切子动作 / 撤销都走这里）。</summary>
    private void RefreshScriptPane()
    {
        bool script = IsScriptOnly(_program);
        ScriptViewButton.Visibility = script ? Visibility.Visible : Visibility.Collapsed;
        if (!script)
        {
            _scriptView = false;
            _scriptLoaded = null;
            ApplyScriptView(false);
            return;
        }

        if (!ReferenceEquals(_scriptLoaded, _program))
        {
            // 换了一份程序：回到源码视图（脚本动作打开就该看见源码）。
            _scriptLoaded = _program;
            _scriptView = true;
        }

        ApplyScriptView(_scriptView);
        if (!_scriptView) return;

        Step step = _program!.Steps[0];
        bool fromFile = step.In.TryGetValue("sourceFile", out StepArg? file) && !file.IsEmpty;
        string source = ProgramWalker.LiteralText(step, "source") ?? "";
        if (fromFile)
        {
            string? path = ProgramWalker.LiteralText(step, "sourceFile")?.Trim();
            if (!string.IsNullOrEmpty(path) && !path.Contains("${", StringComparison.Ordinal))
                source = UnitFile.TryRead(path, ResourceRoot) ?? source;
        }

        if (!string.Equals(ScriptEditor.Text ?? "", source, StringComparison.Ordinal))
            ScriptEditor.Text = source;
        ScriptEditor.IsReadOnly = fromFile;
        ScriptHint.Text = fromFile ? ScriptFileHint : ScriptDefaultHint;
        UpdateScriptInfo(ScriptSignature.Parse(source));
    }

    /// <summary>切换「步骤视图 / 源码视图」：只换外观区，头部按钮与试运行条留着。</summary>
    private void ApplyScriptView(bool script)
    {
        StepArea.Visibility = script ? Visibility.Collapsed : Visibility.Visible;
        StepSearchArea.Visibility = script ? Visibility.Collapsed : Visibility.Visible;
        RunFromButton.Visibility = script ? Visibility.Collapsed : Visibility.Visible;
        StepsHeader.Text = script ? "脚本动作" : "步骤";
        ScriptPane.Visibility = script ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>把编辑器里的源码写回当前步骤（切目标 / 保存 / 试运行前都要先做）。</summary>
    private void PushScriptSource()
    {
        if (!IsScriptOnly(_program) || !_scriptView) return;
        // 还没给这份程序装过源码视图：别拿空编辑器覆盖磁盘上的 source。
        if (!ReferenceEquals(_scriptLoaded, _program)) return;

        Step step = _program!.Steps[0];
        bool fromFile = step.In.TryGetValue("sourceFile", out StepArg? file) && !file.IsEmpty;
        if (fromFile || ScriptEditor.IsReadOnly) return;

        string text = ScriptEditor.Text ?? "";
        if (!string.Equals(ProgramWalker.LiteralText(step, "source") ?? "", text, StringComparison.Ordinal))
            step.In["source"] = StepArg.FromText(text);
    }

    /// <summary>保存时调用：源码写回 + 按签名重建输入变量（代码是唯一真相）。</summary>
    private void CommitScriptSource()
    {
        if (!IsScriptOnly(_program)) return;

        PushScriptSource();

        Step step = _program!.Steps[0];
        bool fromFile = step.In.TryGetValue("sourceFile", out StepArg? file) && !file.IsEmpty;
        string source = ProgramWalker.LiteralText(step, "source") ?? "";
        if (fromFile)
        {
            string? path = ProgramWalker.LiteralText(step, "sourceFile")?.Trim();
            if (!string.IsNullOrEmpty(path) && !path.Contains("${", StringComparison.Ordinal))
                source = UnitFile.TryRead(path, ResourceRoot) ?? source;
        }

        ScriptSignature signature = ScriptSignature.Parse(source);
        if (signature.Ok) ScriptParamsSync.Apply(_program, signature);
    }

    private void UpdateScriptInfo(ScriptSignature signature)
    {
        var parameters = new List<string>();
        foreach (ScriptParam parameter in signature.EntryParams())
        {
            string type = parameter.Nullable ? parameter.TypeName + "?" : parameter.TypeName;
            string defaultText = parameter.Default != null ? " = " + parameter.Default.AsText() : "";
            string required = parameter.Optional ? "" : "（必填）";
            parameters.Add($"{ScriptParamsSync.LabelOf(parameter)}: {type}{defaultText}{required}");
        }

        ScriptParamsText.Text = parameters.Count == 0
            ? "参数：Main 没有参数"
            : "参数：" + string.Join("；", parameters);

        ScriptMenusText.Text = signature.Menus.Count > 0
            ? "菜单：" + string.Join("、", signature.Menus.Select(menu => $"{menu.Title} → {menu.Method}()"))
            : "";

        ScriptInfoPanel.Visibility = parameters.Count > 0 || signature.Menus.Count > 0
            ? Visibility.Visible
            : Visibility.Collapsed;

        ScriptHint.Text = signature.Ok
            ? (ScriptEditor.IsReadOnly ? ScriptFileHint : ScriptDefaultHint)
            : "源码有问题：" + string.Join("；", signature.Errors.Take(3));
    }

    /// <summary>边写边看签名：参数 / 菜单 / 错误提示跟着源码变（保存仍走「确定」）。</summary>
    private void ScriptEditor_TextChanged(object sender, EventArgs e)
    {
        if (!IsScriptOnly(_program) || !_scriptView) return;
        UpdateScriptInfo(ScriptSignature.Parse(ScriptEditor.Text ?? ""));
    }

    private void ScriptToggleView_Click(object sender, RoutedEventArgs e)
    {
        if (IsScriptOnly(_program) && !_scriptView)
        {
            _scriptView = true;
            RefreshScriptPane();
            return;
        }

        PushScriptSource();
        _scriptView = false;
        ApplyScriptView(false);
    }

    private void ScriptSync_Click(object sender, RoutedEventArgs e)
    {
        if (!IsScriptOnly(_program)) return;
        PushScriptSource();

        ScriptSignature signature = ScriptSignature.Parse(ScriptEditor.Text ?? "");
        if (!signature.Ok)
        {
            ConfirmDialog.Info(this, "同步参数",
                "源码有错，先改源码：" + Environment.NewLine + string.Join(Environment.NewLine,
                    signature.Errors.Take(5)));
            return;
        }

        bool changed = ScriptParamsSync.Apply(_program!, signature);
        BuildVariableRows();
        UpdateScriptInfo(signature);
        SetStatus(changed ? "已按 Main 的签名同步参数" : "参数已经与源码一致", hint: true);
    }

    private void ScriptCheck_Click(object sender, RoutedEventArgs e)
    {
        if (!IsScriptOnly(_program)) return;
        PushScriptSource();

        string source = ScriptEditor.Text ?? "";
        ScriptSignature signature = ScriptSignature.Parse(source);
        if (!signature.Ok)
        {
            ConfirmDialog.Info(this, "检查", string.Join(Environment.NewLine, signature.Errors.Take(8)));
            return;
        }

        string code = signature.Build(source, ProgramWalker.LiteralText(_program!.Steps[0], "entry"));
        IReadOnlyList<string> references = ScriptCompiler.ParseReferences(
            ProgramWalker.LiteralText(_program.Steps[0], "references"));
        CSharpCheckResult result = CSharpRunner.Check(code, references, ResourceRoot);
        // 编译是这批脚本唯一的重活：收尾回收 + 交还工作集，检查完任务管理器里就回落。
        ScriptCompiler.TrimAfterCheck();
        SetStatus(result.Ok ? "检查通过（只编译，没有执行）" : "检查没通过：" + result.Message, hint: true);
        if (!result.Ok) ConfirmDialog.Info(this, "检查", result.Message);
    }

    private void ScriptRun_Click(object sender, RoutedEventArgs e)
    {
        if (!IsScriptOnly(_program)) return;
        PushScriptSource();
        StartRun(RunScope.All);
    }
}
