using System.IO.Compression;
using LTools.Core;
using LTools.Core.Actions;
using LTools.Core.Ai;
using LTools.Core.Storage;
using LTools.Features;

namespace LTools.Core.SelfTest;

/// <summary>
/// 公共子动作自己的素材目录、内容哈希与运行时资源根。
/// </summary>
internal static class SubActionSuite
{
    public static void Register(List<SelfTestCase> cases)
    {
        cases.Add(new("subactions", "素材：保存 / 清单 / 覆盖 / 删除", FilesRoundTrip));
        cases.Add(new("subactions", "哈希：素材变化算内容变化", RevisionIncludesFiles));
        cases.Add(new("subactions", "资源根：本地继承、公共切自己的、返回恢复", ResourceRootScoping));
        cases.Add(new("subactions", "没有资源根：本地子动作的 ctx 根保持为空", NoRootSubAction));
        cases.Add(new("subactions", "__files 跟随当前作用域", FilesVariable));
        cases.Add(new("subactions", "草稿：新建预留 id、复制带素材、写盘归一化", DraftCreate));
        cases.Add(new("subactions", "试跑：输入写默认值、输出回读、flow.return 正常结束", DraftTestProgram));
        cases.Add(new("subactions", "草稿：输入 / 顶层路径校验", DraftValidation));
        cases.Add(new("subactions", "采纳：新建 / 覆盖 / CAS / 素材", Adoption));
        cases.Add(new("subactions", "引用索引含动作与公共子动作", References));
        cases.Add(new("subactions", "引用索引含 xamlFile 文件里的引用；改名同步文件", XamlFileReferences));
        cases.Add(new("subactions", "导出 / 导入：依赖闭包、素材、Id 重映射、重复导入复用", ExportImport));
        cases.Add(new("subactions", "导出 / 导入：依赖环重复导入也能复用", ExportImportCycle));
        cases.Add(new("subactions", "导出：动态子动作引用拒绝", ExportDynamicRefs));
        cases.Add(new("subactions", "打开子动作：动作内优先、公共库兜底、动态 / 找不到", JumpTargets));
        cases.Add(new("subactions", "草稿：草稿动作可调用草稿子动作，正式环境看不到", DraftSubActionCalls));
        cases.Add(new("subactions", "草稿：同 id 草稿优先、采纳 / 删除护栏", DraftSubActionGuards));
        cases.Add(new("subactions", "列表 / 对象穿过子动作与 sub.run 仍是列表", ListValuesSurvive));
        cases.Add(new("subactions", "output 没被赋值：运行成功，按运行去重记警告", UnassignedOutputWarnsOnce));
        cases.Add(new("subactions", "校验：有脚本步骤时不报「输出没赋值」", ScriptOutputNotWarned));
        cases.Add(new("subactions", "参数：必填 / 说明 JSON 往返、缺省与文本读写", ParamMetadata));
        cases.Add(new("subactions", "参数：动态规格带必填与说明，未写说明用类型提示", DynamicSpecs));
        cases.Add(new("subactions", "校验：必填参数缺失 / 空串 / 变量引用", RequiredValidation));
        cases.Add(new("subactions", "运行：必填缺失或空串失败，默认值与变量引用放行", RequiredRuntime));
    }

    private static void FilesRoundTrip() => InTemp(root =>
    {
        using var _ = SubActionStore.UseDirectoryForTests(Path.Combine(root, "subactions"));

        string source = Path.Combine(root, "source");
        Directory.CreateDirectory(Path.Combine(source, "nested"));
        File.WriteAllText(Path.Combine(source, "a.txt"), "a");
        File.WriteAllText(Path.Combine(source, "nested", "b.txt"), "b");

        var def = new SubActionDef { Id = "g1", Name = "第一版" };
        SubActionStore.Save(def, createNew: true, sourceFilesDir: source);

        Check.True(File.Exists(Path.Combine(SubActionStore.FilesDir("g1"), "a.txt")), "顶层素材写进去了");
        Check.True(File.Exists(Path.Combine(SubActionStore.FilesDir("g1"), "nested", "b.txt")),
            "子目录素材写进去了");
        Check.Equal(SubActionStore.FilesDir("g1"), SubActionStore.ResourceRootFor("g1"),
            "资源根就是自己的 files/");

        IReadOnlyList<SubActionFile> files = SubActionStore.ListFiles("g1");
        Check.Equal(2, files.Count, "素材清单数量");
        Check.Equal("a.txt", files[0].Name, "素材清单按相对路径排序");

        string second = Path.Combine(root, "second");
        Directory.CreateDirectory(second);
        File.WriteAllText(Path.Combine(second, "c.txt"), "c");
        def.Name = "第二版";
        SubActionStore.Save(def, sourceFilesDir: second);

        files = SubActionStore.ListFiles("g1");
        Check.Equal(1, files.Count, "覆盖时整目录替换，旧素材不残留");
        Check.Equal("c.txt", files[0].Name, "覆盖后是新素材");
        Check.Equal("第二版", SubActionStore.Load("g1")?.Name, "定义也更新了");

        SubActionStore.Delete("g1");
        Check.False(SubActionStore.Exists("g1"), "定义删掉了");
        Check.False(Directory.Exists(SubActionStore.FilesDir("g1")), "素材目录也跟着删掉了");

        SubActionStore.Save(def, createNew: true);
        Check.Throws<ActionException>(() => SubActionStore.Save(def, createNew: true),
            "createNew 撞 id 要拒绝");
    });

    private static void RevisionIncludesFiles() => InTemp(root =>
    {
        using var _ = SubActionStore.UseDirectoryForTests(Path.Combine(root, "subactions"));

        string source = Path.Combine(root, "source");
        Directory.CreateDirectory(source);
        File.WriteAllText(Path.Combine(source, "a.txt"), "one");

        var def = new SubActionDef { Id = "g1", Name = "一样" };
        SubActionStore.Save(def, createNew: true, sourceFilesDir: source);
        string? first = SubActionStore.Revision("g1");
        Check.True(!string.IsNullOrEmpty(first), "第一次能算出 revision");

        File.WriteAllText(Path.Combine(SubActionStore.FilesDir("g1"), "a.txt"), "two");
        string? second = SubActionStore.Revision("g1");
        Check.NotEqual(first, second, "改素材后 revision 必须变");

        var copy = def.Clone();
        copy.Id = "g2";
        SubActionStore.Save(copy, createNew: true, sourceFilesDir: SubActionStore.FilesDir("g1"));
        Check.Equal(second, SubActionStore.Revision("g2"), "同内容的子动作哈希一致（id 不算内容）");
    });

    private static void ResourceRootScoping() => InTemp(root =>
    {
        using var _ = SubActionStore.UseDirectoryForTests(Path.Combine(root, "subactions"));

        string actionRoot = Path.Combine(root, "actions", "a1", "files");
        Directory.CreateDirectory(actionRoot);

        var global = new SubActionDef { Id = "g1", Name = "公共" };
        global.Steps.Add(Step.Of("test.capture").WithText("label", "global"));
        SubActionStore.Save(global, createNew: true);
        string globalRoot = SubActionStore.FilesDir("g1");
        Directory.CreateDirectory(globalRoot);

        var local = new SubActionDef { Id = "local1", Name = "本地" };
        local.Steps.Add(Step.Of("test.capture").WithText("label", "local"));

        var program = new ActionProgram { Id = "a1", Name = "动作" };
        program.SubActions.Add(local);
        program.Steps.Add(Step.Of("test.capture").WithText("label", "top-1"));
        program.Steps.Add(Step.Of("sub.run").WithText("subAction", "local1"));
        program.Steps.Add(Step.Of("test.capture").WithText("label", "top-2"));
        program.Steps.Add(Step.Of("sub.run").WithText("subAction", "g1"));

        var roots = new List<(string Label, string Root)>();
        var capture = new FakeUnit("test.capture", "记录资源根",
            inputs: new[] { new InputSpec("label", "标签") },
            run: (step, args) => roots.Add((args.Text("label"), step.ResourceRoot ?? "")));

        ActionRunResult result = new ActionEngine(TestRegistry.Create(capture)).Run(program,
            new ActionRunOptions { ResourceRoot = actionRoot });

        Check.True(result.Ok, "动作应跑完：" + result.Error);
        Check.Equal(4, roots.Count, "四个步骤各记一次");
        Check.Equal(actionRoot, roots[0].Root, "顶层用动作资源根");
        Check.Equal(actionRoot, roots[1].Root, "动作内子动作继承动作资源根");
        Check.Equal(actionRoot, roots[2].Root, "子动作返回后恢复动作资源根");
        Check.Equal(globalRoot, roots[3].Root, "公共子动作切到自己的 files/");
    });

    /// <summary>
    /// 调用方没有资源根时，本地子动作的 <c>StepContext.ResourceRoot</c> 必须保持 null：
    /// 顶成数据根会让相对工作目录解析到数据根的父目录，也会把产物写到数据根。
    /// </summary>
    private static void NoRootSubAction() => InTemp(root =>
    {
        using var _ = SubActionStore.UseDirectoryForTests(Path.Combine(root, "subactions"));

        var local = new SubActionDef { Id = "local1", Name = "本地" };
        local.Steps.Add(Step.Of("test.capture").WithText("label", "local"));

        var program = new ActionProgram { Id = "a1", Name = "动作" };
        program.SubActions.Add(local);
        program.Steps.Add(Step.Of("sub.run").WithText("subAction", "local1"));

        string? rootValue = "unset";
        string filesValue = "";
        var capture = new FakeUnit("test.capture", "记录资源根",
            inputs: new[] { new InputSpec("label", "标签") },
            run: (step, _) =>
            {
                rootValue = step.ResourceRoot;
                filesValue = step.Scope.TryGet(ActionVariables.FilesDir, out Value value)
                    ? value.AsText()
                    : "";
            });

        ActionRunResult result = new ActionEngine(TestRegistry.Create(capture)).Run(program,
            new ActionRunOptions());

        Check.True(result.Ok, "动作应跑完：" + result.Error);
        Check.True(rootValue == null, "没有资源根时本地子动作的 ResourceRoot 保持 null");
        Check.Equal(AppPaths.DataRoot, filesValue, "__files 仍按约定退回数据根");
    });

    private static void FilesVariable() => InTemp(root =>
    {        using var _ = SubActionStore.UseDirectoryForTests(Path.Combine(root, "subactions"));

        string actionRoot = Path.Combine(root, "actions", "a1", "files");
        Directory.CreateDirectory(actionRoot);

        var global = new SubActionDef { Id = "g1", Name = "公共" };
        global.Steps.Add(Step.Of("test.capture").WithText("label", "global"));
        SubActionStore.Save(global, createNew: true);

        var program = new ActionProgram { Id = "a1", Name = "动作" };
        program.Steps.Add(Step.Of("test.capture").WithText("label", "top"));
        program.Steps.Add(Step.Of("sub.run").WithText("subAction", "g1"));

        var values = new List<(string Label, string Files)>();
        var capture = new FakeUnit("test.capture", "记录 __files",
            inputs: new[] { new InputSpec("label", "标签") },
            run: (step, args) =>
            {
                string files = step.Scope.TryGet(ActionVariables.FilesDir, out Value value)
                    ? value.AsText()
                    : "";
                values.Add((args.Text("label"), files));
            });

        ActionRunResult result = new ActionEngine(TestRegistry.Create(capture)).Run(program,
            new ActionRunOptions { ResourceRoot = actionRoot });

        Check.True(result.Ok, "动作应跑完：" + result.Error);
        Check.Equal(2, values.Count, "两次记录");
        Check.Equal(actionRoot, values[0].Files, "顶层 __files 是动作资源根");
        Check.Equal(SubActionStore.FilesDir("g1"), values[1].Files, "公共子动作里的 __files 是自己的根");
    });

    private static void DraftCreate() => InTemp(root =>
    {
        using var _ = SubActionStore.UseDirectoryForTests(Path.Combine(root, "subactions"));

        DraftMeta? fresh = null;
        DraftMeta? copied = null;
        try
        {
            fresh = DraftStore.CreateSubAction("新子动作", "说明");
            Check.Equal(DraftKind.subaction, fresh.Kind, "类型是子动作");
            DraftSnapshot snapshot = DraftStore.Read(fresh.Id);
            Check.Equal(fresh.Id, snapshot.Program?.Id ?? "", "新草稿预留最终子动作 id");
            Check.False(snapshot.Program?.Resident ?? true, "子动作草稿不能常驻");
            Check.Equal(0, snapshot.Program?.SubActions.Count ?? -1, "子动作草稿不带动作内子动作");

            var changed = snapshot.Program!.Clone();
            changed.Resident = true;
            changed.SubActions.Add(new SubActionDef { Id = "local", Name = "本地" });
            DraftStore.WriteProgram(fresh.Id, changed);
            snapshot = DraftStore.Read(fresh.Id);
            Check.False(snapshot.Program?.Resident ?? true, "写盘时清掉常驻");
            Check.Equal(0, snapshot.Program?.SubActions.Count ?? -1, "写盘时清掉动作内子动作");

            string sourceFiles = Path.Combine(root, "src");
            Directory.CreateDirectory(sourceFiles);
            File.WriteAllText(Path.Combine(sourceFiles, "template.txt"), "x");
            var source = new SubActionDef { Id = "g1", Name = "来源" };
            SubActionStore.Save(source, createNew: true, sourceFilesDir: sourceFiles);

            copied = DraftStore.CreateSubAction("复制子动作", copyFromSubActionId: "g1");
            DraftSnapshot copy = DraftStore.Read(copied.Id);
            Check.Equal("g1", copy.Program?.Id ?? "", "复制草稿保留源 id");
            Check.Equal("g1", copied.BaseSubActionId, "记录来源子动作");
            Check.True(File.Exists(Path.Combine(DraftStore.FilesDir(copied.Id), "template.txt")),
                "素材一起复制进草稿");
            Check.Equal(SubActionStore.Revision("g1"), copied.BaseSourceHash, "来源哈希含素材");
        }
        finally
        {
            if (fresh != null) DraftStore.Delete(fresh.Id, force: true);
            if (copied != null) DraftStore.Delete(copied.Id, force: true);
        }
    });

    private static void DraftTestProgram()
    {
        var def = new SubActionDef { Id = "g1", Name = "打招呼" };
        def.Variables.Add(new VariableDef
        {
            Key = "who", Type = ValueKind.text, Direction = VariableDirection.input,
            Default = Value.FromText("世界"),
        });
        def.Variables.Add(new VariableDef
        {
            Key = "text", Type = ValueKind.text, Direction = VariableDirection.output,
        });
        def.Steps.Add(Step.Of("flow.set").WithText("name", "text").WithText("value", "你好 ${who}"));
        def.Steps.Add(Step.Of("flow.return"));

        var inputs = new Dictionary<string, Value>(StringComparer.OrdinalIgnoreCase)
        {
            ["who"] = Value.FromText("LTools"),
        };
        ActionProgram program = SubActionDraft.BuildTestProgram(def, inputs);

        ActionRunResult result = new ActionEngine(TestRegistry.Create()).Run(program,
            new ActionRunOptions { AllowReturn = true });

        Check.True(result.Ok, "子动作试跑应正常结束：" + result.Error);
        Check.Equal("LTools", TextOf(result, "who"), "输入写进默认值");
        Check.Equal("你好 LTools", TextOf(result, "text"), "输出按变量回读");

        var mark = TestRegistry.Mark();
        var early = new ActionProgram { Id = "g2", Name = "提前返回" };
        early.Steps.Add(Step.Of("flow.return"));
        early.Steps.Add(Step.Of("test.mark"));
        ActionRunResult returned = new ActionEngine(TestRegistry.Create(mark)).Run(early,
            new ActionRunOptions { AllowReturn = true });
        Check.True(returned.Ok, "顶层 flow.return 在子动作模式应算成功");
        Check.Equal(0, mark.Calls, "返回后的步骤不该执行");

        ActionRunResult normal = new ActionEngine(TestRegistry.Create()).Run(early);
        Check.False(normal.Ok, "普通动作里的 flow.return 仍然失败");
    }

    /// <summary>列表 / 对象穿过子动作输出与 <c>sub.run</c> 不该被压成文本（窗口事件回写是同一套）。</summary>
    /// <remarks>
    /// 参数求值认得「整串只有一个 <c>${名}</c>」= 引用，所以列表能原样进函数；回写走
    /// <see cref="StepContext.SetOutput"/> → <c>out</c> 映射 → <see cref="VariableScope"/>，全程是 <see cref="Value"/>。
    /// 这条用例守着「列表只剩空值」那类回归：文本 / 数字看着正常，列表悄悄丢了。
    /// </remarks>
    private static void ListValuesSurvive()
    {
        var program = new ActionProgram { Id = "a1", Name = "列表往返" };
        program.Variables.Add(new VariableDef { Key = "src", Type = ValueKind.list });
        program.Variables.Add(new VariableDef { Key = "got", Type = ValueKind.list });

        var sub = new SubActionDef { Id = "s1", Name = "过一手" };
        sub.Variables.Add(new VariableDef
        {
            Key = "in", Type = ValueKind.list, Direction = VariableDirection.input,
        });
        sub.Variables.Add(new VariableDef
        {
            Key = "rows", Type = ValueKind.list, Direction = VariableDirection.output,
        });
        sub.Steps.Add(Step.Of("flow.set").WithText("name", "rows").WithVar("value", "in"));
        program.SubActions.Add(sub);

        Value twoRows = Value.FromList(new[]
        {
            Value.Object(("name", Value.FromText("a")), ("pid", Value.FromNumber(1))),
            Value.Object(("name", Value.FromText("b")), ("pid", Value.FromNumber(2))),
        });

        program.Steps.Add(Step.Of("flow.set")
            .WithText("name", "src")
            .With("value", StepArg.FromValue(twoRows)));
        program.Steps.Add(Step.Of("sub.run")
            .WithText("subAction", "s1")
            .WithVar("in", "src")
            .Output("rows", "got"));

        ActionRunResult result = new ActionEngine(TestRegistry.Create()).Run(program);
        Check.True(result.Ok, "列表往返应成功：" + result.Error);
        Check.True(result.Variables.TryGetValue("got", out Value? got) && got != null,
            "子动作输出变量应存在");
        if (got != null)
        {
            Check.Equal(ValueKind.list, got.Kind, "子动作输出仍是列表");
            Check.Equal(2, got.Items.Count, "列表条数不变");
            Check.Equal("a", got.Items[0].GetMember("name").AsText(), "第一项成员");
            Check.Equal("2", got.Items[1].GetMember("pid").AsText(), "第二项成员");
        }

        // 窗口事件走 RunSubActionWithInputs：同一个列表也必须原样回来。
        var state = new ActionRunState(new ActionRunOptions(), program);
        Dictionary<string, Value> outputs = new ActionEngine().RunSubActionWithInputs(state, "s1",
            new Dictionary<string, Value>(StringComparer.OrdinalIgnoreCase) { ["in"] = twoRows });
        Check.True(outputs.TryGetValue("rows", out Value? rows) && rows != null,
            "界面事件回写应带列表");
        Check.Equal(2, rows?.Items.Count ?? -1, "界面事件回写条数");
    }

    private static void DraftValidation()
    {
        var def = new SubActionDef { Id = "g1", Name = "校验" };
        def.Variables.Add(new VariableDef
        {
            Key = "who", Type = ValueKind.text, Direction = VariableDirection.input,
        });
        def.Variables.Add(new VariableDef
        {
            Key = "text", Type = ValueKind.text, Direction = VariableDirection.output,
        });
        def.Steps.Add(Step.Of("flow.set").WithText("name", "text").WithText("value", "x"));

        var wrong = new Dictionary<string, Value>(StringComparer.OrdinalIgnoreCase)
        {
            ["nope"] = Value.FromText("x"),
        };
        Check.Throws<ActionException>(
            () => SubActionDraftRunner.ValidateInputs(def, wrong), "未知输入要拒绝");

        Check.Throws<ActionException>(
            () => SubActionDraftRunner.ResolveRange(def.Steps, "/steps/0/then/0", null),
            "嵌套路径要拒绝");
        (string? start, string? stop) = SubActionDraftRunner.ResolveRange(def.Steps, "/steps/0", null);
        Check.True(start == null, "从第 1 步开始等价于不设起点");
        Check.True(stop == null, "没给停止点就是跑到底");
    }

    private static void Adoption() => InTemp(root =>
    {
        using var _ = SubActionStore.UseDirectoryForTests(Path.Combine(root, "subactions"));

        string sourceFiles = Path.Combine(root, "src");
        Directory.CreateDirectory(sourceFiles);
        File.WriteAllText(Path.Combine(sourceFiles, "template.txt"), "one");

        var source = new SubActionDef { Id = "g1", Name = "来源" };
        source.Variables.Add(new VariableDef
        {
            Key = "who", Type = ValueKind.text, Direction = VariableDirection.input,
        });
        source.Variables.Add(new VariableDef
        {
            Key = "text", Type = ValueKind.text, Direction = VariableDirection.output,
        });
        source.Steps.Add(Step.Of("flow.set").WithText("name", "text").WithText("value", "hi"));
        SubActionStore.Save(source, createNew: true, sourceFilesDir: sourceFiles);

        DraftMeta? made = null;
        DraftMeta? replaced = null;
        DraftMeta? conflict = null;
        string? createdId = null;
        try
        {
            made = DraftStore.CreateSubAction("新子动作", copyFromSubActionId: "g1");
            var madeSnapshot = DraftStore.Read(made.Id);
            var changed = madeSnapshot.Program!.Clone();
            changed.Name = "新子动作改名";
            DraftStore.WriteProgram(made.Id, changed);

            var result = SubActionAdoption.Adopt(made.Id, "new");
            createdId = result.SubActionId;
            Check.True(result.Created, "新建采纳");
            Check.NotEqual("g1", result.SubActionId, "复制来源另存为新 id");
            Check.Equal("新子动作改名", SubActionStore.Load(result.SubActionId)?.Name, "名字写进去");
            Check.True(File.Exists(Path.Combine(SubActionStore.FilesDir(result.SubActionId), "template.txt")),
                "素材跟着采纳");
            Check.Equal(result.SubActionId, DraftStore.Find(made.Id)?.BaseSubActionId,
                "采纳后来源指针指向新子动作");

            replaced = DraftStore.CreateSubAction("覆盖子动作", copyFromSubActionId: "g1");
            var replaceSnapshot = DraftStore.Read(replaced.Id);
            var replaceProgram = replaceSnapshot.Program!.Clone();
            replaceProgram.Name = "覆盖版";
            DraftStore.WriteProgram(replaced.Id, replaceProgram);

            var replacedResult = SubActionAdoption.Adopt(replaced.Id, "replace");
            Check.False(replacedResult.Created, "覆盖不是新建");
            Check.Equal("g1", replacedResult.SubActionId, "覆盖保留来源 id");
            Check.Equal("覆盖版", SubActionStore.Load("g1")?.Name, "定义被覆盖");

            // 复制之后来源又改了：覆盖必须拒绝。
            conflict = DraftStore.CreateSubAction("冲突", copyFromSubActionId: "g1");
            var current = SubActionStore.Load("g1")!;
            current.Name = "别处改过";
            SubActionStore.Save(current);
            Check.Throws<ActionException>(
                () => SubActionAdoption.Adopt(conflict.Id, "replace"),
                "来源哈希变了要拒绝覆盖");
        }
        finally
        {
            if (made != null) DraftStore.Delete(made.Id, force: true);
            if (replaced != null) DraftStore.Delete(replaced.Id, force: true);
            if (conflict != null) DraftStore.Delete(conflict.Id, force: true);
            if (createdId != null) SubActionStore.Delete(createdId);
            SubActionStore.Delete("g1");
        }
    });

    private static void References() => InTemp(root =>
    {
        using var _ = SubActionStore.UseDirectoryForTests(Path.Combine(root, "subactions"));

        var target = new SubActionDef { Id = "g1", Name = "目标" };
        target.Steps.Add(Step.Of("test.mark"));
        SubActionStore.Save(target, createNew: true);

        var other = new SubActionDef { Id = "g2", Name = "调用方子动作" };
        other.Steps.Add(Step.Of("sub.run").WithText("subAction", "g1"));
        SubActionStore.Save(other, createNew: true);

        var program = new ActionProgram { Id = "a1", Name = "调用方动作" };
        program.Steps.Add(Step.Of("sub.run").WithText("subAction", "g1"));
        var action = new ActionDto { Id = "a1", Name = "调用方动作", Program = program };
        ActionRegistry.Register(action);

        try
        {
            var refs = SubActionStore.FindReferences("g1");
            Check.True(refs.Any(r => r.Kind == SubActionOwnerKind.action && r.OwnerId == "a1"),
                "扫到动作里的 sub.run");
            Check.True(refs.Any(r => r.Kind == SubActionOwnerKind.subaction && r.OwnerId == "g2"),
                "扫到公共子动作里的 sub.run");
        }
        finally
        {
            ActionRegistry.Remove("a1");
            SubActionStore.Delete("g1");
            SubActionStore.Delete("g2");
        }
    });

    private static void XamlFileReferences()
    {
        string root = Path.Combine(Path.GetTempPath(), "ltools-xamlfile-ref-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(root);
        try
        {
            // 界面放文件里：文件里的 sub: 必须参与引用索引 / 导出依赖 / 改名，否则删子动作时没人拦。
            const string ns = "xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" xmlns:lt=\"clr-namespace:LTools.Features.UserUi;assembly=LTools\"";
            File.WriteAllText(Path.Combine(root, "ui.xaml"),
                $"<Border {ns}><Button lt:Att.Action=\"sub:g1\"/><Button lt:Att.Action=\"sub:本地\"/></Border>");

            var program = new ActionProgram { Id = "a1", Name = "文件界面" };
            var local = new SubActionDef { Id = "local", Name = "本地" };
            program.SubActions.Add(local);
            // 「files/ui.xaml」与裸「ui.xaml」都认：AI 常照图片素材的写法带前缀。
            program.Steps.Add(Step.Of("ui.xaml").WithText("xamlFile", "files/ui.xaml"));

            List<(string Id, string Where)> refs = SubActionRefs.Of(program, root).ToList();
            Check.True(refs.Any(r => r.Id == "g1"), "xamlFile 里的全局子动作进了引用索引");
            Check.True(refs.Any(r => r.Id == "local"), "xamlFile 里按名字写的本地子动作解析成 id");

            int changed = LocalSubActionRename.Apply(program, "g1", "g9", root);
            Check.Equal(1, changed, "改 id 只改文件里那一处引用");
            Check.Contains(File.ReadAllText(Path.Combine(root, "ui.xaml")), "sub:g9",
                "文件里的引用改到新 id");
            Check.Contains(File.ReadAllText(Path.Combine(root, "ui.xaml")), "sub:本地",
                "按名字的引用不受改 id 影响");

            int renamed = LocalSubActionRename.ApplyName(program, local, "本地", "导出", root);
            Check.Equal(1, renamed, "改名字改文件里按名字的引用");
            string text = File.ReadAllText(Path.Combine(root, "ui.xaml"));
            Check.Contains(text, "sub:导出", "文件里的名字引用改到新名字");
            Check.NotContains(text, "sub:本地", "旧名字不再出现");
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { /* 留给系统 */ }
        }
    }

    private static void ExportImport() => InTemp(root =>
    {
        string anchorA = Path.Combine(root, "configsA", "LTools.json");
        string anchorB = Path.Combine(root, "configsB", "LTools.json");
        const string actionId = "01jsubactionexport0001";
        string archive = Path.Combine(root, "deps.ltact");

        using (var _ = SubActionStore.UseDirectoryForTests(Path.Combine(root, "storeA")))
        {
            string bFiles = Path.Combine(root, "b-files");
            Directory.CreateDirectory(bFiles);
            File.WriteAllText(Path.Combine(bFiles, "b.txt"), "b");
            var b = new SubActionDef { Id = "b1", Name = "被调用" };
            b.Steps.Add(Step.Of("test.mark"));
            SubActionStore.Save(b, createNew: true, sourceFilesDir: bFiles);

            string aFiles = Path.Combine(root, "a-files");
            Directory.CreateDirectory(aFiles);
            File.WriteAllText(Path.Combine(aFiles, "a.txt"), "a");
            var a = new SubActionDef { Id = "a1", Name = "调用方" };
            a.Steps.Add(Step.Of("sub.run").WithText("subAction", "b1"));
            SubActionStore.Save(a, createNew: true, sourceFilesDir: aFiles);

            var program = new ActionProgram { Id = actionId, Name = "带依赖的动作" };
            program.Steps.Add(Step.Of("sub.run").WithText("subAction", "a1"));
            var dto = new ActionDto { Id = actionId, Name = "带依赖的动作", Program = program };
            ActionStore.SaveAll(anchorA, new[] { dto });

            BackupService.ExportActionAt(anchorA, actionId, archive);
        }

        using (ZipArchive zip = ZipFile.OpenRead(archive))
        {
            Check.True(zip.GetEntry("subactions/d0/subaction.json") != null, "依赖定义进包");
            Check.True(zip.GetEntry("subactions/d0/files/a.txt") != null, "依赖素材进包");
            Check.True(zip.GetEntry("subactions/d1/files/b.txt") != null, "传递依赖素材进包");
        }

        using (var _ = SubActionStore.UseDirectoryForTests(Path.Combine(root, "storeB")))
        {
            var preview = BackupService.InspectAction(archive);
            try
            {
                Check.Equal(2, preview.Dependencies.Count, "预检数到两个依赖");
                Check.Equal(2, preview.DependencyFileCount, "预检数到依赖素材");

                var imported = BackupService.ImportActionAt(anchorB, preview, "01jsubactionimport0001",
                    "导入的动作", out IReadOnlyList<string> created);
                Check.Equal(2, created.Count, "两个依赖都新建");

                string newA = imported.Program!.Steps[0].In["subAction"].Literal.AsText();
                Check.NotEqual("a1", newA, "动作引用重映射");
                SubActionDef newADef = SubActionStore.Load(newA)!;
                string newB = newADef.Steps[0].In["subAction"].Literal.AsText();
                Check.NotEqual("b1", newB, "传递依赖引用重映射");
                Check.True(File.Exists(Path.Combine(SubActionStore.FilesDir(newA), "a.txt")),
                    "A 的素材跟着导入");
                Check.True(File.Exists(Path.Combine(SubActionStore.FilesDir(newB), "b.txt")),
                    "B 的素材跟着导入");
            }
            finally
            {
                BackupService.CleanupAction(preview);
            }

            var again = BackupService.InspectAction(archive);
            try
            {
                Check.True(again.Dependencies.All(d => d.Reused), "重复导入时两个依赖都能复用");
                BackupService.ImportActionAt(anchorB, again, "01jsubactionimport0002",
                    "导入的动作 2", out IReadOnlyList<string> createdAgain);
                Check.Equal(0, createdAgain.Count, "重复导入不新建子动作");
            }
            finally
            {
                BackupService.CleanupAction(again);
            }
        }
    });

    private static void ExportImportCycle() => InTemp(root =>
    {
        string anchorA = Path.Combine(root, "configsA", "LTools.json");
        string anchorB = Path.Combine(root, "configsB", "LTools.json");
        const string actionId = "01jsubactioncycle0001";
        string archive = Path.Combine(root, "cycle.ltact");

        using (var _ = SubActionStore.UseDirectoryForTests(Path.Combine(root, "storeA")))
        {
            string aFiles = Path.Combine(root, "a-files");
            Directory.CreateDirectory(aFiles);
            File.WriteAllText(Path.Combine(aFiles, "a.txt"), "a");
            string bFiles = Path.Combine(root, "b-files");
            Directory.CreateDirectory(bFiles);
            File.WriteAllText(Path.Combine(bFiles, "b.txt"), "b");

            var a = new SubActionDef { Id = "a1", Name = "环 A" };
            a.Steps.Add(Step.Of("sub.run").WithText("subAction", "b1"));
            SubActionStore.Save(a, createNew: true, sourceFilesDir: aFiles);

            var b = new SubActionDef { Id = "b1", Name = "环 B" };
            b.Steps.Add(Step.Of("sub.run").WithText("subAction", "a1"));
            SubActionStore.Save(b, createNew: true, sourceFilesDir: bFiles);

            var program = new ActionProgram { Id = actionId, Name = "环动作" };
            program.Steps.Add(Step.Of("sub.run").WithText("subAction", "a1"));
            var dto = new ActionDto { Id = actionId, Name = "环动作", Program = program };
            ActionStore.SaveAll(anchorA, new[] { dto });

            BackupService.ExportActionAt(anchorA, actionId, archive);
        }

        using (var _ = SubActionStore.UseDirectoryForTests(Path.Combine(root, "storeB")))
        {
            var first = BackupService.InspectAction(archive);
            try
            {
                Check.Equal(2, first.Dependencies.Count, "环包有两个依赖");
                Check.True(first.Dependencies.All(d => !d.Reused), "首次导入不会复用");

                var imported = BackupService.ImportActionAt(anchorB, first, "01jsubactioncycleimp001",
                    "环动作", out IReadOnlyList<string> created);
                Check.Equal(2, created.Count, "首次导入新建两个");

                string newA = imported.Program!.Steps[0].In["subAction"].Literal.AsText();
                string newB = SubActionStore.Load(newA)!.Steps[0].In["subAction"].Literal.AsText();
                Check.NotEqual(newA, newB, "环里是两个不同的子动作");
                Check.Equal(newA,
                    SubActionStore.Load(newB)!.Steps[0].In["subAction"].Literal.AsText(),
                    "环闭合回 A");
            }
            finally
            {
                BackupService.CleanupAction(first);
            }

            var second = BackupService.InspectAction(archive);
            try
            {
                Check.True(second.Dependencies.All(d => d.Reused), "重导入时环里两个都能复用");
                BackupService.ImportActionAt(anchorB, second, "01jsubactioncycleimp002",
                    "环动作 2", out IReadOnlyList<string> createdAgain);
                Check.Equal(0, createdAgain.Count, "重导入不新建环内成员");
                Check.Equal(2, SubActionStore.LoadAll().Count(), "重导入后子动作数量不变");
            }
            finally
            {
                BackupService.CleanupAction(second);
            }
        }
    });

    private static void ExportDynamicRefs() => InTemp(root =>
    {
        const string actionId = "01jsubactiondynamic0001";
        string anchor = Path.Combine(root, "configs", "LTools.json");
        var program = new ActionProgram { Id = actionId, Name = "动态引用" };
        program.Steps.Add(Step.Of("sub.run").WithVar("subAction", "which"));
        var dto = new ActionDto { Id = actionId, Name = "动态引用", Program = program };
        ActionStore.SaveAll(anchor, new[] { dto });

        Check.Throws<InvalidDataException>(
            () => BackupService.ExportActionAt(anchor, actionId, Path.Combine(root, "dynamic.ltact")),
            "动态子动作引用导出要拒绝");
    });

    /// <summary>
    /// 「打开子动作」的目标解析：动作内优先、公共库兜底；变量 / 模板 / 找不到都不算可跳。
    /// </summary>
    private static void JumpTargets()
    {
        var program = new ActionProgram();
        program.SubActions.Add(new SubActionDef { Id = "local", Name = "本动作的" });

        var globalDef = new SubActionDef { Id = "g1", Name = "公共的" };
        SubActionDef? Global(string id) =>
            string.Equals(id, "g1", StringComparison.OrdinalIgnoreCase) ? globalDef : null;

        // 大小写不敏感，动作内命中。
        SubActionMatch local = SubActionLookup.Resolve(
            Step.Of("sub.run").WithText("subAction", "LOCAL"), program, Global);
        Check.Equal(SubActionScope.local, local.Scope, "动作内优先");
        Check.Equal("本动作的", local.Def?.Name, "拿到动作内的定义");
        Check.True(local.CanJump, "动作内可以跳");

        // 动作内没有 → 公共库。
        SubActionMatch global = SubActionLookup.Resolve(
            Step.Of("sub.run").WithText("subAction", "g1"), program, Global);
        Check.Equal(SubActionScope.global, global.Scope, "公共库兜底");
        Check.True(ReferenceEquals(globalDef, global.Def), "拿到公共库的定义");
        Check.True(global.CanJump, "公共库也可以跳");

        // 同名时动作内优先。
        program.SubActions.Add(new SubActionDef { Id = "g1", Name = "动作内同名" });
        Check.Equal(SubActionScope.local,
            SubActionLookup.Resolve(Step.Of("sub.run").WithText("subAction", "g1"), program, Global).Scope,
            "同名时动作内优先");

        // 空 / 变量 / 模板 → 不跳。
        Check.Equal(SubActionScope.none, SubActionLookup.Resolve(Step.Of("sub.run"), program, Global).Scope,
            "还没选子动作");
        Check.Equal(SubActionScope.dynamic,
            SubActionLookup.Resolve(Step.Of("sub.run").WithVar("subAction", "which"), program, Global).Scope,
            "变量决定的子动作不跳");
        Check.Equal(SubActionScope.dynamic,
            SubActionLookup.Resolve(Step.Of("sub.run").WithText("subAction", "${which}"), program, Global).Scope,
            "模板写的子动作不跳");
        Check.False(SubActionLookup.Resolve(Step.Of("sub.run"), program, Global).CanJump,
            "空目标不能跳");

        // 找不到 / 不是调用子动作。
        SubActionMatch missing = SubActionLookup.Resolve(
            Step.Of("sub.run").WithText("subAction", "nope"), program, Global);
        Check.Equal(SubActionScope.missing, missing.Scope, "找不到标 missing");
        Check.Equal("nope", missing.Id, "带上原始 id");
        Check.False(missing.CanJump, "找不到不能跳");
        Check.Equal(SubActionScope.none, SubActionLookup.Resolve(Step.Of("ui.toast"), program, Global).Scope,
            "普通步骤不参与");
    }

    /// <summary>
    /// 子动作声明了 output 却没写：运行照常成功；每个运行只记一条（含子动作名与变量名），
    /// 别让循环里调 100 次刷 100 条。
    /// </summary>
    private static void ScriptOutputNotWarned()
    {
        var scripted = new SubActionDef { Id = "scripted", Name = "脚本子动作" };
        scripted.Variables.Add(new VariableDef
        {
            Key = "status", Type = ValueKind.text, Direction = VariableDirection.output,
        });
        scripted.Steps.Add(Step.Of("script.csharp")
            .WithText("code", "lt.Vars.SetText(\"status\", \"ok\");"));

        ActionValidationResult result = ActionValidator.ValidateSubAction(scripted);
        Check.False(result.Issues.Any(i => i.Key == "status" && i.Message.Contains("没有被赋值")),
            "有脚本步骤时不该报输出没赋值（脚本能按名字写任意变量）");

        var plain = new SubActionDef { Id = "plain", Name = "无脚本" };
        plain.Variables.Add(new VariableDef
        {
            Key = "status", Type = ValueKind.text, Direction = VariableDirection.output,
        });
        plain.Steps.Add(Step.Of("ui.toast").WithText("text", "hi"));

        Check.True(ActionValidator.ValidateSubAction(plain).Issues.Any(i => i.Key == "status"),
            "没有脚本时仍然提醒输出没赋值");
    }

    private static void UnassignedOutputWarnsOnce()
    {
        var program = new ActionProgram { Id = "output-warn", Name = "输出未赋值" };
        var noop = new SubActionDef { Id = "noop", Name = "空输出" };
        noop.Variables.Add(new VariableDef
        {
            Key = "outText", Type = ValueKind.text, Direction = VariableDirection.output,
        });
        program.SubActions.Add(noop);

        var echo = new SubActionDef { Id = "echo", Name = "有输出" };
        echo.Variables.Add(new VariableDef
        {
            Key = "outText", Type = ValueKind.text, Direction = VariableDirection.output,
        });
        echo.Steps.Add(Step.Of("flow.set").WithText("name", "outText").WithText("value", "x"));
        program.SubActions.Add(echo);

        program.Variables.Add(new VariableDef { Key = "got", Type = ValueKind.text });
        program.Steps.Add(Step.Of("sub.run").WithText("subAction", "noop").Output("outText", "got"));
        program.Steps.Add(Step.Of("sub.run").WithText("subAction", "noop").Output("outText", "got"));
        program.Steps.Add(Step.Of("sub.run").WithText("subAction", "echo").Output("outText", "got"));

        var logs = new List<string>();
        var warnings = new List<string>();
        ActionRunResult run = new ActionEngine().Run(program, new ActionRunOptions
        {
            // 提醒走 Warn（正式运行接 AppLog.Warn）；诊断日志默认级别下不落盘，不能靠它提醒。
            Log = logs.Add,
            Warn = warnings.Add,
        });

        Check.True(run.Ok, "输出没赋值不算失败：" + run.Error);
        List<string> reported = warnings.Where(line => line.Contains("没有被赋值", StringComparison.Ordinal)).ToList();
        Check.Equal(1, reported.Count, "同一个子动作 / 变量在一次运行里只警告一次：" + string.Join(" / ", warnings));
        Check.Contains(reported[0], "空输出", "警告里带子动作名");
        Check.Contains(reported[0], "outText", "警告里带变量名");
        Check.False(warnings.Any(line => line.Contains("有输出", StringComparison.Ordinal)),
            "真的写了的输出不该警告");
        Check.False(logs.Any(line => line.Contains("没有被赋值", StringComparison.Ordinal)),
            "提醒不该混进诊断日志");
        Check.Equal("x", run.Variables["got"].AsText(), "最后一次调用拿到真的输出");

        // 只接 Log 的场合（编辑器试运行 / 自测）也要看得见：Warn 为空时退回 Log。
        var fallback = new List<string>();
        new ActionEngine().Run(program, new ActionRunOptions { Log = fallback.Add });
        Check.True(fallback.Any(line => line.Contains("没有被赋值", StringComparison.Ordinal)),
            "没接 Warn 时提醒退回诊断日志");
    }

    private static string TextOf(ActionRunResult result, string key) =>
        result.Variables.TryGetValue(key, out Value? value) && value != null ? value.AsText() : "";

    /// <summary>造一个子动作草稿：只做一件事——把 <paramref name="text"/> 写进输出 text。</summary>
    private static DraftMeta MakeSubActionDraft(string text)
    {
        DraftMeta meta = DraftStore.CreateSubAction("草稿子动作");
        DraftStore.WriteProgram(meta.Id, SubActionProgram(text, meta));
        return meta;
    }

    private static ActionProgram SubActionProgram(string text, DraftMeta meta)
    {
        var program = new ActionProgram
        {
            Id = DraftStore.SubActionIdOf(meta),
            Name = "草稿子动作",
        };
        program.Variables.Add(new VariableDef
        {
            Key = "text", Type = ValueKind.text, Direction = VariableDirection.output,
        });
        program.Steps.Add(Step.Of("flow.set").WithText("name", "text").WithText("value", text));
        program.Steps.Add(Step.Of("flow.return"));
        return program;
    }

    /// <summary>草稿环境里草稿子动作可用；正式环境（资源根不在 staging 下）看不到它。</summary>
    private static void DraftSubActionCalls() => InTemp(root =>
    {
        using var subStore = SubActionStore.UseDirectoryForTests(Path.Combine(root, "subactions"));
        using var staging = DraftStore.UseDirectoryForTests(Path.Combine(root, "staging"));

        DraftMeta? sub = null;
        DraftMeta? caller = null;
        try
        {
            sub = MakeSubActionDraft("来自草稿");
            caller = DraftStore.Create("调用方");
            string subId = DraftStore.SubActionIdOf(sub);

            var program = new ActionProgram { Id = caller.Id, Name = "调用方" };
            program.Variables.Add(new VariableDef { Key = "got", Type = ValueKind.text });
            program.Steps.Add(Step.Of("sub.run").WithText("subAction", subId).Output("text", "got"));

            ActionRunResult draftRun = new ActionEngine(TestRegistry.Create()).Run(program,
                new ActionRunOptions { ResourceRoot = DraftStore.FilesDir(caller.Id) });
            Check.True(draftRun.Ok, "草稿环境应能调用草稿子动作：" + draftRun.Error);
            Check.Equal("来自草稿", TextOf(draftRun, "got"), "跑的是草稿版本");

            ActionRunResult formalRun = new ActionEngine(TestRegistry.Create()).Run(program,
                new ActionRunOptions());
            Check.False(formalRun.Ok, "正式环境不该看到草稿子动作");
            Check.Contains(formalRun.Error ?? "", "找不到子动作", "报的是找不到");

            // 校验侧同一套顺序：草稿环境能解析，正式环境报错。
            var draftCheck = ActionValidator.Validate(program, null, DraftStore.FilesDir(caller.Id), draftCheck: true);
            Check.False(draftCheck.Issues.Any(i => i.Message.Contains("找不到子动作")),
                "草稿校验应能解析草稿子动作");
            Check.True(draftCheck.Issues.Any(i => i.Message.Contains("未采纳")),
                "草稿校验应提示这是未采纳的草稿子动作");

            var formalCheck = ActionValidator.Validate(program, null, null, draftCheck: true);
            Check.True(formalCheck.Issues.Any(i => i.Severity == IssueSeverity.error &&
                                                    i.Message.Contains("找不到子动作")),
                "没有草稿资源根时按正式库校验，找不到就报错");
        }
        finally
        {
            if (caller != null) DraftStore.Delete(caller.Id, force: true);
            if (sub != null) DraftStore.Delete(sub.Id, force: true);
        }
    });

    /// <summary>同 id 时草稿优先；采纳前 / 删除前的护栏都按「引用的是草稿」拦。</summary>
    private static void DraftSubActionGuards() => InTemp(root =>
    {
        using var subStore = SubActionStore.UseDirectoryForTests(Path.Combine(root, "subactions"));
        using var staging = DraftStore.UseDirectoryForTests(Path.Combine(root, "staging"));

        DraftMeta? sub = null;
        DraftMeta? caller = null;
        try
        {
            var formal = new SubActionDef { Id = "g1", Name = "正式版" };
            formal.Variables.Add(new VariableDef
            {
                Key = "text", Type = ValueKind.text, Direction = VariableDirection.output,
            });
            formal.Steps.Add(Step.Of("flow.set").WithText("name", "text").WithText("value", "来自正式"));
            formal.Steps.Add(Step.Of("flow.return"));
            SubActionStore.Save(formal, createNew: true);

            // 覆盖式草稿：与正式版同 id。
            sub = DraftStore.CreateSubAction("覆盖 g1", copyFromSubActionId: "g1");
            DraftStore.WriteProgram(sub.Id, SubActionProgram("来自草稿", sub));
            Check.Equal("g1", DraftStore.SubActionIdOf(sub), "覆盖式草稿沿用来源 id");

            caller = DraftStore.Create("调用方");
            string filesRoot = DraftStore.FilesDir(caller.Id);
            var program = new ActionProgram { Id = caller.Id, Name = "调用方" };
            program.Variables.Add(new VariableDef { Key = "got", Type = ValueKind.text });
            program.Steps.Add(Step.Of("sub.run").WithText("subAction", "g1").Output("text", "got"));
            DraftStore.WriteProgram(caller.Id, program);

            ActionRunResult draftRun = new ActionEngine(TestRegistry.Create()).Run(program,
                new ActionRunOptions { ResourceRoot = filesRoot });
            Check.True(draftRun.Ok, "草稿环境应跑通：" + draftRun.Error);
            Check.Equal("来自草稿", TextOf(draftRun, "got"), "同 id 时草稿优先");

            ActionRunResult formalRun = new ActionEngine(TestRegistry.Create()).Run(program,
                new ActionRunOptions());
            Check.True(formalRun.Ok, "正式环境应跑通：" + formalRun.Error);
            Check.Equal("来自正式", TextOf(formalRun, "got"), "正式环境用正式版");

            // 采纳护栏：引用的子动作还没采纳 → 拦住（这里 g1 有正式版，所以先把正式版删掉）。
            // 直接问护栏本身，不走 Promote：自测里 Promote 会写进真实动作库。
            SubActionStore.Delete("g1");
            DraftSubActionIndex.Invalidate();
            List<string> pending = DraftPromoter.PendingSubActionDrafts(program);
            Check.True(pending.Count == 1, "应认出引用了未采纳的子动作草稿：" + string.Join("、", pending));

            // 删除：还有草稿在调用它 → 拦住；force 才删得掉。
            ActionException? deleteError = null;
            try { DraftStore.Delete(sub.Id); }
            catch (ActionException ex) { deleteError = ex; }
            Check.True(deleteError != null, "被草稿引用的子动作草稿不能直接删");
            Check.Contains(deleteError?.Message ?? "", "调用这个子动作", "提示说清是谁在引用");

            DraftStore.Delete(sub.Id, force: true);
            Check.False(Directory.Exists(DraftStore.DirectoryOf(sub.Id)), "force 能删掉");
            sub = null;
        }
        finally
        {
            if (caller != null) DraftStore.Delete(caller.Id, force: true);
            if (sub != null) DraftStore.Delete(sub.Id, force: true);
            try { SubActionStore.Delete("g1"); } catch { /* 已删 */ }
        }
    });
    private static void ParamMetadata() => InTemp(root =>
    {
        using var _ = SubActionStore.UseDirectoryForTests(Path.Combine(root, "subactions"));

        // 缺省（JSON 不写 required / description）：自然默认非必填、无说明。
        var plain = SubActionStore.Deserialize("""
            {"id":"g1","name":"简单定义","variables":[{"key":"host","type":"text","direction":"input"}],"steps":[]}
            """);
        Check.False(plain.Variables[0].Required, "没写 required 默认非必填");
        Check.Equal("", plain.Variables[0].Description, "没写 description 默认空");

        var def = new SubActionDef { Id = "g2", Name = "发信" };
        def.Variables.Add(new VariableDef
        {
            Key = "服务器", Type = ValueKind.text, Direction = VariableDirection.input,
            Required = true, Description = "SMTP 服务器地址",
        });
        def.Variables.Add(new VariableDef
        {
            Key = "端口", Type = ValueKind.number, Direction = VariableDirection.input,
            Default = Value.FromNumber(465),
        });

        SubActionStore.Save(def, createNew: true);
        SubActionDef loaded = SubActionStore.Load("g2")!;
        Check.True(loaded.Variables[0].Required, "必填写盘后读回");
        Check.Equal("SMTP 服务器地址", loaded.Variables[0].Description, "说明写盘后读回");
        Check.False(loaded.Variables[1].Required, "未声明必填读回仍是非必填");
        Check.Equal("", loaded.Variables[1].Description, "未写说明读回空");

        SubActionDef clone = loaded.Clone();
        Check.True(clone.Variables[0].Required, "克隆保留必填");
        Check.Equal("SMTP 服务器地址", clone.Variables[0].Description, "克隆保留说明");

        // 文本 DSL（MCP / 草稿）也认 @required 与已有的 @description。
        var program = new ActionProgram { Name = "文本" };
        program.Variables.Add(new VariableDef
        {
            Key = "服务器", Type = ValueKind.text, Direction = VariableDirection.input,
            Required = true, Description = "SMTP 服务器地址",
        });
        program.Variables.Add(new VariableDef
        {
            Key = "端口", Type = ValueKind.number, Direction = VariableDirection.input,
            Default = Value.FromNumber(465),
        });
        string text = ProgramText.Write(program);
        Check.Contains(text, "@required", "DSL 写出必填");
        Check.Contains(text, "@description=\"SMTP 服务器地址\"", "DSL 写出说明");
        Check.True(ProgramText.TryParse(text, out ActionProgram back, out string? error),
            "DSL 应能读回：" + error);
        Check.True(back.Variables[0].Required, "DSL 读回必填");
        Check.Equal("SMTP 服务器地址", back.Variables[0].Description, "DSL 读回说明");
        Check.False(back.Variables[1].Required, "DSL 未写必填仍为 false");
    });

    private static void DynamicSpecs()
    {
        var def = new SubActionDef { Id = "s1", Name = "发信" };
        var host = new VariableDef
        {
            Key = "服务器", Type = ValueKind.text, Direction = VariableDirection.input,
            Required = true, Description = "  SMTP 服务器地址  ",
        };
        var port = new VariableDef
        {
            Key = "端口", Type = ValueKind.number, Direction = VariableDirection.input,
            Default = Value.FromNumber(465),
        };
        var blankDesc = new VariableDef
        {
            Key = "安全方式", Type = ValueKind.text, Direction = VariableDirection.input,
            Description = "   ",
        };
        def.Variables.Add(host);
        def.Variables.Add(port);
        def.Variables.Add(blankDesc);
        def.Variables.Add(new VariableDef { Key = "内部", Type = ValueKind.text, Direction = VariableDirection.local });
        def.Variables.Add(new VariableDef { Key = "结果", Type = ValueKind.text, Direction = VariableDirection.output });

        IReadOnlyList<VariableDef> inputs = SubActionParams.InputsOf(def);
        Check.Equal(3, inputs.Count, "只列输入变量");
        Check.Equal("服务器", inputs[0].Key, "保持声明顺序");

        InputSpec hostSpec = SubActionParams.SpecFor(host);
        Check.Equal("服务器（文本）", hostSpec.Label, "动态标签带类型");
        Check.True(hostSpec.Required, "动态规格带必填");
        Check.Equal("SMTP 服务器地址", hostSpec.Description, "说明去掉首尾空白");
        Check.Equal("SMTP 服务器地址", InputHint.Of(hostSpec), "写了说明就显示说明");

        InputSpec portSpec = SubActionParams.SpecFor(port);
        Check.False(portSpec.Required, "非必填不带标记");
        Check.True(portSpec.Description == null, "未写说明时规格不带说明");
        Check.Equal("数字；可用 ${变量}", InputHint.Of(portSpec), "未写说明仍显示类型提示");

        InputSpec blankSpec = SubActionParams.SpecFor(blankDesc);
        Check.True(blankSpec.Description == null, "纯空白说明按没写处理");
        Check.Equal("文本；可用 ${变量} 引用变量", InputHint.Of(blankSpec), "空白说明不显示额外文字");

        // 判空口径：空串 / 空列表算空；0 与 false 不算空；变量引用视为已填。
        Check.True(SubActionParams.IsEmptyValue(Value.FromText("")), "空文本算空");
        Check.False(SubActionParams.IsEmptyValue(Value.FromNumber(0)), "数字 0 不算空");
        Check.False(SubActionParams.IsEmptyValue(Value.FromBool(false)), "false 不算空");
        Check.True(SubActionParams.IsEmptyValue(Value.FromList()), "空列表算空");
        Check.False(SubActionParams.IsEmptyArg(StepArg.FromVar("x")), "变量引用视为已填");
        Check.False(SubActionParams.IsMissingInEditor(host, StepArg.FromText("${x}")), "模板视为已填");

        Check.True(SubActionParams.IsMissingInEditor(host, StepArg.FromText("")), "必填空着要标缺失");
        var withDefault = new VariableDef
        {
            Key = "端口", Type = ValueKind.number, Direction = VariableDirection.input,
            Required = true, Default = Value.FromNumber(465),
        };
        Check.False(SubActionParams.IsMissingInEditor(withDefault, StepArg.FromText("")),
            "有非空默认值时留空不算缺失");
        Check.True(SubActionParams.IsMissingAtRuntime(withDefault, provided: false, value: null) == false,
            "运行期省略但有默认值不算缺失");
        Check.True(SubActionParams.IsMissingAtRuntime(withDefault, provided: true, value: Value.FromText("")),
            "运行期显式传空串覆盖默认值仍算缺失");
        var requiredNumber = new VariableDef
        {
            Key = "端口", Type = ValueKind.number, Direction = VariableDirection.input,
            Required = true,
        };
        Check.True(SubActionParams.IsMissingAtRuntime(requiredNumber, provided: false, value: null),
            "必填数字没默认值、没传值算缺失（不拿 0 兜底）");
        Check.False(SubActionParams.IsMissingAtRuntime(requiredNumber, provided: true, value: Value.FromNumber(0)),
            "必填数字显式传 0 算已填");
    }

    private static void RequiredValidation()
    {
        var def = new SubActionDef { Id = "send", Name = "发信" };
        def.Variables.Add(new VariableDef
        {
            Key = "服务器", Type = ValueKind.text, Direction = VariableDirection.input, Required = true,
        });
        def.Variables.Add(new VariableDef
        {
            Key = "端口", Type = ValueKind.number, Direction = VariableDirection.input,
            Required = true, Default = Value.FromNumber(465),
        });
        def.Variables.Add(new VariableDef
        {
            Key = "备注", Type = ValueKind.text, Direction = VariableDirection.input,
        });
        def.Steps.Add(Step.Of("flow.return"));

        ActionValidationResult Validate(Step call)
        {
            var program = new ActionProgram { Id = "a1", Name = "调用方" };
            program.Variables.Add(new VariableDef { Key = "host", Type = ValueKind.text });
            program.SubActions.Add(def);
            program.Steps.Add(call);
            return ActionValidator.Validate(program);
        }

        bool HasMsg(ActionValidationResult r, string part, IssueSeverity severity =
            IssueSeverity.error) =>
            r.Issues.Any(i => i.Severity == severity && i.Message.Contains(part, StringComparison.Ordinal));

        ActionValidationResult missing = Validate(Step.Of("sub.run").WithText("subAction", "send"));
        Check.True(HasMsg(missing, "缺少必填参数「服务器」"), "没传必填输入报 error");
        Check.False(missing.Issues.Any(i => i.Message.Contains("端口", StringComparison.Ordinal)
                                             && i.Message.Contains("必填", StringComparison.Ordinal)),
            "有非空默认值的必填输入不报缺失");
        Check.False(missing.Issues.Any(i => i.Message.Contains("备注", StringComparison.Ordinal)
                                             && i.Severity == IssueSeverity.error),
            "非必填输入缺失不报 error");

        ActionValidationResult empty = Validate(Step.Of("sub.run").WithText("subAction", "send")
            .WithText("服务器", ""));
        Check.True(HasMsg(empty, "必填参数「服务器」还是空的"), "显式空串报 error");

        ActionValidationResult template = Validate(Step.Of("sub.run").WithText("subAction", "send")
            .WithText("服务器", "${host}"));
        Check.False(template.Issues.Any(i => i.Message.Contains("必填", StringComparison.Ordinal)),
            "${变量} 模板视为已填写");

        ActionValidationResult variable = Validate(Step.Of("sub.run").WithText("subAction", "send")
            .WithVar("服务器", "host"));
        Check.False(variable.Issues.Any(i => i.Message.Contains("必填", StringComparison.Ordinal)),
            "变量引用视为已填写");

        ActionValidationResult filled = Validate(Step.Of("sub.run").WithText("subAction", "send")
            .WithText("服务器", "smtp.qq.com"));
        Check.False(filled.Issues.Any(i => i.Message.Contains("必填", StringComparison.Ordinal)),
            "填了值不报必填问题");

        // 必填但显式传空串：即使有默认值也报错（空串覆盖默认值）。
        ActionValidationResult emptyWithDefault = Validate(Step.Of("sub.run").WithText("subAction", "send")
            .WithText("服务器", "x").WithText("端口", ""));
        Check.True(HasMsg(emptyWithDefault, "必填参数「端口」还是空的"),
            "有默认值的必填参数显式空串仍报错");
    }

    private static void RequiredRuntime()
    {
        ActionRunResult RunCall(SubActionDef def, Action<Step>? fill, out ActionProgram program)
        {
            program = new ActionProgram { Id = "a1", Name = "调用方" };
            program.Variables.Add(new VariableDef { Key = "got", Type = ValueKind.text });
            program.Variables.Add(new VariableDef
            {
                Key = "name", Type = ValueKind.text, Default = Value.FromText("变量值"),
            });
            program.SubActions.Add(def);
            Step call = Step.Of("sub.run").WithText("subAction", def.Id).Output("got", "got");
            fill?.Invoke(call);
            program.Steps.Add(call);
            return new ActionEngine().Run(program);
        }

        var mandatory = new SubActionDef { Id = "send", Name = "发信" };
        mandatory.Variables.Add(new VariableDef
        {
            Key = "who", Type = ValueKind.text, Direction = VariableDirection.input, Required = true,
        });
        mandatory.Variables.Add(new VariableDef
        {
            Key = "got", Type = ValueKind.text, Direction = VariableDirection.output,
        });
        mandatory.Steps.Add(Step.Of("flow.set").WithText("name", "got").WithText("value", "给 ${who}"));
        mandatory.Steps.Add(Step.Of("flow.return"));

        ActionRunResult missing = RunCall(mandatory, null, out _);
        Check.False(missing.Ok, "缺必填参数应失败");
        Check.Contains(missing.Error ?? "", "缺少必填参数", "错误说明缺必填");
        Check.Contains(missing.Error ?? "", "who", "错误点名缺哪个参数");

        ActionRunResult empty = RunCall(mandatory, call => call.In["who"] = StepArg.FromText(""), out _);
        Check.False(empty.Ok, "显式空串应失败");
        Check.Contains(empty.Error ?? "", "who", "空串错误点名参数");

        ActionRunResult template = RunCall(mandatory, call =>
        {
            call.In["who"] = StepArg.FromText("${name}");
        }, out _);
        Check.True(template.Ok, "${变量} 模板能提供值并放行：" + template.Error);
        Check.Equal("给 变量值", TextOf(template, "got"), "模板求值结果传给子动作");

        ActionRunResult fromVar = RunCall(mandatory, call =>
        {
            call.In["who"] = StepArg.FromVar("name");
        }, out _);
        Check.True(fromVar.Ok, "变量引用能提供值并放行：" + fromVar.Error);
        Check.Equal("给 变量值", TextOf(fromVar, "got"), "变量引用求值结果传给子动作");

        var withDefault = new SubActionDef { Id = "send2", Name = "带默认" };
        withDefault.Variables.Add(new VariableDef
        {
            Key = "who", Type = ValueKind.text, Direction = VariableDirection.input,
            Required = true, Default = Value.FromText("兜底"),
        });
        withDefault.Variables.Add(new VariableDef
        {
            Key = "got", Type = ValueKind.text, Direction = VariableDirection.output,
        });
        withDefault.Steps.Add(Step.Of("flow.set").WithText("name", "got").WithText("value", "${who}"));
        withDefault.Steps.Add(Step.Of("flow.return"));

        ActionRunResult defaulted = RunCall(withDefault, null, out _);
        Check.True(defaulted.Ok, "省略但有非空默认值应成功：" + defaulted.Error);
        Check.Equal("兜底", TextOf(defaulted, "got"), "默认值生效");

        ActionRunResult defaultOverridden = RunCall(withDefault,
            call => call.In["who"] = StepArg.FromText(""), out _);
        Check.False(defaultOverridden.Ok, "显式空串覆盖默认值仍算缺失");

        var requiredNumber = new SubActionDef { Id = "port", Name = "必填数字" };
        requiredNumber.Variables.Add(new VariableDef
        {
            Key = "port", Type = ValueKind.number, Direction = VariableDirection.input, Required = true,
        });
        requiredNumber.Steps.Add(Step.Of("flow.return"));
        ActionRunResult numberMissing = RunCall(requiredNumber, null, out _);
        Check.False(numberMissing.Ok, "必填数字没默认值、没传值应失败（不拿 0 兜底）");
        Check.Contains(numberMissing.Error ?? "", "port", "错误点名数字参数");
        ActionRunResult numberZero = RunCall(requiredNumber,
            call => call.In["port"] = StepArg.FromNumber(0), out _);
        Check.True(numberZero.Ok, "必填数字显式传 0 应成功：" + numberZero.Error);

        // AI 子动作试跑（草稿 / MCP）走 ValidateInputs，也必须拦下缺失的必填输入。
        ActionException noInputs = Check.Throws<ActionException>(
            () => SubActionDraftRunner.ValidateInputs(mandatory, null), "试跑缺必填参数应报错");
        Check.Contains(noInputs.Message, "缺少必填参数", "试跑错误说明缺必填");
        Check.Contains(noInputs.Message, "who", "试跑错误点名缺哪个参数");
        bool inputsOk = true;
        try
        {
            SubActionDraftRunner.ValidateInputs(withDefault, null);
            SubActionDraftRunner.ValidateInputs(mandatory,
                new Dictionary<string, Value>(StringComparer.OrdinalIgnoreCase) { ["who"] = Value.FromText("x") });
        }
        catch (ActionException)
        {
            inputsOk = false;
        }
        Check.True(inputsOk, "试跑默认值兜底与显式传值放行");
    }

    private static void InTemp(Action<string> body)
    {
        string root = Path.Combine(Path.GetTempPath(), "ltools-subaction-" + IdFactory.ShortId(4));
        Directory.CreateDirectory(root);
        try
        {
            body(root);
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); }
            catch { /* 清理失败不影响断言 */ }
        }
    }
}
