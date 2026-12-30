namespace LTools.Core.Actions;

/// <summary>
/// 动作编辑器「变量」页的可见写法说明：变量引用与列表 / 对象默认值格式。
/// 文案与 <see cref="ListText"/> 的实际解析规则保持一致（示例也进自测校验）。
/// </summary>
internal static class VariableHelp
{
    public const string Syntax =
        "• 列表下标：${list[0]}（从 0 开始）\n" +
        "• 对象成员：${obj.name}\n" +
        "• 可嵌套：${list[0].name}、${obj.items[1]}\n" +
        "• 列表项数：${list.count}；文本长度：${text.length}\n" +
        "• 整串只写一个 ${name} 保留列表 / 对象类型；夹在文本里会拼成字符串。";

    public const string Defaults =
        "• 列表：每行一项或逗号分隔；项里含逗号、换行或要嵌套时写 JSON 数组，如 [\"a,b\", 1]。\n" +
        "• 对象：写 JSON 对象，如 {\"name\": \"张三\", \"age\": 18}。\n" +
        "• 「设置变量」的值按文本写入；列表 / 对象请用变量默认值或对应步骤的输出赋值。";
}
