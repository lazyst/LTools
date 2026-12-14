using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace LTools.Views;

/// <summary>
/// 「多选」窗口：一段话 + 候选列表（每行一个复选框）+ 全选 / 清空 + 确定 / 取消。
/// </summary>
/// <remarks>
/// <para>
/// 由 <c>ui.selectMany</c> 经 <see cref="Features.ChoiceWindowService"/> 打开，动作单元自己轮询结果——
/// 与确认框 / 选择器一样**不用 <c>ShowDialog</c>**：模态对话框会卡住 UI 线程，停止热键就中止不了流程。
/// </para>
/// <para>
/// 整行点一下就是勾 / 取消（复选框只负责显示）；键盘：方向键换行、空格切换、Enter 确定、Esc 取消。
/// 勾了 0 项点确定算**确认空选**（<see cref="Accepted"/> 为真、结果为空），与取消 / 超时区分开。
/// </para>
/// </remarks>
public partial class MultiSelectWindow : Window, Features.IChoiceDialog
{
    private readonly List<Option> _options;

    /// <summary>窗口是否已经关掉（动作单元轮询它决定何时继续）。</summary>
    public bool IsClosed { get; private set; }

    /// <summary>用户是否给出了答案（关窗 / 取消 / 超时都是 false）。</summary>
    public bool Accepted { get; private set; }

    /// <summary>勾中的下标（0 起，按候选顺序）；取消 / 超时为空。</summary>
    public List<int> Indexes { get; } = new();

    /// <summary>勾中的文字（与 <see cref="Indexes"/> 同序）；取消 / 超时为空。</summary>
    public List<string> Values { get; } = new();

    public MultiSelectWindow(string title, string message, IReadOnlyList<string> options,
        IReadOnlyList<string> prechecked)
    {
        InitializeComponent();

        var candidates = options ?? Array.Empty<string>();
        var wanted = new HashSet<string>(prechecked ?? Array.Empty<string>(), StringComparer.Ordinal);
        _options = candidates
            .Select(item => new Option(item, wanted.Contains(item)))
            .ToList();

        Title = string.IsNullOrWhiteSpace(title) ? "请多选" : title.Trim();
        MessageText.Text = message ?? "";
        MessageText.Visibility = MessageText.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;

        Bar.ShowMinimize = false;
        Bar.ShowMaximize = false;

        OptionList.ItemsSource = _options;
        if (_options.Count > 0) OptionList.SelectedIndex = 0;

        BuildButtons();
        UpdateCount();

        PreviewKeyDown += OnKeyDown;
        Loaded += (_, _) => OptionList.Focus();
        Closed += (_, _) => IsClosed = true;
    }

    private void BuildButtons()
    {
        var labels = new[] { "确定", "取消" };
        for (int i = 0; i < labels.Length; i++)
        {
            var button = new Button
            {
                Content = labels[i],
                MinWidth = 78,
                Margin = new Thickness(0, 0, 8, 0),
                Style = (Style)FindResource(i == 0 ? "BtnPrimary" : "BtnGhost"),
            };

            int index = i;
            button.Click += (_, _) => Accept(index);
            ButtonHost.Children.Add(button);
        }
    }

    private void Accept(int buttonIndex)
    {
        if (buttonIndex != 0)
        {
            Accepted = false;
            Close();
            return;
        }

        Indexes.Clear();
        Values.Clear();
        for (int i = 0; i < _options.Count; i++)
        {
            if (!_options[i].Checked) continue;
            Indexes.Add(i);
            Values.Add(_options[i].Text);
        }

        // 勾了 0 项点确定也是作答：脚本靠 found = true + count = 0 认出「确认空选」。
        Accepted = true;
        Close();
    }

    private void Toggle(Option option)
    {
        option.Checked = !option.Checked;
        UpdateCount();
    }

    private void UpdateCount() =>
        CountText.Text = $"已选 {_options.Count(option => option.Checked)} / {_options.Count} 项";

    private void All_Click(object sender, RoutedEventArgs e)
    {
        foreach (Option option in _options) option.Checked = true;
        UpdateCount();
        OptionList.Focus();
    }

    private void None_Click(object sender, RoutedEventArgs e)
    {
        foreach (Option option in _options) option.Checked = false;
        UpdateCount();
        OptionList.Focus();
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Accepted = false;
            Close();
            return;
        }

        // 空格切换当前行；焦点在按钮上时留给按钮自己（空格 = 按一下）。
        if (e.Key == Key.Space && Keyboard.FocusedElement is not Button)
        {
            e.Handled = true;
            if (OptionList.SelectedIndex >= 0) Toggle(_options[OptionList.SelectedIndex]);
            return;
        }

        if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None &&
            Keyboard.FocusedElement is not Button)
        {
            e.Handled = true;
            Accept(0);
        }
    }

    private void OptionList_MouseDown(object sender, MouseButtonEventArgs e)
    {
        // 双击的第二下不再切一次，否则「点快点」等于没勾。
        if (e.ClickCount > 1) return;
        if (ItemsControl.ContainerFromElement(OptionList, e.OriginalSource as DependencyObject)
            is not ListBoxItem item) return;
        if (item.DataContext is Option option) Toggle(option);
    }

    /// <summary>一行候选：文字 + 勾没勾（绑定只读，勾选由窗口改）。</summary>
    private sealed class Option : INotifyPropertyChanged
    {
        private bool _checked;

        public Option(string text, bool prechecked)
        {
            Text = text;
            _checked = prechecked;
        }

        public string Text { get; }

        public bool Checked
        {
            get => _checked;
            set
            {
                if (_checked == value) return;
                _checked = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Checked)));
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
    }
}
