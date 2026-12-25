using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using LTools.Core;
using LTools.Core.Actions;
using LTools.Features;

namespace LTools.Views;

/// <summary>
/// 记事本式 / 编辑器式的文本编辑器：显示一段文本 / 代码，或让用户改完再读回。
/// </summary>
/// <remarks>
/// <para>
/// 由「文本编辑器」动作单元（<c>ui.textWindow</c>）经 <see cref="Features.TextWindowService"/> 打开，
/// 动作单元自己负责轮询结果——窗口**不是**模态的，这样流程停止热键仍然有效（模态对话框会卡住 UI 线程）。
/// </para>
/// <para>
/// 只读模式：不抢焦点（<see cref="Window.ShowActivated"/> = false），用户点进来仍能选中复制；
/// 读写模式：可编辑，「确定」或 Ctrl+Enter 返回内容，Esc / 关闭 = 取消。
/// 两种模式的外观差别集中在 <see cref="ApplyModeChrome"/>：标题栏徽标、正文底色、底部按钮。
/// 位置尺寸由服务记住（最大化时存还原后的矩形）。
/// </para>
/// <para>
/// 内容格式（<see cref="Language"/>）决定源码高亮：代码格式等宽 + 行号，Markdown 额外提供
/// 「预览」开关（<see cref="MarkdownRender"/>，与速记预览同一套）。底栏的格式下拉只影响显示，
/// 不改变窗口内容，也不改变动作返回的文本。
/// </para>
/// <para>
/// **是一扇普通窗口**：默认不置顶（标题栏图钉可钉，偏好记 <c>ui.json</c>），并在任务栏里有按钮
/// ——无边框窗口若没有任务栏按钮，最小化后 Windows 会把「最小化的窗口」摆在屏幕左下角，
/// 看起来就是露出一条小标题栏（踩过）。所以 <c>ShowInTaskbar</c> 保持 true，别再改回去。
/// 正文（源码与 Markdown 预览共用一个字号）默认 16，<c>Ctrl+滚轮</c> / <c>Ctrl+±0</c> 缩放并记在
/// <c>ui.json</c> 的 <c>TextWindowFontSize</c>（见 <see cref="TextWindowFont"/>），窗口其它 UI 不跟着缩放。
/// </para>
/// </remarks>
public partial class TextViewWindow : Window
{
    private readonly bool _editable;
    private readonly bool _dialog;
    private readonly bool _monospaceHint;
    private CodeLanguage _language;
    private string _baseDirectory = "";
    private bool _formatTouched;
    private bool _syncingFormat;
    private string _initial = "";
    private readonly Border _modeBadge = new()
    {
        CornerRadius = new CornerRadius(10),
        Padding = new Thickness(8, 2, 8, 2),
        BorderThickness = new Thickness(1),
        VerticalAlignment = VerticalAlignment.Center,
    };
    private readonly TextBlock _modeGlyph = new()
    {
        FontFamily = new FontFamily("Segoe MDL2 Assets"),
        VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(0, 0, 5, 0),
    };
    private readonly TextBlock _modeText = new() { VerticalAlignment = VerticalAlignment.Center };

    /// <summary>窗口是否可编辑（读写模式）。</summary>
    public bool IsEditable => _editable;

    /// <summary>当前内容格式；用户可以在底栏下拉里临时换（只影响显示）。</summary>
    public CodeLanguage ContentLanguage => _language;

    /// <summary>当前格式是不是 Markdown（决定「预览」开关是否出现）。</summary>
    public bool IsMarkdown => _language == CodeLanguage.markdown;

    /// <summary>读写模式下用户是否点了「确定」。</summary>
    public bool Confirmed { get; private set; }

    /// <summary>窗口是否已经关掉（动作单元轮询它决定何时继续）。</summary>
    public bool IsClosed { get; private set; }

    /// <summary>窗口里的当前内容；只能在 UI 线程读。</summary>
    public string Text => Body.Text;

    /// <summary>读写模式下内容是否被改过（与打开 / 最后一次设置的内容比较）。</summary>
    public bool Changed => Body.Text != _initial;

    /// <summary>用户点了标题栏图钉（true = 现在置顶）。服务据此记住偏好（<c>ui.json</c> 的 <c>TextWindowTopmost</c>）。</summary>
    public event EventHandler<bool>? TopmostChanged;

    /// <summary>按偏好设置 / 取消置顶（服务在打开与复用窗口时调）。</summary>
    public void ApplyTopmost(bool pinned)
    {
        Topmost = pinned;
        Bar.IsPinned = pinned;
    }

    private void Bar_PinClicked(object? sender, EventArgs e)
    {
        ApplyTopmost(!Topmost);
        TopmostChanged?.Invoke(this, Topmost);
    }

    public TextViewWindow(string title, string text, bool editable, bool monospace, bool wrap, bool activate,
        CodeLanguage language = CodeLanguage.text, bool dialog = false, string baseDirectory = "")
    {
        InitializeComponent();

        Title = string.IsNullOrWhiteSpace(title) ? (editable ? "输入文本" : "文本编辑器") : title.Trim();
        _editable = editable;
        _dialog = dialog;
        _monospaceHint = monospace;
        _language = language;
        _baseDirectory = BaseDir(baseDirectory);
        ShowActivated = activate;

        Body.WordWrap = wrap;
        WrapCheck.IsChecked = wrap;
        PreviewCheck.IsChecked = !editable;   // 只读默认看预览，读写默认看源码

        _syncingFormat = true;
        FormatBox.ItemsSource = CodeLanguages.OptionLabels;
        _syncingFormat = false;

        // 语言 / 高亮 / 行号 / 预览开关的初始状态。
        ApplyLanguage(language, fromUser: false);

        // 标题栏徽标：图标 + 文字 + 底色三重区分，不只靠颜色。
        var badgeContent = new StackPanel { Orientation = Orientation.Horizontal };
        badgeContent.Children.Add(_modeGlyph);
        badgeContent.Children.Add(_modeText);
        _modeBadge.Child = badgeContent;
        Bar.ExtraContent = _modeBadge;
        Bar.IsPinned = Topmost;

        // 读写模式才给按钮；只读模式只有「关闭」（标题栏关闭按钮与 Esc 也行）。
        Body.IsReadOnly = !editable;
        ApplyModeChrome(editable);
        InitializeMarkdownEditing();
        InitializeFind();

        SetContent(text);
        Body.TextChanged += (_, _) =>
        {
            UpdateStats();
            if (!_suppressFindRefresh && FindVisible && !_findInPreview) RefreshFindAfterChange();
        };

        Loaded += (_, _) =>
        {
            if (!editable) return;
            Body.FocusEditor();
            Body.CaretIndex = Body.Text.Length;
            Body.ScrollToEnd();
        };
        Closed += (_, _) =>
        {
            IsClosed = true;
            TextWindowFont.Changed -= OnSharedFontChanged;
        };
        SizeChanged += (_, _) => UpdateFooterDensity();
        Loaded += (_, _) => UpdateFooterDensity();
        PreviewKeyDown += OnPreviewKeyDown;
    }

    /// <summary>
    /// 换内容格式（只影响高亮 / 预览，不改内容）。
    /// <paramref name="fromUser"/> = 用户从下拉里选的：以后动作复用窗口时不再覆盖；
    /// 否则（动作参数）在用户没手动换过时跟随参数。
    /// </summary>
    public void ApplyLanguage(CodeLanguage language, bool fromUser = false)
    {
        if (!fromUser && _formatTouched) return;

        bool changed = !fromUser && _language != language;
        _language = language;
        if (fromUser) _formatTouched = true;

        Body.SyntaxLanguage = language;
        Body.Monospace = _monospaceHint || CodeLanguages.IsCode(language);

        PreviewCheck.Visibility = IsMarkdown ? Visibility.Visible : Visibility.Collapsed;
        if (IsMarkdown && (fromUser || changed || PreviewCheck.IsChecked == null))
            PreviewCheck.IsChecked = !_editable;   // 只读默认看预览，读写默认看源码

        ApplyView();
        UpdateStats();
        SelectFormatInPicker();
    }

    /// <summary>替换窗口内容（同一个 key 复用窗口时用；给 <paramref name="baseDirectory"/> 就换图片解析根）。</summary>
    public void SetContent(string text, string? baseDirectory = null)
    {
        if (baseDirectory != null) _baseDirectory = BaseDir(baseDirectory);
        Body.Text = text ?? "";
        _initial = Body.Text;
        Body.CaretIndex = 0;
        Body.ScrollToHome();
        UpdateStats();
        RenderMarkdown();
        RefreshFindAfterChange();
    }

    /// <summary>把一段内容接在末尾（只读模式的「追加」）。</summary>
    public void AppendContent(string text, string? baseDirectory = null)
    {
        if (string.IsNullOrEmpty(text)) return;
        if (baseDirectory != null) _baseDirectory = BaseDir(baseDirectory);
        string current = Body.Text;
        if (current.Length > 0 && !current.EndsWith('\n') && !current.EndsWith('\r'))
            current += LTools.Views.Controls.EditorEditing.NewLineOf(Body.Editor.Document, current.Length);
        Body.Text = current + text;
        Body.CaretIndex = Body.Text.Length;
        Body.ScrollToEnd();
        UpdateStats();
        RenderMarkdown();
        RefreshFindAfterChange();
    }

    /// <summary>把源码渲染成只读文档；Markdown 模式下内容 / 追加 / 切回预览时调用。</summary>
    private void RenderMarkdown()
    {
        if (!IsMarkdown) return;
        MarkdownView.Document = MarkdownRender.Build(Body.Text, _baseDirectory, this, bodySize: _fontSize);
    }

    /// <summary>按当前「预览」开关切正文 / 渲染视图。</summary>
    private void ApplyView()
    {
        bool preview = IsMarkdown && PreviewCheck.IsChecked == true;
        Body.Visibility = preview ? Visibility.Collapsed : Visibility.Visible;
        MarkdownView.Visibility = preview ? Visibility.Visible : Visibility.Collapsed;
        WrapCheck.Visibility = preview ? Visibility.Collapsed : Visibility.Visible;
        if (preview) RenderMarkdown();
        UpdateMarkdownVisibility();
        RefreshFindAfterChange();
    }

    private void SelectFormatInPicker()
    {
        if (FormatBox == null) return;

        _syncingFormat = true;
        int index = 0;
        for (int i = 0; i < CodeLanguages.DisplayOptions.Count; i++)
        {
            if (CodeLanguages.DisplayOptions[i] == _language) { index = i; break; }
        }
        FormatBox.SelectedIndex = index;
        _syncingFormat = false;
    }

    /// <summary>图片相对路径的缺省根：调用方没给就退数据根，别落到进程当前目录。</summary>
    private static string BaseDir(string? path) =>
        string.IsNullOrWhiteSpace(path) ? AppPaths.DataRoot : path;

    /// <summary>
    /// 给动作编辑器的参数开一扇「编辑文本」窗口：模态、居中于编辑器，确定回填 / 取消丢弃。
    /// 图标 / 语言 / 位置都按参数本身来。
    /// </summary>
    public static TextViewWindow ForEditor(Window? owner, string title, string text, CodeLanguage language) =>
        new(title, text, editable: true, monospace: CodeLanguages.IsCode(language),
            wrap: true, activate: true, language: language, dialog: true)
        {
            Owner = owner,
            WindowStartupLocation = owner == null
                ? WindowStartupLocation.CenterScreen
                : WindowStartupLocation.CenterOwner,
        };

    /// <summary>模态显示；确定返回新文本，取消 / 关闭返回 null。</summary>
    public string? ShowEditorDialog() =>
        _dialog && WindowDialogs.ShowDialog(this, Owner) == true ? Text : null;

    /// <summary>读写模式：拿当前内容并关窗（<see cref="Confirmed"/> 由调用方决定）。</summary>
    public void CloseWithResult(bool confirmed)
    {
        Confirmed = confirmed && _editable;

        if (_dialog)
        {
            try
            {
                DialogResult = Confirmed;
                return;
            }
            catch (InvalidOperationException)
            {
                // 不是模态打开（调试 / 冒烟）：退回普通关窗。
            }
        }

        Close();
    }

    private void UpdateStats()
    {
        string text = Body.Text ?? "";
        int lines = text.Length == 0 ? 1 : 1;
        foreach (char c in text) if (c == '\n') lines++;
        StatsText.Text = $"{lines} 行 · {text.Length} 字";
        ResetBtn.IsEnabled = _editable && Body.Text != _initial;
    }

    /// <summary>
    /// 底栏保持一行：窗口变窄时先收起「格式」标签、再收起行数统计，
    /// 把横向空间让给格式下拉和按钮（560 最小宽度时仍排得下）。
    /// </summary>
    private void UpdateFooterDensity()
    {
        double width = ActualWidth;
        if (width <= 0) return;

        FormatLabel.Visibility = width >= 620 ? Visibility.Visible : Visibility.Collapsed;
        StatsText.Visibility = width >= 680 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.ImeProcessed) return;

        bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;

        if (e.Key == Key.Escape)
        {
            if (FindVisible) { e.Handled = true; CloseFind(); }
            else { e.Handled = true; CloseWithResult(false); }
            return;
        }

        if (ctrl && e.Key == Key.F)
        {
            e.Handled = true;
            if (FindVisible) { FindBox.Focus(); FindBox.SelectAll(); }
            else OpenFind(replace: false, useSelection: true);
            return;
        }

        if (ctrl && e.Key == Key.H)
        {
            e.Handled = true;
            if (!_editable) { if (!FindVisible) OpenFind(replace: false, useSelection: true); }
            else if (FindVisible)
            {
                if (_findInPreview)
                {
                    PreviewCheck.IsChecked = false;
                    ApplyView();
                    _findInPreview = false;
                }
                ShowReplaceRow(true);
            }
            else OpenFind(replace: true, useSelection: true);
            return;
        }

        if (ctrl && e.Key == Key.G)
        {
            e.Handled = true;
            GoToLine();
            return;
        }

        // 与速记一致：仅 Markdown 格式下 Ctrl+P 在只读预览 / 源码之间切换（等价于勾选 / 取消底栏「预览」）
        if (ctrl && e.Key == Key.P && IsMarkdown)
        {
            e.Handled = true;
            PreviewCheck.IsChecked = PreviewCheck.IsChecked != true;
            return;
        }

        if (e.Key == Key.F3)
        {
            e.Handled = true;
            if (FindVisible) StepFind(shift ? -1 : 1);
            else OpenFind(replace: false, useSelection: true);
            return;
        }

        if (ctrl && e.Key is Key.OemPlus or Key.Add)
        {
            ZoomBy(1);
            e.Handled = true;
            return;
        }

        if (ctrl && e.Key is Key.OemMinus or Key.Subtract)
        {
            ZoomBy(-1);
            e.Handled = true;
            return;
        }

        if (ctrl && e.Key is Key.D0 or Key.NumPad0)
        {
            ResetZoom();
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Enter && ctrl && _editable)
        {
            e.Handled = true;
            CloseWithResult(true);
        }
    }

    private void Ok_Click(object sender, RoutedEventArgs e) => CloseWithResult(true);

    private void Cancel_Click(object sender, RoutedEventArgs e) => CloseWithResult(false);

    private void Close_Click(object sender, RoutedEventArgs e) => CloseWithResult(false);

    /// <summary>重置为动作传入的文本；改动过时先确认一句。</summary>
    private void Reset_Click(object sender, RoutedEventArgs e)
    {
        if (!_editable || Body.Text == _initial) return;
        if (!ConfirmDialog.Confirm(this, "重置",
                "把内容恢复为动作传入的文本？当前改动会丢失。", danger: true))
            return;

        Body.Text = _initial;
        Body.CaretIndex = 0;
        Body.ScrollToHome();
        UpdateStats();
        RenderMarkdown();
        Body.FocusEditor();
    }

    /// <summary>
    /// 只读 / 读写两套外观：标题栏徽标（图标 + 文字 + 底色）、正文底色、鼠标光标、底部按钮。
    /// 形状与文字都不同，不只靠颜色——本主题是灰阶，单靠颜色对比不牢。
    /// </summary>
    private void ApplyModeChrome(bool editable)
    {
        var fontSize = (double)FindResource("FontSizeSecondary");
        _modeGlyph.FontSize = fontSize;
        _modeText.FontSize = fontSize;

        _modeBadge.Background = (Brush)FindResource(editable ? "AccentBrush" : "SurfaceAltBrush");
        _modeBadge.BorderBrush = (Brush)FindResource(editable ? "AccentBrush" : "BorderBrush");
        var foreground = (Brush)FindResource(editable ? "BgBrush" : "SecondaryTextBrush");
        _modeGlyph.Foreground = foreground;
        _modeText.Foreground = foreground;
        _modeGlyph.Text = editable ? "\uE70F" : "\uE72E";   // 铅笔 / 锁
        _modeText.Text = editable ? "读写" : "只读";
        _modeBadge.ToolTip = editable
            ? "可以改：点「确定」或 Ctrl+Enter 把内容交回流程，Esc 取消"
            : "只能看：可以全选复制，但改不了内容；Esc 或「关闭」关掉";

        // 只读偏灰、不给闪烁插入符：一眼看出不是输入框（但仍能选中复制）。
        // Markdown 渲染用白底：代码块 / 引用块本身就是浅灰（SurfaceAlt），灰底会糊在一起。
        BodyHost.Background = (Brush)FindResource(editable || IsMarkdown ? "SurfaceBrush" : "SurfaceAltBrush");
        Body.Cursor = Cursors.IBeam;

        OkBtn.Visibility = editable ? Visibility.Visible : Visibility.Collapsed;
        CancelBtn.Visibility = editable ? Visibility.Visible : Visibility.Collapsed;
        CloseBtn.Visibility = editable ? Visibility.Collapsed : Visibility.Visible;
        ResetBtn.Visibility = editable ? Visibility.Visible : Visibility.Collapsed;
        UpdateMarkdownVisibility();
    }

    private void WrapCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (Body == null) return;   // XAML 初始化期间 IsChecked 先于 Body 赋值
        Body.WordWrap = WrapCheck.IsChecked == true;
    }

    /// <summary>Markdown 窗口在「预览 / 源码」之间切换；切回预览时重排一次。</summary>
    private void PreviewCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (Body == null || MarkdownView == null) return;
        ApplyView();
    }

    private void FormatBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingFormat) return;
        int index = FormatBox.SelectedIndex;
        if (index < 0 || index >= CodeLanguages.DisplayOptions.Count) return;

        ApplyLanguage(CodeLanguages.DisplayOptions[index], fromUser: true);
    }
}
