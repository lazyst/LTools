using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using LTools.Config;
using LTools.Features.Panel;

namespace LTools.Views;

/// <summary>分组原地改名的纯规则：trim 后非空且与原名不同才写回；空 / 纯空白 / 同名都不改。</summary>
internal static class GroupRenameRules
{
    public static bool TryResolve(string? input, string currentName, out string resolved)
    {
        resolved = currentName;
        string value = (input ?? "").Trim();
        if (value.Length == 0 || string.Equals(value, currentName, StringComparison.Ordinal))
            return false;
        resolved = value;
        return true;
    }
}

/// <summary>
/// 超级面板分组标题原地改名：同一时刻只允许一个改名框；双击 / 右键菜单共用入口，
/// 已有一个在改名时先自动提交上一个再打开新框；Enter 提交、Esc 取消、失焦提交。
/// </summary>
public partial class SuperPanelWindow
{
    private sealed class GroupRenameSession
    {
        public required PanelGroupDto Group { get; init; }
        public required bool Global { get; init; }
        public required TextBlock? Title { get; init; }
        public required TextBox Box { get; init; }
        public bool Finished { get; set; }
    }

    private GroupRenameSession? _groupRename;

    /// <summary>重建 / 场景切换 / 关闭等生命周期前把正在改的名字按现有规则提交并清掉视觉。</summary>
    private void FlushActiveGroupRename()
    {
        if (_groupRename != null) CommitActiveGroupRename(rebuild: false);
    }

    /// <summary>分组名原地改名：临时插一个输入框，Enter 提交、Esc 取消、失焦提交。</summary>
    private void BeginRenameGroup(PanelGroupDto group, bool global)
    {
        // 双击正在改名的同一个分组：不插第二个框，只重新聚焦并全选。
        if (_groupRename is { Finished: false } current && ReferenceEquals(current.Group, group))
        {
            FocusRenameBox(current);
            return;
        }

        // 已有别的分组在改名：先自动完成上一个（非空且变化才写盘），再为新分组打开唯一改名框。
        FlushActiveGroupRename();

        var host = global ? GlobalGroups : ContextGroups;
        var block = host.Children.OfType<StackPanel>()
            .FirstOrDefault(p => ReferenceEquals(p.Tag, group));
        if (block == null) return;

        var title = block.Children.OfType<TextBlock>().FirstOrDefault();
        if (title != null) title.Visibility = Visibility.Collapsed;

        var box = new TextBox
        {
            Text = group.Name,
            MinHeight = 26,
            FontSize = (double)FindResource("FontSizeSecondary"),
            Margin = new Thickness(0, 2, 0, 2),
            Tag = "GroupRename",
        };
        block.Children.Insert(0, box);

        var session = new GroupRenameSession
        {
            Group = group,
            Global = global,
            Title = title,
            Box = box,
        };
        _groupRename = session;

        box.KeyDown += (_, e) =>
        {
            if (!ReferenceEquals(_groupRename, session)) return;
            if (e.Key == Key.Enter)
            {
                CommitActiveGroupRename(rebuild: true);
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                CancelActiveGroupRename();
                e.Handled = true;
            }
        };
        box.LostFocus += (_, _) =>
        {
            if (!ReferenceEquals(_groupRename, session) || session.Finished) return;
            CommitActiveGroupRename(rebuild: true);
        };
        box.Loaded += (_, _) => FocusRenameBox(session);
        FocusRenameBox(session);
    }

    /// <summary>
    /// 聚焦并全选改名框：面板可能是不拿前台的窗口，先走 <see cref="ActivateForInput"/> 拿键盘，
    /// 再在 Input 优先级补一次（双击事件 / 布局结束后焦点才真正落到文本框上）。
    /// </summary>
    private void FocusRenameBox(GroupRenameSession session)
    {
        if (!ReferenceEquals(_groupRename, session) || session.Finished) return;
        if (!session.Box.IsLoaded) return;

        ActivateForInput();
        session.Box.Focus();
        Keyboard.Focus(session.Box);
        session.Box.SelectAll();

        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
        {
            if (!ReferenceEquals(_groupRename, session) || session.Finished || !session.Box.IsLoaded) return;
            ActivateForInput();
            if (!ReferenceEquals(Keyboard.FocusedElement, session.Box)) Keyboard.Focus(session.Box);
            session.Box.SelectAll();
        }));
    }

    /// <summary>提交当前改名框（非空且变化才写回并 Save）；名字没变也清掉框恢复标题。</summary>
    private bool CommitActiveGroupRename(bool rebuild)
    {
        GroupRenameSession? session = _groupRename;
        if (session == null || session.Finished) return false;
        session.Finished = true;
        _groupRename = null;

        bool changed = false;
        if (GroupRenameRules.TryResolve(session.Box.Text, session.Group.Name, out string name))
        {
            session.Group.Name = name;
            PanelLibrary.Save();
            changed = true;
        }
        RestoreRenameVisual(session);
        if (rebuild) RebuildAll();
        return changed;
    }

    /// <summary>Esc 取消：恢复原标题、移除改名框、不写盘。</summary>
    private void CancelActiveGroupRename()
    {
        GroupRenameSession? session = _groupRename;
        if (session == null || session.Finished) return;
        session.Finished = true;
        _groupRename = null;
        RestoreRenameVisual(session);
    }

    private static void RestoreRenameVisual(GroupRenameSession session)
    {
        if (session.Box.Parent is Panel parent) parent.Children.Remove(session.Box);
        if (session.Title != null)
        {
            session.Title.Text = session.Group.Name;
            session.Title.Visibility = Visibility.Visible;
        }
    }
}
