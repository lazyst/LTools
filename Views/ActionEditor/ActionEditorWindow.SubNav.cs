using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using LTools.Core.Actions;

namespace LTools.Views;

/// <summary>
/// 子动作页的新建 / 删除 / 改 id：动作内子动作与公共子动作共用一套入口。
/// </summary>
/// <remarks>
/// <para>
/// 动作内子动作进当前动作的撤销快照；公共子动作仍是「按确定才写回 subactions/」，
/// 新建与删除先在内存里排队（<see cref="_newGlobalIds"/> / <see cref="_deletedGlobalIds"/>），
/// 取消整窗就都不算数。
/// </para>
/// <para>
/// 删除前给出引用清单：动作内扫当前动作的 <c>sub.run</c>，公共子动作扫动作库 + 当前动作。
/// 删除不阻止「仍被引用」——和子动作库页一样，提醒后由用户决定。
/// </para>
/// </remarks>
public partial class ActionEditorWindow
{
    private readonly HashSet<string> _newGlobalIds = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _deletedGlobalIds = new(StringComparer.OrdinalIgnoreCase);

    private bool OnLocalSubPage => TargetNav.SelectedIndex == 1;

    private void NewSub_Click(object sender, RoutedEventArgs e)
    {
        if (_actionProgram == null) return;

        bool local = OnLocalSubPage;
        if (!SwitchToAction()) return;

        SubActionDef def;
        if (local)
        {
            PushUndo("新建动作内子动作");
            def = new SubActionDef { Id = NextLocalId(_actionProgram), Name = "新子动作" };
            _actionProgram.SubActions.Add(def);
            BuildSubList(local: true);
        }
        else
        {
            EnsureGlobalRows();
            def = new SubActionDef { Id = SubActionStore.NewId(), Name = "新子动作" };
            _globalRows.Add(new SubNavRow(def, false));
            _newGlobalIds.Add(def.Id);
            _globalBaselines[def] = "";   // 新建：第一次签名一定不同，按 createNew 落盘
            BuildSubList(local: false);
        }

        OpenSub(def, local);
        SelectSubRow(def, local);
        SetStatus(local ? "已新建动作内子动作" : "已新建公共子动作；按「确定」写回库", hint: true);
    }

    private void DeleteSub_Click(object sender, RoutedEventArgs e)
    {
        if (SubActionList.SelectedItem is not SubNavRow row)
        {
            ConfirmDialog.Info(this, "删除子动作", "先在列表里选一个子动作。");
            return;
        }

        // 先确认删除，再切换主栏：点「删除」当下不能把中间栏变成动作。
        if (row.Local) DeleteLocal(row.Def);
        else DeleteGlobal(row.Def);
    }

    private void DeleteLocal(SubActionDef def)
    {
        if (_actionProgram == null) return;

        int refs = ProgramWalker.AllSteps(_actionProgram).Count(step =>
            step.Unit.Equals("sub.run", StringComparison.OrdinalIgnoreCase)
            && ProgramWalker.LiteralText(step, "subAction") is string id
            && string.Equals(id.Trim(), def.Id, StringComparison.OrdinalIgnoreCase));

        string name = string.IsNullOrWhiteSpace(def.Name) ? def.Id : def.Name!;
        string body = refs == 0
            ? $"删除动作内子动作「{name}」？"
            : $"「{name}」还被 {refs} 步调用；删除后这些步骤会报「找不到子动作」。仍然删除？";
        if (!ConfirmDialog.Confirm(this, "删除动作内子动作", body, danger: true, okText: "删除")) return;

        // 确认之后才离开子动作页；此前主栏保持原样。
        if (!SwitchToAction()) return;
        PushUndo("删除动作内子动作");
        _actionProgram.SubActions.Remove(def);
        BuildSubList(local: true);
        if (_subRows.Count > 0) SubActionList.SelectedIndex = 0;
        SetStatus($"已删除动作内子动作「{name}」", hint: true);
    }

    private void DeleteGlobal(SubActionDef def)
    {
        string name = string.IsNullOrWhiteSpace(def.Name) ? def.Id : def.Name!;
        var refs = NewGlobalReferences(def.Id);
        string body = refs.Count == 0
            ? $"删除公共子动作「{name}」？按「确定」后从 subactions/ 删除；取消则什么都不变。"
            : $"「{name}」会被删除，下面 {refs.Count} 处调用之后会报「找不到子动作」：\n\n"
              + string.Join("\n", refs.Take(8)) + (refs.Count > 8 ? $"\n…还有 {refs.Count - 8} 处" : "");
        if (!ConfirmDialog.Confirm(this, "删除公共子动作", body, danger: true, okText: "删除")) return;

        // 确认之后才离开子动作页；此前主栏保持原样。
        if (!SwitchToAction()) return;
        _globalRows.RemoveAll(row => ReferenceEquals(row.Def, def));
        _globalBaselines.Remove(def);
        if (!_newGlobalIds.Remove(def.Id))
            _deletedGlobalIds.Add(def.Id);

        BuildSubList(local: false);
        if (_subRows.Count > 0) SubActionList.SelectedIndex = 0;
        SetStatus($"已删除公共子动作「{name}」；按「确定」写回库", hint: true);
    }

    private void RenameSub_Click(object sender, RoutedEventArgs e)
    {
        if (SubActionList.SelectedItem is not SubNavRow row || !row.Local)
        {
            ConfirmDialog.Info(this, "改动作内 id", "公共子动作的 id 就是文件名，不能在这里改。");
            return;
        }

        SubActionDef def = row.Def;
        string oldId = (def.Id ?? "").Trim();
        var (ok, value) = InputDialog.Show(this, "改动作内 id",
            $"「{oldId}」的新 id（字母 / 数字 / _ / -，动作内唯一）", oldId);
        if (!ok) return;

        string newId = (value ?? "").Trim();
        if (newId.Length == 0 || newId == oldId) return;
        if (!newId.All(ch => char.IsLetterOrDigit(ch) || ch == '_' || ch == '-'))
        {
            ConfirmDialog.Info(this, "改动作内 id", "id 只能用字母、数字、下划线和连字符。");
            return;
        }

        if (_actionProgram!.SubActions.Any(sub => !ReferenceEquals(sub, def)
                && string.Equals((sub.Id ?? "").Trim(), newId, StringComparison.OrdinalIgnoreCase)))
        {
            ConfirmDialog.Info(this, "改动作内 id", $"动作内已经有 id「{newId}」了。");
            return;
        }

        // 输入框关闭、id 校验通过后才离开子动作页。
        if (!SwitchToAction()) return;
        PushUndo("改动作内 id");
        int refs = LocalSubActionRename.Apply(_actionProgram, oldId, newId, ResourceRoot);
        def.Id = newId;
        BuildSubList(local: true);
        SelectSubRow(def, local: true);

        if (refs > 0)
            ConfirmDialog.Info(this, "改动作内 id", $"已改名为「{newId}」，并同步了 {refs} 处引用。");
    }

    // ============ 列表与引用 ============

    /// <summary>
    /// 动作内子动作改名：<c>ui.xaml</c> 里按名字写的 <c>sub:旧名</c> / <c>tickAction</c> 跟着改。
    /// 按 id 引用的不动（id 没变）；全局子动作没有名字引用，直接跳过。
    /// </summary>
    private void RewriteNameReferences(string oldName, string newName)
    {
        if (!_isLocalSub || _subDef == null || _actionProgram == null) return;
        if (string.Equals((oldName ?? "").Trim(), (newName ?? "").Trim(), StringComparison.Ordinal)) return;
        LocalSubActionRename.ApplyName(_actionProgram, _subDef, oldName ?? "", newName ?? "", ResourceRoot);
    }

    private void SelectSubRow(SubActionDef def, bool local)
    {
        SubNavRow? row = _subRows.FirstOrDefault(item =>
            ReferenceEquals(item.Def, def) && item.Local == local);
        if (row == null) return;

        _switching = true;
        try { SubActionList.SelectedItem = row; }
        finally { _switching = false; }
    }

    /// <summary>公共子动作的引用：动作库里已保存的 + 当前动作里还没保存的步骤。</summary>
    private List<string> NewGlobalReferences(string id)
    {
        var lines = new List<string>();
        foreach (SubActionReference reference in SubActionStore.FindReferences(id))
            lines.Add($"· {(reference.Kind == SubActionOwnerKind.subaction ? "子动作" : "动作")}「{reference.OwnerName}」 · {reference.Where}");

        if (_actionProgram != null)
        {
            foreach (var (target, where) in SubActionRefs.Of(_actionProgram, ResourceRoot))
            {
                if (!string.Equals(target, id, StringComparison.OrdinalIgnoreCase)) continue;
                string line = $"· 动作「{DisplayName()}」 · 当前编辑中的步骤 · {where}";
                if (!lines.Contains(line)) lines.Add(line);
            }
        }

        return lines;
    }
}
