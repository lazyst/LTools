using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using LTools.Core.Actions;
using LTools.Features;
using LTools.Features.Script;
using LTools.Views.Controls;

namespace LTools.Views;

/// <summary>
/// 把表单写回步骤：必填校验、重试参数就地校验、输出映射与步骤选项落值。
/// </summary>
public partial class StepFormView
{
    /// <summary>
    /// 把表单写回步骤；必填项为空时提示并返回 false（抽屉 / 弹窗都不关）。
    /// 成功时 <see cref="Result"/> 是**独立克隆**：抽屉保存后表单继续开着，
    /// 之后在表单里的改动不能直接落到已经进动作列表的那一步上。
    /// </summary>
    private bool TrySave()
    {
        SyncStepArgs();
        SyncConditions();

        // 带条件的单元（如果 / 条件循环）：一行条件都没有就别关框，先填一行
        if (_spec.Conditioned && _step.When.Rows.Count == 0)
        {
            ProblemText.Text = "还没有条件：至少填一行（左值 + 比较方式）";
            ProblemText.ToolTip = ProblemText.Text;
            ProblemText.Visibility = Visibility.Visible;
            return false;
        }

        var missing = new List<InputSpec>();
        foreach (var row in _rows)
        {
            if (!row.Spec.Required) continue;
            if (!StepSummary.IsVisible(row.Spec, _step, _spec)) continue;

            bool present = _step.In.TryGetValue(row.Spec.Key, out var arg);
            if (present && arg != null && !arg.IsEmpty) continue;

            // 根本没写这一项：有默认值就是取默认值（ShouldKeep 也不把等于默认值的数写进步骤，
            // 校验器同样只在 Default == null 时才算缺）。写了但空着仍算缺。
            if (!present && row.Spec.Default != null) continue;

            missing.Add(row.Spec);
            row.Editor.MarkMissing(true);
        }

        if (missing.Count > 0)
        {
            // 必填项在高级参数里时先展开，别让用户对着看不见的框找错误。
            if (missing.Any(spec => spec.Advanced)) SetAdvancedExpanded(true);

            ProblemText.Text = $"还缺 {missing.Count} 项：{string.Join("、", missing.Select(s => s.Label))}";
            ProblemText.ToolTip = ProblemText.Text;
            ProblemText.Visibility = Visibility.Visible;
            return false;
        }

        foreach (var row in _rows) row.Editor.MarkMissing(false);
        ProblemText.Visibility = Visibility.Collapsed;

        // 重试次数 / 间隔：填错了就地拦下（否则存进 JSON 只能靠校验器报）。
        string retryText = (RetryBox.Text ?? "").Trim();
        int retry = 0;
        if (retryText.Length > 0 &&
            (!int.TryParse(retryText, NumberStyles.Integer, CultureInfo.InvariantCulture, out retry)
             || retry < 0 || retry > Step.MaxRetry))
        {
            ProblemText.Text = $"重试次数要在 0–{Step.MaxRetry} 之间（填的是「{retryText}」）";
            ProblemText.ToolTip = ProblemText.Text;
            ProblemText.Visibility = Visibility.Visible;
            return false;
        }

        string retryDelayText = (RetryDelayBox.Text ?? "").Trim();
        int retryDelay = Step.DefaultRetryDelayMs;
        if (retryDelayText.Length > 0 &&
            (!int.TryParse(retryDelayText, NumberStyles.Integer, CultureInfo.InvariantCulture, out retryDelay)
             || retryDelay < 0))
        {
            ProblemText.Text = $"重试间隔要写非负整数毫秒（填的是「{retryDelayText}」）";
            ProblemText.ToolTip = ProblemText.Text;
            ProblemText.Visibility = Visibility.Visible;
            return false;
        }

        _step.Out.Clear();
        foreach (var row in _outputs.Concat(_dynamicOutputs))
        {
            if (row.Toggle.IsChecked != true) continue;
            string name = (row.Box.Text ?? "").Trim();
            if (name.Length > 0) _step.Out[row.Key] = name;
        }

        _step.OnFail = FailBox.SelectedIndex == 1 ? FailMode.@continue : FailMode.stop;
        _step.DelayMs = int.TryParse((DelayBox.Text ?? "").Trim(),
            NumberStyles.Integer, CultureInfo.InvariantCulture, out int delay)
            ? Math.Max(0, delay) : 0;
        _step.Retry = retry;
        _step.RetryDelayMs = retryDelay;

        // 重试条件：只认 ActionErrors.Keys，写错就地拦下（等于让用户在这里看懂有哪些类）。
        string retryOnText = (RetryOnBox.Text ?? "").Trim();
        if (!ActionErrors.TryParse(retryOnText, out var retryKinds))
        {
            ProblemText.Text =
                $"「只重试」只认 {string.Join(" / ", ActionErrors.Keys)}（用逗号分隔，填的是「{retryOnText}」）";
            ProblemText.ToolTip = ProblemText.Text;
            ProblemText.Visibility = Visibility.Visible;
            return false;
        }

        _step.RetryOn = retryKinds.Count == 0 ? null : ActionErrors.Normalize(retryOnText);
        if (retryKinds.Count > 0 && retry <= 0)
        {
            ProblemText.Text = "设了「只重试」的条件，但重试次数是 0（不会重试）";
            ProblemText.ToolTip = ProblemText.Text;
            ProblemText.Visibility = Visibility.Visible;
            return false;
        }

        _step.Disabled = DisabledBox.IsChecked == true;
        _step.Note = string.IsNullOrWhiteSpace(NoteBox.Text) ? null : NoteBox.Text.Trim();

        Result = _step.Clone();
        return true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => Cancelled?.Invoke();
    // ============ 文件选择 ============

    public sealed record SubChoice(string Id, string Display)
    {
        public override string ToString() => Display;
    }

}
