namespace LTools.Core.Actions;

/// <summary>
/// 改一个动作内子动作的 slug，并同步引用它的地方（<c>sub.run</c> / <c>tickAction</c> /
/// <c>ui.xaml</c> 里的 <c>sub:旧id</c>）。
/// </summary>
/// <remarks>
/// 本地子动作的 id 是动作内 slug；用户改 id 时引用必须一起改，否则运行期只会报「找不到子动作」。
/// 只改**字面量**：变量引用的 id 是运行期才知道的值，不能猜。
/// </remarks>
internal static class LocalSubActionRename
{
    /// <summary>返回改了多少处引用（不含 id 本身）。</summary>
    public static int Apply(ActionProgram program, string oldId, string newId)
    {
        ArgumentNullException.ThrowIfNull(program);

        oldId = (oldId ?? "").Trim();
        newId = (newId ?? "").Trim();
        if (oldId.Length == 0 || newId.Length == 0) return 0;

        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [oldId] = newId,
        };
        return SubActionRefRewriter.Apply(program, map);
    }
}
