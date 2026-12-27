using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using LTools.Config;
using LTools.Core.Actions;
using LTools.Features;
using LTools.Views;

namespace ParamFormSmoke;

/// <summary>
/// 动作编辑器「切走自动保存」：默认开启、开关持久化、失焦 / 切步骤 / 切走 / 关闭自动落盘、
/// 校验失败不落盘并提示、关闭开关后手动保存与关窗确认仍正常、撤销 / 重做后仍按最新状态保存。
/// </summary>
internal static partial class Program
{
    private const string AutoSaveActionId = "act-autosave-smoke";
    private const string AutoSaveNewActionId = "act-autosave-new";
    private const string AutoSaveInvalidId = "act-autosave-invalid";
    private const string AutoSaveUndoId = "act-autosave-undo";
    private const string AutoSaveEmptyNameId = "act-autosave-emptyname";
    private const string AutoSaveEmptyTargetId = "act-autosave-emptytarget";
    private const string AutoSaveSelectId = "act-autosave-select";

    private static void AutoSaveOnLeaveSection()
    {
        string root = Path.Combine(Path.GetTempPath(), "ltools-selftest",
            "editor-autosave-" + Guid.NewGuid().ToString("N")[..8]);
        string anchor = Path.Combine(root, "LTools.json");
        string previousConfigPath = ConfigStore.ConfigPath;
        var opened = new List<ActionEditorWindow>();
        var touchedIds = new List<string>();

        try
        {
            ConfigStore.UsePathOnly(anchor);

            string? Persist(ActionDto dto)
            {
                if (!touchedIds.Contains(dto.Id)) touchedIds.Add(dto.Id);
                bool exists = ActionRegistry.FindById(dto.Id) != null;
                string? error;
                bool ok = exists ? ActionWrites.Update(dto, out error) : ActionWrites.Add(dto, out error);
                if (!ok) return error ?? "动作没能保存";
                ConfigStore.NotifyChanged();
                return null;
            }

            ActionEditorWindow OpenEditor(ActionDto dto, List<ActionDto> saved)
            {
                var editor = new ActionEditorWindow("自动保存冒烟", dto);
                editor.Width = 1180;
                editor.Height = 720;
                editor.AutoSaveActionHandler = result =>
                {
                    string? error = Persist(result);
                    if (error == null) saved.Add(result.Clone());
                    return error;
                };
                editor.Show();
                editor.UpdateLayout();
                PumpFor(editor, 60);
                opened.Add(editor);
                return editor;
            }

            // ============ ① 默认开启：离开参数表单 / 切换步骤 / 切走窗口 / 关闭编辑器都自动保存 ============
            var program = new ActionProgram { Id = AutoSaveActionId, Name = "自动保存冒烟", Icon = "app" };
            program.Steps.Add(new Step { Unit = "flow.delay", In = { ["ms"] = StepArg.FromNumber(100) } });
            program.Steps.Add(new Step { Unit = "flow.delay", In = { ["ms"] = StepArg.FromNumber(200) } });
            var dto = new ActionDto
            {
                Id = AutoSaveActionId, Name = "自动保存冒烟", Icon = "app", Program = program,
            };

            var savedOn = new List<ActionDto>();
            ActionEditorWindow editorOn = OpenEditor(dto, savedOn);
            var toggle = (CheckBox?)Field(editorOn, "AutoSaveOnLeaveBox");
            var resultText = (TextBlock?)Field(editorOn, "AutoSaveResultText");
            Check(toggle != null && toggle.Content as string == "切走自动保存",
                "编辑器底栏有「切走自动保存」开关");
            Check(toggle?.IsChecked == true && (bool)Field(editorOn, "_autoSaveOnLeave")!,
                "默认开启切走自动保存（缺 ui.json）");

            // ①-1 离开参数表单（失焦到同窗其它控件）自动保存并写盘
            StepFormView? form0 = OpenStepForm(editorOn, 0);
            TextBox? msBox = form0 == null ? null : DelayMsBox(form0);
            Check(form0 != null && msBox != null, "抽屉打开了第 1 步参数表单");
            if (form0 != null && msBox != null)
            {
                msBox.Text = "150";
                editorOn.UpdateLayout();
                LeaveStepForm(editorOn, form0, (TextBox)Field(editorOn, "NameBox")!);
                Check(savedOn.Count == 1, $"离开参数表单自动保存一次（实际 {savedOn.Count}）");
                Check(MsOf(DiskAction(anchor, AutoSaveActionId)?.Program?.Steps.FirstOrDefault()) == "150",
                    "离开参数表单后已落盘（ms=150）");
                Check(Prop(form0, "HasEdits") is false, "宿主机自动保存后表单清掉未保存标记");
                Check(CallResult(editorOn, "IsDirty") is false, "自动保存后动作不再算脏");
                Check(resultText?.Visibility == Visibility.Visible
                      && (resultText.Text ?? "").Contains("已自动保存", StringComparison.Ordinal),
                    $"底栏提示自动保存成功（实际「{resultText?.Text}」）");
            }

            // ①-2 切换步骤：切到第 2 步前把第 1 步的修改自动保存
            StepFormView? form1 = OpenStepForm(editorOn, 1);
            TextBox? msBox1 = form1 == null ? null : DelayMsBox(form1);
            Check(form1 != null && msBox1 != null, "抽屉切到第 2 步参数表单");
            if (form1 != null && msBox1 != null)
            {
                msBox1.Text = "250";
                editorOn.UpdateLayout();
                var rows = RowsOf(editorOn);
                Call(editorOn, "EditSelected", rows[0]);
                editorOn.UpdateLayout();
                PumpFor(editorOn, 60);
                Check(savedOn.Count == 2, $"切换步骤前自动保存（实际 {savedOn.Count}）");
                ActionDto? disk = DiskAction(anchor, AutoSaveActionId);
                Check(disk?.Program?.Steps.Count == 2
                      && MsOf(disk.Program.Steps[0]) == "150"
                      && MsOf(disk.Program.Steps[1]) == "250",
                    $"切换步骤后两处修改都已落盘（实际 {MsOf(disk?.Program?.Steps.ElementAtOrDefault(0))}/{MsOf(disk?.Program?.Steps.ElementAtOrDefault(1))}）");
            }

            // ①-3 开关开启时抽屉「保存」按钮照样能手保存
            if (form1 != null)
            {
                var live = (ActionProgram?)Field(editorOn, "_program");
                StepFormView? formAgain = OpenStepForm(editorOn, 1);
                TextBox? noteBox = formAgain == null ? null : Field(formAgain, "NoteBox") as TextBox;
                if (formAgain != null && noteBox != null)
                {
                    noteBox.Text = "手动保存一步";
                    editorOn.UpdateLayout();
                    int beforeManual = savedOn.Count;
                    Call(formAgain, "Ok_Click", formAgain, new RoutedEventArgs());
                    editorOn.UpdateLayout();
                    Check(Prop(formAgain, "HasEdits") is false, "开关开启时抽屉「保存」仍生效");
                    Check(savedOn.Count == beforeManual, "抽屉「保存」只收进编辑器，不额外触发自动保存");
                    Check(live?.Steps[1].Note == "手动保存一步", "保存的步骤备注写回模型");
                }
            }

            // ①-4 切走窗口（失活）自动保存名称修改
            var nameBoxOn = (TextBox?)Field(editorOn, "NameBox");
            if (nameBoxOn != null)
            {
                nameBoxOn.Text = "切走窗口保存";
                editorOn.UpdateLayout();
                EditorDeactivated(editorOn);
                Check(savedOn.Count == 3, $"切走窗口自动保存（实际 {savedOn.Count}）");
                Check(DiskAction(anchor, AutoSaveActionId)?.Name == "切走窗口保存",
                    "切走后名称已落盘");
            }

            // ①-5 关闭编辑器自动保存说明修改
            var descBox = (TextBox?)Field(editorOn, "DescriptionBox");
            if (descBox != null)
            {
                descBox.Text = "关闭时保存";
                editorOn.UpdateLayout();
                int beforeClose = savedOn.Count;
                editorOn.Close();
                Check(!editorOn.IsVisible, "开启时关闭编辑器直接关窗");
                Check(savedOn.Count == beforeClose + 1, $"关闭编辑器自动保存（实际 {savedOn.Count}）");
                Check(DiskAction(anchor, AutoSaveActionId)?.Program?.Description == "关闭时保存",
                    "关闭后说明已落盘");
            }

            // ============ ② 撤销 / 重做后自动保存写的是最新状态 ============
            var undoProgram = new ActionProgram { Id = AutoSaveUndoId, Name = "撤销重做冒烟", Icon = "app" };
            undoProgram.Steps.Add(new Step { Unit = "flow.delay", In = { ["ms"] = StepArg.FromNumber(100) } });
            var undoDto = new ActionDto
            {
                Id = AutoSaveUndoId, Name = "撤销重做冒烟", Icon = "app", Program = undoProgram,
            };
            var savedUndo = new List<ActionDto>();
            ActionEditorWindow editorUndo = OpenEditor(undoDto, savedUndo);
            StepFormView? undoForm = OpenStepForm(editorUndo, 0);
            TextBox? undoMs = undoForm == null ? null : DelayMsBox(undoForm);
            if (undoForm != null && undoMs != null)
            {
                undoMs.Text = "300";
                editorUndo.UpdateLayout();
                LeaveStepForm(editorUndo, undoForm, (TextBox)Field(editorUndo, "NameBox")!);
                Check(savedUndo.Count == 1 && savedUndo[^1].Program?.Steps[0].In["ms"].Literal.AsText() == "300",
                    "改参数后自动保存 300");
                Call(editorUndo, "Undo");
                editorUndo.UpdateLayout();
                var liveUndo = (ActionProgram?)Field(editorUndo, "_program");
                Check(MsOf(liveUndo?.Steps[0]) == "100", "撤销后模型回到 100");
                EditorDeactivated(editorUndo);
                Check(savedUndo.Count == 2 && savedUndo[^1].Program?.Steps[0].In["ms"].Literal.AsText() == "100",
                    "撤销后切走自动保存最新状态 100");
                Call(editorUndo, "Redo");
                editorUndo.UpdateLayout();
                Check(MsOf(((ActionProgram?)Field(editorUndo, "_program"))?.Steps[0]) == "300", "重做后模型回到 300");
                editorUndo.Close();
                Check(savedUndo.Count == 3 && savedUndo[^1].Program?.Steps[0].In["ms"].Literal.AsText() == "300",
                    "重做后关闭自动保存最新状态 300");
                Check(MsOf(DiskAction(anchor, AutoSaveUndoId)?.Program?.Steps[0]) == "300",
                    "撤销 / 重做后的最终状态已落盘");
            }

            // ============ ③ 校验失败不落盘、给出提示、留在编辑器 ============
            var validProgram = new ActionProgram { Id = AutoSaveNewActionId, Name = "有效名称", Icon = "app" };
            validProgram.Steps.Add(new Step { Unit = "flow.delay", In = { ["ms"] = StepArg.FromNumber(100) } });
            var validDto = new ActionDto
            {
                Id = AutoSaveNewActionId, Name = "有效名称", Icon = "app", Program = validProgram,
            };
            var savedValid = new List<ActionDto>();
            ActionEditorWindow editorValid = OpenEditor(validDto, savedValid);
            var validNameBox = (TextBox?)Field(editorValid, "NameBox");
            var validErrorText = (TextBlock?)Field(editorValid, "NameErrorText");
            var validResultText = (TextBlock?)Field(editorValid, "AutoSaveResultText");
            if (validNameBox != null && validErrorText != null && validResultText != null)
            {
                validNameBox.Text = "";
                editorValid.UpdateLayout();
                editorValid.Close();
                Check(editorValid.IsVisible, "校验失败（名称为空）时关闭被拦下、窗口仍在");
                Check(savedValid.Count == 0, "校验失败不写盘（没有调用保存回调）");
                Check(validErrorText.Visibility == Visibility.Visible, "名称错误态显示");
                Check(validResultText.Visibility == Visibility.Visible
                      && (validResultText.Text ?? "").Contains("自动保存失败", StringComparison.Ordinal),
                    $"底栏提示自动保存失败（实际「{validResultText.Text}」）");
                Check(!File.Exists(Path.Combine(root, "actions", AutoSaveNewActionId, "action.json")),
                    "校验失败时新动作文件不存在");

                validNameBox.Text = "修好名字";
                editorValid.UpdateLayout();
                editorValid.Close();
                Check(!editorValid.IsVisible, "修正名称后关闭成功");
                Check(savedValid.Count == 1 && DiskAction(anchor, AutoSaveNewActionId)?.Name == "修好名字",
                    "修正后自动保存并落盘");
            }

            // 参数格式错误：不写盘、停在表单上提示；改对后才保存
            var invalidProgram = new ActionProgram { Id = AutoSaveInvalidId, Name = "参数校验冒烟", Icon = "app" };
            invalidProgram.Steps.Add(new Step { Unit = "flow.delay", In = { ["ms"] = StepArg.FromNumber(100) } });
            var invalidDto = new ActionDto
            {
                Id = AutoSaveInvalidId, Name = "参数校验冒烟", Icon = "app", Program = invalidProgram,
            };
            var savedInvalid = new List<ActionDto>();
            ActionEditorWindow editorInvalid = OpenEditor(invalidDto, savedInvalid);
            StepFormView? invalidForm = OpenStepForm(editorInvalid, 0);
            TextBox? invalidDelay = invalidForm == null ? null : Field(invalidForm, "DelayBox") as TextBox;
            TextBox? invalidMs = invalidForm == null ? null : DelayMsBox(invalidForm);
            if (invalidForm != null && invalidDelay != null && invalidMs != null)
            {
                invalidMs.Text = "700";
                invalidDelay.Text = "不是数字";
                editorInvalid.UpdateLayout();
                LeaveStepForm(editorInvalid, invalidForm, (TextBox)Field(editorInvalid, "NameBox")!);
                Check(savedInvalid.Count == 0, "参数格式错误时自动保存不写盘");
                var invalidStatus = (TextBlock?)Field(editorInvalid, "AutoSaveResultText");
                Check(invalidStatus?.Visibility == Visibility.Visible
                      && (invalidStatus.Text ?? "").Contains("自动保存失败", StringComparison.Ordinal),
                    $"参数格式错误显示失败提示（实际「{invalidStatus?.Text}」）");
                Check(Prop(invalidForm, "HasEdits") is true
                      && MsOf(DiskAction(anchor, AutoSaveInvalidId)?.Program?.Steps[0]) != "700",
                    "格式错误时停在表单、磁盘仍是旧值");
                editorInvalid.Close();
                Check(editorInvalid.IsVisible, "参数格式错误时关闭被拦下、不丢改动");

                invalidDelay.Text = "120";
                editorInvalid.UpdateLayout();
                LeaveStepForm(editorInvalid, invalidForm, (TextBox)Field(editorInvalid, "NameBox")!);
                Check(savedInvalid.Count == 1 && MsOf(DiskAction(anchor, AutoSaveInvalidId)?.Program?.Steps[0]) == "700",
                    "改对参数后自动保存 700");
                editorInvalid.Close();
                Check(!editorInvalid.IsVisible, "修正后正常关闭");
            }

            // ============ ④ 关闭开关：写进 ui.json、重启保留，切走不自动保存 ============
            ActionEditorWindow editorToggle = OpenEditor(new ActionDto
            {
                Id = AutoSaveActionId,
                Name = "切走窗口保存",
                Icon = "app",
                Program = DiskAction(anchor, AutoSaveActionId)!.Program!.Clone(),
            }, new List<ActionDto>());
            var toggleBox = (CheckBox?)Field(editorToggle, "AutoSaveOnLeaveBox");
            toggleBox!.IsChecked = false;
            PumpFor(editorToggle, 40);
            Check(UiStore.Read(anchor).EditorAutoSaveOnLeave == false,
                "取消勾选写入 ui.json（EditorAutoSaveOnLeave=false）");
            Check(File.Exists(Path.Combine(root, "configs", "ui.json"))
                  && File.ReadAllText(Path.Combine(root, "configs", "ui.json"))
                      .Contains("\"EditorAutoSaveOnLeave\": false", StringComparison.Ordinal),
                "ui.json 落盘保存关闭状态");
            editorToggle.Close();

            var savedOff = new List<ActionDto>();
            ActionEditorWindow editorOff = OpenEditor(new ActionDto
            {
                Id = AutoSaveActionId,
                Name = "切走窗口保存",
                Icon = "app",
                Program = DiskAction(anchor, AutoSaveActionId)!.Program!.Clone(),
            }, savedOff);
            var toggleOff = (CheckBox?)Field(editorOff, "AutoSaveOnLeaveBox");
            Check(toggleOff?.IsChecked == false && (bool)Field(editorOff, "_autoSaveOnLeave")! == false,
                "重新打开编辑器仍保持关闭（重启保留）");

            // ④-1 关闭开关：失焦 / 切走都不自动保存；手动「保存」+「确定」仍正常写盘
            StepFormView? offForm = OpenStepForm(editorOff, 0);
            TextBox? offMs = offForm == null ? null : DelayMsBox(offForm);
            if (offForm != null && offMs != null)
            {
                offMs.Text = "450";
                editorOff.UpdateLayout();
                LeaveStepForm(editorOff, offForm, (TextBox)Field(editorOff, "NameBox")!);
                EditorDeactivated(editorOff);
                Check(savedOff.Count == 0, "开关关闭时失焦 / 切走不自动保存");
                Check(Prop(offForm, "HasEdits") is true, "开关关闭时表单保留未保存改动");
                Check(CallResult(editorOff, "IsDirty") is true, "开关关闭时关窗仍会提示未保存");

                // 抽屉手动「保存」：写进编辑器模型
                Call(offForm, "Ok_Click", offForm, new RoutedEventArgs());
                editorOff.UpdateLayout();
                var liveOff = (ActionProgram?)Field(editorOff, "_program");
                Check(Prop(offForm, "HasEdits") is false && MsOf(liveOff?.Steps[0]) == "450",
                    "开关关闭时抽屉「保存」仍把参数写回模型");
                Check(savedOff.Count == 0, "抽屉「保存」不等于落盘（仍由窗口「确定」落盘）");

                // 窗口「确定」：产生 Result，由调用方回调落盘
                ActionDto? resultOff = null;
                editorOff.Closed += (_, _) => resultOff = editorOff.Result;
                Call(editorOff, "Ok_Click", editorOff, new RoutedEventArgs());
                PumpFor(editorOff, 40);
                Check(!editorOff.IsVisible && resultOff != null, "开关关闭时窗口「确定」正常保存并关窗");
                if (resultOff != null) Persist(resultOff);
                Check(MsOf(DiskAction(anchor, AutoSaveActionId)?.Program?.Steps[0]) == "450",
                    "手动保存结果已落盘（ms=450）");
            }

            // ④-2 关闭开关：带未保存改动点关闭 → 三选确认；取消不丢改动，不保存则关闭且不写盘
            ActionEditorWindow editorOff2 = OpenEditor(new ActionDto
            {
                Id = AutoSaveActionId,
                Name = "切走窗口保存",
                Icon = "app",
                Program = DiskAction(anchor, AutoSaveActionId)!.Program!.Clone(),
            }, new List<ActionDto>());
            var offName = (TextBox?)Field(editorOff2, "NameBox");
            Check(offName != null, "关闭确认冒烟：名称框在");
            if (offName != null)
            {
                offName.Text = "不保存的名字";
                editorOff2.UpdateLayout();
                bool prompted = DriveModalDialog(() => editorOff2.Close(), dialog =>
                {
                    Check(dialog.Title == "动作", $"关闭确认框标题为「动作」（实际「{dialog.Title}」）");
                    Call(dialog, "Cancel_Click", dialog, new RoutedEventArgs());
                });
                Check(prompted, "关闭开关 + 有未保存改动：点关闭弹出保存确认");
                Check(editorOff2.IsVisible && offName.Text == "不保存的名字",
                    "在确认框选「取消」：窗口留着、未保存输入不丢");
                Check(DiskAction(anchor, AutoSaveActionId)?.Name == "切走窗口保存",
                    "取消关闭不改磁盘");

                bool discarded = DriveModalDialog(() => editorOff2.Close(), dialog =>
                    Call(dialog, "Discard_Click", dialog, new RoutedEventArgs()));
                Check(discarded && !editorOff2.IsVisible, "在确认框选「不保存」：窗口关闭");
                Check(DiskAction(anchor, AutoSaveActionId)?.Name == "切走窗口保存",
                    "选「不保存」不改磁盘");
            }

            // ④-3 重新开启开关：持久化为 true，重启保留
            ActionEditorWindow editorOnAgain = OpenEditor(new ActionDto
            {
                Id = AutoSaveActionId,
                Name = "切走窗口保存",
                Icon = "app",
                Program = DiskAction(anchor, AutoSaveActionId)!.Program!.Clone(),
            }, new List<ActionDto>());
            var toggleAgain = (CheckBox?)Field(editorOnAgain, "AutoSaveOnLeaveBox");
            Check(toggleAgain?.IsChecked == false, "关闭状态仍保留到新开的编辑器");
            toggleAgain!.IsChecked = true;
            PumpFor(editorOnAgain, 40);
            Check(UiStore.Read(anchor).EditorAutoSaveOnLeave == true
                  && File.ReadAllText(Path.Combine(root, "configs", "ui.json"))
                      .Contains("\"EditorAutoSaveOnLeave\": true", StringComparison.Ordinal),
                "重新勾选写入 ui.json（EditorAutoSaveOnLeave=true）");
            editorOnAgain.Close();

            ActionEditorWindow editorRestart = OpenEditor(new ActionDto
            {
                Id = AutoSaveActionId,
                Name = "切走窗口保存",
                Icon = "app",
                Program = DiskAction(anchor, AutoSaveActionId)!.Program!.Clone(),
            }, new List<ActionDto>());
            var toggleRestart = (CheckBox?)Field(editorRestart, "AutoSaveOnLeaveBox");
            Check(toggleRestart?.IsChecked == true && (bool)Field(editorRestart, "_autoSaveOnLeave")!,
                "重新开启后重开编辑器恢复开启（重启保留）");
            editorRestart.Close();

            // ============ ⑤ 空名称：编辑动作内部不拦，退出编辑器仍校验名称 ============
            var emptyProgram = new ActionProgram { Id = AutoSaveEmptyNameId, Name = "", Icon = "app" };
            var emptyDto = new ActionDto
            {
                Id = AutoSaveEmptyNameId, Name = "", Icon = "app", Program = emptyProgram,
            };
            var savedEmpty = new List<ActionDto>();
            ActionEditorWindow editorEmpty = OpenEditor(emptyDto, savedEmpty);
            var emptyNameBox = (TextBox?)Field(editorEmpty, "NameBox");
            var emptyNameError = (TextBlock?)Field(editorEmpty, "NameErrorText");
            var emptyStatus = (TextBlock?)Field(editorEmpty, "AutoSaveResultText");
            Check(emptyNameBox?.Text == "", "空名称冒烟：新建动作名称为空");

            Call(editorEmpty, "AddStep", "flow.delay");
            editorEmpty.UpdateLayout();
            PumpFor(editorEmpty, 190);
            var liveEmpty = (ActionProgram?)Field(editorEmpty, "_program");
            var emptyForm = (Field(editorEmpty, "DrawerHost") as ContentControl)?.Content as StepFormView;
            Check(liveEmpty?.Steps.Count == 1, "空名称新建动作可以添加步骤");
            Check(emptyForm != null && Field(editorEmpty, "_frame") != null,
                "空名称新建动作添加步骤后直接进入参数表单（不被名称校验拦住）");
            Check(emptyNameError?.Visibility != Visibility.Visible, "空名称内部编辑不弹名称错误");
            Check(emptyStatus?.Visibility != Visibility.Visible
                  || !(emptyStatus.Text ?? "").Contains("失败", StringComparison.Ordinal),
                "空名称内部编辑不挂自动保存失败提示");
            Check(savedEmpty.Count == 0
                  && !File.Exists(Path.Combine(root, "actions", AutoSaveEmptyNameId, "action.json")),
                "空名称内部自动保存不写非法动作文件");

            TextBox? emptyMs = emptyForm == null ? null : DelayMsBox(emptyForm);
            if (emptyForm != null && emptyMs != null)
            {
                emptyMs.Text = "120";
                editorEmpty.UpdateLayout();
                LeaveStepForm(editorEmpty, emptyForm, (TextBox)Field(editorEmpty, "NameBox")!);
            }
            Check(savedEmpty.Count == 0, "空名称失焦自动保存延后落盘、不调用写入回调");
            Check(MsOf(liveEmpty?.Steps.FirstOrDefault()) == "120",
                "空名称失焦仍把表单改动收进编辑器模型");
            Check(emptyNameError?.Visibility != Visibility.Visible, "空名称失焦不弹名称错误");

            Call(editorEmpty, "AddStep", "flow.delay");
            editorEmpty.UpdateLayout();
            PumpFor(editorEmpty, 190);
            Check(liveEmpty?.Steps.Count == 2, "空名称可以继续添加第 2 步");
            Check(ReferenceEquals(Prop(Field(editorEmpty, "_frame")!, "Original"), liveEmpty?.Steps[1]),
                "空名称添加第 2 步后抽屉切到新步骤参数");
            Check(emptyNameError?.Visibility != Visibility.Visible
                  && savedEmpty.Count == 0,
                "空名称切换步骤 / 进入参数仍不拦、不写非法数据");

            var emptyRow0 = RowsOf(editorEmpty).FirstOrDefault(r =>
                ReferenceEquals(r.Step, liveEmpty?.Steps[0]));
            if (emptyRow0 != null)
            {
                Call(editorEmpty, "EditSelected", emptyRow0);
                editorEmpty.UpdateLayout();
                PumpFor(editorEmpty, 60);
            }
            Check(ReferenceEquals(Prop(Field(editorEmpty, "_frame")!, "Original"), liveEmpty?.Steps[0])
                  && (Field(editorEmpty, "DrawerHost") as ContentControl)?.Content is StepFormView,
                "空名称切回编辑第 1 步参数不被拦住");
            Check(savedEmpty.Count == 0 && emptyNameError?.Visibility != Visibility.Visible,
                "空名称切步骤仍是延后落盘、不报名称错");

            editorEmpty.Close();
            Check(editorEmpty.IsVisible, "空名称退出动作编辑器仍被拦下");
            PumpFor(editorEmpty, 40);
            Check(savedEmpty.Count == 0, "空名称退出失败不写盘");
            Check(emptyNameError?.Visibility == Visibility.Visible
                  && emptyNameError.Text == "给动作起一个名字。",
                $"空名称退出时显示既有名称错误（实际「{emptyNameError?.Text}」）");
            Check(emptyStatus?.Visibility == Visibility.Visible
                  && (emptyStatus.Text ?? "").Contains("自动保存失败", StringComparison.Ordinal),
                $"空名称退出时底栏提示自动保存失败（实际「{emptyStatus?.Text}」）");
            if (emptyNameBox != null)
            {
                Check(emptyNameBox.IsKeyboardFocused, "空名称退出拦截后定位到名称框");
                emptyNameBox.Text = "空名称补全";
                editorEmpty.UpdateLayout();
                PumpFor(editorEmpty, 40);
                editorEmpty.Close();
                Check(!editorEmpty.IsVisible, "补上名称后退出成功");
                ActionDto? diskEmpty = DiskAction(anchor, AutoSaveEmptyNameId);
                Check(savedEmpty.Count == 1 && diskEmpty?.Name == "空名称补全"
                      && diskEmpty.Program?.Steps.Count == 2
                      && MsOf(diskEmpty.Program?.Steps[0]) == "120",
                    "补名称后退出自动保存完整动作（两步与参数都在）");
            }

            // 空名称切换编辑目标（动作 → 动作内子动作 → 动作）同样不被拦住
            var emptyTargetProgram = new ActionProgram { Id = AutoSaveEmptyTargetId, Name = "", Icon = "app" };
            emptyTargetProgram.Steps.Add(new Step { Unit = "flow.delay", In = { ["ms"] = StepArg.FromNumber(100) } });
            var emptyLocalSub = new SubActionDef { Id = "sub-empty-target", Name = "空名称子动作" };
            emptyLocalSub.Steps.Add(new Step { Unit = "flow.delay", In = { ["ms"] = StepArg.FromNumber(300) } });
            emptyTargetProgram.SubActions.Add(emptyLocalSub);
            var emptyTargetDto = new ActionDto
            {
                Id = AutoSaveEmptyTargetId, Name = "", Icon = "app", Program = emptyTargetProgram,
            };
            var savedEmptyTarget = new List<ActionDto>();
            ActionEditorWindow editorEmptyTarget = OpenEditor(emptyTargetDto, savedEmptyTarget);
            StepFormView? emptyTargetForm = OpenStepForm(editorEmptyTarget, 0);
            TextBox? emptyTargetMs = emptyTargetForm == null ? null : DelayMsBox(emptyTargetForm);
            if (emptyTargetForm != null && emptyTargetMs != null)
            {
                emptyTargetMs.Text = "110";
                editorEmptyTarget.UpdateLayout();
                LeaveStepForm(editorEmptyTarget, emptyTargetForm,
                    (TextBox)Field(editorEmptyTarget, "NameBox")!);
            }
            var emptyNav = (ListBox?)Field(editorEmptyTarget, "TargetNav");
            var emptySubs = (ListBox?)Field(editorEmptyTarget, "SubActionList");
            if (emptyNav != null && emptySubs != null)
            {
                emptyNav.SelectedIndex = 1;
                editorEmptyTarget.UpdateLayout();
                PumpFor(editorEmptyTarget, 60);
                emptySubs.SelectedIndex = 0;
                editorEmptyTarget.UpdateLayout();
                PumpFor(editorEmptyTarget, 140);
                Check(emptyNav.SelectedIndex == 1 && emptySubs.SelectedIndex == 0,
                    "空名称切换编辑目标后导航 / 子动作选中保持");
                Check(Field(editorEmptyTarget, "_subDef") is SubActionDef activeEmptySub
                      && activeEmptySub.Id == emptyLocalSub.Id
                      && (TextBox?)Field(editorEmptyTarget, "NameBox") is { Text: "空名称子动作" },
                    "空名称仍能切到动作内子动作并显示子动作名称");
                Check(Field(editorEmptyTarget, "_target")?.ToString() == "LocalSub",
                    "空名称切换编辑目标未被自动保存拦住");
                Check(savedEmptyTarget.Count == 0
                      && (TextBlock?)Field(editorEmptyTarget, "NameErrorText") is { Visibility: not Visibility.Visible },
                    "空名称切目标延后落盘、不弹名称错误");

                emptyNav.SelectedIndex = 0;
                editorEmptyTarget.UpdateLayout();
                PumpFor(editorEmptyTarget, 120);
                Check(emptyNav.SelectedIndex == 0
                      && (TextBox?)Field(editorEmptyTarget, "NameBox") is { Text: "" }
                      && MsOf(((ActionProgram?)Field(editorEmptyTarget, "_program"))?.Steps[0]) == "110",
                    "空名称切回动作目标正常、步参数保留");
            }
            editorEmptyTarget.Close();
            Check(editorEmptyTarget.IsVisible, "空名称目标切换后退出动作编辑器仍被拦下");
            var emptyTargetNameBox = (TextBox?)Field(editorEmptyTarget, "NameBox");
            if (emptyTargetNameBox != null)
            {
                emptyTargetNameBox.Text = "目标切换补全";
                editorEmptyTarget.UpdateLayout();
                PumpFor(editorEmptyTarget, 40);
                editorEmptyTarget.Close();
                ActionDto? diskTarget = DiskAction(anchor, AutoSaveEmptyTargetId);
                Check(!editorEmptyTarget.IsVisible && savedEmptyTarget.Count == 1
                      && diskTarget?.Name == "目标切换补全"
                      && MsOf(diskTarget.Program?.Steps[0]) == "110"
                      && diskTarget.Program?.SubActions.Any(s => s.Id == "sub-empty-target") == true,
                    "补名称后目标切换后的动作与子动作一起保存");
            }

            // ============ ⑥ 自动保存不跳回旧步骤 / 不抢选中与焦点 ============
            var selectProgram = new ActionProgram { Id = AutoSaveSelectId, Name = "选中保持冒烟", Icon = "app" };
            selectProgram.Steps.Add(new Step { Unit = "flow.delay", In = { ["ms"] = StepArg.FromNumber(100) } });
            selectProgram.Steps.Add(new Step { Unit = "flow.delay", In = { ["ms"] = StepArg.FromNumber(200) } });
            selectProgram.Steps.Add(new Step { Unit = "flow.delay", In = { ["ms"] = StepArg.FromNumber(300) } });
            var selectSub = new SubActionDef { Id = "sub-select", Name = "选中子动作" };
            selectSub.Steps.Add(new Step { Unit = "flow.delay", In = { ["ms"] = StepArg.FromNumber(400) } });
            selectProgram.SubActions.Add(selectSub);
            var selectDto = new ActionDto
            {
                Id = AutoSaveSelectId, Name = "选中保持冒烟", Icon = "app", Program = selectProgram,
            };
            var savedSelect = new List<ActionDto>();
            ActionEditorWindow editorSelect = OpenEditor(selectDto, savedSelect);
            var selectLive = (ActionProgram?)Field(editorSelect, "_program");
            var selectList = (ListBox?)Field(editorSelect, "StepList");
            StepFormView? selectForm = OpenStepForm(editorSelect, 0);
            TextBox? selectMs = selectForm == null ? null : DelayMsBox(selectForm);
            Check(selectLive != null && selectList != null && selectForm != null && selectMs != null,
                "选中回归：三步动作与第 1 步表单就绪");
            if (selectLive != null && selectList != null && selectForm != null && selectMs != null)
            {
                // ⑥-1 修改参数后单击另一个步骤：自动保存完成，用户点的新步骤保持选中
                selectMs.Text = "150";
                editorSelect.UpdateLayout();
                StepRow? row1 = SelectStep(editorSelect, selectLive.Steps[1]);
                LeaveStepForm(editorSelect, selectForm, selectList);
                Check(savedSelect.Count == 1, $"失焦自动保存一次（实际 {savedSelect.Count}）");
                StepRow? selectedAfterLeave = SelectedStep(editorSelect);
                Check(selectedAfterLeave != null
                      && ReferenceEquals(selectedAfterLeave.Step, selectLive.Steps[1]),
                    "修改参数后单击其他步骤：自动保存不把选中项跳回原步骤");
                Check(MsOf(savedSelect.LastOrDefault()?.Program?.Steps[0]) == "150",
                    "单击其他步骤后原步骤参数已自动落盘");

                // ⑥-2 修改参数后切换到另一条步骤编辑：抽屉打开新步骤、选中留在新步骤
                selectMs.Text = "160";
                editorSelect.UpdateLayout();
                StepRow? row1Again = SelectStep(editorSelect, selectLive.Steps[1]);
                if (row1Again != null)
                {
                    Call(editorSelect, "EditSelected", row1Again);
                    editorSelect.UpdateLayout();
                    PumpFor(editorSelect, 60);
                }
                Check(savedSelect.Count == 2
                      && ReferenceEquals(Prop(Field(editorSelect, "_frame")!, "Original"), selectLive.Steps[1]),
                    "切到另一条步骤编辑：旧步骤自动保存并打开新步骤表单");
                StepRow? selectedAfterSwitch = SelectedStep(editorSelect);
                Check(selectedAfterSwitch != null
                      && ReferenceEquals(selectedAfterSwitch.Step, selectLive.Steps[1]),
                    "切到另一条步骤编辑后新步骤保持选中（不回跳）");

                // ⑥-3 真实焦点离开表单到另一条步骤：保存后选中与键盘焦点都留在用户点的新步骤
                StepFormView? selectForm1 = (Field(editorSelect, "DrawerHost") as ContentControl)?.Content as StepFormView;
                TextBox? ms1 = selectForm1 == null ? null : DelayMsBox(selectForm1);
                if (selectForm1 != null && ms1 != null)
                {
                    editorSelect.Activate();
                    PumpFor(editorSelect, 50);
                    ms1.Focus();
                    PumpFor(editorSelect, 30);
                    bool couldFocus = ms1.IsKeyboardFocused;
                    ms1.Text = "250";
                    editorSelect.UpdateLayout();
                    StepRow? row2 = SelectStep(editorSelect, selectLive.Steps[2]);
                    if (row2 != null)
                    {
                        UIElement focusTarget = selectList.ItemContainerGenerator.ContainerFromItem(row2) is ListBoxItem item
                                                && item.Focusable
                            ? item : selectList;
                        bool moved = focusTarget.Focus();
                        PumpFor(editorSelect, 130);
                        Check(savedSelect.Count == 3, $"真实失焦触发自动保存（实际 {savedSelect.Count}）");
                        StepRow? selectedAfterBlur = SelectedStep(editorSelect);
                        Check(selectedAfterBlur != null
                              && ReferenceEquals(selectedAfterBlur.Step, selectLive.Steps[2]),
                            "失焦自动保存不把选中项跳回原步骤");
                        if (couldFocus && moved)
                            Check(focusTarget.IsKeyboardFocused, "失焦自动保存不抢回键盘焦点");
                        Check(MsOf(savedSelect.LastOrDefault()?.Program?.Steps[1]) == "250",
                            "失焦自动保存写入被编辑步骤参数");
                    }
                }

                // ⑥-4 修改参数后切换编辑目标（动作 → 动作内子动作 → 动作）：选中与目标跟手
                if (ms1 != null)
                {
                    ms1.Text = "260";
                    editorSelect.UpdateLayout();
                }
                var selectNav = (ListBox?)Field(editorSelect, "TargetNav");
                var selectSubs = (ListBox?)Field(editorSelect, "SubActionList");
                if (selectNav != null && selectSubs != null)
                {
                    selectNav.SelectedIndex = 1;
                    editorSelect.UpdateLayout();
                    PumpFor(editorSelect, 60);
                    selectSubs.SelectedIndex = 0;
                    editorSelect.UpdateLayout();
                    PumpFor(editorSelect, 150);
                    Check(selectNav.SelectedIndex == 1 && selectSubs.SelectedIndex == 0
                          && Field(editorSelect, "_subDef") is SubActionDef activeSelectSub
                          && activeSelectSub.Id == selectSub.Id,
                        "切到动作内子动作：左栏选中与编辑目标跟手");
                    Check(savedSelect.Count == 4
                          && MsOf(DiskAction(anchor, AutoSaveSelectId)?.Program?.Steps[1]) == "260",
                        "切换编辑目标前自动保存旧目标参数且不高亮跳回");
                    Check((TextBox?)Field(editorSelect, "NameBox") is { Text: "选中子动作" },
                        "切目标后名称框显示子动作名");

                    StepFormView? subForm = OpenStepForm(editorSelect, 0);
                    TextBox? subMs = subForm == null ? null : DelayMsBox(subForm);
                    if (subForm != null && subMs != null)
                    {
                        subMs.Text = "450";
                        editorSelect.UpdateLayout();
                        LeaveStepForm(editorSelect, subForm, (TextBox)Field(editorSelect, "NameBox")!);
                        Check(savedSelect.Count == 5
                              && selectNav.SelectedIndex == 1 && selectSubs.SelectedIndex == 0,
                            "子动作失焦自动保存后编辑目标与左栏选中不跳回");
                    }

                    selectNav.SelectedIndex = 0;
                    editorSelect.UpdateLayout();
                    PumpFor(editorSelect, 120);
                    Check(selectNav.SelectedIndex == 0
                          && (TextBox?)Field(editorSelect, "NameBox") is { Text: "选中保持冒烟" },
                        "切回动作：左栏选中与目标跟手");
                    Check(savedSelect.Count == 5
                          && MsOf(DiskAction(anchor, AutoSaveSelectId)?.Program?.SubActions
                              .FirstOrDefault(s => s.Id == "sub-select")?.Steps.FirstOrDefault()) == "450",
                        "子动作改动已保存且切回不再重复保存");
                }

                // ⑥-5 关闭开关：单击其他步骤 / 失焦不触发自动保存，选中保持用户点击
                var selectToggle = (CheckBox?)Field(editorSelect, "AutoSaveOnLeaveBox");
                if (selectToggle != null)
                {
                    selectToggle.IsChecked = false;
                    PumpFor(editorSelect, 40);
                }
                StepFormView? offSelectForm = OpenStepForm(editorSelect, 0);
                TextBox? offSelectMs = offSelectForm == null ? null : DelayMsBox(offSelectForm);
                if (offSelectForm != null && offSelectMs != null)
                {
                    offSelectMs.Text = "777";
                    editorSelect.UpdateLayout();
                    int beforeOff = savedSelect.Count;
                    StepRow? row2 = SelectStep(editorSelect, selectLive.Steps[2]);
                    LeaveStepForm(editorSelect, offSelectForm, selectList);
                    Check(savedSelect.Count == beforeOff, "开关关闭时失焦不自动保存");
                    StepRow? selectedOff = SelectedStep(editorSelect);
                    Check(selectedOff != null && ReferenceEquals(selectedOff.Step, selectLive.Steps[2]),
                        "开关关闭时单击其他步骤保持新步骤选中");
                }
            }
            editorSelect.GetType().GetField("_saved", Any)?.SetValue(editorSelect, true);
            editorSelect.Close();
        }
        finally
        {
            foreach (ActionEditorWindow editor in opened)
            {
                try
                {
                    if (editor.IsVisible)
                    {
                        editor.GetType().GetField("_saved", Any)?.SetValue(editor, true);
                        editor.Close();
                    }
                }
                catch { /* 关窗清理 */ }
            }
            foreach (string id in touchedIds)
            {
                try { ActionRegistry.Remove(id); } catch { /* 清理注册表 */ }
            }
            ConfigStore.UsePathOnly(previousConfigPath);
            try { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); }
            catch { /* 临时目录清理失败不影响断言 */ }
        }
    }

    private static ActionDto? DiskAction(string anchor, string id) =>
        AppConfig.Load(anchor).Actions?.FirstOrDefault(a => a.Id == id);

    private static StepFormView? OpenStepForm(ActionEditorWindow editor, int index)
    {
        var live = (ActionProgram?)Field(editor, "_program");
        if (live == null || index < 0 || index >= live.Steps.Count) return null;
        Call(editor, "OpenRootEdit", live.Steps[index], live.Steps, index, false);
        editor.UpdateLayout();
        PumpFor(editor, 30);
        return (Field(editor, "DrawerHost") as ContentControl)?.Content as StepFormView;
    }

    private static TextBox? DelayMsBox(StepFormView form)
    {
        ValueField? field = FindAll<ValueField>(form).FirstOrDefault(f => f.Spec?.Key == "ms");
        return field == null ? null : Field(field, "Box") as TextBox;
    }

    private static string MsOf(Step? step)
    {
        if (step == null) return "";
        return step.In.TryGetValue("ms", out StepArg? arg) ? arg.Literal.AsText() : "";
    }

    private static StepRow? SelectStep(ActionEditorWindow editor, Step step)
    {
        var list = (ListBox?)Field(editor, "StepList");
        StepRow? row = RowsOf(editor).FirstOrDefault(r => ReferenceEquals(r.Step, step));
        if (list == null || row == null) return null;
        list.SelectedItems.Clear();
        list.SelectedItems.Add(row);
        editor.UpdateLayout();
        return row;
    }

    private static StepRow? SelectedStep(ActionEditorWindow editor) =>
        (Field(editor, "StepList") as ListBox)?.SelectedItem as StepRow;

    /// <summary>模拟焦点离开参数表单、落到同一扇编辑器的其它控件（路由 LostKeyboardFocus）。</summary>
    private static void LeaveStepForm(ActionEditorWindow editor, StepFormView form, FrameworkElement destination)
    {
        var args = new KeyboardFocusChangedEventArgs(Keyboard.PrimaryDevice, Environment.TickCount, form, destination)
        {
            RoutedEvent = FrameworkElement.LostKeyboardFocusEvent,
        };
        form.RaiseEvent(args);
        PumpFor(editor, 90);
    }

    private static void EditorDeactivated(ActionEditorWindow editor)
    {
        Call(editor, "OnAutoSaveWindowDeactivated");
        PumpFor(editor, 90);
    }

    /// <summary>执行一个会弹模态确认框的动作，用 DispatcherTimer 在嵌套消息循环里驱动它。</summary>
    private static bool DriveModalDialog(Action closeAction, Action<Window> drive, int timeoutMs = 5000)
    {
        bool drove = false;
        var watch = Stopwatch.StartNew();
        var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(40), DispatcherPriority.Background,
            (_, _) => { }, Dispatcher.CurrentDispatcher);
        timer.Tick += (_, _) =>
        {
            if (drove || watch.ElapsedMilliseconds > timeoutMs) return;
            Window? dialog = Application.Current.Windows.OfType<Window>()
                .FirstOrDefault(w => w.GetType() == typeof(ConfirmDialog) && w.IsVisible);
            if (dialog == null) return;
            drove = true;
            try { drive(dialog); }
            catch
            {
                try { dialog.Close(); } catch { /* 别把冒烟拖死 */ }
            }
        };
        timer.Start();
        try { closeAction(); }
        finally { timer.Stop(); }
        Window? visible = Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.IsVisible);
        if (visible != null) PumpFor(visible, 40);
        return drove;
    }
}
