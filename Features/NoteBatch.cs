using System;
using System.Collections.Generic;
using System.Linq;

namespace LTools.Features;

/// <summary>
/// 速记列表的批量动作作用对象：右键落在哪一行上，决定动一条还是动整组。
/// </summary>
/// <remarks>
/// 右键点在已选中的行上 → 作用整组（多选后右键任意一条都能批量操作）；
/// 点在没选中的行上 → 只作用这一条（右键也顺手换成它）；
/// 没有点（键盘菜单）→ 作用已选。路径比较忽略大小写，和 <c>NoteRepository</c> 的口径一致。
/// </remarks>
internal static class NoteBatch
{
    public static IReadOnlyList<string> ResolveTargets(IReadOnlyList<string> selected, string? clicked)
    {
        if (selected.Count == 0)
            return clicked == null ? Array.Empty<string>() : new[] { clicked };

        if (clicked == null) return selected;

        return selected.Any(path => string.Equals(path, clicked, StringComparison.OrdinalIgnoreCase))
            ? selected
            : new[] { clicked };
    }
}
