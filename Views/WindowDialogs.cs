using System;
using System.Windows;

namespace LTools.Views;

/// <summary>
/// 一次模态弹窗的呈现决策（纯逻辑，<c>--selftest</c> 直接断言）：
/// 有没有宿主、要不要置顶、任务栏要不要留按钮、相对谁居中。
/// </summary>
internal readonly record struct ModalChrome(bool Owned, bool Topmost, bool ShowInTaskbar, bool CenterOnOwner);

/// <summary>编辑对话框的结果类别：取消 / 已确定保存 / 已就地删除该动作的全部对应配置。</summary>
public enum EditDialogOutcome
{
    Cancelled,
    Saved,
    Deleted,
}

/// <summary>编辑对话框统一返回：保存的结果或删掉了多少条对应配置。</summary>
public readonly record struct EditDialogResult<T>(EditDialogOutcome Outcome, T? Value, int Removed = 0);

/// <summary>
/// 模态弹窗的统一入口：归属、置顶、任务栏、居中、置前与面板模态镜像都在这一处决定。
/// </summary>
/// <remarks>
/// <para>
/// 规则见 <c>docs/wpf.md</c> §3：有可见宿主就挂 <c>Owner</c> 并跟随它的置顶态（普通弹窗不自行置顶）；
/// 没有宿主（托盘 / 面板先收起 / 动作流程 / 快捷键）就当普通窗口：给任务栏按钮、屏幕居中，
/// 靠 <see cref="WindowFront"/> 在显示后提到前台——否则前台锁会把它压在别的程序后面，用户看不到。
/// </para>
/// <para>
/// **隐藏 / 未加载的宿主不算宿主**：钉住的面板打开外部窗口前会先 <c>Hide</c> 让开，
/// 隐藏的 Owner 既会让弹窗闪黑块，也不能让弹窗获得焦点。所有 <c>ShowDialog</c> 一律走这里，
/// 别再在各个对话框 <c>Show</c> 里手写 <c>Owner / Topmost / ShowInTaskbar / CenterWhenNoOwner / WindowFront.Attach</c>。
/// </para>
/// </remarks>
internal static class WindowDialogs
{
    /// <summary>能当宿主的窗口：存在、不是自己、已加载且可见、没最小化、同一个 UI 线程。</summary>
    internal static bool CanOwn(bool exists, bool isSelf, bool loaded, bool visible, bool minimized, bool sameThread) =>
        exists && !isSelf && loaded && visible && !minimized && sameThread;

    /// <summary>能当宿主的窗口；没加载 / 隐藏 / 最小化的窗口不算（按无宿主处理）。</summary>
    internal static Window? UsableOwner(Window? owner, Window dialog) =>
        owner != null && CanOwn(
            exists: true,
            isSelf: ReferenceEquals(owner, dialog),
            loaded: owner.IsLoaded,
            visible: owner.IsVisible,
            minimized: owner.WindowState == WindowState.Minimized,
            sameThread: ReferenceEquals(owner.Dispatcher, dialog.Dispatcher))
                ? owner
                : null;

    /// <summary>
    /// 模态弹窗的归属 / 置顶 / 任务栏 / 居中决策（纯函数）。
    /// 无宿主：不跟随任何窗口置顶（除非调用方显式要求），必须有任务栏按钮，自己屏幕居中。
    /// 有宿主：挂宿主并把置顶 inherit 给宿主（宿主置顶才跟随置顶），不单独占任务栏按钮，相对宿主居中。
    /// </summary>
    internal static ModalChrome ResolveChrome(bool hasOwner, bool ownerTopmost, bool requestedTopmost) =>
        hasOwner
            ? new ModalChrome(true, requestedTopmost || ownerTopmost, false, true)
            : new ModalChrome(false, requestedTopmost, true, false);

    /// <summary>按宿主可用性与呈现决策设置归属 / 置顶 / 任务栏 / 居中属性（模态与普通非模态窗口共用）。</summary>
    private static void ApplyChrome(Window window, Window? host, bool requestedTopmost)
    {
        ModalChrome chrome = ResolveChrome(host != null, host?.Topmost == true, requestedTopmost || window.Topmost);

        if (host != null)
        {
            window.Owner = host;
            window.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }
        else
        {
            window.Owner = null;
            WindowSizing.CenterWhenNoOwner(window, null);
        }

        window.Topmost = chrome.Topmost;
        window.ShowInTaskbar = chrome.ShowInTaskbar;
    }

    /// <summary>
    /// 显示模态对话框。返回 <see cref="Window.ShowDialog"/> 的 <c>DialogResult</c>；
    /// 宿主是 <see cref="SuperPanelWindow"/> 时顺手包一层面板模态镜像（钩子不把点弹窗算点外部）。
    /// </summary>
    public static bool? ShowDialog(Window dialog, Window? owner, bool topmost = false)
    {
        Window? host = UsableOwner(owner, dialog);
        ApplyChrome(dialog, host, topmost);
        WindowFront.Attach(dialog);

        if (host is SuperPanelWindow panel)
        {
            using (panel.BeginModal()) return dialog.ShowDialog();
        }
        return dialog.ShowDialog();
    }

    /// <summary>
    /// 显示普通非模态窗口：与模态弹窗同一套宿主可用性 / 归属 / 置顶 / 任务栏 / 居中规则，
    /// 并经 <see cref="WindowFront.Show"/> 显示后提到最前（前台锁下也不落在别的程序后面）。
    /// </summary>
    public static void ShowWindow(Window window, Window? owner = null, bool topmost = false)
    {
        Window? host = UsableOwner(owner, window);
        ApplyChrome(window, host, topmost);
        WindowFront.Show(window);
    }
}
