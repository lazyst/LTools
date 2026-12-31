using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using LTools.Config;
using LTools.Core;
using LTools.Core.Actions;
using LTools.Core.Ai;
using LTools.Core.Link;
using LTools.Features;
using LTools.Features.ActionGroups;
using LTools.Features.Builtin;
using LTools.Features.Floating;
using LTools.Features.Panel;
using LTools.Native;
using LTools.Views.Controls;

namespace LTools.Views;

/// <summary>
/// 菜单 / 磁贴 CRUD（全部先关面板再开对话框）
/// </summary>
public partial class SuperPanelWindow
{
    // ============ 菜单 ============

    private ContextMenu BuildFilledMenu(PanelTileRef tref)
    {
        string id = tref.ActionId;
        if (FeatureCatalog.IsFeatureRef(id)) return BuildFeatureMenu(tref);

        var menu = new ContextMenu();

        // 正在运行：给一个就地停止入口（普通 + 常驻都停，队列里排着的也撤掉）。
        AppendStopRunItem(menu, id);
        // 键鼠回放动作（单步「键鼠回放」）：磁贴就是一段录制，右键直接试放，不必进编辑器。
        var action = ActionRegistry.FindById(id);
        if (MacroAction.IsMacro(action))
        {
            AddMenuItem(menu, "▶ 试放", () => PlayMacro(action!), icon: "play");
            menu.Items.Add(new Separator());
        }

        var simple = SimpleActions.KindOf(action);
        AppendScriptMenu(menu, action);
        AddMenuItem(menu, simple != null ? "编辑简单动作" : "编辑", () => EditAction(tref), icon: "edit");
        if (simple != null)
            AddMenuItem(menu, "转换为组合动作", () => ConvertAction(tref), icon: "combo");
        // 复制级联：直接选目标分组完成「复制引用到 / 复制副本到」；名称 / Id 仍写系统剪贴板。
        PanelCopyMenu.AppendAction(menu, id, action?.Name ?? id, action != null,
            target => InvokeAfterMenuClosed(menu, () => CopyReferenceToGroup(id, target)),
            target => InvokeAfterMenuClosed(menu, () => CopyCopyToGroup(id, target)));
        PanelPasteMenu.Append(menu, tref.Group, PasteIntoGroup, tref.Index + 1);
        // 照 Quicker「以暂存区方式编辑」：正式动作只读，先复制一份到暂存区再改
        AddMenuItem(menu, "在暂存区编辑", () => EditInStash(id), icon: "stash");
        AddMenuItem(menu, "导出动作", () => ExportAction(tref), icon: "export");
        AddMenuItem(menu, "打开动作目录", () =>
        {
            Features.SuperPanel.CloseForFeature();
            PanelActionOps.OpenDirectory(id);
        }, icon: "folder");
        AddMenuItem(menu, "另存为子动作", () => ToSubAction(tref), icon: "sub");
        menu.Items.Add(new Separator());
        // 唤起方式：为这个动作绑一条热键 / 建一条触发规则，末项回设置页管理。
        // 改的是动作的全局配置（与场景 / 分组无关），面板里不做排序 / 启停 / 删除。
        AppendEntryMenu(menu, id);
        menu.Items.Add(new Separator());
        AppendFloatToggleItem(menu, id, feature: false);
        menu.Items.Add(new Separator());
        AddMenuItem(menu, "从此组移除", () => RemoveFromGroup(tref), icon: "remove");
        AddMenuItem(menu, "删除动作", () => DeleteAction(tref.ActionId), danger: true, icon: "delete");
        return menu;
    }

    /// <summary>
    /// 脚本动作的 <c>[ActionMenu]</c> 方法：直接挂在磁贴菜单最前面（标题里的 <c>/</c> 生成子菜单），
    /// 点击只跑那个方法、不跑 <c>Main</c>、不弹参数表单。
    /// </summary>
    private void AppendScriptMenu(ContextMenu menu, ActionDto? action)
    {
        if (action == null) return;
        IReadOnlyList<Core.Scripting.ScriptMenu> items = ScriptMenus.Of(action);
        if (items.Count == 0) return;

        foreach (ScriptMenuNode node in ScriptMenus.BuildTree(items))
            menu.Items.Add(BuildScriptMenuItem(menu, node, action.Id));
        menu.Items.Add(new Separator());
    }

    private MenuItem BuildScriptMenuItem(ContextMenu root, ScriptMenuNode node, string actionId)
    {
        var item = new MenuItem
        {
            Header = node.Title,
            ToolTip = string.IsNullOrWhiteSpace(node.Item?.Description) ? null : node.Item.Description,
        };
        MenuIcons.Apply(item, node.Item?.Icon);

        foreach (ScriptMenuNode child in node.Children)
            item.Items.Add(BuildScriptMenuItem(root, child, actionId));

        if (node.Item != null)
        {
            string method = node.Item.Method;
            item.Click += (_, _) => InvokeAfterMenuClosed(root, () => RunScriptMenu(actionId, method));
        }
        else if (item.Items.Count > 0)
        {
            // 父菜单点一下也要展开（WPF 默认只认悬停）
            item.Click += (_, _) => item.IsSubmenuOpen = true;
        }

        return item;
    }

    private void RunScriptMenu(string actionId, string method)
    {
        Features.SuperPanel.CloseAfterUse();
        if (PanelHostBridge.TryForwardRun(actionId, _invokeX, _invokeY, RunSource.Panel, method)) return;
        ActionExecutor.RunRef(actionId, _invokeX, _invokeY, RunSource.Panel, method);
    }

    /// <summary>内置功能的磁贴菜单：功能只读，能改的只有参数与悬浮 / 移除。</summary>
    private ContextMenu BuildFeatureMenu(PanelTileRef tref)
    {
        string id = tref.ActionId;
        var def = FeatureCatalog.Find(FeatureRef.IdOf(id));
        var menu = new ContextMenu();

        // 正在运行（内置功能也可能在跑）：同样给就地停止。
        AppendStopRunItem(menu, id);

        if (def is { HasParams: true })
            AddMenuItem(menu, "参数", () => EditFeatureParams(tref), icon: "settings");

        string summary = FeatureCatalog.ParamSummary(id);
        var info = new MenuItem
        {
            Header = summary.Length > 0 ? $"当前参数：{summary}" : "没有可调参数",
            IsEnabled = false,
            ToolTip = def?.Description,
        };
        MenuIcons.Apply(info, "info");
        menu.Items.Add(info);
        menu.Items.Add(new Separator());

        // 内置功能没有本体可复制，只能「复制引用 / 复制引用到」（带参数的整串照原样带走）。
        PanelCopyMenu.AppendFeature(menu, id,
            target => InvokeAfterMenuClosed(menu, () => CopyReferenceToGroup(id, target)));
        PanelPasteMenu.Append(menu, tref.Group, PasteIntoGroup, tref.Index + 1);
        menu.Items.Add(new Separator());

        // 悬浮窗是提权进程里的窗口：宿主里改成 panel.op，状态从快照里那一份读。
        AppendFloatToggleItem(menu, id, feature: true);
        menu.Items.Add(new Separator());
        AddMenuItem(menu, "从此组移除", () => RemoveFromGroup(tref), icon: "remove");
        return menu;
    }

    /// <summary>
    /// 磁贴菜单的「悬浮此动作 / 悬浮此功能 / 取消悬浮 / 显示悬浮」：每次打开菜单都按当前状态重算文字，
    /// 菜单建好之后悬浮状态变了（比如取消分组悬浮）也不会停在旧的「取消悬浮」。
    /// </summary>
    private void AppendFloatToggleItem(ContextMenu menu, string actionId, bool feature)
    {
        MenuItem item = MenuBuild.Item(FloatMenuLabel(actionId, feature),
            () => InvokeAfterMenuClosed(menu, () => ToggleFloat(actionId)), "float");
        item.Tag = "floatToggle";
        menu.Items.Add(item);
        menu.Opened += (_, _) => item.Header = FloatMenuLabel(actionId, feature);
    }

    private string FloatMenuLabel(string actionId, bool feature)
    {
        bool floating = IsFloating(actionId);
        bool onDesktop = _preview || FloatingManager.IsOnDesktop(actionId);
        return feature
            ? FloatingMenuText.Feature(floating, onDesktop)
            : FloatingMenuText.Action(floating, onDesktop);
    }

    /// <summary>
    /// 「唤起方式」一段：为这个动作绑一条热键 / 建一条触发规则。
    /// 文案只写「绑定热键」「自动触发」——改的是动作的全局配置，不是「只对这个面板生效」。
    /// </summary>
    private void AppendEntryMenu(ContextMenu menu, string actionId)
    {
        foreach (PanelEntryItem entry in PanelEntryMenu.Items())
        {
            PanelEntryAction action = entry.Action;
            string? icon = action == PanelEntryAction.BindHotkey ? "keyboard" : "trigger";
            var item = new MenuItem { Header = entry.Header, ToolTip = entry.Hint };
            MenuIcons.Apply(item, icon);
            item.Click += (_, _) => InvokeAfterMenuClosed(menu, action == PanelEntryAction.BindHotkey
                ? () => BindHotkeyFor(actionId)
                : () => AddTriggerFor(actionId));
            menu.Items.Add(item);
        }
    }

    /// <summary>
    /// 为一个动作绑 / 改一条热键：就地弹既有录入框（动作已预填），该动作已有绑定就改那一条；
    /// 新绑定固定落「我的热键」（组不存在就建）。同键冲突只确认，不替换、不删旧绑定。
    /// </summary>
    private void BindHotkeyFor(string actionId)
    {
        var existing = HotkeyOps.Find(actionId);
        var draft = existing is { } found
            ? found.Binding.Clone()
            : new HotkeyBinding { ActionId = actionId, Enabled = true };

        using var aside = Features.SuperPanel.StepAside();
        var outcome = HotkeyEditDialog.Show(null, draft,
            binding => HotkeyOps.ConflictConfirmText(binding.Chord, binding.Id));
        if (outcome.Outcome == EditDialogOutcome.Deleted)
        {
            ToastService.Show($"已删除「{BindingRef.Describe(actionId)}」的全部 {outcome.Removed} 条热键绑定",
                "热键", ToastService.DefaultDurationMs);
            return;
        }
        if (outcome.Outcome != EditDialogOutcome.Saved || outcome.Value == null) return;   // 取消 / 冲突里选了「取消」：一个字都不写
        HotkeyBinding result = outcome.Value;

        HotkeySaveResult saved = HotkeyOps.Save(ConfigStore.Anchor, result, existing?.Group.Id);
        if (saved.Error is { Length: > 0 } error)
        {
            ToastService.Show(error, "热键", ToastService.LongMs, ToastKind.error);
            return;
        }

        string text = "已绑定 " + HotkeyChord.Format(result.Chord);
        if (!saved.GroupEnabled)
            text += $"（组「{saved.GroupName}」已停用，启用后才生效）";
        else if (_pinned)
            text += "；收起面板后按一次试试";
        ToastService.Show(text, "热键", ToastService.DefaultDurationMs);
    }

    /// <summary>
    /// 为一个动作新建一条触发规则：事件固定「窗口切换」，前台拿得到进程名时预填成窗口条件；
    /// 至少一条窗口条件才写得下去；目标动作就是这块磁贴的动作。
    /// </summary>
    private void AddTriggerFor(string actionId)
    {
        // 预填取「点击那一刻」的前台；右键菜单 / 面板自己拿了前台时退回唤起面板时记的那一份。
        TriggerRule draft = TriggerPrefill.Draft(
            TriggerPrefill.Choose(ForegroundApp.Capture(), _foreground), actionId);

        using var aside = Features.SuperPanel.StepAside();
        var outcome = TriggerRuleEditDialog.Show(null, draft, TriggerOps.WindowConditionError);
        if (outcome.Outcome == EditDialogOutcome.Deleted)
        {
            ToastService.Show($"已删除「{BindingRef.Describe(actionId)}」的全部 {outcome.Removed} 条自动触发规则",
                "自动触发", ToastService.DefaultDurationMs);
            return;
        }
        if (outcome.Outcome != EditDialogOutcome.Saved || outcome.Value == null) return;
        TriggerRule rule = outcome.Value;

        TriggerAddResult added = TriggerOps.Add(ConfigStore.Anchor, rule);
        if (added.Error is { Length: > 0 } error)
        {
            ToastService.Show(error, "自动触发", ToastService.LongMs, ToastKind.error);
            return;
        }
        if (added.Duplicate)
        {
            ToastService.Show("已有一条相同条件的触发规则，这次没有新建。", "自动触发");
            return;
        }

        string tail = added.MasterEnabled ? "已立即生效" : "总开关关闭，暂不生效";
        ToastService.Show($"已为「{BindingRef.Describe(actionId)}」新建触发规则 · {tail}",
            "自动触发", ToastService.DefaultDurationMs);
    }

    /// <summary>改功能参数：面板让开（钉住时只隐藏，改完回来），改完写回槽位引用。</summary>
    private void EditFeatureParams(PanelTileRef tref)
    {
        string oldRef = tref.ActionId;
        using var aside = Features.SuperPanel.StepAside();

        string? updated = FeatureParamsDialog.Show(null, oldRef);
        if (string.IsNullOrEmpty(updated) || updated == oldRef) return;

        var actions = tref.Group.Actions;
        if (tref.Index >= 0 && tref.Index < actions.Count && actions[tref.Index] == oldRef)
            actions[tref.Index] = updated;
        else
        {
            int i = actions.IndexOf(oldRef);
            if (i >= 0) actions[i] = updated;
        }

        PanelLibrary.Save();
        RebuildAll();
    }

    /// <summary>
    /// 悬浮 / 取消悬浮一个动作。悬浮项**全局常驻**（不绑进程），所以这里不需要知道前台程序。
    /// **面板不关**（照 Quicker）：可以接着悬浮下一个动作，不用重新唤面板。
    /// </summary>
    private void ToggleFloat(string actionId)
    {
        // 悬浮窗在提权进程：宿主里转过去（提权侧 ToggleAction 自己处理「新建 / 显示 / 取消」）。
        if (_preview)
        {
            if (PanelHostBridge.TryActionOp(new ActionOpRequest(PanelOps.Float, Id: actionId)))
            {
                return;
            }
        }

        FloatingManager.ToggleAction(actionId);
    }

    /// <summary>这个动作现在有没有悬浮项（宿主里从快照读，提权进程读悬浮库）。</summary>
    private bool IsFloating(string actionId) =>
        _preview ? PanelHostBridge.IsFloating(actionId) : FloatingLibrary.IsFloating(actionId);

    // ============ 键鼠回放（磁贴 / 分组菜单） ============

    /// <summary>
    /// 面板里「录制键鼠回放」：先收起面板（录制期间钩子透明，面板上的点击也会被录进去），
    /// 停止后自动挂成动作并放进面板（见 <see cref="MacroAction"/>）。
    /// </summary>
    private void RecordMacro()
    {
        // 录制要钩子 + 注入，只在提权进程里；未钉住先收起面板，钉住时由 MacroRecording.Started
        // 临时隐藏、停止后恢复（SuperPanel.HideForRecording），不算关闭面板。
        Features.SuperPanel.CloseForFeature();
        if (_preview)
        {
            PanelHostBridge.TryActionOp(new ActionOpRequest(PanelOps.RecordMacro));
            return;
        }

        MacroRecorder.Start();
    }

    /// <summary>试放一段键鼠回放：未钉住先收起面板，回放放后台线程（失败只提示，不抛到 UI）。</summary>
    private void PlayMacro(ActionDto action)
    {
        Features.SuperPanel.CloseForFeature();
        if (_preview)
        {
            PanelHostBridge.TryActionOp(new ActionOpRequest(PanelOps.ReplayMacro, Id: action.Id));
            return;
        }

        if (MacroPlaybackRunner.PlayAction(action.Id, out string? error)) return;
        ToastService.Show(error ?? "没能开始试放", "键鼠回放", ToastService.LongMs,
            ToastKind.error, key: "macro:play:hint");
    }

    /// <summary>「悬浮此分组」：把整组动作一起放上桌面（面板同样不关）。</summary>
    private void FloatGroupToDesktop(PanelGroupDto group)
    {
        if (_preview)
        {
            if (PanelHostBridge.TryActionOp(new ActionOpRequest(PanelOps.FloatGroup, GroupId: group.Id)))
            {
                return;
            }
        }

        FloatingManager.FloatGroup(group);
    }

    private ContextMenu BuildMissingMenu(PanelTileRef tref)
    {
        var menu = new ContextMenu();
        AddMenuItem(menu, "从此组移除", () => RemoveFromGroup(tref), icon: "remove");
        return menu;
    }

    /// <summary>「新建简单动作 ▸」：点一种预设，只问它自己的那一两个参数。</summary>
    private void AddSimpleMenu(ContextMenu menu, PanelGroupDto group)
    {
        var simple = MenuBuild.Submenu(menu, "新建简单动作", "add");
        foreach (var kind in SimpleActions.Catalog)
        {
            var item = new MenuItem { Header = kind.Name, ToolTip = kind.Description };
            MenuIcons.Apply(item, kind.Icon);
            SimpleActions.Kind captured = kind;
            item.Click += (_, _) => InvokeAfterMenuClosed(menu, () => NewSimpleFor(group, captured));
            simple.Items.Add(item);
        }
    }

    private void NewSimpleFor(PanelGroupDto group, SimpleActions.Kind kind)
    {
        using var aside = Features.SuperPanel.StepAside();
        if (PanelActionOps.AddSimple(null, group, kind) != null) RebuildAll();
    }

    /// <summary>
    /// 「常用功能 ▸」/「LTools 功能 ▸」：两组都按 <see cref="FeatureDef.Category"/> 再分一层，
    /// 点叶子直接往这颗分组里加一块磁贴。
    /// </summary>
    private void AddFeatureMenus(ItemsControl menu, PanelGroupDto group)
    {
        AddFeatureGroup(menu, group, FeatureGroup.Common);
        AddFeatureGroup(menu, group, FeatureGroup.Ltools);
    }

    private void AddFeatureGroup(ItemsControl menu, PanelGroupDto group, FeatureGroup which)
    {
        var defs = FeatureCatalog.InGroup(which).ToList();
        if (defs.Count == 0) return;

        var root = MenuBuild.Submenu(menu, FeatureCatalog.GroupName(which),
            which == FeatureGroup.Common ? "app" : "script");
        foreach (var byCategory in defs.GroupBy(d => d.Category))
        {
            if (byCategory.Key.Length == 0)
            {
                // 没写分类的（以后新加的漏了）直接挂在父项下，别造一个没名字的子菜单
                foreach (var def in byCategory) AddFeatureItem(root, group, def);
                continue;
            }

            var cat = MenuBuild.Submenu(root, byCategory.Key, "folder");
            foreach (var def in byCategory) AddFeatureItem(cat, group, def);
        }
    }

    private void AddFeatureItem(ItemsControl parent, PanelGroupDto group, FeatureDef def)
    {
        var item = new MenuItem { Header = def.Name, ToolTip = def.Description };
        MenuIcons.Apply(item, def.Icon);
        item.Click += (_, _) => AddFeatureToGroup(group, def.DefaultReference);
        parent.Items.Add(item);
    }

    private void AddFeatureToGroup(PanelGroupDto group, string reference)
    {
        PanelGroupDto? target = PanelLibrary.ResolveGroup(group);
        if (target == null)
        {
            ToastService.Show("目标分组已经不在了，刷新后再试", "添加内置功能", 4000, ToastKind.error);
            return;
        }
        target.Actions.Add(reference);
        PanelLibrary.Save();
        RebuildAll();
    }

    private ContextMenu NewTrackedMenu()
    {
        var menu = new ContextMenu();
        TrackInteract(menu);
        return menu;
    }

    /// <summary>分组菜单（分组标题 / 左缘导航条）：新建动作、重命名、删除、去设置里管理。</summary>
    private ContextMenu BuildGroupMenu(PanelGroupDto group, bool global)
    {
        var menu = new ContextMenu();
        AddSimpleMenu(menu, group);
        AddMenuItem(menu, "新建组合动作", () => NewActionFor(group), icon: "combo");
        AddMenuItem(menu, "新建脚本动作", () => NewScriptFor(group), icon: "script");
        AddMenuItem(menu, "从动作池选择", () => PickExistingFor(group), icon: "list");
        AddMenuItem(menu, "导入动作", () => ImportActionFor(group), icon: "import");
        AddMenuItem(menu, "录制键鼠回放", RecordMacro, icon: "record");
        PanelPasteMenu.Append(menu, group, PasteIntoGroup);
        AddPickActionGroupMenu(menu, group);
        menu.Items.Add(new Separator());
        AddFeatureMenus(menu, group);
        menu.Items.Add(new Separator());
        AddFloatGroupItem(menu, group);
        menu.Items.Add(new Separator());
        AddGroupTransferMenus(menu, group, global);
        AddMenuItem(menu, "重命名分组", () => RenameGroupFromPanel(group), icon: "edit");
        AddMenuItem(menu, "删除分组", () => DeleteGroupFromPanel(group, global), danger: true, icon: "delete");
        menu.Items.Add(new Separator());
        AddMenuItem(menu, "在设置中管理", () => OpenSceneSettings(group, global), icon: "settings");
        return menu;
    }

    /// <summary>
    /// 分组菜单里的「移动到场景 / 合并到分组 / 合并到场景」三项（跨区域目标由共用 helper 枚举）；
    /// 点击统一经 <see cref="InvokeAfterMenuClosed"/> 等菜单真正收起后再执行 / 弹确认框。
    /// </summary>
    private void AddGroupTransferMenus(ContextMenu menu, PanelGroupDto group, bool global)
    {
        List<PanelGroupDto> sourceGroups = PanelGroupTargets.LocateGroup(group)?.Groups ?? ZoneGroups(global);
        bool added = PanelGroupMoveMenu.Append(menu, group, sourceGroups,
            target => InvokeAfterMenuClosed(menu, () => MoveGroupAcross(group, sourceGroups, target)),
            target => InvokeAfterMenuClosed(menu, () => MergeGroupIntoAcross(group, sourceGroups, target)),
            target => InvokeAfterMenuClosed(menu, () => MergeGroupIntoSceneAcross(group, sourceGroups, target)));
        if (added) menu.Items.Add(new Separator());
    }

    /// <summary>分组菜单 / 分组内空白处的「从动作组添加 ▸」：点动作组即并入本分组末尾（无确认）。</summary>
    private void AddPickActionGroupMenu(ContextMenu menu, PanelGroupDto group)
    {
        ActionGroupTargetMenu.AppendPickForThisGroup(menu, groupId =>
            InvokeAfterMenuClosed(menu, () => AddActionGroupToGroup(group, groupId)));
    }

    private void AddActionGroupToGroup(PanelGroupDto group, string groupId)
    {
        PanelGroupDto? live = PanelLibrary.ResolveGroup(group);
        if (live == null)
        {
            ToastService.Show("目标分组已经不在了，刷新后再试", "动作组", 4000, ToastKind.error);
            return;
        }
        ActionGroupMergeIntoGroupOutcome outcome = ActionGroupOps.MergeIntoPanelGroup(groupId, live.Id);
        if (!outcome.Ok)
        {
            ToastService.Show(outcome.Error ?? "合并到场景分组失败", "动作组", 4000, ToastKind.error);
            return;
        }
        if (outcome.Counts.Added > 0) RebuildAll();
        string text = ActionGroupText.DescribeAppendIntoThisGroup(outcome.GroupName, outcome.SourceEmpty, outcome.Counts);
        ToastKind kind = outcome.SourceEmpty ? ToastKind.info
            : outcome.Counts.Added > 0 ? ToastKind.success : ToastKind.info;
        ToastService.Show(text, "动作组", ToastService.DefaultDurationMs, kind);
    }

    /// <summary>场景标签右键 / 通用菜单的「添加动作组到场景（或通用） ▸」：目标场景键 → 动作组 Id。</summary>
    private void AddAddActionGroupToSceneMenu(ContextMenu menu, string targetKey, bool common)
    {
        string header = common ? ActionGroupTargetMenu.AddToCommonHeader : ActionGroupTargetMenu.AddToSceneHeader;
        ActionGroupTargetMenu.AppendAddToScene(menu, header, groupId =>
            InvokeAfterMenuClosed(menu, () => AddActionGroupToScene(targetKey, groupId)));
    }

    private void AddActionGroupToScene(string targetKey, string groupId)
    {
        ActionGroupAddToSceneOutcome outcome = ActionGroupOps.AddToScene(groupId, targetKey);
        if (!outcome.Ok)
        {
            ToastService.Show(outcome.Error ?? "添加到场景失败", "动作组", 4000, ToastKind.error);
            return;
        }
        if (outcome.Result.Applied) RebuildAll();
        string text = ActionGroupText.DescribeAddToScene(outcome.GroupName, outcome.SceneLabel, outcome.Result);
        ToastKind kind = outcome.Result.IsEmpty ? ToastKind.info
            : outcome.Result.Applied ? ToastKind.success : ToastKind.info;
        ToastService.Show(text, "动作组", ToastService.DefaultDurationMs, kind);
    }

    private void MoveGroupAcross(PanelGroupDto group, List<PanelGroupDto> sourceGroups, PanelSceneTarget target)
    {
        PanelLibrary.GroupMoveResult? result = PanelGroupOps.Move(group, sourceGroups, target);
        if (result == null) return;
        RebuildAll();
        ToastService.Show(PanelGroupOps.DescribeMove(result), "超级面板", ToastService.DefaultDurationMs, ToastKind.success);
    }

    private void MergeGroupIntoAcross(PanelGroupDto group, List<PanelGroupDto> sourceGroups, PanelGroupTarget target)
    {
        PanelLibrary.GroupMergeResult? result =
            PanelGroupOps.ConfirmAndMergeIntoGroup(this, group, sourceGroups, target.Group);
        if (result is not { Merged: true }) return;
        RebuildAll();
        ToastService.Show(PanelGroupOps.DescribeMerge(result), "超级面板", ToastService.DefaultDurationMs, ToastKind.success);
    }

    private void MergeGroupIntoSceneAcross(PanelGroupDto group, List<PanelGroupDto> sourceGroups, PanelSceneTarget target)
    {
        PanelLibrary.GroupMergeResult? result =
            PanelGroupOps.ConfirmAndMergeIntoScene(this, group, sourceGroups, target);
        if (result is not { Merged: true }) return;
        RebuildAll();
        ToastService.Show(PanelGroupOps.DescribeMerge(result), "超级面板", ToastService.DefaultDurationMs, ToastKind.success);
    }

    /// <summary>分组菜单里的「悬浮此分组」（分组为空或动作都已在桌面时置灰）。</summary>
    private void AddFloatGroupItem(ContextMenu menu, PanelGroupDto group)
    {
        var item = new MenuItem
        {
            Header = "悬浮此分组",
            ToolTip = "把这一组的动作放到桌面上（已在桌面上的动作会跳过）",
        };
        bool CanFloat() => group.Actions.Count > 0 && group.Actions.Any(id => !IsFloating(id));
        item.IsEnabled = CanFloat();
        menu.Opened += (_, _) => item.IsEnabled = CanFloat();
        MenuIcons.Apply(item, "float");
        item.Click += (_, _) => FloatGroupToDesktop(group);
        menu.Items.Add(item);
    }

    /// <summary>
    /// 面板空白处菜单（照 Quicker）：新建动作 / 导入 / 功能（分组内空白处另有分组管理项）。
    /// 光标在某个分组里时，新建动作直接落到那个分组。末尾不再放「新建分组 / 在设置中管理」。
    /// </summary>
    private void ShowZoneMenu(bool global, PanelGroupDto? group)
    {
        var menu = NewTrackedMenu();
        var target = group ?? ZoneGroups(global).FirstOrDefault();
        if (target != null)
        {
            AddSimpleMenu(menu, target);
            AddMenuItem(menu, "新建组合动作", () => NewActionFor(target), icon: "combo");
            AddMenuItem(menu, "新建脚本动作", () => NewScriptFor(target), icon: "script");
            AddMenuItem(menu, "从动作池选择", () => PickExistingFor(target), icon: "list");
            AddMenuItem(menu, "导入动作", () => ImportActionFor(target), icon: "import");
            PanelPasteMenu.Append(menu, target, PasteIntoGroup);
            AddPickActionGroupMenu(menu, target);
            menu.Items.Add(new Separator());
            AddFeatureMenus(menu, target);
        }

        if (group != null)
        {
            if (menu.Items.Count > 0) menu.Items.Add(new Separator());
            AddFloatGroupItem(menu, group);
            menu.Items.Add(new Separator());
            AddGroupTransferMenus(menu, group, global);
            AddMenuItem(menu, "重命名分组", () => RenameGroupFromPanel(group), icon: "edit");
            AddMenuItem(menu, "删除分组", () => DeleteGroupFromPanel(group, global), danger: true, icon: "delete");
        }

        if (menu.Items.Count == 0) return;
        menu.Placement = PlacementMode.MousePoint;
        menu.IsOpen = true;
    }

    private ContextMenu BuildGlobalSceneMenu(PanelSceneDto scene)
    {
        var menu = new ContextMenu();
        AddMenuItem(menu, "修改场景名称", () => RenameSceneFromPanel(scene), icon: "edit");
        AddMenuItem(menu, "编辑场景", () => OpenScenePage(scene.Id), icon: "edit");
        AddMenuItem(menu, "新建全局场景", NewGlobalSceneFromPanel, icon: "add");
        PanelSceneTarget? target = PanelGroupTargets.Scenes()
            .FirstOrDefault(t => ReferenceEquals(t.Scene, scene));
        if (target != null) AddAddActionGroupToSceneMenu(menu, ActionGroupOps.SceneTargetKey(target), common: false);
        menu.Items.Add(new Separator());
        AddMenuItem(menu, "删除场景", () => DeleteSceneFromPanel(scene), danger: true, icon: "delete");
        return menu;
    }

    private ContextMenu BuildContextSceneMenu(PanelSceneDto? scene)
    {
        var menu = new ContextMenu();
        if (scene == null)
        {
            AddMenuItem(menu, "编辑通用分组", () => OpenScenePage(PanelManageView.CommonKey), icon: "edit");
            AddMenuItem(menu, "新建上下文场景", NewContextSceneFromPanel, icon: "add");
            PanelSceneTarget? common = PanelGroupTargets.Scenes().FirstOrDefault(t => t.IsCommon);
            if (common != null) AddAddActionGroupToSceneMenu(menu, ActionGroupOps.SceneTargetKey(common), common: true);
            return menu;
        }

        AddMenuItem(menu, "修改场景名称", () => RenameSceneFromPanel(scene), icon: "edit");
        AddMenuItem(menu, "编辑场景", () => OpenScenePage(scene.Id), icon: "edit");
        AddMenuItem(menu, "新建上下文场景", NewContextSceneFromPanel, icon: "add");
        PanelSceneTarget? target = PanelGroupTargets.Scenes()
            .FirstOrDefault(t => ReferenceEquals(t.Scene, scene));
        if (target != null) AddAddActionGroupToSceneMenu(menu, ActionGroupOps.SceneTargetKey(target), common: false);
        menu.Items.Add(new Separator());
        AddMenuItem(menu, "改为显示通用", () =>
        {
            _contextSceneId = null;
            BuildContext();
            ContextScroll.ScrollToTop();
        }, icon: "refresh");
        AddMenuItem(menu, "删除场景", () => DeleteSceneFromPanel(scene), danger: true, icon: "delete");
        return menu;
    }

    /// <summary>
    /// 分组右键「重命名分组」与双击分组标题共用：弹出与「修改场景名称」同一套面板 Owner 模态输入框，
    /// 确认且名称变化时刷新面板；设置页经 ConfigStore.NotifyChanged 同步。
    /// </summary>
    private void RenameGroupFromPanel(PanelGroupDto group)
    {
        if (!PanelGroupOps.Rename(this, group)) return;
        RebuildAll();
    }

    /// <summary>
    /// 面板场景标签右键「修改场景名称」：以面板为 Owner 模态居中（面板不关不隐藏，钩子镜像 Modal / Interacting），
    /// trim 后非空才能确定、同名不写盘；确认后立即重建标签并通知设置页同步。
    /// </summary>
    private void RenameSceneFromPanel(PanelSceneDto scene)
    {
        var (ok, value) = InputDialog.Show(this, "修改场景名称", "输入新的场景名称：", scene.Name,
            validate: text => string.IsNullOrWhiteSpace(text) ? "场景名称不能为空。" : null);
        if (!ok) return;

        string name = value.Trim();
        if (name.Length == 0 || string.Equals(name, scene.Name, StringComparison.Ordinal)) return;
        scene.Name = name;
        PanelLibrary.Save();
        RefreshSceneTabsPreservingScroll();
        ConfigStore.NotifyChanged();   // 设置页开着时跟着刷新场景列表 / 详情标题
    }

    private void NewGlobalSceneFromPanel()
    {
        var scene = PanelLibrary.NewScene("新场景");
        PanelLibrary.Current.Global.Scenes.Add(scene);
        PanelLibrary.Current.Global.ActiveSceneId = scene.Id;
        PanelLibrary.Save();
        RebuildAll();
    }

    private void NewContextSceneFromPanel()
    {
        var scene = _foreground != null
            ? PanelLibrary.CreateContextScene(_foreground.ExeName, _foreground.ExeName, _foreground.ExePath)
            : PanelLibrary.CreateContextScene("新程序", null, null);
        _contextSceneId = scene.Id;
        RebuildAll();
    }

    private void DeleteSceneFromPanel(PanelSceneDto scene)
    {
        bool children = PanelLibrary.ChildrenOf(scene.Id).Any();
        string extra = children ? "\n它的窗口子场景也会一并删除。" : "";
        if (!ConfirmDialog.Confirm(this, "删除场景",
                $"确定删除场景「{scene.Name}」吗？{extra}\n动作本体仍保留在动作池。",
                danger: true))
            return;

        PanelLibrary.DeleteScene(scene);
        if (_contextSceneId == scene.Id) _contextSceneId = null;
        RebuildAll();
    }

    private void DeleteGroupFromPanel(PanelGroupDto group, bool global)
    {
        var groups = ZoneGroups(global);
        if (groups.Count <= 1)
        {
            ToastService.Show("每个场景至少保留一个分组");
            return;
        }
        if (!ConfirmDialog.Confirm(this, "删除分组",
                $"确定删除分组「{group.Name}」吗？\n里面的动作只是从分组移除，不会删除动作本体。",
                danger: true))
            return;

        groups.Remove(group);
        PanelLibrary.Save();
        RebuildAll();
    }

    private static PanelSceneDto? SceneOfGroup(PanelGroupDto group) =>
        PanelLibrary.Current.Global.Scenes.Concat(PanelLibrary.Current.Context.Scenes)
            .FirstOrDefault(s => s.Groups.Contains(group));

    /// <summary>去设置里管理：优先定位到分组所属场景；通用 / 找不到场景时定位到「通用」。</summary>
    private void OpenSceneSettings(PanelGroupDto? group, bool global)
    {
        var scene = group != null ? SceneOfGroup(group)
            : global ? PanelLibrary.ActiveGlobalScene() : GetContextScene();
        OpenScenePage(scene?.Id ?? PanelManageView.CommonKey);
    }

    /// <summary>打开「面板管理 → 场景」（设置窗口在宿主里，和面板同一个进程）；钉住时保留面板。</summary>
    private void OpenScenePage(string? sceneId)
    {
        Features.SuperPanel.CloseForFeature();
        ConfigHelper.OpenPanelScene(sceneId);
    }

    /// <summary>
    /// 动作 / 内置功能正在跑时，在菜单最前面加「停止运行」；多份时带上份数。
    /// 菜单项常驻在集合里，按当前运行表切换可见性：面板会预热，磁贴菜单建得比常驻动作开跑更早，
    /// 不能在构建菜单那一刻就决定“永远没有停止项”。
    /// </summary>
    private void AppendStopRunItem(ContextMenu menu, string id)
    {
        var item = new MenuItem { Tag = "stopRun", Visibility = Visibility.Collapsed };
        item.Click += (_, _) => Defer(() => PanelHostBridge.TryActionOp(
            new ActionOpRequest(PanelOps.StopAction, id)));
        var separator = new Separator { Tag = "stopRunSeparator", Visibility = Visibility.Collapsed };

        menu.Items.Add(item);
        menu.Items.Add(separator);
        menu.Opened += (_, _) => SyncStopRunItem(menu, id);
        SyncStopRunItem(menu, id);
    }

    /// <summary>按这个动作当前的运行份数切换「停止运行」项（普通 + 常驻合并）。</summary>
    private void SyncStopRunItem(ContextMenu menu, string id)
    {
        MenuItem? item = menu.Items.OfType<MenuItem>()
            .FirstOrDefault(entry => (string?)entry.Tag == "stopRun");
        Separator? separator = menu.Items.OfType<Separator>()
            .FirstOrDefault(entry => (string?)entry.Tag == "stopRunSeparator");
        if (item == null) return;

        int running = RunCountOf(id);
        Visibility visibility = running > 0 ? Visibility.Visible : Visibility.Collapsed;
        item.Visibility = visibility;
        item.Header = running > 1 ? $"停止运行（{running} 份）" : "停止运行";
        if (separator != null) separator.Visibility = visibility;
    }

    private void AddMenuItem(ContextMenu menu, string header, Action invoke, bool danger = false,
        string? icon = null, string? gesture = null)
    {
        MenuItem mi = MenuBuild.Item(header, () => InvokeAfterMenuClosed(menu, invoke),
            icon, danger, gesture: gesture);
        menu.Items.Add(mi);
    }

    /// <summary>
    /// 菜单项点击后先等菜单真的收起来，再执行命令（下一 Dispatcher 周期）。
    /// </summary>
    /// <remarks>
    /// 不能拿 <see cref="ContextMenu.IsOpen"/> 判断「已经收好」：真实点击时 WPF 在
    /// <c>PreviewClick</c> 里就把 IsOpen 置 false 去启动关闭，Popup 还要淡出
    /// （<c>SystemParameters.MenuPopupAnimationKey</c>，通常 150–250ms）才真正收起、
    /// 才触发 <c>Closed</c>。用 IsOpen 判断就会让面板先消失、菜单还在屏幕上慢慢收
    /// （2026-12-06 用户报「点编辑 / 导出后面板立刻关，右键菜单顿一会」）。
    /// <see cref="_openMenu"/> 只在 <c>Closed</c> 里清空，还指向这个菜单就说明「正在收」，
    /// 必须等 <c>Closed</c>。
    /// </remarks>
    private void InvokeAfterMenuClosed(ContextMenu menu, Action action)
    {
        if (!ReferenceEquals(_openMenu, menu))
        {
            // 菜单本来就没开，或已经彻底收完了：没有关闭过程可等。
            Defer(action);
            return;
        }

        bool done = false;
        DispatcherTimer? timeout = null;

        void Finish()
        {
            if (done) return;
            done = true;
            menu.Closed -= OnClosed;
            timeout?.Stop();
            Defer(action);
        }

        void OnClosed(object? sender, EventArgs e) => Finish();

        menu.Closed += OnClosed;
        if (menu.IsOpen) menu.IsOpen = false;

        // 兜底：Closed 理论上一定来；万一被别处摘掉 / 没触发，别把命令吞了。
        timeout = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromSeconds(1) };
        timeout.Tick += (_, _) => Finish();
        timeout.Start();
    }

    private void TrackInteract(ContextMenu menu)
    {
        menu.Opened += (_, _) =>
        {
            _openMenu = menu;
            _interactCount++;
            PublishPanelMirror();
        };
        menu.Closed += (_, _) =>
        {
            if (_openMenu == menu) _openMenu = null;
            if (_interactCount > 0) _interactCount--;
            // 菜单关掉后焦点回到面板，Windows 可能顺手把面板提到最前；悬浮项要一直盖在面板上面。
            FloatingManager.RaiseAllAbove();
            PublishPanelMirror();
        };
        // 子菜单展开 / 收起会改变「点在菜单里」的矩形集合。它们是 Bubble 路由事件，从任意
        // MenuItem 冒泡到根 ContextMenu，用 AddHandler 监听就不用管菜单项何时加入——
        // NewTrackedMenu() 是先 TrackInteract 再填 Items，逐个挂事件会漏掉。
        menu.AddHandler(MenuItem.SubmenuOpenedEvent, new RoutedEventHandler((_, _) => PublishPanelMirror()));
        menu.AddHandler(MenuItem.SubmenuClosedEvent, new RoutedEventHandler((_, _) => PublishPanelMirror()));
    }

    /// <summary>
    /// 阶段 2：面板交互态 / 菜单矩形变化后重推钩子镜像。同步一次让 Interacting 立刻生效，
    /// 再排到 Background 一拍，等 Popup 的 HWND 建好后把根菜单 + 子菜单矩形补全。
    /// </summary>
    private void PublishPanelMirror()
    {
        Features.SuperPanel.PublishMirror();
        Dispatcher.BeginInvoke(new Action(Features.SuperPanel.PublishMirror), DispatcherPriority.Background);
    }

    /// <summary>
    /// 当前打开的右键菜单（含已展开子菜单）的物理屏幕矩形，供钩子线程的纯数据镜像使用
    /// （阶段 2）。只能在 UI 线程调用；钩子线程读的是这里算好后发布的不可变数组，绝不碰 WPF 对象。
    /// </summary>
    /// <remarks>
    /// 菜单浮在面板**外面**，只按面板矩形判断会把它当成「点面板外部」——钩子在那一步就把面板关了，
    /// 菜单项的命令还会连带一起被销毁。所以钩子判「点外面」时要把菜单（含已展开的子菜单）排除掉；
    /// 面板是前台窗口，矩形就是真相（<see cref="MenuGeometry.HoldsPoint"/> 的窗口比对在这里用不上）。
    /// </remarks>
    internal HookMirror.Rect[] OpenMenuRects() => MenuGeometry.Rects(_openMenu);

    /// <summary>菜单在场时点击面板其它位置：只关菜单，**这一下点击照常交给面板内容**（不再吞）。</summary>
    private void OnWindowMouseDown(object sender, MouseButtonEventArgs e)
    {
        bool hadMenu = _openMenu != null;
        if (hadMenu)
        {
            var m = _openMenu!;
            _openMenu = null;
            if (m.IsOpen) m.IsOpen = false;
            PublishPanelMirror();   // 阶段 2：手动关菜单后撤掉镜像里的菜单矩形 / 交互态
        }

        // 空白处按下：记住起点，移动超过 4px 才拖窗口（磁贴 / 按钮等交互元素不参与）
        if (!hadMenu && e.ChangedButton == MouseButton.Left && !IsInteractive(e.OriginalSource as DependencyObject))
        {
            _blankDragStart = e.GetPosition(this);
            _blankDragArmed = true;
        }

        // 照 Quicker：中键点空白处收起面板（钉住时不收，见 SuperPanel.CloseAfterUse）
        if (!hadMenu && e.ChangedButton == MouseButton.Middle && !IsInteractive(e.OriginalSource as DependencyObject))
        {
            Features.SuperPanel.CloseAfterUse();
            e.Handled = true;
        }
    }

    /// <summary>交互控件（按钮 / 输入框 / 滚动条 / 分割条）上的拖动归控件自己。</summary>
    private static bool IsInteractive(DependencyObject? d)
    {
        while (d != null)
        {
            if (d is ButtonBase or TextBoxBase or ScrollBar or GridSplitter or Thumb
                or ComboBox or Slider or MenuItem)
                return true;
            d = d is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(d)
                : LogicalTreeHelper.GetParent(d);
        }
        return false;
    }

    private void Defer(Action action) => Dispatcher.InvokeAsync(action);

    // ============ 磁贴 CRUD（全部先让开面板再开对话框；钉住时只隐藏，回来接着用） ============

    private void NewActionFor(PanelGroupDto group)
    {
        // 编辑器是非模态的：未钉住先关面板；钉住时保留面板并把面板当 Owner（编辑器跟着置顶，不挡操作）。
        Window? owner = Features.SuperPanel.TakeFeatureOwner();
        PanelActionOps.AddNew(owner, group);
    }

    private void NewScriptFor(PanelGroupDto group)
    {
        Window? owner = Features.SuperPanel.TakeFeatureOwner();
        PanelActionOps.AddNewScript(owner, group);
    }

    private void PickExistingFor(PanelGroupDto group)
    {
        using var aside = Features.SuperPanel.StepAside();
        PanelActionOps.AddExisting(null, group);
    }

    private void ImportActionFor(PanelGroupDto group)
    {
        using var aside = Features.SuperPanel.StepAside();
        if (PanelActionOps.Import(null, group).Count > 0) RebuildAll();
    }

    private void EditAction(PanelTileRef tref)
    {
        // 非模态编辑器：未钉住先关面板，钉住时保留面板并当 Owner。
        Window? owner = Features.SuperPanel.TakeFeatureOwner();
        PanelActionOps.Edit(owner, tref.ActionId, Features.SuperPanel.Refresh);
    }

    /// <summary>简单动作 → 组合动作：清掉预设标记后再开编辑器（取消编辑器就什么都不变）。</summary>
    private void ConvertAction(PanelTileRef tref)
    {
        Window? owner = Features.SuperPanel.TakeFeatureOwner();
        PanelActionOps.ConvertToComposite(owner, tref.ActionId, Features.SuperPanel.Refresh);
    }

    /// <summary>
    /// 照 Quicker「以暂存区方式编辑」：把正式动作复制成一份草稿（正式动作只读），
    /// 切到暂存区页继续改；改完由用户决定「覆盖原动作」还是「另存为新动作」。
    /// 钉住时面板不关，原地切页。
    /// </summary>
    private void EditInStash(string actionId)
    {
        // 草稿写 staging/、暂存区也在主程序里：转过去做。
        Features.SuperPanel.CloseAfterUse();
        if (_preview)
        {
            PanelHostBridge.TryActionOp(new ActionOpRequest(PanelOps.EditInStash, Id: actionId));
            return;
        }

        var action = ActionRegistry.FindById(actionId);
        if (action == null) return;

        try
        {
            DraftStore.Create(action.Name, action.Program?.Description, actionId, "user");
            ShowStashPage();
        }
        catch (Exception ex)
        {
            ToastService.Show(ex.Message, "复制到暂存区失败", 4000, ToastKind.error);
        }
    }

    /// <summary>粘贴到某个分组（索引 -1 = 末尾）；面板不关，粘完就地重建。</summary>
    private void PasteIntoGroup(PanelGroupDto group, int index)
    {
        if (PanelActionOps.Paste(group, index)) RebuildAll();
    }

    /// <summary>复制引用到目标分组；面板不关，复制完就地重建。</summary>
    private void CopyReferenceToGroup(string reference, PanelGroupDto group)
    {
        if (PanelActionOps.CopyReferenceTo(group, reference)) RebuildAll();
    }

    /// <summary>复制副本到目标分组：新建独立动作并追加到目标分组；面板不关，复制完就地重建。</summary>
    private void CopyCopyToGroup(string actionId, PanelGroupDto group)
    {
        if (PanelActionOps.CopyCopyTo(group, actionId)) RebuildAll();
    }

    private void RemoveFromGroup(PanelTileRef tref)
    {
        PanelActionOps.RemoveFromGroup(tref.Group, tref.Index);
        RebuildAll();
    }

    /// <summary>面板里删除动作：确认框以面板为 Owner 原地弹出（不关不隐藏面板），确认删除后重建磁贴。</summary>
    private void DeleteAction(string id)
    {
        if (PanelActionOps.Delete(this, id)) RebuildAll();
    }

    /// <summary>导出一个动作（<c>.ltact</c>）：先让开面板再开保存对话框。</summary>
    private void ExportAction(PanelTileRef tref)
    {
        using var aside = Features.SuperPanel.StepAside();
        PanelActionOps.Export(null, tref.ActionId);
    }

    /// <summary>动作另存为子动作：同样先让开面板，再开子动作编辑器让用户标输入 / 输出。</summary>
    private void ToSubAction(PanelTileRef tref)
    {
        using var aside = Features.SuperPanel.StepAside();
        PanelActionOps.ToSubAction(null, tref.ActionId);
    }
}
