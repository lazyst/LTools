using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using LTools.Config;
using LTools.Core;
using LTools.Core.Actions;
using LTools.Core.Link;
using LTools.Core.Storage;
using LTools.Features.Builtin;
using LTools.Features.CapturePro;
using LTools.Views;

namespace LTools.Features.Panel;

/// <summary>
/// 面板入口的增删改（动作本体仍由 <see cref="ConfigStore"/> 管理）。
/// 面板窗口与设置「面板管理」页共用，保证两处的「新建 / 选择 / 编辑 / 删除」行为一致。
/// </summary>
/// <remarks>
/// 打开编辑器等外部窗口沿用「用完即收」：未钉住时调用方先关面板并把 <c>owner</c> 传 null；钉住时面板保留，
/// 把自己的窗口当 <c>owner</c> 传进来（对话框居中在面板上、置顶跟随面板）。磁贴右键「删除动作」例外：
/// 确认框直接拿面板当 <c>owner</c>，未钉住与钉住都保持面板可见、不关不隐藏。设置页传自己的窗口。
/// </remarks>
internal static class PanelActionOps
{
    /// <summary>把目标分组解析成 <see cref="PanelLibrary.Current"/> 里的活对象；已被删 / 淘汰时给提示。</summary>
    private static PanelGroupDto? LiveGroup(PanelGroupDto? group, string title)
    {
        PanelGroupDto? live = PanelLibrary.ResolveGroup(group);
        if (live == null)
            ToastService.Show("目标分组已经不在了，刷新后再试", title, 4000, ToastKind.error);
        return live;
    }

    /// <summary>新建动作并加入分组（编辑器非模态，保存后回调 <paramref name="onAdded"/>）。</summary>
    public static void AddNew(Window? owner, PanelGroupDto group, Action<ActionDto>? onAdded = null)
    {
        string? Persist(ActionDto dto)
        {
            bool exists = ActionRegistry.FindById(dto.Id) != null;
            string? error;
            bool ok = exists ? ActionWrites.Update(dto, out error) : ActionWrites.Add(dto, out error);
            if (!ok) return error ?? "动作没能保存";

            PanelGroupDto? target = LiveGroup(group, "新建组合动作");
            if (target == null) return "目标分组已经不在了，刷新后再试";
            if (!target.Actions.Contains(dto.Id)) target.Actions.Add(dto.Id);
            PanelLibrary.Save();
            ConfigStore.NotifyChanged();   // 结构变了：设置里的「引用位置 / 面板管理」跟着刷
            LTools.Features.SuperPanel.Refresh();
            onAdded?.Invoke(dto);
            return null;
        }

        ActionEditor.Open(owner, "新建组合动作", null, dto =>
        {
            if (Persist(dto) is string error) ConfirmDialog.Info(owner, "新建组合动作", error);
        }, autoSave: Persist);
    }

    /// <summary>
    /// 新建脚本动作并加入分组：直接进脚本窗口，起始模板可跑（取选区 → 判空 → 写一行到动作数据目录）。
    /// 与 <see cref="AddNew"/> 同一条收尾：写库、进分组、刷新列表。
    /// </summary>
    public static void AddNewScript(Window? owner, PanelGroupDto group, Action<ActionDto>? onAdded = null)
    {
        string? Persist(ActionDto dto)
        {
            dto.Program?.Id = dto.Id;
            bool exists = ActionRegistry.FindById(dto.Id) != null;
            string? error;
            bool ok = exists ? ActionWrites.Update(dto, out error) : ActionWrites.Add(dto, out error);
            if (!ok) return error ?? "动作没能保存";

            PanelGroupDto? target = LiveGroup(group, "新建脚本动作");
            if (target == null) return "目标分组已经不在了，刷新后再试";
            if (!target.Actions.Contains(dto.Id)) target.Actions.Add(dto.Id);
            PanelLibrary.Save();
            ConfigStore.NotifyChanged();
            LTools.Features.SuperPanel.Refresh();
            onAdded?.Invoke(dto);
            return null;
        }

        ActionEditor.Open(owner, "新建脚本动作", null, dto =>
        {
            if (Persist(dto) is string error) ConfirmDialog.Info(owner, "新建脚本动作", error);
        }, shape: ActionShape.script, autoSave: Persist);
    }

    /// <summary>新建一个简单动作并加入分组；取消返回 null。</summary>
    public static ActionDto? AddSimple(Window? owner, PanelGroupDto group, SimpleActions.Kind kind)
    {
        var edit = SimpleActionDialog.Show(owner, kind, null);
        return edit == null ? null : AddSimple(owner, group, kind, edit);
    }

    /// <summary>按表单结果建动作并放进分组（对话框之外的那一半，冒烟直接调）。</summary>
    internal static ActionDto? AddSimple(Window? owner, PanelGroupDto group, SimpleActions.Kind kind,
        SimpleActionEdit edit)
    {
        var dto = BuildSimpleDto(kind, edit);

        if (!ActionWrites.Add(dto, out string? error))
        {
            ConfirmDialog.Info(owner, "新建简单动作", error ?? "动作没能保存");
            return null;
        }

        // 动作体里的 Id / 名称 / 图标跟外层对齐（与 PanelDrop.Insert 同一条约定）
        dto.Program!.Id = dto.Id;
        PanelGroupDto? target = LiveGroup(group, "新建简单动作");
        if (target == null) return null;
        target.Actions.Add(dto.Id);
        PanelLibrary.Save();
        ConfigStore.NotifyChanged();   // 与新建组合动作同一条：设置里的引用位置跟着刷
        return dto;
    }

    /// <summary>表单结果 → 新动作 DTO（不落盘 / 不碰面板，自测直接断言）。</summary>
    internal static ActionDto BuildSimpleDto(SimpleActions.Kind kind, SimpleActionEdit edit)
    {
        string icon = SimpleActions.IconForEdit(kind, edit.Icon);
        var dto = new ActionDto
        {
            Name = edit.Name,
            Icon = icon,
            SimpleKind = kind.Key,
            Program = SimpleActions.Build(kind, edit.Values),
        };
        dto.Program.Name = dto.Name;
        dto.Program.Icon = dto.Icon;
        return dto;
    }

    /// <summary>表单结果 → 覆盖已有简单动作的 DTO（保留 Id / 原有步骤私有参数；自测直接断言）。</summary>
    internal static ActionDto BuildEditedSimple(ActionDto cur, SimpleActions.Kind kind, SimpleActionEdit edit)
    {
        var dto = cur.Clone();
        dto.Name = edit.Name;
        dto.Icon = SimpleActions.IconForEdit(kind, edit.Icon);
        dto.Program = SimpleActions.Build(kind, edit.Values, cur.Program);
        dto.Program.Id = dto.Id;
        dto.Program.Name = dto.Name;
        dto.Program.Icon = dto.Icon;
        return dto;
    }

    /// <summary>从动作池选一个已有动作加入分组。</summary>
    public static bool AddExisting(Window? owner, PanelGroupDto group)
    {
        string? picked = ActionPoolPicker.Show(owner, "面板分组 — 选择动作");
        if (picked == null) return false;
        PanelGroupDto? target = LiveGroup(group, "从动作池选择");
        if (target == null) return false;
        target.Actions.Add(picked);
        PanelLibrary.Save();
        ConfigStore.NotifyChanged();   // 面板结构变了，已打开的设置页要跟着刷
        return true;
    }

    /// <summary>
    /// 复制引用到目标分组：把同一个动作 / 内置功能的引用追加到目标分组末尾（已有则不重复加）。
    /// 动作本体只有一份，两边编辑处处生效。
    /// </summary>
    public static bool CopyReferenceTo(PanelGroupDto group, string reference)
    {
        if (group == null || string.IsNullOrEmpty(reference)) return false;
        PanelGroupDto? target = LiveGroup(group, "复制引用到");
        if (target == null) return false;

        if (!BindingRef.Exists(reference))
        {
            ToastService.Show($"「{BindingRef.Name(reference)}」已经不存在了", "复制引用到", 4000, ToastKind.error);
            return false;
        }

        if (target.Actions.Contains(reference)) return false;
        target.Actions.Add(reference);
        PanelLibrary.Save();
        ConfigStore.NotifyChanged();   // 面板结构变了，已打开的设置页要跟着刷
        return true;
    }

    /// <summary>
    /// 复制副本到目标分组：立即复制一份独立新动作（新 Id / 名字加「副本」/ <c>files/</c> 一并带走），
    /// 再追加到目标分组末尾。
    /// </summary>
    public static bool CopyCopyTo(PanelGroupDto group, string actionId)
    {
        if (group == null || string.IsNullOrEmpty(actionId)) return false;
        PanelGroupDto? target = LiveGroup(group, "复制副本到");
        if (target == null) return false;

        var copyDto = ActionWrites.Duplicate(actionId, out string? error);
        if (copyDto == null)
        {
            ToastService.Show(error ?? "原动作已经不存在了", "复制副本到", 4000, ToastKind.error);
            return false;
        }

        target.Actions.Add(copyDto.Id);
        PanelLibrary.Save();
        ConfigStore.NotifyChanged();
        return true;
    }

    /// <summary>复制引用：剪贴板里放「同一个动作再放一处」，粘到别的分组 / 场景后两边永远是同一个动作。</summary>
    public static void CopyReference(string reference)
    {
        ActionClipboard.CopyReference(reference);
    }

    /// <summary>复制为副本：剪贴板里放「粘贴时现复制一份」，副本带新的 Id / 名字与它自己的 files/。</summary>
    public static void CopyCopy(string actionId)
    {
        ActionClipboard.CopyCopy(actionId);
    }

    /// <summary>
    /// 把剪贴板里的那一份粘进分组：引用 = 再加一颗磁贴（同一个动作）；
    /// 副本 = 现复制一份新动作（<c>files/</c> 一并带走）再加磁贴。
    /// </summary>
    /// <param name="group">目标分组。</param>
    /// <param name="index">插到第几颗前面；<c>-1</c> 或越界 = 追加到末尾。</param>
    /// <returns>是否真的粘了（剪贴板为空 / 源已被删返回 false）。</returns>
    public static bool Paste(PanelGroupDto group, int index = -1)
    {
        var entry = ActionClipboard.Entry;
        if (entry == null || group == null) return false;

        return PasteEntry(group, index, entry.Kind == ActionClipKind.Copy, entry.Reference, entry.Name);
    }

    /// <summary>
    /// 把一条剪贴板条目粘进分组（引用 = 再加一颗磁贴；副本 = 现复制一份新动作）。
    /// 源已经不在了（动作被删 / 内置功能下线）就清空剪贴板并提示——留着一个粘不动的东西只会误导。
    /// </summary>
    internal static bool PasteEntry(PanelGroupDto group, int index, bool copy, string reference, string name)
    {
        if (group == null || string.IsNullOrEmpty(reference)) return false;
        PanelGroupDto? target = LiveGroup(group, "粘贴");
        if (target == null) return false;

        if (!copy)
        {
            if (!BindingRef.Exists(reference))
            {
                ActionClipboard.Clear();
                ToastService.Show($"「{name}」已经不存在了，剪贴板已清空", "粘贴", 4000, ToastKind.error);
                return false;
            }

            InsertAt(target, index, reference);
            PanelLibrary.Save();
            ConfigStore.NotifyChanged();   // 面板结构变了，已打开的设置页要跟着刷
            return true;
        }

        var copyDto = ActionWrites.Duplicate(reference, out string? error);
        if (copyDto == null)
        {
            // 只有「源真的没了」才清；链路超时这类失败留着，重试还能粘上。
            if (!BindingRef.Exists(reference)) ActionClipboard.Clear();
            ToastService.Show(error ?? "原动作已经不存在了", "粘贴副本", 4000, ToastKind.error);
            return false;
        }

        InsertAt(target, index, copyDto.Id);
        PanelLibrary.Save();
        ConfigStore.NotifyChanged();
        return true;
    }

    /// <summary>把引用插进分组（越界 / -1 = 追加）。</summary>
    private static void InsertAt(PanelGroupDto group, int index, string reference)
    {
        if (index < 0 || index > group.Actions.Count) group.Actions.Add(reference);
        else group.Actions.Insert(index, reference);
    }

    /// <summary>
    /// 编辑分组里的动作（编辑器非模态，保存后回调）；简单动作仍走它自己的极简表单。
    /// </summary>
    public static void Edit(Window? owner, string id, Action? onSaved = null)
    {
        var cur = ActionRegistry.FindById(id);
        if (cur == null) return;

        if (SimpleActions.KindOf(cur) is { } kind)
        {
            EditSimple(owner, cur, kind, onSaved);
            return;
        }

        string? Persist(ActionDto dto)
        {
            dto.Id = cur.Id;
            if (!ActionWrites.Update(dto, out string? error)) return error ?? "动作没能保存";
            ConfigStore.NotifyChanged();
            LTools.Features.SuperPanel.Refresh();
            onSaved?.Invoke();
            return null;
        }

        ActionEditor.Open(owner, "编辑动作", cur, dto =>
        {
            if (Persist(dto) is string error) ConfirmDialog.Info(owner, "保存动作", error);
        }, autoSave: Persist);
    }

    private static void EditSimple(Window? owner, ActionDto cur, SimpleActions.Kind kind, Action? onSaved)
    {
        var edit = SimpleActionDialog.Show(owner, kind, cur);
        if (edit == null) return;

        var dto = BuildEditedSimple(cur, kind, edit);

        // 「转换为组合动作」：先按表单改好，再交给编辑器；用户在编辑器里取消就什么都不写。
        if (edit.Convert)
        {
            OpenComposite(owner, dto, onSaved);
            return;
        }

        if (!ActionWrites.Update(dto, out string? error))
        {
            ConfirmDialog.Info(owner, "保存简单动作", error ?? "动作没能保存");
            return;
        }
        onSaved?.Invoke();
    }

    /// <summary>把简单动作转换为组合动作（清掉预设标记）并在编辑器里打开；保存后回调。</summary>
    public static void ConvertToComposite(Window? owner, string id, Action? onSaved = null)
    {
        var cur = ActionRegistry.FindById(id);
        if (cur == null || SimpleActions.KindOf(cur) == null) return;

        if (!ConfirmDialog.Confirm(owner, "转换为组合动作",
                "转换后只能用组合动作编辑器修改，不能再回到简单动作。\n动作本身、以及它在面板 / 快捷键 / 悬浮里的引用都不变。",
                okText: "转换并编辑"))
            return;

        OpenComposite(owner, cur.Clone(), onSaved);
    }

    private static void OpenComposite(Window? owner, ActionDto dto, Action? onSaved)
    {
        // "target" 只属于目标类简单动作；转成组合动作时映射回该种类的固定内置图标再进编辑器。
        SimpleActions.Kind? simpleKind = SimpleActions.Find(dto.SimpleKind);
        if (simpleKind != null)
        {
            string mapped = SimpleActions.IconForNonSimple(simpleKind, dto.Icon);
            dto.Icon = mapped;
            if (dto.Program != null) dto.Program.Icon = mapped;
        }

        string? Persist(ActionDto edited)
        {
            edited.Id = dto.Id;
            edited.SimpleKind = null;
            edited.Icon = SimpleActions.IconForNonSimple(null, edited.Icon);
            if (edited.Program != null) edited.Program.Icon = edited.Icon ?? "";
            if (!ActionWrites.Update(edited, out string? error)) return error ?? "动作没能保存";
            ConfigStore.NotifyChanged();
            LTools.Features.SuperPanel.Refresh();
            onSaved?.Invoke();
            return null;
        }

        ActionEditor.Open(owner, "编辑动作", dto, edited =>
        {
            if (Persist(edited) is string error) ConfirmDialog.Info(owner, "保存动作", error);
        }, autoSave: Persist);
    }

    /// <summary>删除动作（确认框列出面板引用位置；owner 传面板时对话框随面板居中置顶且面板保持）；返回是否删除。</summary>
    public static bool Delete(Window? owner, string id)
    {
        if (!ConfirmDialog.Confirm(owner, "删除动作", ActionRemoval.ConfirmMessage(id), danger: true))
            return false;

        if (!ActionWrites.Delete(id, out string? error))
        {
            ConfirmDialog.Info(owner, "删除动作", error);
            return false;
        }
        return true;
    }

    /// <summary>
    /// 导出单个动作（<c>.ltact</c>）：打包 <c>actions/&lt;id&gt;/</c>（action.json + files/）。
    /// 导出在后台线程跑，完成后用 toast 报告路径（失败常驻并可点击开日志目录）。
    /// </summary>
    public static void Export(Window? owner, string id)
    {
        var action = ActionRegistry.FindById(id);
        if (action == null) return;

        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Filter = "LTools 动作 (*.ltact)|*.ltact",
            FileName = SafeFileName(action.Name) + BackupService.ActionExtension,
            DefaultExt = BackupService.ActionExtension,
            AddExtension = true,
            Title = "导出动作",
        };
        if (dlg.ShowDialog(owner) != true) return;

        string dest = dlg.FileName;
        string name = action.Name;
        Task.Run(() => BackupService.ExportAction(id, dest)).ContinueWith(t =>
        {
            if (!t.IsFaulted) return;

            string msg = t.Exception?.GetBaseException().Message ?? "未知错误";
            ToastService.Show($"导出失败：{msg}", name, ToastService.LongMs, ToastKind.error,
                onClick: () => { try { System.Diagnostics.Process.Start("explorer.exe", AppPaths.DataRoot); } catch { } },
                actionText: "打开数据目录");
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    /// <summary>
    /// 从文件对话框导入一个 / 多个动作（<c>.ltact</c>）；有分组就顺手挂进去。
    /// </summary>
    public static List<ActionDto> Import(Window? owner, PanelGroupDto? group)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Filter = "LTools 动作 (*.ltact)|*.ltact",
            DefaultExt = BackupService.ActionExtension,
            CheckFileExists = true,
            Multiselect = true,
            Title = "导入动作",
        };
        return dlg.ShowDialog(owner) == true
            ? ImportFiles(owner, group, dlg.FileNames)
            : new List<ActionDto>();
    }

    /// <summary>
    /// 导入一批动作文件：先逐个预检并汇总确认（素材 / 体积 / 可执行文件），
    /// 再由 <see cref="ActionWrites.Import"/> 交给执行器落到动作库；<paramref name="group"/> 为空时只进动作库。
    /// </summary>
    /// <remarks>一个包坏了不拦其余的：失败的逐条报出来，成功的照常导入。</remarks>
    public static List<ActionDto> ImportFiles(Window? owner, PanelGroupDto? group, IReadOnlyList<string> paths)
    {
        var imported = new List<ActionDto>();
        var previews = new List<(string Src, BackupService.ActionImportPreview Preview)>();
        var errors = new List<string>();

        foreach (string src in paths)
        {
            if (!string.Equals(Path.GetExtension(src), BackupService.ActionExtension,
                    StringComparison.OrdinalIgnoreCase))
                continue;

            try
            {
                previews.Add((src, BackupService.InspectAction(src)));
            }
            catch (Exception ex)
            {
                errors.Add($"{Path.GetFileName(src)}：{ex.Message}");
            }
        }

        if (previews.Count == 0)
        {
            if (errors.Count > 0) ConfirmDialog.Info(owner, "导入动作", string.Join("\n", errors));
            return imported;
        }

        string message;
        if (previews.Count == 1)
        {
            BackupService.ActionImportPreview one = previews[0].Preview;
            message = $"动作「{one.Name}」\n"
                      + $"素材 {one.FileCount + one.DependencyFileCount} 个，共 {CaptureCatalog.FormatBytes(one.SizeBytes)}";
            int executables = one.ExecutableCount + one.DependencyExecutableCount;
            if (executables > 0)
                message += $"\n其中 {executables} 个可执行文件（脚本 / DLL），动作运行时会用到它们。";
            if (one.Dependencies.Count > 0)
            {
                int reused = one.Dependencies.Count(d => d.Reused);
                message += $"\n公共子动作依赖 {one.Dependencies.Count} 个" +
                           (reused > 0 ? $"（{reused} 个目标机已有同内容，会复用）" : "") +
                           "：" + string.Join("、", one.Dependencies.Select(d => $"「{d.Name}」"));
            }
            if (one.MissingCustomIcons.Count > 0)
            {
                message += $"\n缺少自定义图标文件：{string.Join("、", one.MissingCustomIcons)}" +
                           "（包内与本机图标库都没有，导入后将回退默认图标）。";
            }
        }
        else
        {
            int files = previews.Sum(p => p.Preview.FileCount + p.Preview.DependencyFileCount);
            int executables = previews.Sum(p => p.Preview.ExecutableCount + p.Preview.DependencyExecutableCount);
            int dependencies = previews.Sum(p => p.Preview.Dependencies.Count);
            int missingIcons = previews.Sum(p => p.Preview.MissingCustomIcons.Count);
            long size = previews.Sum(p => p.Preview.SizeBytes);
            message = $"导入 {previews.Count} 个动作："
                      + string.Join("、", previews.Select(p => $"「{p.Preview.Name}」"))
                      + $"\n素材 {files} 个，共 {CaptureCatalog.FormatBytes(size)}";
            if (dependencies > 0)
                message += $"\n公共子动作依赖 {dependencies} 个（目标机已有同内容的会复用）。";
            if (executables > 0)
                message += $"\n其中 {executables} 个可执行文件（脚本 / DLL），动作运行时会用到它们。";
            if (missingIcons > 0)
                message += $"\n其中 {missingIcons} 个自定义图标文件在包内与本机图标库都找不到，导入后将回退默认图标。";
        }

        if (errors.Count > 0) message += "\n\n读不出来、会被跳过：\n" + string.Join("\n", errors);
        if (!ConfirmDialog.Confirm(owner, "导入动作", message, okText: "导入"))
        {
            foreach (var (_, preview) in previews) BackupService.CleanupAction(preview);
            return imported;
        }

        PanelGroupDto? target = group == null ? null : LiveGroup(group, "导入动作");
        if (group != null && target == null)
        {
            foreach (var (_, preview) in previews) BackupService.CleanupAction(preview);
            return imported;
        }
        foreach (var (src, preview) in previews)
        {
            try
            {
                ActionDto? dto = ActionWrites.Import(src, out string? error);
                if (dto == null)
                {
                    errors.Add($"{Path.GetFileName(src)}：{error ?? "导入失败"}");
                    continue;
                }

                imported.Add(dto);
                target?.Actions.Add(dto.Id);
            }
            finally
            {
                BackupService.CleanupAction(preview);
            }
        }

        if (imported.Count > 0)
        {
            if (target != null) PanelLibrary.Save();
            ConfigStore.NotifyChanged();
            ToastService.Show(imported.Count == 1
                    ? $"已导入「{imported[0].Name}」" + (target == null ? "" : $"，加进「{target.Name}」")
                    : $"已导入 {imported.Count} 个动作" + (target == null ? "" : $"，加进「{target.Name}」"),
                "导入动作", 3500, ToastKind.success);
        }

        if (errors.Count > 0 && imported.Count > 0)
            ConfirmDialog.Info(owner, "导入动作", string.Join("\n", errors));

        return imported;
    }

    /// <summary>拖进来的是不是单动作包（至少有一个 <c>.ltact</c>）。</summary>
    public static bool IsActionDrop(IDataObject? data) => TryGetDroppedActions(data, out _);

    /// <summary>从拖放数据里挑出 <c>.ltact</c>；混着别的文件时只取动作包。</summary>
    public static bool TryGetDroppedActions(IDataObject? data, out string[] files)
    {
        files = Array.Empty<string>();
        if (data == null || !data.GetDataPresent(DataFormats.FileDrop)) return false;
        if (data.GetData(DataFormats.FileDrop) is not string[] list) return false;

        files = list
            .Where(p => string.Equals(Path.GetExtension(p), BackupService.ActionExtension,
                StringComparison.OrdinalIgnoreCase))
            .ToArray();
        return files.Length > 0;
    }

    /// <summary>拖进来的是不是动作组包（至少有一个 <c>.ltag</c>）。</summary>
    public static bool IsActionGroupDrop(IDataObject? data) => TryGetDroppedActionGroups(data, out _);

    /// <summary>从拖放数据里挑出 <c>.ltag</c>；混着别的文件时只取动作组包。</summary>
    public static bool TryGetDroppedActionGroups(IDataObject? data, out string[] files)
    {
        files = Array.Empty<string>();
        if (data == null || !data.GetDataPresent(DataFormats.FileDrop)) return false;
        if (data.GetData(DataFormats.FileDrop) is not string[] list) return false;

        files = list
            .Where(p => string.Equals(Path.GetExtension(p), BackupService.ActionGroupExtension,
                StringComparison.OrdinalIgnoreCase))
            .ToArray();
        return files.Length > 0;
    }

    /// <summary>
    /// 在资源管理器里打开动作自己的目录（脚本 / 模板图都在 <c>actions/&lt;id&gt;/files/</c> 下）。
    /// 面板磁贴与设置「场景」页的磁贴右键都调它。
    /// </summary>
    public static void OpenDirectory(string id)
    {
        try
        {
            string dir = Path.Combine(ActionStore.Root(ConfigStore.ConfigPath), id);
            if (!Directory.Exists(dir))
            {
                ToastService.Show("动作目录还不存在（动作刚建、或已经被删掉）", "打开动作目录", 3000,
                    ToastKind.warning);
                return;
            }

            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{dir}\"")
            {
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            ToastService.Show("打开失败：" + ex.Message, "打开动作目录", 4000, ToastKind.error);
        }
    }

    /// <summary>
    /// 子动作 → 新动作：先转成动作草稿，再在动作编辑器里让用户确认名称 / 图标后保存（非模态，保存后回调）。
    /// 变量方向一律归「本地」（子动作的输入 / 输出是它独有的概念，见 <see cref="SubActionTransfer"/>）。
    /// </summary>
    public static void ToAction(Window? owner, SubActionDef def, Action<ActionDto>? onSaved = null)
    {
        var dto = SubActionTransfer.ToAction(def);
        dto.Id = ActionRegistry.NextId();

        // 编辑期图片按子动作自己的 files/ 解析（保存后整体复制进新动作），
        // 否则 files/x.png 在这段时间里既不在新动作目录、也不在共享目录，缩略图会报丢失。
        bool filesCopied = false;
        string? Persist(ActionDto saved)
        {
            saved.Program?.Id = saved.Id;
            bool exists = ActionRegistry.FindById(saved.Id) != null;
            string? error;
            bool ok = exists ? ActionWrites.Update(saved, out error) : ActionWrites.Add(saved, out error);
            if (!ok) return error ?? "动作没能保存";

            if (!filesCopied)
            {
                filesCopied = true;
                string? sourceFiles = SubActionStore.ResourceRootFor(def.Id);
                if (!string.IsNullOrWhiteSpace(sourceFiles) && Directory.Exists(sourceFiles))
                {
                    try
                    {
                        ActionStore.CopyFilesFrom(ConfigStore.ConfigPath, saved.Id, sourceFiles);
                    }
                    catch (Exception ex)
                    {
                        return "动作已经保存，但子动作素材复制失败：" + ex.Message;
                    }
                }
            }

            ConfigStore.NotifyChanged();
            LTools.Features.SuperPanel.Refresh();
            onSaved?.Invoke(saved);
            return null;
        }

        ActionEditor.Open(owner, "子动作另存为动作", dto, saved =>
        {
            if (Persist(saved) is string error) ConfirmDialog.Info(owner, "另存为动作", error);
        }, SubActionStore.ResourceRootFor(def.Id), autoSave: Persist);
    }

    /// <summary>
    /// 动作 → 新子动作：先转成子动作定义（变量归「本地」），再在子动作编辑器里让用户标输入 / 输出。
    /// 动作本体不动，两边之后各走各的。编辑器非模态，保存后回调。
    /// </summary>
    public static void ToSubAction(Window? owner, string id, Action? onSaved = null)
    {
        var action = ActionRegistry.FindById(id);
        if (action == null) return;

        // 全局子动作没有 subActions[]：硬转会把动作内子动作丢掉，先在入口拦住。
        if (action.Program?.SubActions.Count > 0)
        {
            ConfirmDialog.Info(owner, "另存为子动作",
                "这个动作里有动作内子动作，全局子动作不支持再嵌套。" +
                "请先把它们提升为全局子动作（或删除），再另存为全局子动作。");
            return;
        }

        var def = SubActionTransfer.FromAction(action, SubActionStore.NewId());
        // 编辑期间先用来源动作的素材做预览 / 校验；确定后整体复制进新子动作。
        bool created = false;
        string? Persist(SubActionDef saved)
        {
            try
            {
                SubActionStore.Save(saved, createNew: !created, ActionStore.ResourceRootFor(action.Id));
                created = true;
            }
            catch (ActionException ex)
            {
                return ex.Message;
            }

            ConfigStore.NotifyChanged();   // 子动作库已建页时跟着刷新
            onSaved?.Invoke();
            return null;
        }

        ActionEditor.OpenSubAction(owner, "动作另存为子动作", def, saved =>
        {
            if (Persist(saved) is string error) ConfirmDialog.Info(owner, "另存为子动作", error);
        }, ActionStore.ResourceRootFor(action.Id), autoSave: Persist);
    }

    /// <summary>文件名里去掉 Windows 不允许的字符（动作名可能带 <c>/</c>、冒号等）。</summary>
    private static string SafeFileName(string name)
    {
        string cleaned = name.Trim();
        foreach (char c in Path.GetInvalidFileNameChars()) cleaned = cleaned.Replace(c, '_');
        return cleaned.Length == 0 ? "action" : cleaned;
    }

    /// <summary>把动作从分组里移除（不删除动作本体）。</summary>
    public static void RemoveFromGroup(PanelGroupDto group, int index)
    {
        if (index < 0 || index >= group.Actions.Count) return;
        group.Actions.RemoveAt(index);
        PanelLibrary.Save();
    }
}
