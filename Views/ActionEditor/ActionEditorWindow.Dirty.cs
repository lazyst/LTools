using System;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using LTools.Core;
using LTools.Core.Actions;
using LTools.Features;

namespace LTools.Views;

/// <summary>
/// 关闭时的「未保存改动」检查。
/// </summary>
/// <remarks>
/// <para>
/// 打开时记下**模型签名**（名称 / 图标 / 说明 / 变量 / 步骤；动作连动作内子动作一起算），
/// 关闭时（标题栏 ✕ / Esc / 取消）再比一次：不一样就问「保存 / 不保存 / 取消」
/// （<see cref="ConfirmDialog.ConfirmDiscard"/>）。比较模型而不是界面：界面只是模型的一个视图，
/// 换编辑目标、抽屉开关都不该影响「有没有改」。
/// </para>
/// <para>
/// 选「保存」走与「确定」相同的 <see cref="Commit"/>（校验不过就留在编辑器里）。
/// 那次关闭先拦下，再按「确定」的路径重新关：结果写进 <see cref="Result"/> /
/// <see cref="SubResult"/>，非模态调用方在 <c>Closed</c> 回调里照常拿得到（模态调用方拿到
/// <c>ShowDialog() == true</c>）。
/// </para>
/// </remarks>
public partial class ActionEditorWindow
{
    /// <summary>动作（或独立子动作窗口）打开时的模型签名。</summary>
    private string _actionBaseline = "";

    private string _subBaseline = "";

    /// <summary>已经收进 <see cref="Result"/>（点过确定，或关闭时选了保存）：之后关闭不再追问。</summary>
    private bool _saved;

    /// <summary>模态打开（ShowModal）时关闭自动保存后仍要把结果交给调用方，即使已经通过回调落盘。</summary>
    internal bool ReturnResultOnAutoSave { get; set; }

    /// <summary>载入完成后记基线：此刻的样子就是「没改过」。</summary>
    private void CaptureBaseline()
    {
        SyncCurrentTarget();   // 先把界面（名称去空格 / 图标默认值）落进模型，再记签名
        if (_actionProgram != null) _actionBaseline = Signature(_actionProgram);
        else if (_subDef != null) _subBaseline = Signature(_subDef);
    }

    /// <summary>
    /// 有没有改动。右栏抽屉里真的改过表单才算——
    /// 只是双击打开看一眼（表单内容没变）不算，否则关编辑器时会被白问一句。
    /// 打开抽屉后表单里的内容还没进 <see cref="_program"/>，要看表单自己的
    /// <see cref="StepFormView.HasEdits"/>。新增步骤已经落在步骤栏里，它本身就算改动。
    /// </summary>
    private bool IsDirty()
    {
        if (_frame?.Form.HasEdits == true) return true;

        SyncCurrentTarget();   // 变量表 / 名称还在界面上，先同步进模型

        if (_actionProgram != null)
        {
            if (!string.Equals(_actionBaseline, Signature(_actionProgram), StringComparison.Ordinal))
                return true;

            return GlobalSubsChanged();
        }

        return _subDef != null
            && !string.Equals(_subBaseline, Signature(_subDef), StringComparison.Ordinal);
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (_discardOnClose)
        {
            // 取消按钮 = 明确放弃当前编辑并关窗：不触发关闭时自动保存。
            ForgetAutosave();
            DropSessionFilesRoot();
            base.OnClosing(e);
            return;
        }

        if (_autoSaveOnLeave && CanAutoSave && !_saved)
        {
            if (!HasPendingAutoSave())
            {
                ForgetAutosave();
                DropSessionFilesRoot();
                base.OnClosing(e);
                return;
            }

            if (!TryAutoSaveOnLeaveNow("关闭编辑器", atExit: true))
            {
                // 校验失败 / 写盘失败：留在编辑器里，别把改动关掉。
                e.Cancel = true;
                return;
            }

            SyncCurrentTarget();
            bool alreadyPersisted = (_actionProgram == null && _isSubAction && AutoSaveSubActionHandler != null)
                                    || (_actionProgram != null && AutoSaveActionHandler != null);
            if (ReturnResultOnAutoSave || !alreadyPersisted)
            {
                if (_actionProgram == null && _isSubAction && _subDef != null)
                {
                    SubResult = _subDef.Clone();
                }
                else if (_actionProgram != null && _draft != null)
                {
                    Result = new ActionDto
                    {
                        Id = _draft.Id,
                        Name = _actionProgram.Name,
                        Icon = _actionProgram.Icon,
                        SimpleKind = _draft.SimpleKind,
                        Program = _actionProgram.Clone(),
                    };
                }
            }

            _saved = true;
            ForgetAutosave();
            base.OnClosing(e);
            return;
        }

        if (_saved || !IsDirty())
        {
            // 没有未保存的改动（或已经保存过）：自动存盘与正式文件一致，留着只会下次多问一句。
            ForgetAutosave();
            DropSessionFilesRoot();
            base.OnClosing(e);
            return;
        }

        switch (ConfirmDialog.ConfirmDiscard(this, _isSubAction ? "子动作" : "动作",
                    "有还没保存的改动，要保存吗？"))
        {
            case SaveConfirmResult.Save:
                if (!Commit())
                {
                    // 名字 / 变量默认值不合格：留在编辑器里改，别关掉丢改动。
                    e.Cancel = true;
                    return;
                }

                // 这次关闭先拦下，再走「确定」的路径重新关（DialogResult = true）。
                e.Cancel = true;
                Dispatcher.BeginInvoke(new Action(() => CloseWithResult(true)));
                return;

            case SaveConfirmResult.Discard:
                // 明确不保存：这份自动存盘也该作废，否则下次打开还会问一遍。
                ForgetAutosave();
                DropSessionFilesRoot();
                base.OnClosing(e);
                return;

            default:
                e.Cancel = true;
                return;
        }
    }

    /// <summary>
    /// 「不保存」关闭时收掉本次编辑新建的资源根（打开时还不存在）：里面只可能有这次
    /// 框选 / 选图 / 粘贴刚写的图。新建动作取消后也不该留 <c>actions/&lt;id&gt;/</c> 空壳。
    /// </summary>
    private void DropSessionFilesRoot()
    {
        if (_saved || _resourceRootExisted) return;

        string root = _resourceRoot?.Trim() ?? "";
        if (root.Length == 0 || !Directory.Exists(root)) return;

        try
        {
            Directory.Delete(root, recursive: true);

            // 同级目录（动作 / 子动作 / 草稿）空了就一起收掉：子动作、草稿那里还有
            // subaction.json / program.json，自然不空，不会被误删。
            string? parent = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(root));
            if (parent != null && Directory.Exists(parent)
                && Directory.GetFileSystemEntries(parent).Length == 0)
                Directory.Delete(parent);
        }
        catch (Exception ex)
        {
            CrashLog.Write("ActionEditorWindow.DropSessionFilesRoot", ex);
            AppLog.Warn("Action", $"清理本次编辑新建的资源目录失败：{root}：{ex.Message}");
        }
    }
}
