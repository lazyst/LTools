using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using LTools.Core;
using LTools.Core.Actions;
using LTools.Features;

namespace LTools.Views;

/// <summary>
/// 键鼠回放的「录制数据」那一行：摘要 +「● 录制」+「▾ 来源（录制 / 从键鼠回放复制 / 清空）」。
/// </summary>
/// <remarks>
/// <para>
/// 数据本身是一长段紧凑文本（<see cref="MacroData"/>），摊进输入框既没法看也没法改，所以只显示
/// 「12.3 秒 · 428 事件 · 约 96 KB」，真正的入口是录制与从别的动作复制。
/// </para>
/// <para>
/// 简单动作表单（键鼠回放）与组合编辑器的 <c>data</c> 参数共用这一份，别再各写一遍。
/// 录制要钩子，执行器那侧录完把数据送回（<see cref="MacroRecording.Recorded"/>），用票号认领。
/// </para>
/// </remarks>
internal sealed class MacroDataPicker : Grid
{
    private readonly FrameworkElement _owner;
    private readonly string? _excludeActionId;
    private readonly TextBlock _summary;
    private readonly Button _record;
    private readonly Button _menu;
    private readonly DispatcherTimer _emptyCheck;

    private string _text;
    private string? _ticket;
    private bool _recording;
    private bool _listening;

    /// <param name="owner">取样式资源用的元素（窗口或表单根）。</param>
    /// <param name="text">当前那段数据（空 = 还没录）。</param>
    /// <param name="excludeActionId">「从键鼠回放复制」里排除的动作（正在编辑的这个自己）。</param>
    public MacroDataPicker(FrameworkElement owner, string? text, string? excludeActionId = null)
    {
        _owner = owner;
        _excludeActionId = excludeActionId;
        _text = text ?? "";

        _summary = new TextBlock
        {
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
        };

        _record = new Button
        {
            Content = "● 录制",
            Style = (Style)owner.FindResource("Btn"),
            MinHeight = 28,
            Padding = new Thickness(10, 2, 10, 2),
            Margin = new Thickness(10, 0, 0, 0),
            ToolTip = "录一段键鼠操作：录制期间窗口会藏起来，按停止热键 / 再点「停止」结束，录完直接填进来",
        };

        _menu = new Button
        {
            Content = "▾ 来源",
            Style = (Style)owner.FindResource("BtnGhost"),
            MinHeight = 28,
            Padding = new Thickness(8, 2, 8, 2),
            Margin = new Thickness(6, 0, 0, 0),
            ToolTip = "录制一段，或从别的键鼠回放复制一份（复制，不是引用）",
        };

        ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        Children.Add(_summary);
        SetColumn(_record, 1);
        Children.Add(_record);
        SetColumn(_menu, 2);
        Children.Add(_menu);

        _record.Click += (_, _) => Record();
        _menu.Click += (_, _) => ShowMenu();

        _emptyCheck = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(1500),
        };
        _emptyCheck.Tick += OnEmptyCheck;

        Loaded += (_, _) => Attach();
        Unloaded += (_, _) => Detach();

        Update();
    }

    /// <summary>当前那段数据（写它不会触发 <see cref="Changed"/>）。</summary>
    public string Data
    {
        get => _text;
        set
        {
            _text = value ?? "";
            Update();
        }
    }

    /// <summary>用户按钮改了数据（录制完成 / 复制 / 清空）后触发。</summary>
    public event Action? Changed;

    /// <summary>窗口真要关了：退订事件并停掉自己发起的录制（<c>Unloaded</c> 也会做一次）。</summary>
    public void DetachWindow()
    {
        Detach();
    }

    private void Attach()
    {
        if (_listening) return;
        _listening = true;
        MacroRecording.Recorded += OnRecorded;
        MacroRecording.Stopped += OnStopped;
    }

    private void Detach()
    {
        if (!_listening) return;
        _listening = false;
        MacroRecording.Recorded -= OnRecorded;
        MacroRecording.Stopped -= OnStopped;
        _emptyCheck.Stop();

        // 正在录、表单却被关掉：把录制停掉，别留一个没人收的录制会话。
        if (_recording)
        {
            _recording = false;
            MacroRecording.Stop();
        }
    }

    /// <summary>刷新摘要与按钮（数据变了 / 录制状态变了都走它）。</summary>
    private void Update()
    {
        MacroData? data = MacroData.Parse(_text);
        bool hasData = data is { IsEmpty: false };

        if (_recording)
        {
            _summary.Text = "录制中…（按停止热键或再点「停止」结束）";
            _summary.Foreground = (Brush)_owner.FindResource("TextBrush");
        }
        else if (hasData)
        {
            int kb = Math.Max(1, _text.Length / 1024);
            _summary.Text = $"{data!.Summary} · 约 {kb} KB";
            _summary.Foreground = (Brush)_owner.FindResource("SecondaryTextBrush");
        }
        else
        {
            _summary.Text = "还没有录制数据";
            _summary.Foreground = (Brush)_owner.FindResource("DangerBrush");
        }

        _record.Content = _recording ? "■ 停止" : "● 录制";
    }

    // ============ 录制 ============

    private void Record()
    {
        if (_recording || MacroRecording.IsRecording)
        {
            // 自己发起的那一段：点第二次 = 停止；别人发起的录制不归这里管。
            if (_recording)
            {
                _recording = false;
                MacroRecording.Stop();
                Update();
            }
            return;
        }

        _ticket = Guid.NewGuid().ToString("N");
        _recording = true;
        if (!MacroRecording.StartForStep(_ticket, out string? error))
        {
            _recording = false;
            Update();
            if (!string.IsNullOrEmpty(error))
                ToastService.Show(error, "键鼠回放", ToastService.LongMs, ToastKind.error,
                    key: "macro:record:hint");
            return;
        }

        Update();
    }

    private void OnRecorded(MacroRecordResult result)
    {
        if (!_recording) return;
        if (!string.Equals(result.Ticket, _ticket, StringComparison.Ordinal)) return;

        _emptyCheck.Stop();
        _recording = false;
        _text = result.Data.Serialize();
        Update();
        Changed?.Invoke();

        ToastService.Show($"已录制 {result.Data.Summary}", "键鼠回放", 2400, ToastKind.success,
            key: "macro:recorded");
    }

    /// <summary>
    /// 录完什么都没录到：录制器不发 <see cref="MacroRecording.Recorded"/>（空数据没地方放），
    /// 这里得把「录制中…」收回来。给数据回传留一点时间（链路往返），到点还没到才当真没录到。
    /// </summary>
    private void OnStopped()
    {
        if (!_recording) return;
        _emptyCheck.Stop();
        _emptyCheck.Start();
    }

    private void OnEmptyCheck(object? sender, EventArgs e)
    {
        _emptyCheck.Stop();
        if (!_recording) return;
        _recording = false;
        Update();
        ToastService.Show("没有录制到内容", "键鼠回放", 2400, ToastKind.warning,
            key: "macro:recorded:empty");
    }

    // ============ 「▾ 来源」 ============

    private void ShowMenu()
    {
        var menu = new ContextMenu();

        menu.Items.Add(Item("● 录制一段…", Record));

        var sources = ActionRegistry.All
            .Where(MacroAction.IsMacro)
            .Where(action => !string.Equals(action.Id, _excludeActionId, StringComparison.Ordinal))
            .OrderBy(action => action.Name, StringComparer.CurrentCulture)
            .ToList();

        if (sources.Count > 0)
        {
            menu.Items.Add(new Separator());
            menu.Items.Add(new MenuItem
            {
                Header = "从键鼠回放复制",
                IsEnabled = false,
                ToolTip = "把别的动作里那段数据复制过来（之后各改各的）",
            });

            foreach (ActionDto action in sources)
            {
                MacroData? data = MacroAction.DataOf(action);
                if (data == null || data.IsEmpty) continue;

                var item = new MenuItem
                {
                    Header = $"{action.Name} — {data.Summary}",
                    ToolTip = "复制这段录制数据到这一步",
                };
                item.Click += (_, _) => CopyFrom(action, data);
                menu.Items.Add(item);
            }
        }

        if (_text.Length > 0)
        {
            menu.Items.Add(new Separator());
            menu.Items.Add(Item("清空", Clear));
        }

        menu.PlacementTarget = _menu;
        menu.IsOpen = true;
    }

    private static MenuItem Item(string header, Action click)
    {
        var item = new MenuItem { Header = header };
        item.Click += (_, _) => click();
        return item;
    }

    private void CopyFrom(ActionDto action, MacroData data)
    {
        _text = data.Serialize();
        Update();
        Changed?.Invoke();

        ToastService.Show($"已复制「{action.Name}」的录制数据（{data.Summary}）", "键鼠回放",
            2600, ToastKind.success, key: "macro:copied");
    }

    private void Clear()
    {
        _text = "";
        Update();
        Changed?.Invoke();
    }
}
