using LTools.Core.Scripting;
using LTools.Core.Storage;
using LTools.Features;

namespace LTools.Core.Actions;

/// <summary>脚本菜单树的一个节点（面板 / 悬浮右键共用）。</summary>
internal sealed class ScriptMenuNode
{
    public required string Title { get; init; }

    /// <summary>叶子节点对应的菜单项；纯父菜单为 null。</summary>
    public ScriptMenu? Item { get; init; }

    public List<ScriptMenuNode> Children { get; } = new();

    public bool IsLeaf => Item != null;
}

/// <summary>
/// 从动作里找出脚本动作的 <c>[ActionMenu]</c> 方法，供面板磁贴 / 悬浮按钮的右键菜单使用。
/// </summary>
/// <remarks>
/// 菜单按**已保存源码**生成：改完源码要保存，菜单才会变。
/// 一个动作只有一个脚本步骤时才有菜单；多个脚本步骤的菜单方法没法确定归属，直接不显示。
/// </remarks>
internal static class ScriptMenus
{
    /// <summary>这个动作的脚本菜单（没有 / 解析失败 → 空）。</summary>
    public static IReadOnlyList<ScriptMenu> Of(ActionDto? action)
    {
        if (action?.Program == null) return Array.Empty<ScriptMenu>();
        return Of(action.Program, ActionStore.ResourceRootFor(action.Id));
    }

    public static IReadOnlyList<ScriptMenu> Of(ActionProgram? program, string? resourceRoot)
    {
        if (program == null) return Array.Empty<ScriptMenu>();

        var scriptSteps = ProgramWalker.AllSteps(program)
            .Where(step => step.Unit.Equals("script.action", StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (scriptSteps.Count != 1) return Array.Empty<ScriptMenu>();

        Step step = scriptSteps[0];
        string? source = ProgramWalker.LiteralText(step, "source");
        string? file = ProgramWalker.LiteralText(step, "sourceFile")?.Trim();
        if (!string.IsNullOrEmpty(file) && !file.Contains("${", StringComparison.Ordinal))
            source = UnitFile.TryRead(file, resourceRoot) ?? source;

        if (string.IsNullOrWhiteSpace(source)) return Array.Empty<ScriptMenu>();

        ScriptSignature signature = ScriptSignature.Parse(source);
        if (!signature.Ok) return Array.Empty<ScriptMenu>();
        return signature.Menus;
    }

    /// <summary>
    /// 按标题里的 <c>/</c> 建菜单树。同一路径既是菜单项又是父菜单、或重复的叶子会被丢掉
    /// （菜单是给人点的，宁少不歧义）；返回的根节点按源码顺序。
    /// </summary>
    public static IReadOnlyList<ScriptMenuNode> BuildTree(IReadOnlyList<ScriptMenu> menus)
    {
        var roots = new List<ScriptMenuNode>();
        var byPath = new Dictionary<string, ScriptMenuNode>(StringComparer.Ordinal);

        foreach (ScriptMenu item in menus)
        {
            string[] segments = (item.Title ?? "").Split('/', StringSplitOptions.RemoveEmptyEntries)
                .Select(part => part.Trim())
                .Where(part => part.Length > 0)
                .ToArray();
            if (segments.Length == 0) continue;

            var path = new List<string>();
            ScriptMenuNode? parent = null;
            bool conflict = false;

            for (int i = 0; i < segments.Length; i++)
            {
                path.Add(segments[i]);
                string key = string.Join("/", path);
                bool last = i == segments.Length - 1;

                if (!byPath.TryGetValue(key, out ScriptMenuNode? node))
                {
                    node = new ScriptMenuNode { Title = segments[i], Item = last ? item : null };
                    byPath[key] = node;
                    if (parent == null) roots.Add(node);
                    else parent.Children.Add(node);
                }
                else if (last)
                {
                    // 重复的菜单项：不覆盖第一个
                    conflict = true;
                }
                else if (node.Item != null)
                {
                    // 这一层已经是菜单项，不能再当父菜单
                    conflict = true;
                }

                if (conflict) break;
                parent = node;
            }
        }

        return roots;
    }
}
