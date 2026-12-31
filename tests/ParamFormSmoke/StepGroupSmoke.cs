using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LTools.Core.Actions;
using LTools.Features;
using LTools.Views;

namespace ParamFormSmoke;

/// <summary>
/// 步骤组（flow.group）编辑器冒烟：块头 / 空占位 / 结束分组、折叠展开摘要、
/// 整组拖动与拖入拖出、复制粘贴、撤销重做、运行选中组与组内子步。
/// 证据写到 %TEMP%\opencode\ocr-parity\flow-group\。
/// </summary>
internal static partial class Program
{
    private const string StepGroupEvidenceDirName = "flow-group";

    private static void StepGroupSection()
    {
        var program = new ActionProgram { Name = "步骤组冒烟" };
        program.Variables.Add(new VariableDef { Key = "a", Type = ValueKind.text });
        program.Variables.Add(new VariableDef { Key = "b", Type = ValueKind.text });
        program.Variables.Add(new VariableDef { Key = "c", Type = ValueKind.text });

        Step group = Step.Of("flow.group").WithText("title", "准备阶段");
        group.Body.Add(Step.Of("flow.set").WithText("name", "a").WithText("value", "1"));
        group.Body.Add(Step.Of("flow.set").WithText("name", "b").WithText("value", "2"));
        group.Body.Add(Step.Of("flow.delay").With("ms", StepArg.FromNumber(5)));
        program.Steps.Add(group);
        program.Steps.Add(Step.Of("flow.set").WithText("name", "c").WithText("value", "3"));
        program.Steps.Add(Step.Of("flow.group").WithText("title", "空组"));

        var editor = new ActionEditorWindow("冒烟", new ActionDto { Name = "步骤组冒烟", Program = program });
        editor.Width = 1180;
        editor.Height = 760;
        editor.Show();
        editor.UpdateLayout();
        Call(editor, "ReloadRows", (object?)null, true);
        editor.UpdateLayout();

        var live = (ActionProgram?)Field(editor, "_program");
        var list = (ListBox?)Field(editor, "StepList");
        Check(live != null && list != null, "编辑器步骤列表可用");
        if (live == null || list == null)
        {
            editor.Close();
            return;
        }

        // 编辑器会克隆传入的动作；后续断言都按它实际持有的步骤对象来。
        Step liveGroup = live.Steps[0];
        Step liveAfter = live.Steps[1];
        Step liveEmpty = live.Steps[2];
        Step liveSetA = liveGroup.Body[0];
        Step liveSetB = liveGroup.Body[1];

        List<StepRow> rows = RowsOf(editor);
        Check(rows.Count == 9,
            $"组头 + 3 子步 + 结束分组 + 组后一步 + 空组 + 空占位 + 结束分组，共 9 行（实际 {rows.Count}）");
        if (rows.Count != 9)
        {
            editor.Close();
            return;
        }

        // --- 渲染：组头 / 中性块样式 / 组名 / 子步 / 结束分组 / 空组占位 ---
        StepRow header = rows[0];
        Check(ReferenceEquals(header.Step, liveGroup), "第一行是步骤组块头");
        Check(header.IsBlock && header.HasChildren, "步骤组是带子步骤的块");
        Check(header.FlowKind == FlowKind.none && !header.IsFlowControl,
            "步骤组是中性块，不占四组流程语义色");
        Check(RailColor(header.RowTintBrush).A == 0,
            $"步骤组块头不铺流程色底（实际 {header.RowTintBrush}）");
        Check(header.FoldVisibility == Visibility.Visible && header.FoldGlyph == "▾",
            "步骤组块头有展开状态的折叠箭头");
        Check(header.Segments.Count > 0 && header.Segments[0].Text == "步骤组"
              && header.Segments[0].Tone == StepTone.Keyword,
            "块头关键字是「步骤组」");
        Check(header.Segments.Any(s => s.Text.Contains("准备阶段", StringComparison.Ordinal)),
            "块头显示可选组名");

        for (int i = 0; i < 3; i++)
        {
            StepRow child = rows[1 + i];
            Check(ReferenceEquals(child.Owner, liveGroup.Body) && child.Depth == 1
                  && child.Rails.Count == 1 && Math.Abs(child.IndentWidth - 20) < 0.01,
                $"第 {i + 1} 个子步骤挂在分组体里（缩进 20px + 一条导轨）");
        }
        Check(rows[1].Number == "2" && rows[2].Number == "3" && rows[3].Number == "4",
            "组内子步接在组头（第 1 步）后按执行顺序编号");

        StepRow closing = rows[4];
        Check(closing.IsMarker && closing.MarkerText == "结束分组"
              && closing.MarkerClosing && closing.MarkerConnected,
            "步骤组有「结束分组」标记行");
        Check(closing.MarkerSegments.Count > 0 && closing.MarkerSegments[0].Text == "结束分组",
            "结束分组标记内容是「结束分组」");
        Check(rows[5].Number == "5" && rows[6].Number == "6",
            "组后一步与空组组号不受组内步骤影响");

        StepRow emptyHeader = rows[6];
        Check(ReferenceEquals(emptyHeader.Step, liveEmpty) && emptyHeader.IsBlock && !emptyHeader.HasChildren,
            "空组仍是块头，但没有折叠箭头");
        Check(emptyHeader.FoldVisibility == Visibility.Collapsed,
            "空组没有可折叠的子步骤");
        StepRow placeholder = rows[7];
        Check(placeholder.IsMarker && placeholder.IsPlaceholder
              && placeholder.MarkerText == "分组为空 · 选中这一行后从左侧添加"
              && !placeholder.MarkerConnected,
            "空组占位行写明「分组为空 · 选中这一行后从左侧添加」");
        Check(rows[8].IsMarker && rows[8].MarkerText == "结束分组" && rows[8].MarkerClosing,
            "空组也有「结束分组」标记");

        SaveGroupEvidence(editor, "01-group-rows.png");

        // --- 折叠 / 展开摘要 ---
        Call(editor, "CollapseAll");
        editor.UpdateLayout();
        rows = RowsOf(editor);
        Check(rows.Count == 5,
            $"折叠全部后组内 3 步与结束标记不占行，只剩 5 行（实际 {rows.Count}）");
        StepRow? collapsed = rows.FirstOrDefault(r => ReferenceEquals(r.Step, liveGroup));
        Check(collapsed != null && collapsed.IsCollapsed && collapsed.FoldGlyph == "▸"
              && collapsed.FoldTip == "展开子步骤",
            "折叠后的组头箭头朝右，提示改为展开");
        Check(collapsed?.Summary.Contains("已折叠 3 步", StringComparison.Ordinal) == true,
            $"折叠摘要写明「已折叠 3 步」（实际「{collapsed?.Summary}」）");
        Check(collapsed?.Segments.Any(s => s.Text.Contains("已折叠 3 步", StringComparison.Ordinal)) == true,
            "折叠摘要进到行片段里");
        Check(!rows.Any(r => ReferenceEquals(r.Step, liveSetA) || ReferenceEquals(r.Step, liveSetB)),
            "折叠后组内步骤不出现在列表行里");
        SaveGroupEvidence(editor, "02-group-collapsed.png");

        Call(editor, "ToggleFold", liveGroup);
        editor.UpdateLayout();
        rows = RowsOf(editor);
        Check(rows.Count == 9 && rows.First(r => ReferenceEquals(r.Step, liveGroup)).IsCollapsed == false,
            "点组头折叠箭头展开这一组，恢复 9 行");
        Call(editor, "CollapseAll");
        Call(editor, "ExpandAll");
        editor.UpdateLayout();
        Check(RowsOf(editor).Count == 9, "展开全部恢复组内子步骤");

        // --- 整组拖动：上下移动 / 拖入组 / 拖出组 ---
        List<Step> bodyRefs = liveGroup.Body.ToList();
        Call(editor, "MoveStepsTo",
            new List<StepRow> { RowsOf(editor).First(r => ReferenceEquals(r.Step, liveGroup)) },
            live.Steps, live.Steps.Count);
        editor.UpdateLayout();
        Check(live.Steps.Count == 3 && ReferenceEquals(live.Steps[^1], liveGroup),
            "拖组行到末尾：整组移到顶层末尾");
        Check(liveGroup.Body.SequenceEqual(bodyRefs),
            "整组移动后 Body 里的 3 个子步骤原样跟随");

        Call(editor, "MoveStepsTo",
            new List<StepRow> { RowsOf(editor).First(r => ReferenceEquals(r.Step, liveGroup)) },
            live.Steps, 0);
        editor.UpdateLayout();
        Check(ReferenceEquals(live.Steps[0], liveGroup) && liveGroup.Body.SequenceEqual(bodyRefs),
            "整组拖回开头，Body 保持不变");

        Call(editor, "MoveStepsTo",
            new List<StepRow> { RowsOf(editor).First(r => ReferenceEquals(r.Step, liveAfter)) },
            liveGroup.Body, 1);
        editor.UpdateLayout();
        Check(live.Steps.Count == 2 && ReferenceEquals(live.Steps[0], liveGroup)
              && ReferenceEquals(live.Steps[1], liveEmpty),
            "把组后一步拖进组：顶层只剩步骤组与空组");
        Check(liveGroup.Body.Count == 4 && ReferenceEquals(liveGroup.Body[1], liveAfter),
            "拖入的步骤落在分组体第 2 位");

        Call(editor, "MoveStepsTo",
            new List<StepRow> { RowsOf(editor).First(r => ReferenceEquals(r.Step, liveAfter)) },
            live.Steps, 1);
        editor.UpdateLayout();
        Check(liveGroup.Body.Count == 3 && liveGroup.Body.SequenceEqual(bodyRefs),
            "把步骤拖出组：分组体恢复原来的 3 步");
        Check(live.Steps.Count == 3 && ReferenceEquals(live.Steps[0], liveGroup)
              && ReferenceEquals(live.Steps[1], liveAfter),
            "拖出的步骤回到顶层组后位置");

        // --- UpdateFrom：抽屉保存原地更新参数，保留实时子步骤列表 ---
        var updateTarget = Step.Of("flow.group").WithText("title", "改名前");
        updateTarget.Body.Add(Step.Of("ui.toast"));
        List<Step> updateChildren = updateTarget.Body.ToList();
        var savedGroup = Step.Of("flow.group").WithText("title", "改名后");
        savedGroup.Body.Add(Step.Of("flow.delay"));
        updateTarget.UpdateFrom(savedGroup);
        Check(updateTarget.Body.SequenceEqual(updateChildren),
            "UpdateFrom 保留实时分组体");
        Check(updateTarget.In.TryGetValue("title", out StepArg? updatedTitle)
              && updatedTitle.Literal.AsText() == "改名后",
            "UpdateFrom 写回分组参数");

        // --- 复制粘贴 / 撤销重做 ---
        StepRow copyRow = RowsOf(editor).First(r => ReferenceEquals(r.Step, liveGroup));
        list.SelectedItems.Clear();
        list.SelectedItems.Add(copyRow);
        Call(editor, "CopySelected");
        list.SelectedItems.Clear();
        list.SelectedItems.Add(RowsOf(editor).First(r => ReferenceEquals(r.Step, liveAfter)));
        Call(editor, "PasteToSelection");
        editor.UpdateLayout();
        Check(live.Steps.Count == 4 && live.Steps[2].Unit == "flow.group"
              && !ReferenceEquals(live.Steps[2], liveGroup),
            "粘贴到所选行下面：多出一个独立的步骤组克隆");
        Step pasted = live.Steps.Count == 4 ? live.Steps[2] : Step.Of("flow.group");
        Check(pasted.Body.Count == 3 && !ReferenceEquals(pasted.Body[0], liveGroup.Body[0]),
            "粘贴的步骤组保留 3 个子步骤且是深拷贝");
        Check(pasted.In.TryGetValue("title", out StepArg? pastedTitle)
              && pastedTitle.Literal.AsText() == "准备阶段",
            "粘贴的步骤组保留组名");
        SaveGroupEvidence(editor, "03-group-pasted.png");

        Call(editor, "Undo");
        editor.UpdateLayout();
        Check(live.Steps.Count == 3 && !live.Steps.Contains(pasted),
            "撤销粘贴还原顶层 3 步");
        Call(editor, "Redo");
        editor.UpdateLayout();
        Check(live.Steps.Count == 4 && live.Steps[2].Unit == "flow.group"
              && live.Steps[2].Body.Count == 3,
            "重做粘贴恢复带 3 个子步骤的步骤组");

        // --- 运行选中组 / 组内某一步 ---
        var runProgram = new ActionProgram { Name = "步骤组运行冒烟" };
        runProgram.Variables.Add(new VariableDef { Key = "a", Type = ValueKind.text });
        runProgram.Variables.Add(new VariableDef { Key = "b", Type = ValueKind.text });
        runProgram.Variables.Add(new VariableDef { Key = "c", Type = ValueKind.text });
        Step runGroup = Step.Of("flow.group").WithText("title", "运行组");
        runGroup.Body.Add(Step.Of("flow.set").WithText("name", "a").WithText("value", "1"));
        runGroup.Body.Add(Step.Of("flow.set").WithText("name", "b").WithText("value", "2"));
        runProgram.Steps.Add(runGroup);
        runProgram.Steps.Add(Step.Of("flow.set").WithText("name", "c").WithText("value", "3"));

        var runEditor = new ActionEditorWindow("冒烟", new ActionDto { Name = "步骤组运行", Program = runProgram });
        runEditor.Width = 1100;
        runEditor.Height = 720;
        runEditor.Show();
        runEditor.UpdateLayout();
        Call(runEditor, "ReloadRows", (object?)null, true);
        runEditor.UpdateLayout();

        var runList = (ListBox?)Field(runEditor, "StepList");
        var runLive = (ActionProgram?)Field(runEditor, "_program");
        Check(runList != null && runLive != null, "运行冒烟编辑器可用");
        if (runList == null || runLive == null)
        {
            runEditor.Close();
        }
        else
        {
            Step liveRunGroup = runLive.Steps[0];

            // 选中组行：运行整组（未选中的组后顶层步骤跳过但保留原下标）。
            StepRow runGroupRow = RowsOf(runEditor).First(r => ReferenceEquals(r.Step, liveRunGroup));
            runList.SelectedItems.Clear();
            runList.SelectedItems.Add(runGroupRow);
            Call(runEditor, "RunSelected");
            bool groupDone = PumpUntil(runEditor, () =>
            {
                var prev = (Dictionary<string, string>?)Field(runEditor, "_previousValues");
                return prev != null && Field(runEditor, "_running") is false
                    && prev.TryGetValue("a", out string? value) && value == "1";
            }, 8000);
            Check(groupDone, "运行选中的步骤组应完成并写入组内变量");
            runEditor.UpdateLayout();

            var prevAfterGroup = (Dictionary<string, string>?)Field(runEditor, "_previousValues");
            Check(prevAfterGroup != null
                  && prevAfterGroup.TryGetValue("b", out string? groupB) && groupB == "2",
                "运行整组会按顺序执行组内全部子步骤");
            Check(prevAfterGroup != null
                  && (!prevAfterGroup.TryGetValue("c", out string? groupC) || groupC != "3"),
                "运行整组不执行未选中的顶层组后步骤");

            List<TraceRow> groupTraces =
                ((System.Collections.IEnumerable?)Field(runEditor, "_traceRows"))?
                    .Cast<TraceRow>().ToList() ?? new List<TraceRow>();
            Check(groupTraces.Any(t => t.Unit == "步骤组" && t.Label == "#1"),
                "运行整组时步骤组本身记一条轨迹");
            Check(groupTraces.Any(t => t.Unit == "设置变量"
                                      && t.Label == "#3 · 分组 › 第 2 个"),
                "组内子步轨迹标签带「分组」链");
            Check(!groupTraces.Any(t => t.Label == "#4"),
                "未选中的组后步骤不产生轨迹");
            SaveGroupEvidence(runEditor, "04-run-selected-group.png");

            // 选中组内某一步：只跑这一步，不跑整组。
            StepRow innerRow = RowsOf(runEditor)
                .First(r => ReferenceEquals(r.Step, liveRunGroup.Body[1]));
            runList.SelectedItems.Clear();
            runList.SelectedItems.Add(innerRow);
            Call(runEditor, "RunSelected");
            bool innerDone = PumpUntil(runEditor, () =>
            {
                var prev = (Dictionary<string, string>?)Field(runEditor, "_previousValues");
                return prev != null && Field(runEditor, "_running") is false
                    && prev.TryGetValue("a", out string? value) && value.Length == 0;
            }, 8000);
            Check(innerDone, "只运行组内某一步应完成");

            var prevAfterInner = (Dictionary<string, string>?)Field(runEditor, "_previousValues");
            Check(prevAfterInner != null
                  && prevAfterInner.TryGetValue("b", out string? innerB) && innerB == "2",
                "选中的组内步骤执行并写入 b");
            Check(prevAfterInner != null
                  && prevAfterInner.TryGetValue("a", out string? innerA) && innerA.Length == 0,
                "组内未选中的第一步不执行（a 未被写入）");
            Check(prevAfterInner != null
                  && (!prevAfterInner.TryGetValue("c", out string? innerC) || innerC != "3"),
                "顶层组后步骤不执行（c 未被写入）");

            List<TraceRow> innerTraces =
                ((System.Collections.IEnumerable?)Field(runEditor, "_traceRows"))?
                    .Cast<TraceRow>().ToList() ?? new List<TraceRow>();
            Check(innerTraces.Count == 1 && innerTraces[0].Unit == "设置变量"
                  && innerTraces[0].Label == "#3 · 分组 › 第 2 个",
                "只运行组内某一步时轨迹只有这一条，并保留「分组」位置");
            SaveGroupEvidence(runEditor, "05-run-selected-inner.png");
        }

        runEditor.GetType().GetField("_saved", Any)?.SetValue(runEditor, true);
        runEditor.Close();
        editor.UpdateLayout();
        SaveGroupEvidence(editor, "06-group-after-undo-redo.png");
        editor.GetType().GetField("_saved", Any)?.SetValue(editor, true);
        editor.Close();
    }

    /// <summary>步骤组参数抽屉：异步开关默认不勾、帮助文案、保存 / 取消勾选不落盘、摘要带异步。</summary>
    private static void StepGroupAsyncSwitchSection()
    {
        var oldStep = Step.Of("flow.group").WithText("title", "旧组");
        oldStep.Body.Add(Step.Of("flow.delay").With("ms", StepArg.FromNumber(5)));

        var dialog = new StepEditorDialog(oldStep);
        dialog.Show();
        dialog.UpdateLayout();

        object? form = Field(dialog, "_form");
        Check(form is StepFormView, "步骤组表单可用");
        if (form is not StepFormView view)
        {
            dialog.Close();
            return;
        }

        object? asyncRow = null;
        var rows = (System.Collections.IList?)Field(view, "_rows");
        if (rows != null)
        {
            foreach (object? row in rows)
            {
                var spec = row == null ? null : Prop(row, "Spec") as InputSpec;
                if (spec?.Key != "async") continue;
                asyncRow = row;
                break;
            }
        }

        Check(asyncRow != null, "步骤组表单有「异步运行」参数行");
        FrameworkElement? host = asyncRow == null ? null : Prop(asyncRow, "Host") as FrameworkElement;
        CheckBox? box = host == null ? null : FindFirst<CheckBox>(host);
        Check(box != null && box.IsChecked == false, "旧步骤组打开表单时异步开关默认不勾");
        List<string> hints = host == null
            ? new List<string>()
            : FindAll<TextBlock>(host).Select(t => t.Text ?? "").ToList();
        Check(hints.Any(t => t.Contains("外层动作收尾", StringComparison.Ordinal) &&
                             t.Contains("不回写", StringComparison.Ordinal)),
            "异步开关下方有帮助文案：" + string.Join(" / ", hints));

        // 不勾直接保存：旧步骤文本不因为多了默认参数而变化。
        bool saved = (bool?)CallResult(view, "TrySaveStep") == true;
        Step? savedStep = view.Result;
        Check(saved && savedStep != null && !savedStep.In.ContainsKey("async"),
            "不勾异步直接保存不写 async");
        Check(savedStep != null &&
              StepText.Write(new[] { savedStep }).StartsWith("flow.group title=\"旧组\"   # 步骤组\n", StringComparison.Ordinal),
            "不勾异步保存后步骤文本仍是旧写法");
        Check(!oldStep.In.ContainsKey("async"), "保存不改原步骤，结果写进独立克隆");

        // 勾选但不保存：原步骤不被表单直接改动（取消可丢弃）。
        if (box != null) box.IsChecked = true;
        view.UpdateLayout();
        Check(!oldStep.In.ContainsKey("async"), "表单勾选不直接改原步骤（取消可丢弃）");

        saved = (bool?)CallResult(view, "TrySaveStep") == true;
        savedStep = view.Result;
        Check(saved && savedStep != null && savedStep.In.TryGetValue("async", out StepArg? onArg) &&
              onArg.Kind == StepArgKind.literal && onArg.Literal.AsBool(),
            "勾选后保存写入 async=true");
        Check(savedStep != null &&
              StepText.Write(new[] { savedStep }).Contains("async=true", StringComparison.Ordinal),
            "保存后步骤文本含 async=true");
        Check(savedStep != null && StepSummary.Segments(savedStep).Any(s => s.Text == "异步"),
            "保存后步骤行摘要带异步标记");

        if (box != null) box.IsChecked = false;
        saved = (bool?)CallResult(view, "TrySaveStep") == true;
        savedStep = view.Result;
        Check(saved && savedStep != null && !savedStep.In.ContainsKey("async"),
            "取消勾选保存后不落盘 false");
        Check(savedStep != null &&
              StepText.Write(new[] { savedStep }).StartsWith("flow.group title=\"旧组\"   # 步骤组\n", StringComparison.Ordinal),
            "取消勾选后步骤文本回到旧写法");
        dialog.Close();
    }

    private static void SaveGroupEvidence(Window window, string name)
    {
        if (window.Content is not FrameworkElement content) return;
        content.UpdateLayout();
        double width = content.ActualWidth;
        double height = content.ActualHeight;
        if (width <= 0 || height <= 0) return;

        const double scale = 1.5;
        const double dpi = 96 * scale;
        int pixelWidth = (int)Math.Ceiling(width * scale);
        int pixelHeight = (int)Math.Ceiling(height * scale);
        var bitmap = new RenderTargetBitmap(pixelWidth, pixelHeight, dpi, dpi, PixelFormats.Pbgra32);
        bitmap.Render(content);

        string dir = Path.Combine(Path.GetTempPath(), "opencode", "ocr-parity", StepGroupEvidenceDirName);
        Directory.CreateDirectory(dir);
        string file = Path.Combine(dir, name);
        using FileStream stream = File.Create(file);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        encoder.Save(stream);
        Console.WriteLine("    flow-group evidence: " + file);
    }
}
