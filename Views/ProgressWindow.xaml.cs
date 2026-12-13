using System;
using System.Windows;

namespace LTools.Views;

/// <summary>
/// 带百分比的进度窗（<c>ui.progress</c>）：显示后继续跑，按复用键就地更新。
/// </summary>
/// <remarks>
/// 非模态、不抢焦点，关闭由标题栏的 ✕、动作的 <c>mode=close</c> 或停止热键负责。
/// 窗口只在普通权限宿主里创建（见 <see cref="Features.ProgressService"/>）。
/// </remarks>
public partial class ProgressWindow : Window
{
    /// <summary>当前百分比（0–100），冒烟与排查用。</summary>
    public double Percent { get; private set; }

    /// <summary>窗口是否已经关掉。</summary>
    public bool IsClosed { get; private set; }

    public ProgressWindow(string title, string text, double value)
    {
        InitializeComponent();
        Bar.ShowMinimize = false;
        Bar.ShowMaximize = false;
        ShowActivated = false;
        Title = string.IsNullOrWhiteSpace(title) ? "进度" : title.Trim();
        SetState(Title, text, value);
        Closed += (_, _) => IsClosed = true;
    }

    /// <summary>就地替换标题 / 说明 / 百分比（空标题沿用原标题）。</summary>
    public void SetState(string title, string text, double value)
    {
        if (!string.IsNullOrWhiteSpace(title)) Title = title.Trim();
        MessageText.Text = text ?? "";
        MessageText.Visibility = MessageText.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;

        Percent = Math.Clamp(double.IsFinite(value) ? value : 0, 0, 100);
        BarView.Value = Percent;
        PercentText.Text = $"{Math.Round(Percent)}%";
    }
}
