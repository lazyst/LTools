using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using LTools.Core;
using LTools.Core.Actions;
using LTools.Core.Link;
using LTools.Views;
using LTools.Views.Controls;

namespace LTools.Features.UserUi;

/// <summary>
/// 宿主里的一扇用户 XAML 窗口：绑定状态、挂事件、跑定时器、收起时把最终状态带回去。
/// </summary>
/// <remarks>
/// 窗口一律**非模态**（<see cref="Window.Show"/>）：模态框会占住宿主 UI 线程，
/// 停止热键 / <c>ui.window.close</c> 就关不掉它。等待由执行器那侧做，不在这里卡 UI。
/// </remarks>
internal sealed class UiXamlHostWindow
{
    private readonly Window _window;
    private readonly UiObject _state;
    private readonly string _sessionId;
    private readonly string _key;
    private readonly string _tickAction;
    private DispatcherTimer? _tick;
    private string _closeReason = "closed";
    private int _closed;
    private bool _applying;

    /// <summary>每个控件、每种动作型事件最后一次真正发出去的时刻（<c>lt:Att.Debounce</c> 用）。</summary>
    private readonly Dictionary<FrameworkElement, Dictionary<string, long>> _lastFired = new();

    private readonly TaskCompletionSource<bool> _shown =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private readonly TaskCompletionSource<(string Reason, Dictionary<string, Value> State)> _closedSignal =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    public UiXamlHostWindow(Window window, UiWindowOpenRequest request)
    {
        _window = window;
        _state = new UiObject(request.State ?? new Dictionary<string, Value>());
        _sessionId = request.SessionId;
        _key = request.Key ?? "";
        _tickAction = request.TickAction ?? "";

        _window.DataContext = _state;
        _window.Closed += (_, _) => OnClosed();

        // 用户窗口是独立窗口：默认任务栏有按钮，最小化后能从任务栏点回来。
        // 只有 XAML 自己写了 ShowInTaskbar="False" 才尊重；这种窗口在下面加一条最小化兜底，
        // 免得用户一旦最小化就再也找不回来（没有 Owner 也没有任务栏按钮）。
        if (!_window.ShowInTaskbar)
            GuardMinimizeWithoutTaskbar();

        // 不再挂 Owner（有 Owner 的窗口不进任务栏，还会跟着宿主窗口一起最小化 / 关闭）。
        // 没有 Owner 时 WPF 的 CenterOwner 会退化成手动定位、落到左上角，直接按屏幕居中。
        if (_window.WindowStartupLocation == WindowStartupLocation.CenterOwner
            || (_window.WindowStartupLocation == WindowStartupLocation.Manual
                && (double.IsNaN(_window.Left) || double.IsNaN(_window.Top))))
        {
            _window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        Attach(_window);

        if (request.TickMs > 0)
        {
            _tick = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(request.TickMs) };
            _tick.Tick += (_, _) => Fire("tick", null, _tickAction);
            _tick.Start();
        }
    }

    public string SessionId => _sessionId;

    public string Key => _key;

    public bool IsClosed => Volatile.Read(ref _closed) != 0;

    public Window Window => _window;

    public Task<bool> Shown => _shown.Task;

    public Task<(string Reason, Dictionary<string, Value> State)> ClosedSignal => _closedSignal.Task;

    /// <summary>显示窗口（必须已经在 UI 线程上）。</summary>
    public void Show()
    {
        try
        {
            WindowFront.Show(_window);
        }
        catch (Exception ex)
        {
            _closeReason = "无法显示窗口：" + ex.Message;
            _shown.TrySetResult(false);
            OnClosed();
            return;
        }

        _shown.TrySetResult(true);
    }

    /// <summary>
    /// 显式关掉任务栏按钮的窗口（HUD）没有恢复入口：最小化时直接还原并提示一次，
    /// 不让它进入「窗口还在、但用户永远找不到」的状态。
    /// </summary>
    private void GuardMinimizeWithoutTaskbar()
    {
        bool hinted = false;
        _window.StateChanged += (_, _) =>
        {
            if (_window.WindowState != WindowState.Minimized) return;

            try
            {
                _window.WindowState = WindowState.Normal;
                _window.Activate();
            }
            catch
            {
                // 正在关闭 / 窗口已释放：不再折腾。
                return;
            }

            if (hinted) return;
            hinted = true;
            try
            {
                ToastService.Show(
                    "这个窗口在 XAML 里关掉了任务栏按钮，最小化后会找不回来，已取消最小化。",
                    "用户界面", ToastService.DefaultDurationMs, ToastKind.info);
            }
            catch
            {
                // 提示失败不影响窗口。
            }
        };
    }

    /// <summary>把新状态写回窗口（<c>ui.window.patch</c>）。</summary>
    public void Apply(IReadOnlyDictionary<string, Value> state)
    {
        // 写模型期间控件会顺势改绑定（清选中、换列表项）：这些不是用户操作，
        // 既不能回发事件，也不能反过来改模型。
        _applying = true;
        try
        {
            using (_state.SuppressWrites())
                _state.Merge(state);
        }
        finally
        {
            _applying = false;
        }
    }

    /// <summary>关窗；<paramref name="state"/> 先写回再关。</summary>
    public void Close(string reason, IReadOnlyDictionary<string, Value>? state = null)
    {
        _closeReason = string.IsNullOrWhiteSpace(reason) ? "closed" : reason;
        if (state != null) Apply(state);

        if (IsClosed) return;
        if (!_window.IsVisible)
        {
            OnClosed();
            return;
        }

        try { _window.Close(); }
        catch { OnClosed(); }
    }

    private void OnClosed()
    {
        if (Interlocked.Exchange(ref _closed, 1) != 0) return;

        _tick?.Stop();
        _tick = null;

        var snapshot = _state.Snapshot();
        _closedSignal.TrySetResult((_closeReason, snapshot));
        UiXamlHost.Forget(this, _closeReason);

        // 窗口对象本身可能被 UIA 客户端通过 WindowAutomationPeer 持有；把内容树和绑定数据摘掉，
        // 至少不再让整个用户 XAML 树、事件闭包和图片跟着窗口一起常驻。
        _lastFired.Clear();
        try
        {
            _window.DataContext = null;
            _window.Content = null;
        }
        catch
        {
            // 窗口已经不可访问，忽略。
        }
    }

    // ============ 事件挂接 ============

    private void Attach(DependencyObject root)
    {
        if (root is FrameworkElement element)
        {
            if (Att.GetAction(element).Trim().Length > 0)
                Wire(element);

            if (element is TextBox textBox && Att.GetPlaceholder(textBox).Length > 0)
                TextBoxPlaceholder.SetText(textBox, Att.GetPlaceholder(textBox));

            if (Att.GetDragMove(element))
                WireDragMove(element);
        }

        System.Collections.IEnumerable children;
        try { children = LogicalTreeHelper.GetChildren(root); }
        catch { return; }

        foreach (object? child in children)
            if (child is DependencyObject dependencyObject)
                Attach(dependencyObject);
    }

    private static void WireDragMove(FrameworkElement element)
    {
        element.AddHandler(UIElement.MouseLeftButtonDownEvent, new MouseButtonEventHandler((_, e) =>
        {
            if (e.Handled || e.ButtonState != MouseButtonState.Pressed) return;
            if (IsInteractiveSource(e.OriginalSource as DependencyObject, element)) return;
            if (Window.GetWindow(element) is not Window window) return;

            try
            {
                window.DragMove();
                e.Handled = true;
            }
            catch (InvalidOperationException)
            {
                // 鼠标已松开或窗口还没显示：不拖动，也不把异常抛给用户。
            }
        }));
    }

    /// <summary>按下点落在按钮 / 输入 / 滑块等交互控件里时不启动窗口拖动。</summary>
    internal static bool IsInteractiveSource(DependencyObject? source, DependencyObject root)
    {
        for (DependencyObject? current = source; current != null; current = ParentOf(current))
        {
            if (current is ButtonBase or TextBoxBase or PasswordBox or Slider or Thumb
                or ScrollBar or ComboBox or Selector)
            {
                return true;
            }

            if (ReferenceEquals(current, root)) break;
        }

        return false;
    }

    private static DependencyObject? ParentOf(DependencyObject current)
    {
        try
        {
            if (current is Visual or System.Windows.Media.Media3D.Visual3D)
                return VisualTreeHelper.GetParent(current) ?? LogicalTreeHelper.GetParent(current);
            return LogicalTreeHelper.GetParent(current);
        }
        catch
        {
            return null;
        }
    }

    private void Wire(FrameworkElement element)
    {
        string declared = Att.GetEvent(element).Trim().ToLowerInvariant();
        string kind = declared.Length > 0 ? declared : DefaultKind(element);

        switch (kind)
        {
            case "click":
                if (element is ButtonBase)
                    element.AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler((_, _) => Fire("click", element, Att.GetAction(element))));
                else
                    element.AddHandler(UIElement.MouseLeftButtonUpEvent, new MouseButtonEventHandler((_, _) => Fire("click", element, Att.GetAction(element))));
                break;

            case "doubleclick":
            case "mousedoubleclick":
                element.AddHandler(Control.MouseDoubleClickEvent, new MouseButtonEventHandler((_, _) => Fire("doubleclick", element, Att.GetAction(element))));
                break;

            case "selectionchanged":
                if (element is Selector selector)
                    selector.AddHandler(Selector.SelectionChangedEvent, new SelectionChangedEventHandler((_, _) => Fire("selectionChanged", element, Att.GetAction(element))));
                break;

            case "textchanged":
                if (element is TextBoxBase textBox)
                    textBox.AddHandler(TextBoxBase.TextChangedEvent, new TextChangedEventHandler((_, _) => Fire("textChanged", element, Att.GetAction(element))));
                break;

            case "checked":
                if (element is ToggleButton toggle)
                    toggle.AddHandler(ToggleButton.CheckedEvent, new RoutedEventHandler((_, _) => Fire("checked", element, Att.GetAction(element))));
                break;

            case "unchecked":
                if (element is ToggleButton untoggle)
                    untoggle.AddHandler(ToggleButton.UncheckedEvent, new RoutedEventHandler((_, _) => Fire("unchecked", element, Att.GetAction(element))));
                break;

            case "valuechanged":
                if (element is RangeBase range)
                    range.AddHandler(RangeBase.ValueChangedEvent,
                        new RoutedPropertyChangedEventHandler<double>((_, _) => Fire("valueChanged", element, Att.GetAction(element))));
                break;

            case "loaded":
                element.AddHandler(FrameworkElement.LoadedEvent, new RoutedEventHandler((_, _) => Fire("loaded", element, Att.GetAction(element))));
                break;

            case "keydown":
                element.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler((_, e) =>
                    Fire("keyDown", element, Att.GetAction(element), key: UiKeyText.Describe(e))), handledEventsToo: true);
                break;

            case "keyup":
                element.AddHandler(UIElement.KeyUpEvent, new KeyEventHandler((_, e) =>
                    Fire("keyUp", element, Att.GetAction(element), key: UiKeyText.Describe(e))), handledEventsToo: true);
                break;

            case "drop":
                element.AllowDrop = true;
                element.AddHandler(UIElement.DragOverEvent, new DragEventHandler((_, e) =>
                {
                    e.Effects = DragDropEffects.Copy;
                    e.Handled = true;
                }));
                element.AddHandler(UIElement.DropEvent, new DragEventHandler((_, e) =>
                {
                    e.Handled = true;
                    var files = new List<string>();
                    if (e.Data.GetData(DataFormats.FileDrop) is string[] paths)
                        files.AddRange(paths.Where(p => !string.IsNullOrWhiteSpace(p)));
                    Fire("drop", element, Att.GetAction(element), files);
                }));
                break;

            case "mousewheel":
                element.AddHandler(UIElement.MouseWheelEvent, new MouseWheelEventHandler((_, _) => Fire("mouseWheel", element, Att.GetAction(element))), handledEventsToo: true);
                break;
        }
    }

    private static string DefaultKind(FrameworkElement element) => element switch
    {
        TextBoxBase => "textchanged",
        Selector => "selectionchanged",
        RangeBase => "valuechanged",
        ButtonBase => "click",
        _ => "click",
    };

    private void Fire(string kind, FrameworkElement? element, string? action, List<string>? files = null,
        string? key = null)
    {
        string text = (action ?? "").Trim();
        if (text.Length == 0 && kind != "tick") return;
        if (_applying) return;
        if (element != null && IsDebouncable(kind) && IsDebounced(element, kind)) return;   // 连点合并

        // 事件前把整扇窗口里「会改值的控件」都写回一次绑定源：TextBox 默认 LostFocus，
        // 但用户点按钮时焦点可能还没挪走；用得到的状态必须是屏幕上的最新值。
        UpdateSources(_window);

        string? name = element?.Name;
        if (string.IsNullOrWhiteSpace(name)) name = null;

        object? value = ReadValue(element, kind);
        int index = element is Selector selector ? selector.SelectedIndex : -1;

        var request = new UiWindowEvent(
            _sessionId,
            kind,
            name,
            text,
            UiValueMap.ToValue(value),
            index,
            files,
            _state.Snapshot(),
            key);

        UiXamlHost.Publish(request);
    }

    private static void UpdateSources(DependencyObject root)
    {
        switch (root)
        {
            case TextBox textBox:
                textBox.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
                break;
            case ToggleButton toggle:
                toggle.GetBindingExpression(ToggleButton.IsCheckedProperty)?.UpdateSource();
                break;
            case Selector selector:
                selector.GetBindingExpression(Selector.SelectedIndexProperty)?.UpdateSource();
                selector.GetBindingExpression(Selector.SelectedItemProperty)?.UpdateSource();
                break;
            case RangeBase range:
                range.GetBindingExpression(RangeBase.ValueProperty)?.UpdateSource();
                break;
        }

        System.Collections.IEnumerable children;
        try { children = LogicalTreeHelper.GetChildren(root); }
        catch { return; }

        foreach (object? child in children)
            if (child is DependencyObject dependencyObject)
                UpdateSources(dependencyObject);
    }

    private static object? ReadValue(FrameworkElement? element, string kind) => element switch
    {
        TextBox textBox => textBox.Text,
        RichTextBox rich => new TextRange(rich.Document.ContentStart, rich.Document.ContentEnd).Text,
        ToggleButton toggle => toggle.IsChecked,
        Selector selector => selector.SelectedItem,
        RangeBase range => range.Value,
        _ => null,
    };

    /// <summary>只有「用户主动做一次」的事件才防抖；输入 / 滑块 / 选中 / 滚轮由执行器侧合并。</summary>
    private static bool IsDebouncable(string kind) => kind.ToLowerInvariant() switch
    {
        "click" or "doubleclick" or "drop" or "checked" or "unchecked" => true,
        _ => false,
    };

    /// <summary>
    /// 同一控件同一种事件在 <c>lt:Att.Debounce</c> 毫秒内只放第一个过去。
    /// 0（默认）= 不合并，恢复「每次点击都执行」。
    /// </summary>
    private bool IsDebounced(FrameworkElement element, string kind)
    {
        int window = ParseDebounce(Att.GetDebounce(element));
        if (window <= 0) return false;

        long now = Environment.TickCount64;
        if (!_lastFired.TryGetValue(element, out Dictionary<string, long>? byKind))
            _lastFired[element] = byKind = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);

        if (byKind.TryGetValue(kind, out long last) && now - last < window) return true;

        byKind[kind] = now;
        return false;
    }

    private static int ParseDebounce(string raw) =>
        int.TryParse((raw ?? "").Trim(), out int ms) ? Math.Clamp(ms, 0, 5_000) : 0;
}
