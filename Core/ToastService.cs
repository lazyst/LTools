using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Threading;
using LTools.Features;
using LTools.Native;
using LTools.Views;

namespace LTools.Core;

/// <summary>提示的语义等级，决定左侧色条的颜色（失败要用红，别和普通提示长一样）。</summary>
public enum ToastKind
{
    info,
    success,
    warning,
    error,
}

/// <summary>提示出现的位置（工作区坐标，多屏时用主显示器的工作区）。</summary>
public enum ToastPosition
{
    bottomRight,
    bottomLeft,
    bottomCenter,
    topRight,
    topLeft,
    topCenter,
}

/// <summary>
/// 提示弹窗（toast）的显示服务：堆叠、自动消失、**不阻塞调用方**。
/// </summary>
/// <remarks>
/// <para>
/// 与 <see cref="MouseTip"/>（跟着鼠标、~1.8 秒的临时提示）分工不同：这里给用户看的是
/// 一段需要读的正文（可以带 <c>${变量}</c>），默认停留 4 秒、点一下就关，最多同时 4 条（多的挤掉最旧的）。
/// </para>
/// <para>
/// 可从任意线程调用（流程在后台线程）：内部统一投递到 UI 线程并立即返回，
/// 所以「提示弹窗」这一步不会拖住后面的步骤。
/// </para>
/// <para>
/// 运行结果提示带 <see cref="ToastKind"/> 与可选的 <c>key</c>：同一个 key 的提示会**就地更新**
/// 并累加次数（循环里反复提示同一句话不会刷屏）；需要「打开日志 / 设置」这类后续动作时，
/// 用 <c>onClick</c> 给底部一个写明动作的按钮（<c>actionText</c>），**正文点击只关闭、不执行回调**——
/// 想关掉就一定能干净关掉。
/// </para>
/// </remarks>
internal static class ToastService
{
    /// <summary>默认停留时长（ms）。</summary>
    public const int DefaultDurationMs = 4000;

    /// <summary>
    /// 需要读一会儿的提示（失败 / 要先看一眼再决定）用这个：**长，但照样会自己消失**。
    /// 别再用「常驻 + 等用户点掉」——模态窗口（动作编辑器 / 确认框）会把同进程其它窗口禁掉，
    /// 那期间卡片根本点不动（见 <c>ToastWindow</c> 的 <c>WM_ENABLE</c> 自愈），常驻就等于关不掉。
    /// </summary>
    public const int LongMs = 15000;

    /// <summary>最多同时显示几条；超出时挤掉最旧的那条。</summary>
    private const int MaxVisible = 4;

    private const double MarginPx = ScreenPlacement.ToastMargin;
    private const double GapPx = ScreenPlacement.ToastGap;

    static ToastService() => DisplayWatcher.Changed += RequestReflow;

    private static readonly List<ToastWindow> Visible = new();

    /// <summary>按 key 去重：同一个 key 只留一条，内容就地换成最新的。</summary>
    private static readonly Dictionary<string, ToastWindow> ByKey = new(StringComparer.Ordinal);

    /// <summary>每张卡片最近一次的标题 / 正文 / 语气 / 时间（无 key 提示的短窗口同文去重用）。</summary>
    private sealed class ToastMeta
    {
        public string? Key;
        public string Title = "";
        public string Text = "";
        public ToastKind Kind;
        public long LastShownTick;
    }

    private static readonly Dictionary<ToastWindow, ToastMeta> Meta = new();

    /// <summary>「默认提示位置」的短缓存（和该卡片一样随时可读，不在每步循环里读盘）。</summary>
    private static ToastPosition _defaultPosition = ToastPosition.bottomRight;
    private static long _defaultPositionAt;

    private const int DefaultPositionCacheMs = 10_000;

    /// <summary>配置里的默认提示位置；读不到时回退右下角。</summary>
    internal static ToastPosition ResolveDefaultPosition()
    {
        long now = Environment.TickCount64;
        if (_defaultPositionAt != 0 && now - _defaultPositionAt < DefaultPositionCacheMs)
            return _defaultPosition;

        try { _defaultPosition = ConfigStore.LoadConfig().ToastPosition; }
        catch { _defaultPosition = ToastPosition.bottomRight; }
        _defaultPositionAt = now;
        return _defaultPosition;
    }

    /// <summary>
    /// 截图 / 抓帧期间提示被临时收起的层数。可嵌套（截图覆盖层、取图流程各自都会调一次），
    /// 只有最外层真正收起、最外层释放时恢复。
    /// </summary>
    private static int _captureDepth;

    /// <summary>本次收起时藏起来的卡片（恢复时原样放回）。</summary>
    private static List<ToastWindow>? _captured;

    /// <summary>收起后等桌面重绘的时间：Hide 完立刻抓屏仍可能抓到还没刷掉的那一帧。</summary>
    private const int CaptureSettleMs = 60;

    private sealed class NoScope : IDisposable
    {
        public void Dispose() { }
    }

    private sealed class CaptureScope : IDisposable
    {
        private bool _done;

        public void Dispose()
        {
            if (_done) return;
            _done = true;
            RestoreAfterCapture();
        }
    }

    /// <summary>显示一条普通提示（不阻塞；可从任意线程调用）。<paramref name="durationMs"/> ≤ 0 = 不自动关闭。</summary>
    public static void Show(string text, string? title = null, int durationMs = DefaultDurationMs) =>
        Show(text, title, durationMs, ToastKind.info);

    /// <summary>显示一条带等级 / 位置 / 去重键 / 操作按钮的提示。</summary>
    /// <param name="durationMs">≤ 0 = 不自动关闭；**内部调用一律用 <see cref="DefaultDurationMs"/> / <see cref="LongMs"/>**，别传 0。</param>
    /// <param name="key">去重键：同一个键的提示就地更新并累计次数。</param>
    /// <param name="onClick">底部主操作按钮执行什么（例如打开运行记录）。<b>正文点击不会执行它</b>。</param>
    /// <param name="actionText">主操作按钮上的文字（「查看日志」「打开键鼠回放设置」…）；为空用「查看详情」。</param>
    /// <param name="position">
    /// 显式位置覆盖；默认值（右下）表示跟随设置里的「默认提示位置」（<see cref="ResolveDefaultPosition"/>）。
    /// 动作里的「提示弹窗」要固定右下时走 <see cref="ShowExplicit"/>。
    /// </param>
    public static void Show(string text, string? title, int durationMs, ToastKind kind,
        string? key = null, Action? onClick = null, string? actionText = null,
        ToastPosition position = ToastPosition.bottomRight) =>
        ShowInternal(text, title, durationMs, kind, key, onClick, actionText,
            position == ToastPosition.bottomRight ? ResolveDefaultPosition() : position,
            dedupeSameText: true);

    /// <summary>
    /// 强制使用给定位置，并跳过「无 key 同文去重」（动作单元的 <c>ui.toast</c> 用：用户显式发的提示原样透传）。
    /// </summary>
    internal static void ShowExplicit(string text, string? title, int durationMs, ToastKind kind,
        ToastPosition position, string? key = null, Action? onClick = null, string? actionText = null) =>
        ShowInternal(text, title, durationMs, kind, key, onClick, actionText, position, dedupeSameText: false);

    private static void ShowInternal(string text, string? title, int durationMs, ToastKind kind,
        string? key, Action? onClick, string? actionText, ToastPosition position, bool dedupeSameText)
    {
        if (string.IsNullOrEmpty(text)) return;

        var app = Application.Current;
        if (app == null) return;

        try
        {
            if (!app.Dispatcher.CheckAccess())
            {
                app.Dispatcher.BeginInvoke(
                    () => SafeShowCore(text, title, durationMs, kind, key, onClick, actionText, position,
                        dedupeSameText));
                return;
            }
            SafeShowCore(text, title, durationMs, kind, key, onClick, actionText, position, dedupeSameText);
        }
        catch (Exception ex)
        {
            // 提示是辅助信息：显示失败（例如程序正在退出）不应该让流程那一步失败。
            AppLog.Warn("Toast", $"提示弹窗显示失败：{ex.Message}");
        }
    }

    /// <summary>按 key 关掉一条提示（例如回放结束收起「按 X 停止」）。不存在的 key 什么也不做。</summary>
    public static void Close(string? key)
    {
        if (string.IsNullOrEmpty(key)) return;

        var app = Application.Current;
        if (app == null) return;

        try
        {
            if (!app.Dispatcher.CheckAccess())
            {
                app.Dispatcher.BeginInvoke(() => CloseCore(key));
                return;
            }
            CloseCore(key);
        }
        catch (Exception ex)
        {
            AppLog.Warn("Toast", $"关闭提示失败：{ex.Message}");
        }
    }

    /// <summary>
    /// 截图 / 抓帧前把所有提示卡片收起来（提示是置顶窗口，会被截进成品图），用完 <c>Dispose</c> 恢复。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 可嵌套：截图覆盖层、取图 / 抓帧流程各自都会调一次，只有最外层真正收起、最外层释放时放回来。
    /// </para>
    /// <para>
    /// 收起在 UI 线程上**同步**完成并留一次桌面重绘的时间（<see cref="CaptureSettleMs"/>），
    /// 否则「刚 Hide 完立刻抓屏」还可能抓到桌面还没刷新掉的那一帧。
    /// 收起期间新弹的提示也一并藏起来、记在同一批里，恢复时一起放回；
    /// 停留时间在收起期间冻住（见 <see cref="ToastWindow.HideForCapture"/>），
    /// 框选十几秒也不会把用户还没读到的提示耗掉。
    /// </para>
    /// </remarks>
    public static IDisposable SuppressForCapture()
    {
        var app = Application.Current;
        if (app == null) return new NoScope();

        try
        {
            if (app.Dispatcher.CheckAccess()) HideForCaptureCore();
            else app.Dispatcher.Invoke(HideForCaptureCore);
        }
        catch (Exception ex)
        {
            AppLog.Warn("Toast", $"收起提示失败：{ex.Message}");
        }

        return new CaptureScope();
    }

    private static void HideForCaptureCore()
    {
        if (_captureDepth++ > 0) return;      // 嵌套：最外层已经收好了
        if (Visible.Count == 0) return;       // 没有卡片，不用等重绘

        _captured = Visible.ToList();
        foreach (var toast in _captured)
        {
            try { toast.HideForCapture(); } catch { /* 正在关闭 */ }
        }

        try { System.Threading.Thread.Sleep(CaptureSettleMs); } catch { /* 正在退出 */ }
    }

    private static void RestoreAfterCapture()
    {
        var app = Application.Current;
        if (app == null) return;

        try
        {
            if (app.Dispatcher.CheckAccess()) RestoreAfterCaptureCore();
            else app.Dispatcher.BeginInvoke(RestoreAfterCaptureCore);
        }
        catch (Exception ex)
        {
            AppLog.Warn("Toast", $"恢复提示失败：{ex.Message}");
        }
    }

    private static void RestoreAfterCaptureCore()
    {
        if (_captureDepth > 0) _captureDepth--;
        if (_captureDepth > 0) return;

        var captured = _captured;
        _captured = null;
        if (captured == null || captured.Count == 0) return;

        foreach (var toast in captured)
        {
            try { toast.ShowAfterCapture(); } catch { /* 已经关掉了 */ }
        }

        Reflow();
    }

    private static void CloseCore(string key)
    {
        if (!ByKey.TryGetValue(key, out var toast)) return;
        ByKey.Remove(key);
        Visible.Remove(toast);
        toast.Dismiss();
        Reflow();
    }

    private static void SafeShowCore(string text, string? title, int durationMs, ToastKind kind,
        string? key, Action? onClick, string? actionText, ToastPosition position, bool dedupeSameText)
    {
        try { ShowCore(text, title, durationMs, kind, key, onClick, actionText, position, dedupeSameText); }
        catch (Exception ex) { AppLog.Warn("Toast", $"提示弹窗显示失败：{ex.Message}"); }
    }

    private static void ShowCore(string text, string? title, int durationMs, ToastKind kind,
        string? key, Action? onClick, string? actionText, ToastPosition position, bool dedupeSameText)
    {
        long now = Environment.TickCount64;
        string normalizedTitle = title ?? "";

        // 同一个 key：就地更新内容 + 次数，不新开一条（循环里的提示不会刷满屏幕）。
        if (!string.IsNullOrEmpty(key) && ByKey.TryGetValue(key, out var existing) && Visible.Contains(existing))
        {
            existing.SetContent(title, text, kind, onClick, actionText);
            existing.Bump();
            existing.StartCountdown(durationMs);
            if (Meta.TryGetValue(existing, out var existingMeta))
            {
                existingMeta.Title = normalizedTitle;
                existingMeta.Text = text;
                existingMeta.Kind = kind;
                existingMeta.LastShownTick = now;
            }
            Reflow();
            return;
        }

        // 无 key 的系统提示：同一标题 + 正文 + 语气在 1 秒内重复，就地累加、重置倒计时，不叠新卡。
        if (dedupeSameText && string.IsNullOrEmpty(key))
        {
            for (int i = Visible.Count - 1; i >= 0; i--)
            {
                ToastWindow candidate = Visible[i];
                if (!Meta.TryGetValue(candidate, out ToastMeta? meta)) continue;
                if (!ToastDedupe.ShouldMerge(meta.Key, meta.Title, meta.Text, meta.Kind, meta.LastShownTick,
                        null, normalizedTitle, text, kind, now))
                    continue;
                candidate.Bump();
                candidate.StartCountdown(durationMs);
                meta.LastShownTick = now;
                Reflow();
                return;
            }
        }

        // 先把最旧的移出列表再让它淡出：Dismiss 是异步的，等它关闭会导致这里空转。
        while (Visible.Count >= MaxVisible)
        {
            var oldest = Visible[0];
            Visible.RemoveAt(0);
            oldest.Dismiss();
        }

        var toast = new ToastWindow(title, text, kind, position)
        {
            ActionText = actionText ?? "",
            ClickAction = onClick,
        };
        toast.Closed += (_, _) =>
        {
            Visible.Remove(toast);
            Meta.Remove(toast);
            if (!string.IsNullOrEmpty(key)
                && ByKey.TryGetValue(key, out var mapped)
                && ReferenceEquals(mapped, toast))
                ByKey.Remove(key);
            Reflow();
        };

        Visible.Add(toast);
        Meta[toast] = new ToastMeta
        {
            Key = key,
            Title = normalizedTitle,
            Text = text,
            Kind = kind,
            LastShownTick = now,
        };
        if (!string.IsNullOrEmpty(key)) ByKey[key] = toast;

        toast.Show();
        toast.UpdateLayout();   // SizeToContent=Height：先量出高度才能往上堆
        Reflow();
        // 首次显示可能恰逢 WM_DPICHANGED：下一帧再排一次，保证用的是稳定后的 DPI 状态（幂等）。
        toast.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(RequestReflow));
        toast.StartCountdown(durationMs);

        // 截图 / 抓帧进行中新弹的提示：直接跟着藏起来，等收起结束再一起放回
        // （否则它会出现在覆盖层的取景里 / 重新截图抓到的画面里）。
        if (_captureDepth > 0)
        {
            toast.HideForCapture();
            (_captured ??= new List<ToastWindow>()).Add(toast);
        }
    }

    /// <summary>全屏拍摄 / 捕获恢复、DPI / 显示设置变化或窗口 DpiChanged 后，在 UI 线程重排一次。</summary>
    internal static void RequestReflow()
    {
        var app = Application.Current;
        if (app == null) return;
        try
        {
            if (app.Dispatcher.CheckAccess()) Reflow();
            else app.Dispatcher.BeginInvoke(new Action(Reflow));
        }
        catch (Exception ex)
        {
            AppLog.Warn("Toast", $"提示重排失败：{ex.Message}");
        }
    }

    /// <summary>重排防重入：跨屏物理移动可能同步触发 Window.DpiChanged → RequestReflow。</summary>
    private static bool _reflowing;
    private static bool _reflowAgain;

    /// <summary>HWND 尚未创建退回 DIP 兜底的警告只写一次，正常路径不应命中。</summary>
    private static bool _noHwndWarned;

    /// <summary>
    /// 按位置分组重新排版：右下 / 左下 / 底部居中往上堆，右上 / 左上 / 顶部居中往下堆。
    /// **全部走物理像素**：实时取主显示器 <see cref="Screens.Primary"/> 的物理工作区与缩放
    /// （查询失败才退回光标所在屏），卡片尺寸优先取 <see cref="WindowPlacement.PhysicalRect"/> 的实际物理宽高，
    /// 边距 / 间距 = DIP × 目标屏实时缩放，最后经 <see cref="WindowPlacement.MovePhysical"/>（SetWindowPos）钉位；
    /// 不再写 <c>Left/Top</c>（仅 HWND 未就绪时兜底并告警），也不把窗口自己的 WPF DPI 换算当成可信来源。
    /// 移动后校验物理矩形是否完整落在目标工作区内，越界则物理夹回并记一次警告。
    /// </summary>
    private static void Reflow()
    {
        if (Visible.Count == 0 || _reflowing)
        {
            if (_reflowing) _reflowAgain = true;
            return;
        }

        _reflowing = true;
        try
        {
            // 跨屏移动可能触发 DpiChanged 再次请求重排：同一轮最多复算几次，避免递归 / 死循环。
            for (int pass = 0; pass < 4; pass++)
            {
                _reflowAgain = false;
                ReflowCore();
                if (!_reflowAgain) break;
            }
        }
        finally
        {
            _reflowing = false;
            _reflowAgain = false;
        }
    }

    private static void ReflowCore()
    {
        if (Visible.Count == 0) return;

        ScreenGeometry? target = Screens.Primary();
        if (target == null && Win32.GetCursorPos(out var cursor))
            target = Screens.At(cursor.X, cursor.Y);
        if (target == null)
        {
            AppLog.Warn("Toast", "无法取得显示器几何，提示未定位");
            return;
        }

        Int32Rect work = target.WorkBounds;
        double scale = target.Scale > 0 ? target.Scale : 1.0;
        double margin = MarginPx * scale;
        double gap = GapPx * scale;
        var area = new Rect(work.X, work.Y, work.Width, work.Height);

        foreach (var group in Visible.GroupBy(t => t.Position))
        {
            var toasts = group.ToList();

            // 最新的贴边，旧的往外推（与原来的堆叠顺序一致）。
            var sizes = new List<Size>(toasts.Count);
            for (int i = toasts.Count - 1; i >= 0; i--)
            {
                ToastWindow toast = toasts[i];
                if (WindowPlacement.PhysicalRect(toast) is Int32Rect actual)
                {
                    sizes.Add(new Size(actual.Width, actual.Height));
                }
                else
                {
                    double widthDip = toast.ActualWidth > 0 ? toast.ActualWidth : toast.Width;
                    double heightDip = toast.ActualHeight > 0 ? toast.ActualHeight : 60;
                    if (double.IsNaN(widthDip) || widthDip <= 0) widthDip = 380;
                    if (double.IsNaN(heightDip) || heightDip <= 0) heightDip = 60;
                    sizes.Add(new Size(Math.Round(widthDip * scale), Math.Round(heightDip * scale)));
                }
            }

            List<Point> spots = ScreenPlacement.ToastStack(sizes, group.Key, area, margin, gap);
            for (int i = 0; i < toasts.Count; i++)
            {
                ToastWindow toast = toasts[toasts.Count - 1 - i];
                int x = (int)Math.Round(spots[i].X);
                int y = (int)Math.Round(spots[i].Y);

                if (!WindowPlacement.MovePhysical(toast, x, y))
                {
                    if (!_noHwndWarned)
                    {
                        _noHwndWarned = true;
                        AppLog.Warn("Toast", "提示窗口句柄未就绪，暂以 DIP 坐标兜底");
                    }
                    toast.Left = x / scale;
                    toast.Top = y / scale;
                    continue;
                }

                // 自检兜底：物理钉位后仍要完整落在目标工作区内；越界就按同一份夹取算法拉回并告警。
                if (WindowPlacement.PhysicalRect(toast) is Int32Rect placed
                    && (placed.X < work.X || placed.Y < work.Y
                        || placed.X + placed.Width > work.X + work.Width
                        || placed.Y + placed.Height > work.Y + work.Height))
                {
                    Int32Rect clamped = ScreenPlacement.ClampPhysical(
                        placed.X, placed.Y, placed.Width, placed.Height, work);
                    if (clamped.X != placed.X || clamped.Y != placed.Y)
                        WindowPlacement.MovePhysical(toast, clamped.X, clamped.Y);
                    AppLog.Warn("Toast",
                        $"提示已从屏外夹回工作区（目标 {work.X},{work.Y},{work.Width},{work.Height} 实际 {placed.X},{placed.Y},{placed.Width},{placed.Height}）");
                }
            }
        }
    }
}

/// <summary>
/// 无 key 提示的短窗口同文去重判定（纯函数，<c>--selftest</c> 直接断言边界）。
/// 带 key 的提示只按 key 就地替换，不参与同文合并；<c>ui.toast</c> 显式提示也不参与。
/// </summary>
internal static class ToastDedupe
{
    /// <summary>同一标题 + 正文 + 语气在该窗口内重复，视为同一次事件的重发。</summary>
    public const int SameTextWindowMs = 1000;

    public static bool ShouldMerge(string? keyA, string? titleA, string textA, ToastKind kindA, long atA,
        string? keyB, string? titleB, string textB, ToastKind kindB, long atB)
    {
        if (!string.IsNullOrEmpty(keyA) || !string.IsNullOrEmpty(keyB)) return false;
        long delta = atB - atA;
        return delta >= 0 && delta <= SameTextWindowMs
               && kindA == kindB
               && string.Equals(titleA ?? "", titleB ?? "", StringComparison.Ordinal)
               && string.Equals(textA, textB, StringComparison.Ordinal);
    }
}
