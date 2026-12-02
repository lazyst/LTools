using System.Collections.Generic;
using System.Windows.Input;

namespace LTools.Features.UserUi;

/// <summary>
/// 把 WPF 的按键 + 修饰键写成子动作能直接比较的文本：<c>Ctrl+V</c> / <c>Ctrl+Shift+S</c>。
/// </summary>
/// <remarks>
/// 修饰键顺序固定（Ctrl → Shift → Alt → Win），子动作用 <c>equals</c> 就能判断，
/// 不用自己想「用户先按的哪个」。
/// </remarks>
internal static class UiKeyText
{
    public static string Describe(KeyEventArgs e)
    {
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        return Describe(key, Keyboard.Modifiers);
    }

    public static string Describe(Key key, ModifierKeys modifiers)
    {
        var parts = new List<string>(5);
        if ((modifiers & ModifierKeys.Control) != 0) parts.Add("Ctrl");
        if ((modifiers & ModifierKeys.Shift) != 0) parts.Add("Shift");
        if ((modifiers & ModifierKeys.Alt) != 0) parts.Add("Alt");
        if ((modifiers & ModifierKeys.Windows) != 0) parts.Add("Win");

        parts.Add(key.ToString());
        return string.Join("+", parts);
    }
}
