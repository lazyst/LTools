using System;

namespace LTools.Core.Actions;

/// <summary>
/// 参数输入框右侧「▾ 来源」里能选的取值方式。
/// </summary>
/// <remarks>
/// 只声明「这个参数可以怎么填」，具体界面由 <c>Views/ActionEditor/ValueField</c> 实现：
/// 变量、选择文件 / 图片 / 窗口 / 进程、屏幕取点、录制按键…都从同一个入口进。
/// 没写 <see cref="InputSpec.Pickers"/> 时按 <see cref="InputEditor"/> 推一个合理默认
/// （见 <see cref="PickerDefaults.For"/>），动作单元作者只在默认不够时补一条。
/// </remarks>
[Flags]
public enum PickerKind
{
    none = 0,

    /// <summary>插入当前动作的变量（文本里插 <c>${名}</c>，变量模式直接填名）。</summary>
    variable = 1 << 0,

    file = 1 << 1,
    folder = 1 << 2,
    image = 1 << 3,

    /// <summary>屏幕区域 <c>x,y,w,h</c>（框选）。</summary>
    region = 1 << 4,

    /// <summary>从当前打开的窗口里挑一个，填标题（按包含匹配）。</summary>
    window = 1 << 5,

    /// <summary>从当前打开的窗口里挑一个，填类名（精确匹配）。</summary>
    windowClass = 1 << 6,

    /// <summary>从正在运行的进程里挑一个，填进程名。</summary>
    process = 1 << 7,

    /// <summary>在屏幕上单击取点；一次填好同组的 <c>x</c> / <c>y</c>。</summary>
    point = 1 << 8,

    /// <summary>在屏幕上单击取色，填 <c>#RRGGBB</c>。</summary>
    color = 1 << 9,

    /// <summary>录一段组合键，追加一行 <c>ctrl+s</c>（「模拟按键」的写法）。</summary>
    keys = 1 << 10,

    /// <summary>速记分类：列出现有分类目录。</summary>
    noteCategory = 1 << 11,

    /// <summary>时间格式：常用格式一键填。</summary>
    timeFormat = 1 << 12,

    /// <summary>文件选择框的筛选器：常用组合一键填。</summary>
    fileFilter = 1 << 13,

    /// <summary>列表分隔符：逗号 / 分号 / 换行…</summary>
    separator = 1 << 14,

    /// <summary>剪贴板历史里的一条记录（填它的 Id）。</summary>
    clipboardRecord = 1 << 15,

    /// <summary>清空当前值。</summary>
    clear = 1 << 16,

    /// <summary>
    /// 从候选列表里挑一项（按键 / 子动作）。候选随用户数据变化（建了新子动作就变），
    /// 所以收进「▾ 来源 → 从列表选…」，不在行内再摆一个下拉。
    /// </summary>
    choices = 1 << 17,

    /// <summary>
    /// 在屏幕上点一个 UI Automation 控件，一次填好名称 / AutomationId / 控件类型 / 窗口类名
    /// （<c>window</c> 模块 uia 操作的定位条件）。见 <c>Views/ControlPickOverlay</c>。
    /// </summary>
    control = 1 << 18,

    /// <summary>
    /// 在屏幕上按住拖一次：一次填好起点（<c>x</c>/<c>y</c>）与终点。
    /// 回填按**用户点的是哪一格**分岔：从 <c>dx</c>/<c>dy</c> 进来写位移，从 <c>toX</c>/<c>toY</c> 进来写终点。
    /// 拖动期间起点高亮、画一条到光标的连线，位移由取到的两个点算出来，用户不用自己减。
    /// </summary>
    drag = 1 << 19,

    /// <summary>
    /// 在浏览器里点选一个网页元素，填 LTools 定位器。浏览器会话在执行器里，编辑器经
    /// <c>BrowserPickBridge</c> 走链路，见 <c>Views/ActionEditor/ValueField.Browser.cs</c>。
    /// </summary>
    browserElement = 1 << 20,

    /// <summary>
    /// 从系统里挑一个应用 / 程序（开始菜单、桌面快捷方式、注册表 App Paths、商店应用），
    /// 填 exe 绝对路径或 <c>shell:AppsFolder\AUMID</c>。见 <c>Views/AppPickerWindow</c>。
    /// </summary>
    app = 1 << 21,
}

/// <summary>没声明 <see cref="InputSpec.Pickers"/> 时，按编辑器形态推出的可用来源。</summary>
internal static class PickerDefaults
{
    public static PickerKind For(InputSpec input)
    {
        // 代码原样传入（不解析 ${变量}），没有「来源」这回事。
        if (input.Raw || input.Editor == InputEditor.code) return PickerKind.none;

        PickerKind kind = input.Editor switch
        {
            InputEditor.enumList or InputEditor.boolean => PickerKind.none,
            // 按键的候选会随用户数据变化：文本框 + ▾（从列表选…），不是纯枚举下拉。
            // 按键只要「一个键」（组合键的修饰键是另一个参数），所以不挂「录制按键」。
            InputEditor.key => PickerKind.variable | PickerKind.choices,
            InputEditor.flags => PickerKind.none,

            // 「变量名」输入框：名字本身是数据，不能再嵌变量。
            InputEditor.variable when input.Type == ValueKind.text => PickerKind.none,
            InputEditor.variable => PickerKind.variable,

            InputEditor.file => PickerKind.variable | PickerKind.file,
            InputEditor.folder => PickerKind.variable | PickerKind.folder,
            InputEditor.image => PickerKind.variable | PickerKind.image,
            InputEditor.region => PickerKind.variable | PickerKind.region,

            _ => PickerKind.variable,
        };

        return kind == PickerKind.none ? kind : kind | PickerKind.clear;
    }
}
