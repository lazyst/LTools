using LTools.Core.Actions;

namespace LTools.Features.Script;

/// <summary>纯数据模块（<c>data</c>）：计算、JSON、时间。</summary>
public sealed class LtData
{
    private readonly LtInvoke _lt;

    internal LtData(LtInvoke lt) => _lt = lt;

    /// <summary>
    /// 按 <paramref name="operation"/> 算一个数：<c>add / subtract / multiply / divide / modulo /
    /// power / min / max / abs / round</c>；返回结果的文本形式。
    /// </summary>
    /// <remarks>
    /// <paramref name="b"/> 与 <paramref name="digits"/> 为 <c>null</c> 时由单元默认值生效（0）；
    /// <paramref name="digits"/> 只对 <c>round</c> 有效。除数为 0 或结果无效时这一步失败。
    /// </remarks>
    [LtUnit("data", Summary = "按 operation 计算加减乘除 / 取余 / 乘方 / 最值 / 绝对值 / 四舍五入，返回结果文本", Returns = "string")]
    public string Calc(string operation, double a, double? b = null, int? digits = null) =>
        _lt.Text(_lt.Run("data",
            ("operation", operation), ("a", a), ("b", b), ("digits", digits)), "text");

    /// <summary>
    /// 解析 JSON 文本，按 <c>a.b[0]</c> 取出其中一段；返回保类型的值，路径不存在时为空值。
    /// </summary>
    /// <remarks>JSON 语法错误直接失败；形状不对（在文本上取成员、列表用名字取项）也是失败，不算「取不到」。</remarks>
    [LtUnit("data", Operation = "json", Summary = "解析 JSON 文本并按 a.b[0] 取值，返回保类型的值；路径不存在时为空值", Returns = "Value")]
    public Value Json(string text, string? path = null) =>
        _lt.Raw(_lt.Run("data", ("operation", "json"), ("text", text), ("path", path)), "value");

    /// <summary>把值序列化成 JSON 文本；<paramref name="indented"/> 为真时带换行与缩进。</summary>
    [LtUnit("data", Operation = "jsonEncode", Summary = "把列表 / 对象 / 数字 / 布尔序列化成 JSON 文本，缩进可选", Returns = "string")]
    public string JsonEncode(object value, bool? indented = null) =>
        _lt.Text(_lt.Run("data",
            ("operation", "jsonEncode"), ("value", value), ("indented", indented)), "text");

    /// <summary>取当前时间的文本；<paramref name="format"/> 留空即 <c>yyyy-MM-dd HH:mm:ss</c>。</summary>
    [LtUnit("data", Operation = "now", Summary = "按 format 取当前时间文本，留空即 yyyy-MM-dd HH:mm:ss", Returns = "string")]
    public string Time(string? format = null) =>
        _lt.Text(_lt.Run("data", ("operation", "now"), ("format", format)), "text");
}
