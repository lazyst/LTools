using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using LTools.Core;
using LTools.Core.Actions;
using LTools.Core.Storage;
using LTools.Features;
using LTools.Features.Panel;
using LTools.Views.Controls;
using Microsoft.Win32;

namespace LTools.Views;

/// <summary>简单动作表单的结果：名称、参数、图标，以及「转换为组合动作」是否被点下。</summary>
internal sealed record SimpleActionEdit(string Name, Dictionary<string, string> Values, bool Convert, string Icon);

/// <summary>
/// 简单动作的极简表单：一种预设只问它自己的那一两个参数（文件 / 文件夹 / 程序 / 网址 / 命令…）。
/// </summary>
/// <remarks>
/// <para>
/// 它替代不了组合动作编辑器——**只改这一个动作单元的参数与名称**，要加步骤 / 变量 / 分支，
/// 走左下角「转换为组合动作…」（清掉 <see cref="ActionDto.SimpleKind"/> 后开编辑器）。
/// </para>
/// <para>
/// 字段按种类现建（照 <see cref="FeatureParamsDialog"/> 的做法），新增简单动作种类时只补一个
/// <c>switch</c> 分支；别为每种预设各写一个窗口。
/// </para>
/// </remarks>
public partial class SimpleActionDialog : Window
{
    private readonly SimpleActions.Kind _kind;
    private readonly ActionDto? _existing;

    private TextBox? _nameBox;
    private TextBox? _text;
    private TextBox? _extra;
    private TextBox? _workdir;
    private TextBox? _keyBox;
    private ComboBox? _terminalBox;
    private ComboBox? _modeBox;
    private MacroDataPicker? _macroData;
    private TextBox? _speedBox;
    private TextBox? _loopsBox;
    private TextBox? _gapBox;
    private TextBox? _countdownBox;
    private ComboBox? _contentBox;

    private ActionIconView? _iconPreview;
    private TextBlock? _iconTitle;
    private TextBlock? _iconSub;
    private Button? _iconChangeBtn;
    private Button? _iconResetBtn;
    private DispatcherTimer? _iconRefresh;
    private string _icon = IconCatalog.Default;

    private bool _nameTouched;
    private bool _settingName;

    /// <summary>录制期间已经让开（最小化了）：别重复让、关窗时也要停录制。</summary>
    private bool _macroSteppedAside;

    /// <summary>让开之前的窗口状态（原来是最大化就还原最大化）。</summary>
    private WindowState _macroRestoreState = WindowState.Normal;

    private SimpleActionDialog(SimpleActions.Kind kind, ActionDto? existing)
    {
        InitializeComponent();

        _kind = kind;
        _existing = existing;
        _nameTouched = existing != null;   // 已有动作的名字是用户的，不跟着参数变
        _icon = SimpleActions.IconForEdit(kind, existing?.Icon);

        Title = (existing == null ? "新建简单动作 · " : "编辑简单动作 · ") + kind.Name;
        Headline.Text = kind.Name;
        ConvertBtn.Visibility = existing == null ? Visibility.Collapsed : Visibility.Visible;

        BuildForm();

        Closed += (_, _) => _iconRefresh?.Stop();

        if (kind.Key == SimpleActions.ReplayMacro)
        {
            // 录制期间窗口必须藏起来（钩子透明，会把这里的点击也录进去）。
            MacroRecording.Started += OnRecordingStarted;
            MacroRecording.Stopped += OnRecordingStopped;
            Closed += (_, _) =>
            {
                MacroRecording.Started -= OnRecordingStarted;
                MacroRecording.Stopped -= OnRecordingStopped;
                _macroData?.DetachWindow();
                if (_macroSteppedAside) MacroRecording.Stop(force: true);
            };
        }
    }

    /// <summary>弹出表单；取消返回 null。</summary>
    internal static SimpleActionEdit? Show(Window? owner, SimpleActions.Kind kind, ActionDto? existing)
    {
        var dialog = new SimpleActionDialog(kind, existing)
        {
            Owner = owner,
            // 不强制置顶：有 owner 跟随它；没有 owner 就是普通窗口（任务栏有按钮、能切走）。
            Topmost = owner?.Topmost ?? false,
            ShowInTaskbar = owner == null,
        };
        WindowFront.Attach(dialog);
        return dialog.ShowDialog() == true ? dialog.Result : null;
    }

    /// <summary>确定后的结果（取消时为 null）。</summary>
    internal SimpleActionEdit? Result { get; private set; }

    // ============ 表单 ============

    private void BuildForm()
    {
        var values = SimpleActions.ValuesOf(_kind, _existing);

        var nameHost = FieldHost("名称");
        _nameBox = new TextBox
        {
            MinHeight = 30,
            Text = _existing?.Name ?? SimpleActions.DefaultName(_kind, values),
        };
        _nameBox.TextChanged += (_, _) =>
        {
            if (!_settingName) _nameTouched = true;
        };
        nameHost.Children.Add(_nameBox);
        FormHost.Children.Add(nameHost);

        switch (_kind.Key)
        {
            case SimpleActions.OpenFile:
                _text = TextRow("文件", values["path"], "要打开的文件");
                AddBrowseButton(_text, PickFile);
                AddWorkdirRow(values["workdir"]);
                break;

            case SimpleActions.OpenFolder:
                _text = TextRow("文件夹", values["path"], "要打开的文件夹");
                AddBrowseButton(_text, PickFolder);
                break;

            case SimpleActions.LaunchApp:
                _text = TextRow("程序", values["target"], "可执行文件 / 快捷方式 / 商店应用");
                // 用「选择应用/程序…」代替旧的文件浏览：开始菜单、桌面、注册表、商店应用都在里面，
                // 绿色软件也能在弹窗里点「浏览 exe…」自己选。
                AddBrowseButton(_text, owner => AppPickerWindow.Pick(owner, _text?.Text), "选择应用…");
                _extra = TextRow("参数", values["args"], "可留空；会原样追加在程序路径后面");
                AddWorkdirRow(values["workdir"]);
                break;

            case SimpleActions.OpenUrl:
                _text = TextRow("网址", values["url"], "如 https://example.com");
                break;
            case SimpleActions.RunCommand:
                _text = TextRow("命令", values["command"], "一行或多行；按下面选的终端执行", multiline: true);
                AddTerminalRow(values["terminal"]);
                AddModeRow(values["capture"] == "true");
                AddWorkdirRow(values["workdir"]);
                break;

            case SimpleActions.SendKeys:
                _keyBox = TextRow("按键", "", "点这里，然后直接按下要发送的组合键（如 Ctrl+S）",
                    hint: "点击按键框后直接按下组合键；Esc 取消、Tab 结束录入。");
                HotkeyCapture.SetHotkey(_keyBox, ChordOf(values));
                HotkeyCapture.Attach(_keyBox, _ => RefreshName());
                break;

            case SimpleActions.ReplayMacro:
                AddMacroDataRow(values[MacroAction.DataKey]);
                _speedBox = TextRow("速度倍率", values["speed"], "0.1–5；1 = 按录制时的节奏");
                _loopsBox = TextRow("循环次数", values["loops"],
                    "1–99；-1 = 一直循环（按停止热键结束）");
                _gapBox = TextRow("循环间隔", values["gapMs"], "毫秒（0–60000）；两轮之间额外等多久，0 = 紧接下一轮");
                _countdownBox = TextRow("开始前倒计时", values["countdownMs"], "毫秒；0 = 立刻开始");
                AddContentRow(values["content"]);
                break;
        }

        if (SimpleActions.IsTargetKind(_kind) && _text != null)
        {
            _text.TextChanged += (_, _) =>
            {
                if (string.Equals(_icon, SimpleActions.TargetIcon, StringComparison.Ordinal))
                    ScheduleIconPreviewRefresh();
            };
        }

        AddIconRow();

        FormHost.Children.Add(new TextBlock
        {
            Text = _kind.Description,
            Style = (Style)FindResource("HintLabel"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 2, 0, 0),
        });

        // 新建时默认名跟着第一个字段走（取文件名的词干、网址的主机名、命令第一行…）
        RefreshName();
    }

    // ============ 图标行 ============

    /// <summary>参数行之后、种类说明之前的「图标」行：36×36 预览（图标 22px Regular）+ 两行文字 + 更换 / 恢复默认。</summary>
    private void AddIconRow()
    {
        var host = FieldHost("图标");
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        _iconPreview = new ActionIconView
        {
            Width = 22,
            Height = 22,
            Weight = ActionIconWeight.Regular,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = (Brush)FindResource("TextBrush"),
        };
        _iconPreview.TargetStateChanged += (_, _) => UpdateIconText();

        grid.Children.Add(new Border
        {
            Width = 36,
            Height = 36,
            CornerRadius = new CornerRadius(8),
            Background = (Brush)FindResource("SurfaceAltBrush"),
            BorderBrush = (Brush)FindResource("BorderBrush"),
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            Child = _iconPreview,
        });

        var texts = new StackPanel
        {
            Margin = new Thickness(10, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        _iconTitle = new TextBlock
        {
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource("TextBrush"),
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        _iconSub = new TextBlock
        {
            FontSize = 11,
            Margin = new Thickness(0, 2, 0, 0),
            Foreground = (Brush)FindResource("HintTextBrush"),
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        texts.Children.Add(_iconTitle);
        texts.Children.Add(_iconSub);
        Grid.SetColumn(texts, 1);
        grid.Children.Add(texts);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _iconChangeBtn = new Button
        {
            Style = (Style)FindResource("Btn"),
            Content = "更换图标…",
            MinWidth = 88,
            Height = 30,
            Padding = new Thickness(10, 0, 10, 0),
        };
        _iconChangeBtn.Click += ChangeIcon_Click;
        _iconResetBtn = new Button
        {
            Style = (Style)FindResource("BtnGhost"),
            Content = "恢复默认",
            MinWidth = 62,
            Height = 30,
            Margin = new Thickness(6, 0, 0, 0),
            Padding = new Thickness(6, 0, 6, 0),
        };
        _iconResetBtn.Click += ResetIcon_Click;
        buttons.Children.Add(_iconChangeBtn);
        buttons.Children.Add(_iconResetBtn);
        Grid.SetColumn(buttons, 2);
        grid.Children.Add(buttons);

        host.Children.Add(grid);
        FormHost.Children.Add(host);
        RefreshIconRow();
    }

    private ActionIconRef CurrentIconRef()
    {
        return ActionIconRef.ForSimple(_kind, _icon, ReadValues());
    }

    private void ScheduleIconPreviewRefresh()
    {
        if (_iconRefresh == null)
        {
            _iconRefresh = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            _iconRefresh.Tick += (_, _) =>
            {
                _iconRefresh!.Stop();
                if (string.Equals(_icon, SimpleActions.TargetIcon, StringComparison.Ordinal))
                    RefreshIconRow();
            };
        }
        _iconRefresh.Stop();
        _iconRefresh.Start();
    }

    private void RefreshIconRow()
    {
        if (_iconPreview == null) return;
        _iconPreview.IconRef = CurrentIconRef();
        UpdateIconText();
        if (_iconResetBtn != null)
            _iconResetBtn.IsEnabled = !string.Equals(_icon, SimpleActions.DefaultIcon(_kind), StringComparison.Ordinal);
    }

    private void UpdateIconText()
    {
        if (_iconTitle == null || _iconSub == null || _iconPreview == null) return;

        if (string.Equals(_icon, SimpleActions.TargetIcon, StringComparison.Ordinal)
            && SimpleActions.IsTargetKind(_kind))
        {
            _iconTitle.Text = "使用目标图标";
            string name = SimpleActions.TargetDisplayName(_iconPreview.IconRef.Target);
            string sub = _iconPreview.TargetMissing || name.Length == 0
                ? "未找到目标，使用默认图标"
                : $"{name} · 跟随目标文件";
            _iconSub.Text = sub;
            _iconSub.ToolTip = sub;
            return;
        }

        if (IconStore.IsCustomLike(_icon))
        {
            if (IconStore.TryParse(_icon, out string sha16))
            {
                string display = IconStore.DisplayNameOf(_icon, out bool customMissing);
                _iconTitle.Text = $"自定义图标 · {display}";
                string sub = customMissing
                    ? $"custom:{sha16} · 文件缺失，将回退默认图标"
                    : $"custom:{sha16}";
                _iconSub.Text = sub;
                _iconSub.ToolTip = sub;
            }
            else
            {
                _iconTitle.Text = $"自定义图标 · {_icon}";
                _iconSub.Text = "引用格式不合法，将回退默认图标";
                _iconSub.ToolTip = _iconSub.Text;
            }
            return;
        }

        if (string.IsNullOrWhiteSpace(_icon))
        {
            _iconTitle.Text = "未选择图标";
            _iconSub.Text = "确定时将使用默认图标";
        }
        else if (IconCatalog.Contains(_icon))
        {
            _iconTitle.Text = $"内置图标 · {_icon}";
            _iconSub.Text = $"Phosphor Regular · {IconCatalog.LabelOf(_icon)}";
        }
        else
        {
            _iconTitle.Text = $"未知图标 · {_icon}";
            _iconSub.Text = "将使用默认图标";
        }
        _iconSub.ToolTip = _iconSub.Text;
    }

    private void ChangeIcon_Click(object sender, RoutedEventArgs e)
    {
        string? chosen = IconPickerDialog.Show(this, _kind, ReadValues(), _icon);
        if (chosen == null) return;
        _icon = chosen;
        RefreshIconRow();
    }

    private void ResetIcon_Click(object sender, RoutedEventArgs e)
    {
        _icon = SimpleActions.DefaultIcon(_kind);
        RefreshIconRow();
    }

    private StackPanel FieldHost(string label)
    {
        var host = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
        host.Children.Add(new TextBlock
        {
            Text = label,
            Style = (Style)FindResource("SectionLabel"),
            Margin = new Thickness(0, 0, 0, 4),
        });
        return host;
    }

    /// <summary>一行文本（可多行）；右边可由调用方补「浏览…」。</summary>
    private TextBox TextRow(string label, string value, string placeholder, bool multiline = false,
        string? hint = null)
    {
        var host = FieldHost(label);
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var box = new TextBox
        {
            MinHeight = 30,
            Text = value,
            AcceptsReturn = multiline,
            TextWrapping = multiline ? TextWrapping.Wrap : TextWrapping.NoWrap,
            Height = multiline ? 88 : double.NaN,
            VerticalContentAlignment = multiline ? VerticalAlignment.Top : VerticalAlignment.Center,
            VerticalScrollBarVisibility = multiline ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled,
        };
        Controls.TextBoxPlaceholder.SetText(box, placeholder);
        box.TextChanged += (_, _) =>
        {
            if (!ReferenceEquals(box, _keyBox)) RefreshName();
        };
        grid.Children.Add(box);

        var browse = new Button
        {
            Content = "浏览…",
            Style = (Style)FindResource("BtnGhost"),
            MinWidth = 70,
            Margin = new Thickness(8, 0, 0, 0),
            Visibility = Visibility.Collapsed,
        };
        Grid.SetColumn(browse, 1);
        grid.Children.Add(browse);

        host.Children.Add(grid);
        if (!string.IsNullOrWhiteSpace(hint))
        {
            host.Children.Add(new TextBlock
            {
                Text = hint,
                Style = (Style)FindResource("HintLabel"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 4, 0, 0),
            });
        }

        FormHost.Children.Add(host);
        return box;
    }

    /// <summary>
    /// 「工作目录」行（打开文件 / 启动程序 / 运行命令）：相对路径的解析起点，留空 = LTools 目录。
    /// 拖进面板自动建的动作会带文件所在目录，这里能看见、也能改。
    /// </summary>
    private void AddWorkdirRow(string value)
    {
        _workdir = TextRow("工作目录", value, "留空 = LTools 目录",
            hint: "相对路径按它解析；留空 = LTools 目录。要换解析基准，先「转换为组合动作…」。");
        AddBrowseButton(_workdir, PickFolder, "选择…");
    }

    /// <summary>亮出输入框右边的按钮并接上取值器（默认文案「浏览…」）。</summary>
    private void AddBrowseButton(TextBox box, Func<Window, string?> pick, string content = "浏览…")
    {
        if (box.Parent is not Grid grid) return;
        var button = grid.Children.OfType<Button>().FirstOrDefault();
        if (button == null) return;

        button.Content = content;
        button.Visibility = Visibility.Visible;
        button.Click += (_, _) =>
        {
            string? picked = pick(this);
            if (!string.IsNullOrEmpty(picked)) box.Text = picked;
        };
    }

    /// <summary>「键鼠回放」的数据行：摘要 + 录制 / 来源；数据不在输入框里摊开。</summary>
    private void AddMacroDataRow(string data)
    {
        var host = FieldHost("录制数据");
        _macroData = new MacroDataPicker(this, data, _existing?.Id);
        _macroData.Changed += OnMacroDataChanged;
        host.Children.Add(_macroData);
        host.Children.Add(new TextBlock
        {
            Text = "点「录制」现录一段，或「▾ 来源」里从别的键鼠回放复制一份（复制，不是引用）。",
            Style = (Style)FindResource("HintLabel"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 4, 0, 0),
        });
        FormHost.Children.Add(host);
    }

    /// <summary>录到数据后：名字还没被用户改过，就跟着换成「录制 MM-dd HH:mm:ss」。</summary>
    private void OnMacroDataChanged()
    {
        if (_nameTouched || _nameBox == null || string.IsNullOrEmpty(_macroData?.Data)) return;

        _settingName = true;
        _nameBox.Text = MacroAction.DefaultName();
        _settingName = false;
    }

    /// <summary>录制的窗口让开：录制期间钩子透明，表单上的点击会被一起录进去。</summary>
    /// <remarks>
    /// **最小化，不能 <c>Hide()</c>**：这是 <c>ShowDialog</c> 打开的模态窗口，一隐藏模态循环
    /// 就结束了，之后「确定 / 取消」设 <c>DialogResult</c> 会抛异常被宿主吞掉，看起来是「点不动」。
    /// 见 <see cref="RecordingStepAside"/>。
    /// </remarks>
    private void OnRecordingStarted()
    {
        if (_macroSteppedAside) return;
        try { _macroRestoreState = RecordingStepAside.StepAside(this); _macroSteppedAside = true; }
        catch (Exception ex) { CrashLog.Write("SimpleActionDialog.Recording", ex); }
    }

    private void OnRecordingStopped()
    {
        if (!_macroSteppedAside) return;
        _macroSteppedAside = false;
        try
        {
            RecordingStepAside.Restore(this, _macroRestoreState);
        }
        catch (Exception ex) { CrashLog.Write("SimpleActionDialog.Recording", ex); }
    }

    private void AddContentRow(string selected)
    {
        var host = FieldHost("回放内容");
        var box = new ComboBox { MinHeight = 30 };
        foreach (string key in MacroPlaybackContents.Keys)
            box.Items.Add(new ComboBoxItem { Content = MacroPlaybackContents.Labels[key], Tag = key });
        SelectTag(box, selected);
        host.Children.Add(box);
        FormHost.Children.Add(host);
        _contentBox = box;
    }

    private void AddTerminalRow(string selected)
    {
        var host = FieldHost("终端");
        var box = new ComboBox { MinHeight = 30 };
        foreach (string value in new[] { "direct", "pwsh7", "pwsh5", "cmd", "gitbash", "wslbash", "wt" })
        {
            box.Items.Add(new ComboBoxItem { Content = OptionLabels.Of(value), Tag = value });
        }
        SelectTag(box, selected);
        host.Children.Add(box);
        FormHost.Children.Add(host);
        _terminalBox = box;
    }

    private void AddModeRow(bool capture)
    {
        var host = FieldHost("运行方式");
        var box = new ComboBox { MinHeight = 30 };
        box.Items.Add(new ComboBoxItem { Content = "打开终端窗口运行", Tag = "window" });
        box.Items.Add(new ComboBoxItem { Content = "在后台运行并收下输出", Tag = "capture" });
        SelectTag(box, capture ? "capture" : "window");
        host.Children.Add(box);
        FormHost.Children.Add(host);
        _modeBox = box;
    }

    private static void SelectTag(ComboBox box, string? tag)
    {
        foreach (var item in box.Items.OfType<ComboBoxItem>())
        {
            if (string.Equals(item.Tag as string, tag, StringComparison.OrdinalIgnoreCase))
            {
                box.SelectedItem = item;
                return;
            }
        }
        if (box.Items.Count > 0) box.SelectedIndex = 0;
    }

    // ============ 读值 ============

    private Dictionary<string, string> ReadValues()
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        switch (_kind.Key)
        {
            case SimpleActions.OpenFile:
                values["path"] = _text?.Text.Trim() ?? "";
                values["workdir"] = _workdir?.Text.Trim() ?? "";
                break;

            case SimpleActions.OpenFolder:
                values["path"] = _text?.Text.Trim() ?? "";
                break;

            case SimpleActions.LaunchApp:
                values["target"] = _text?.Text.Trim() ?? "";
                values["args"] = _extra?.Text.Trim() ?? "";
                values["workdir"] = _workdir?.Text.Trim() ?? "";
                break;

            case SimpleActions.OpenUrl:
                values["url"] = _text?.Text.Trim() ?? "";
                break;
            case SimpleActions.RunCommand:
                values["command"] = _text?.Text.Trim() ?? "";
                values["terminal"] = TagOf(_terminalBox) is { Length: > 0 } terminal ? terminal : "direct";
                values["capture"] = TagOf(_modeBox) == "capture" ? "true" : "false";
                values["workdir"] = _workdir?.Text.Trim() ?? "";
                break;

            case SimpleActions.SendKeys:
            {
                string chord = _keyBox == null ? "" : HotkeyCapture.GetHotkey(_keyBox);
                SplitChord(chord, out string key, out string mods);
                values["key"] = key;
                values["mods"] = mods;
                break;
            }

            case SimpleActions.ReplayMacro:
                values[MacroAction.DataKey] = _macroData?.Data ?? "";
                values["speed"] = _speedBox?.Text.Trim() ?? "";
                values["loops"] = _loopsBox?.Text.Trim() ?? "";
                values["countdownMs"] = _countdownBox?.Text.Trim() ?? "";
                values["gapMs"] = _gapBox?.Text.Trim() ?? "";
                values["content"] = TagOf(_contentBox) is { Length: > 0 } content
                    ? content
                    : MacroPlaybackContents.AllId;
                break;
        }

        return values;
    }

    private void RefreshName()
    {
        if (_nameBox == null || _nameTouched) return;

        var values = ReadValues();
        string name = SimpleActions.DefaultName(_kind, values);
        if (name.Length == 0 || name == _nameBox.Text) return;

        _settingName = true;
        _nameBox.Text = name;
        _settingName = false;
    }

    // ============ 确定 / 转换 ============

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        if (TryBuild(requireFields: true, convert: false) is not { } edit) return;
        Result = edit;
        CloseWithResult(true);
    }

    private void Convert_Click(object sender, RoutedEventArgs e)
    {
        if (TryBuild(requireFields: false, convert: true) is not { } edit) return;
        Result = edit;
        CloseWithResult(true);
    }

    /// <summary>
    /// 按对话框结果关窗；万一窗口已经变成非模态（没有 <c>DialogResult</c> 可设），直接
    /// <see cref="Window.Close"/>，别让异常被宿主吞掉、按钮看起来「点不动」。
    /// </summary>
    private void CloseWithResult(bool result)
    {
        try
        {
            DialogResult = result;
        }
        catch (InvalidOperationException)
        {
            Close();
        }
    }

    /// <summary>把表单读成结果；必填项不合格（只在校验时）返回 null 并就地提示。</summary>
    internal SimpleActionEdit? TryBuild(bool requireFields, bool convert)
    {
        var values = ReadValues();

        if (requireFields && Missing(values) is { } missing)
        {
            ConfirmDialog.Info(this, _kind.Name, missing);
            return null;
        }

        string name = _nameBox?.Text.Trim() ?? "";
        if (name.Length == 0) name = SimpleActions.DefaultName(_kind, values);
        if (name.Length == 0) name = _kind.Name;

        return new SimpleActionEdit(name, values, convert, SimpleActions.IconForEdit(_kind, _icon));
    }

    private string? Missing(IReadOnlyDictionary<string, string> values)
    {
        string Get(string key) => values.TryGetValue(key, out string? value) ? value : "";

        return _kind.Key switch
        {
            SimpleActions.OpenFile when Get("path").Length == 0 => "先选一个要打开的文件。",
            SimpleActions.OpenFolder when Get("path").Length == 0 => "先选一个文件夹。",
            SimpleActions.LaunchApp when Get("target").Length == 0 => "先选要启动的程序。",
            SimpleActions.OpenUrl when Get("url").Length == 0 => "先填要打开的网址。",
            SimpleActions.RunCommand when Get("command").Length == 0 => "填要运行的命令。",
            SimpleActions.SendKeys when Get("key").Length == 0 => "点按键框，然后按下要发送的组合键。",
            SimpleActions.ReplayMacro when Get(MacroAction.DataKey).Length == 0 =>
                "先录一段：点「● 录制」，或「▾ 来源」里从别的键鼠回放复制一份。",
            _ => null,
        };
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => CloseWithResult(false);

    // ============ 选择文件 ============

    private static string? PickFile(Window owner)
    {
        var dialog = new OpenFileDialog
        {
            Title = "选择要打开的文件",
            CheckFileExists = true,
            Filter = "所有文件|*.*",
        };
        return dialog.ShowDialog(owner) == true ? dialog.FileName : null;
    }

    private static string? PickFolder(Window owner)
    {
        var dialog = new OpenFolderDialog { Title = "选择文件夹" };
        return dialog.ShowDialog(owner) == true ? dialog.FolderName : null;
    }

    // ============ 小工具 ============

    private static string TagOf(ComboBox? box) =>
        (box?.SelectedItem as ComboBoxItem)?.Tag as string ?? "";

    private static string ChordOf(IReadOnlyDictionary<string, string> values)
    {
        string key = values.TryGetValue("key", out string? k) ? k : "";
        string mods = values.TryGetValue("mods", out string? m) ? m : "";
        if (key.Length == 0) return "";
        return mods.Length > 0 ? mods + "+" + key : key;
    }

    /// <summary>把 <c>ctrl+shift+s</c> 拆成主键 <c>s</c> 与修饰键 <c>ctrl+shift</c>。</summary>
    private static void SplitChord(string chord, out string key, out string mods)
    {
        string[] parts = chord.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0) { key = ""; mods = ""; return; }

        key = parts[^1].ToLowerInvariant();
        mods = string.Join("+", parts[..^1]).ToLowerInvariant();
    }
}
