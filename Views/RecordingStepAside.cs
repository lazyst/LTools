using System.Windows;

namespace LTools.Views;

/// <summary>
/// 录制键鼠期间把窗口「让开」：**最小化**，不要 <see cref="Window.Hide"/>。
/// </summary>
/// <remarks>
/// <para>
/// 模态窗口（<c>ShowDialog</c>）一旦 <c>Hide()</c>，WPF 的模态循环当场结束：调用方拿到
/// 「取消」继续往下走，窗口对象却还活着；之后 <c>Show()</c> 出来的是**非模态**窗口，
/// 「确定 / 取消」里设 <see cref="Window.DialogResult"/> 直接抛
/// <see cref="System.InvalidOperationException"/>，而界面宿主把 UI 异常吞掉（只写日志），
/// 用户看到的就是「点了取消关不掉，只有标题栏 ✕ 能关」。
/// 2026-12-07 的线上偶发正是这条路径：动作编辑器里重录按键宏 → <c>Hide()</c> → 录完 <c>Show()</c>
/// → 取消 / 确定全部失灵（<c>logs/ltools-uihost-*.log</c> 里是一串
/// 「只能在创建 Window 并且作为对话框显示之后才能设置 DialogResult」）。
/// </para>
/// <para>
/// 最小化不动模态循环，窗口也不会被录进去（录的是别处的操作）；录完按原来的状态还原。
/// 与截图遮罩临时让开窗口的做法一致（见 <c>CHANGELOG</c> 里「最小化后窗口变小」那条）。
/// </para>
/// </remarks>
internal static class RecordingStepAside
{
    /// <summary>让开窗口；返回录完后该还原成什么状态（原来是最大化就还原最大化）。</summary>
    public static WindowState StepAside(Window window)
    {
        WindowState restore = window.WindowState == WindowState.Maximized
            ? WindowState.Maximized
            : WindowState.Normal;

        window.WindowState = WindowState.Minimized;
        return restore;
    }

    /// <summary>录制结束后还原并提到前面。</summary>
    public static void Restore(Window window, WindowState state)
    {
        window.WindowState = state;
        window.Activate();
    }
}
