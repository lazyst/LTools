using System;
using LTools.Core.Actions;
using LTools.Native;

namespace LTools.Features.Units.Input;

/// <summary>
/// 某个键是不是按着的（<c>input.keyState</c>）：只读 <c>GetAsyncKeyState</c>，不注入、不改键盘状态。
/// </summary>
/// <remarks>
/// <para>
/// 键名与「模拟按键」同一套（<see cref="KeyStroke.TryResolveKey"/>）：字母 / 数字 / 功能键 /
/// 小键盘 / 命名键都认，写法见那个单元的「按键」下拉。修饰键也能单独查（<c>ctrl</c> / <c>shift</c> …）。
/// </para>
/// <para>
/// **不是注入类**：不进 <c>InputGate</c>、不吞键、不产生输入。读的是这一瞬间的物理状态，
/// 松开之后再读就是 false；要「按住期间做点什么」，就和「模拟按键」的按下 / 抬起配着用。
/// </para>
/// </remarks>
public sealed class KeyStateUnit : IStepUnit
{
    public UnitSpec Spec { get; } = new()
    {
        Key = "input.keyState",
        Name = "按键状态",
        Category = "键鼠与输入",
        Icon = "keyboard",
        Description = "读某个键当前是不是按着的；只读状态，不发送、不吞键",
        Kind = UnitKind.pure,
        Inputs = new[]
        {
            new InputSpec("key", "按键", ValueKind.text, InputEditor.key, Required: true,
                Description: "与「模拟按键」同一份键名：字母 / 数字 / 功能键 / 小键盘 / 命名键，修饰键也能查"),
        },
        Outputs = new[]
        {
            new OutputSpec("down", "按着", ValueKind.@bool, Description: "读的这一刻这个键是不是按着的"),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
    {
        string keyName = args.Text("key").Trim();
        if (keyName.Length == 0) throw ActionErrors.Precondition("没有选择要查的按键");
        if (!KeyStroke.TryResolveKey(keyName, out ushort vk))
            throw ActionErrors.Precondition($"未知按键「{keyName}」");

        bool down = (Win32.GetAsyncKeyState(vk) & 0x8000) != 0;
        ctx.SetOutput("down", Value.FromBool(down));
    }
}
