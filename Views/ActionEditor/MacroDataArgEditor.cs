using System.Windows;
using LTools.Core.Actions;
using LTools.Features;

namespace LTools.Views;

/// <summary>
/// 组合编辑器里「键鼠回放」步骤的 <c>data</c> 参数：把 <see cref="MacroDataPicker"/> 这一行接到参数表单上。
/// </summary>
/// <remarks>
/// 数据是一整段文本，没有变量 / 三态，所以不走 <see cref="ValueField"/>；
/// 摘要、录制、来源菜单都在 <see cref="MacroDataPicker"/> 里，简单动作表单用的是同一份。
/// </remarks>
internal sealed class MacroDataArgEditor : IArgEditor
{
    private readonly MacroDataPicker _picker;

    public MacroDataArgEditor(ArgEditorContext context)
    {
        _picker = new MacroDataPicker(context.Owner, context.Current?.Literal.AsText());
        _picker.Changed += context.Edited;
        Element = _picker;
    }

    public FrameworkElement Element { get; }

    public StepArg? Read() => StepArg.FromText(_picker.Data);

    public ValueField? Field => null;
}
