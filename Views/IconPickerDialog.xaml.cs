using System.Collections.Generic;
using System.Windows;
using LTools.Features;
using LTools.Features.Panel;

namespace LTools.Views;

/// <summary>
/// 简单动作的图标选择对话框（450px）：与动作编辑器共用 <see cref="Controls.IconPicker"/>。
/// 目标类简单动作多一个「默认（目标图标）」页签（选中值 <c>"target"</c>）；所有动作都有「内置」「自定义」两页，
/// 自定义页支持上传 SVG / PNG / ICO 与删除（被引用时阻止，未引用移回收站）。
/// </summary>
public partial class IconPickerDialog : Window
{
    private readonly SimpleActions.Kind _kind;

    private IconPickerDialog(SimpleActions.Kind kind, IReadOnlyDictionary<string, string> values, string? currentIcon)
    {
        InitializeComponent();
        _kind = kind;

        Picker.ShowDefaultTab = SimpleActions.IsTargetKind(kind);
        if (Picker.ShowDefaultTab)
            Picker.DefaultIconRef = ActionIconRef.ForSimple(kind, SimpleActions.TargetIcon, values);
        Picker.SelectedIcon = SimpleActions.IconForEdit(kind, currentIcon);
    }

    /// <summary>打开选择器；取消返回 null；确定返回归一化后的图标值（空选择回退默认）。</summary>
    internal static string? Show(Window? owner, SimpleActions.Kind kind,
        IReadOnlyDictionary<string, string> values, string? currentIcon)
    {
        var dialog = new IconPickerDialog(kind, values, currentIcon)
        {
            Owner = owner,
            Topmost = owner?.Topmost ?? false,
            ShowInTaskbar = owner == null,
        };
        WindowFront.Attach(dialog);
        return dialog.ShowDialog() == true ? dialog.Result : null;
    }

    internal string? Result { get; private set; }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        Result = SimpleActions.IconForEdit(_kind, Picker.SelectedIcon);
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
