using System;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace LTools.Views;

/// <summary>
/// 抽屉里的保存状态：主按钮叫「保存」，保存后不关右栏；
/// 标题右侧常驻「● 未保存 / ✓ 已保存」，按钮自己再给一次 1.2 秒的回执。
/// </summary>
/// <remarks>
/// 只有抽屉宿主（<c>ActionEditorWindow.Drawer.cs</c>）调用 <see cref="UseDrawerMode"/>；
/// 弹窗壳 <see cref="StepEditorDialog"/> 仍是「确定」+ 保存就关窗，这里的状态它一律不显示。
/// </remarks>
public partial class StepFormView
{
    /// <summary>按钮上的「✓ 已保存」停留多久；到点回到「保存」，状态徽标保持。</summary>
    private static readonly TimeSpan ReceiptDuration = TimeSpan.FromMilliseconds(1200);

    private readonly DispatcherTimer _receiptTimer = new() { Interval = ReceiptDuration };

    private bool _drawerMode;

    /// <summary>主按钮平时的文字（抽屉「保存」/ 弹窗「确定」）。</summary>
    private string _okText = "确定";

    /// <summary>抽屉宿主调用：主按钮改成「保存」，保存成功后由这里回执 + 显示状态。</summary>
    internal void UseDrawerMode()
    {
        _drawerMode = true;
        _okText = "保存";
        OkButton.Content = _okText;
        OkButton.ToolTip = "保存这一步，右栏保持打开（Ctrl+Enter 同样）";
    }

    /// <summary>宿主代表单保存成功（切走自动保存）后收掉「● 未保存」并给保存回执。</summary>
    internal void MarkSavedByHost() => MarkSaved();

    /// <summary>当前表单底部显示的错误文案（没有错误返回空串）。</summary>
    internal string ProblemMessage =>
        ProblemText.Visibility == System.Windows.Visibility.Visible ? ProblemText.Text ?? "" : "";

    /// <summary>保存成功：把「有改动」清掉，标题右侧标「✓ 已保存」，按钮短暂变绿回执。</summary>
    private void MarkSaved()
    {
        HasEdits = false;
        if (!_drawerMode) return;

        ShowSaveState("✓ 已保存", "SuccessBrush", "SuccessBgBrush", "SuccessBorderBrush");
        OkButton.Content = "✓ 已保存";
        OkButton.Background = Res("SuccessBgBrush");
        OkButton.BorderBrush = Res("SuccessBorderBrush");
        OkButton.Foreground = Res("SuccessBrush");
        OkButton.Tag = Res("SuccessBgBrush");   // 悬停别跳回主色

        _receiptTimer.Stop();
        _receiptTimer.Start();
    }

    /// <summary>用户又改了东西：状态回到「● 未保存」，回执按钮立刻恢复（不等 1.2 秒）。</summary>
    private void MarkUnsaved()
    {
        if (!_drawerMode) return;

        ResetOkButton();
        ShowSaveState("● 未保存", "WarningBrush", "WarningBgBrush", "WarningBorderBrush");
    }

    private void ResetOkButton()
    {
        _receiptTimer.Stop();
        OkButton.Content = _okText;
        OkButton.ClearValue(Button.BackgroundProperty);
        OkButton.ClearValue(Button.BorderBrushProperty);
        OkButton.ClearValue(Button.ForegroundProperty);
        OkButton.ClearValue(Button.TagProperty);
    }

    private void ShowSaveState(string text, string foreground, string background, string border)
    {
        SaveStateText.Text = text;
        SaveStateText.Foreground = Res(foreground);
        SaveStateBadge.Background = Res(background);
        SaveStateBadge.BorderBrush = Res(border);
        SaveStateBadge.Visibility = System.Windows.Visibility.Visible;
    }

    private Brush Res(string key) => TryFindResource(key) as Brush ?? Brushes.Transparent;
}
