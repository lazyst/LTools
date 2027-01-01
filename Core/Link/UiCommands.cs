using System.Collections.Generic;

namespace LTools.Core.Link;

/// <summary>
/// 交互类动作单元的方法名（**提权进程 → 宿主**）：动作在执行器里跑，但界面归普通权限宿主。
/// </summary>
/// <remarks>
/// 与面板那批（宿主 → 执行器）方向相反：这里是执行器**发请求**、宿主弹窗并回值。
/// 见 <c>docs/architecture.md</c>。
/// </remarks>
internal static class UiMethods
{
    /// <summary>要一段文本（对应动作单元 <c>ui.input</c>）。</summary>
    public const string Input = "ui.input";

    /// <summary>确认框 / 选择器（对应 <c>ui.confirm</c> / <c>ui.select</c>）。</summary>
    public const string Choice = "ui.choice";

    /// <summary>多选（对应 <c>ui.selectMany</c>）。</summary>
    public const string ChoiceMany = "ui.choiceMany";

    /// <summary>关掉一个还开着的交互窗口（停止热键 / 超时）。</summary>
    public const string Cancel = "ui.cancel";

    /// <summary>记事本式文本编辑器（对应 <c>ui.textWindow</c>）。</summary>
    public const string TextWindow = "ui.textWindow";

    /// <summary>系统文件 / 文件夹选择框（对应 <c>file</c> 的 select 操作）。</summary>
    public const string SelectFile = "ui.selectFile";

    /// <summary>屏幕取点（对应 <c>screen</c> 的 pickPoint 操作）。</summary>
    public const string PickPoint = "ui.pickPoint";

    /// <summary>声明式表单（对应 <c>ui.form</c>）。</summary>
    public const string Form = "ui.form";

    /// <summary>进度窗（对应 <c>ui.progress</c>）。</summary>
    public const string Progress = "ui.progress";
}

/// <summary>要文本：<see cref="DialogId"/> 用来在停止 / 超时时把窗口关掉。</summary>
internal sealed record UiInputRequest(string DialogId, string Title, string Prompt, string Default, bool Multiline);

/// <summary>要文本的结果；<see cref="Ok"/> = 用户点了确定（取消 / 关窗为 false）。</summary>
internal sealed record UiInputReply(bool Ok, string Text);

/// <summary>
/// 确认框 / 选择器。<see cref="SelectMode"/> = true 时 <see cref="Options"/> 是候选；
/// <see cref="TimeoutMs"/> = 0 表示一直等。
/// </summary>
internal sealed record UiChoiceRequest(
    string DialogId,
    string Title,
    string Message,
    List<string> Options,
    List<string> Buttons,
    bool SelectMode,
    int TimeoutMs);

/// <summary>选择结果：<see cref="Accepted"/> = 作答了；<see cref="Index"/> = -1 表示没作答。</summary>
internal sealed record UiChoiceReply(bool Accepted, int Index, string Value);

/// <summary>
/// 多选。<see cref="Options"/> 是候选，<see cref="Checked"/> 是与候选逐字相同的预勾选项；
/// <see cref="TimeoutMs"/> = 0 表示一直等。
/// </summary>
internal sealed record UiChoiceManyRequest(
    string DialogId,
    string Title,
    string Message,
    List<string> Options,
    List<string> Checked,
    int TimeoutMs);

/// <summary>
/// 多选结果：<see cref="Accepted"/> = 点了确定（取消 / 关窗 / 超时为假）；
/// <see cref="Indexes"/> 与 <see cref="Values"/> 同序，空选确认时两者都是空表。
/// </summary>
internal sealed record UiChoiceManyReply(bool Accepted, List<int> Indexes, List<string> Values);

/// <summary>关掉一个交互窗口（按 <see cref="DialogId"/> 找）。</summary>
internal sealed record UiCancelRequest(string DialogId);

/// <summary>
/// 记事本式文本编辑器（<c>ui.textWindow</c>）。<see cref="Mode"/> = <c>show</c> / <c>read</c> / <c>close</c>；
/// <see cref="Wait"/> 只在 <c>show</c> 下有意义（勾上就等用户关窗再回）。
/// <see cref="Language"/> 是内容格式（text / markdown / json / csharp / python …）：
/// 决定源码高亮；markdown 还可切预览。<see cref="BaseDirectory"/> 是图片相对路径的根（空 = 数据根）。
/// </summary>
internal sealed record UiTextWindowRequest(
    string DialogId,
    string Mode,
    string Key,
    string Title,
    string Text,
    bool Append,
    bool Wait,
    bool Monospace,
    string Language = "text",
    string BaseDirectory = "");

/// <summary>文本编辑器的结果：<see cref="Found"/> = 读取方式下用户点了确定（显示 / 关闭恒为真）。</summary>
internal sealed record UiTextWindowReply(bool Found, string Text, bool Changed);

/// <summary>选择文件 / 文件夹：<see cref="Kind"/> = <c>openFile</c> / <c>saveFile</c> / <c>folder</c>。</summary>
internal sealed record UiSelectFileRequest(string Kind, string Title, string Filter, string InitialDir);

/// <summary>选择文件的结果；<see cref="Ok"/> = 用户选了（取消为 false）。</summary>
internal sealed record UiSelectFileReply(bool Ok, string Path);

/// <summary>
/// 屏幕取点 / 取色：<see cref="Hint"/> 是遮罩顶部那句「点哪里」，空 = 默认提示；
/// <see cref="WantColor"/> = 显示放大镜并带回色值（同一套遮罩，不是第二种选取方式）。
/// </summary>
internal sealed record UiPickPointRequest(string DialogId, string Hint, bool WantColor = false);

/// <summary>
/// 取点 / 取色结果；<see cref="Ok"/> = 取到了（右键 / Esc 取消为 false）。坐标是虚拟桌面物理像素，
/// <see cref="Color"/> 只在取色时有值（<c>#RRGGBB</c>）。
/// </summary>
internal sealed record UiPickPointReply(bool Ok, int X, int Y, string Color = "");

/// <summary>
/// 声明式表单的一个字段：<see cref="Type"/> = text / textarea / number / integer / boolean /
/// select / radio / dateTime / password；<see cref="Options"/> 只对 select / radio 有效。
/// </summary>
internal sealed record UiFormField(
    string Key,
    string Label,
    string Type,
    string Default,
    string Help,
    string Group,
    bool Required,
    List<string> Options,
    double? Min,
    double? Max,
    bool OnlyDate);

/// <summary>要一张声明式表单（<c>ui.form</c>）；<see cref="DialogId"/> 用于停止 / 超时关窗。</summary>
internal sealed record UiFormRequest(string DialogId, string Title, List<UiFormField> Fields, int TimeoutMs);

/// <summary>表单结果；<see cref="Ok"/> = 用户点了确定，<see cref="Values"/> = 字段键 → 文本值。</summary>
internal sealed record UiFormReply(bool Ok, Dictionary<string, string> Values);

/// <summary>
/// 进度窗（<c>ui.progress</c>）：<see cref="Mode"/> = show / update / close；
/// <see cref="Key"/> 是复用键（同键就地更新，留空 = 默认那一扇）。
/// </summary>
internal sealed record UiProgressRequest(
    string DialogId,
    string Mode,
    string Key,
    string Title,
    double Value,
    string Text);

/// <summary>进度窗的结果；<see cref="Shown"/> = 窗口在显示中（close 时 = 真的关掉了一扇）。</summary>
internal sealed record UiProgressReply(bool Shown);
