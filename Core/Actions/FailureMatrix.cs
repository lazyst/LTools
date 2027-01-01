using System;
using System.Collections.Generic;

namespace LTools.Core.Actions;

/// <summary>
/// 失败性质矩阵：每个动作单元**可能抛出**哪些 <see cref="ActionErrorKind"/>，按单元族给一份契约表。
/// </summary>
/// <remarks>
/// <para>
/// 性质只标在语义明确处；表里同时保留 <see cref="ActionErrorKind.unknown"/>，因为任何单元都可能有
/// 未分类的运行错误。等待类单元把 <c>timeout</c> 写进表里，但运行时不抛——「等不到」是正常返回
/// （<c>done / found / changed = false</c>），见 <c>fields/failures</c>。
/// </para>
/// <para>
/// 表是**纯声明**，不改变控制流；<c>retryOn</c> 据此挑要重试的失败。新增单元按族归属即可，
/// <c>declaration</c> 自测会遍历全部单元检查「至少一类、带 timeoutMs 必须含 timeout、没有 aborted」。
/// </para>
/// </remarks>
internal static class FailureMatrix
{
    private static readonly ActionErrorKind[] Base = { ActionErrorKind.unknown };

    public static IReadOnlyList<ActionErrorKind> Of(UnitSpec spec)
    {
        // 模块单元：单元级列表 = 全部操作失败性质的并集（供旧调用点 / 文档总览）。
        if (spec.Operations.Count > 0)
        {
            var merged = new List<ActionErrorKind>(Base);
            foreach (OperationSpec operation in spec.Operations)
            foreach (ActionErrorKind kind in operation.Failures)
                if (!merged.Contains(kind)) merged.Add(kind);
            return merged;
        }

        IReadOnlyList<ActionErrorKind> family = Family(spec);
        if (!spec.Inputs.Any(input => input.Key.Equals("timeoutMs", StringComparison.OrdinalIgnoreCase)))
            return family;

        var withTimeout = new List<ActionErrorKind>(family);
        if (!withTimeout.Contains(ActionErrorKind.timeout)) withTimeout.Add(ActionErrorKind.timeout);
        return withTimeout;
    }

    /// <summary>
    /// 某个具体操作的失败性质：模块单元直接取操作表；旧式单元回落 <see cref="Of(UnitSpec)"/>。
    /// </summary>
    public static IReadOnlyList<ActionErrorKind> Of(UnitSpec spec, OperationSpec? operation)
    {
        if (operation != null) return operation.Failures;
        return Of(spec);
    }

    /// <summary>按操作键取失败性质；操作未知 / 非模块单元回落单元级列表。</summary>
    public static IReadOnlyList<ActionErrorKind> Of(UnitSpec spec, string? operationKey) =>
        Of(spec, spec.Operation(operationKey));

    private static IReadOnlyList<ActionErrorKind> Family(UnitSpec spec)
    {
        string key = spec.Key;

        if (key is "window.wait" or "screen.waitChange" or "input.waitClipboard" or "browser.wait")
            return Set(ActionErrorKind.timeout, ActionErrorKind.notFound, ActionErrorKind.precondition);
        if (key is "screen.findText" or "screen.findImage" or "input.clickImage" or "input.clickText")
            return Set(ActionErrorKind.notFound, ActionErrorKind.timeout, ActionErrorKind.precondition);
        if (key.StartsWith("browser.", StringComparison.OrdinalIgnoreCase))
            return Set(ActionErrorKind.notFound, ActionErrorKind.timeout, ActionErrorKind.precondition);
        // 翻译走外部端点：超时来自设置里的「超时」（单元本身不带 timeoutMs 参数），所以单独标。
        if (key is "text.translate")
            return Set(ActionErrorKind.timeout, ActionErrorKind.precondition);
        if (key.StartsWith("web.", StringComparison.OrdinalIgnoreCase))
            return Set(ActionErrorKind.notFound, ActionErrorKind.timeout, ActionErrorKind.precondition);
        if (key.StartsWith("script.", StringComparison.OrdinalIgnoreCase))
            return Set(ActionErrorKind.timeout, ActionErrorKind.precondition);
        if (key.StartsWith("file.", StringComparison.OrdinalIgnoreCase)
            || key is "path.parts" or "image.info")
            return Set(ActionErrorKind.notFound, ActionErrorKind.precondition);
        if (key.StartsWith("screen.", StringComparison.OrdinalIgnoreCase))
            return Set(ActionErrorKind.notFound, ActionErrorKind.precondition, ActionErrorKind.timeout);
        if (key.StartsWith("system.", StringComparison.OrdinalIgnoreCase))
            return Set(ActionErrorKind.notFound, ActionErrorKind.precondition);
        // 列表是纯读取：一条都没枚举到是 found=false，不抛 notFound。
        if (key is "window.list")
            return Set(ActionErrorKind.precondition);
        if (key.StartsWith("window.", StringComparison.OrdinalIgnoreCase)
            || key.StartsWith("ui.uia", StringComparison.OrdinalIgnoreCase)
            || key.StartsWith("app.", StringComparison.OrdinalIgnoreCase))
            return Set(ActionErrorKind.notFound, ActionErrorKind.precondition);
        if (key.StartsWith("image.", StringComparison.OrdinalIgnoreCase))
            return Set(ActionErrorKind.notFound, ActionErrorKind.precondition);
        if (key.StartsWith("ui.", StringComparison.OrdinalIgnoreCase)
            || key.StartsWith("ltools.", StringComparison.OrdinalIgnoreCase)
            || key.StartsWith("clipboard.", StringComparison.OrdinalIgnoreCase))
            return Set(ActionErrorKind.precondition, ActionErrorKind.notFound);
        if (key.StartsWith("crypto.", StringComparison.OrdinalIgnoreCase)
            || key.StartsWith("text.", StringComparison.OrdinalIgnoreCase)
            || key.StartsWith("data.", StringComparison.OrdinalIgnoreCase)
            || key.StartsWith("state.", StringComparison.OrdinalIgnoreCase)
            || key.StartsWith("input.", StringComparison.OrdinalIgnoreCase))
            return Set(ActionErrorKind.precondition);

        // 流程 / 子动作 / 运行控制：参数写错是 precondition，其余是 unknown。
        return Set(ActionErrorKind.precondition);
    }

    private static IReadOnlyList<ActionErrorKind> Set(params ActionErrorKind[] kinds)
    {
        var all = new List<ActionErrorKind>(Base);
        foreach (ActionErrorKind kind in kinds)
            if (!all.Contains(kind)) all.Add(kind);
        return all;
    }
}
