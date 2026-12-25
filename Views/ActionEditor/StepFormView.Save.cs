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
/// 把表单写回步骤：输入 / 条件落值、重试参数就地校验、输出映射与步骤选项落值。
/// </summary>
public partial class StepFormView
{
    /// <summary>
    /// 把表单写回步骤；空参数（含必填 / 空条件）照样保存，只有格式填错（重试次数、间隔）才返回 false。
    /// 成功时 <see cref="Result"/> 是**独立克隆**：抽屉保存后表单继续开着，
    /// 之后在表单里的改动不能直接落到已经进动作列表的那一步上。
    /// </summary>
    private bool TrySave()
    {
        SyncStepArgs();
        SyncConditions();

        // 空参数也允许保存：必填没填、条件还没加都不拦（和「先落位、后补参数」一致）。
        // 缺什么由行首 ✕ / 「校验」继续标出来，运行前补齐即可。
        foreach (var row in _rows) row.Editor.MarkMissing(false);
        ProblemText.Visibility = Visibility.Collapsed;

        // 执行后等待 / 重试次数 / 间隔：留空 = 跟随动作默认（不校验空）；填了就按显式覆盖校验，
        // 填错就地拦下（否则存进 JSON 只能靠校验器报）。
        string delayText = (DelayBox.Text ?? "").Trim();
        int delay = 0;
        if (delayText.Length > 0 &&
            (!int.TryParse(delayText, NumberStyles.Integer, CultureInfo.InvariantCulture, out delay)
             || delay < 0))
        {
            ProblemText.Text = $"执行后等待要写非负整数毫秒（填的是「{delayText}」）";
            ProblemText.ToolTip = ProblemText.Text;
            ProblemText.Visibility = Visibility.Visible;
            return false;
        }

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
        int retryDelay = 0;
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

        // 失败时：第一项「跟随动作默认」= null；具体项 = 显式覆盖。
        _step.OnFail = FailBox.SelectedIndex switch
        {
            1 => FailMode.stop,
            2 => FailMode.@continue,
            _ => null,
        };

        _step.DelayMs = delayText.Length == 0 ? null : delay;
        _step.Retry = retryText.Length == 0 ? null : retry;
        _step.RetryDelayMs = retryDelayText.Length == 0 ? null : retryDelay;

        // 重试条件：只认 ActionErrors.Keys，写错就地拦下（等于让用户在这里看懂有哪些类）；留空 = 任何失败都重试。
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
        int effectiveRetry = retryText.Length == 0 ? Math.Max(0, _actionDefaults.Retry) : retry;
        if (retryKinds.Count > 0 && effectiveRetry <= 0)
        {
            ProblemText.Text = retryText.Length == 0
                ? "设了「只重试」的条件，但动作级默认的重试次数是 0（不会重试）；请填写重试次数覆盖，或改「运行」页的动作级默认"
                : "设了「只重试」的条件，但重试次数是 0（不会重试）";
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
