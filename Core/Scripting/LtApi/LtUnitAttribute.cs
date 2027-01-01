namespace LTools.Features.Script;

/// <summary>
/// 把一个 <c>lt.*</c> 成员映射到一个已注册的动作单元键；<c>null</c> = 纯函数（不经过引擎）。
/// </summary>
/// <remarks>
/// 这个属性只是**门面**的声明：运行时仍走引擎的同一条管线（参数解析 / 输出 / 轨迹 / 预算），
/// 不新增执行路径。自测与知识包按这张表核对「成员 ↔ 单元」是否漂移。
/// </remarks>
[AttributeUsage(AttributeTargets.Method | AttributeTargets.Property, Inherited = false)]
public sealed class LtUnitAttribute : Attribute
{
    public LtUnitAttribute(string? unit = null) => Unit = unit;

    /// <summary>动作单元键；<c>null</c> 表示纯函数成员。</summary>
    public string? Unit { get; }

    /// <summary>模块单元的操作键（<c>UnitSpec.Operations</c>）；旧式单操作单元留空。</summary>
    public string? Operation { get; set; }

    /// <summary>一句话说明（知识包 <c>api/&lt;域&gt;</c> 页与索引共用）。</summary>
    public string Summary { get; set; } = "";

    /// <summary>返回值说明（给人看的类型 / 含义）。</summary>
    public string Returns { get; set; } = "";
}
