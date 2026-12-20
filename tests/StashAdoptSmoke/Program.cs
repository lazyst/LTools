using System.IO;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using LTools.Config;
using LTools.Core.Actions;
using LTools.Features;
using LTools.Views.Controls;

namespace StashAdoptSmoke;

/// <summary>
/// 暂存区采纳的冒烟（真实数据路径，无窗口交互）：
/// 「采纳」只进动作库、「采纳到场景」顺手插磁贴、已采纳过的那份被复用（不造同名副本）、
/// 以及卡片右键菜单的三项平级结构。
/// </summary>
/// <remarks>
/// 配置与动作清单锚到 %TEMP%，草稿落在本冒烟自己的 bin 下（<c>AppPaths.DataRoot</c>），跑完即删。
/// 用反射驱动 <c>LTools.dll</c> 里的 internal 类型。
/// </remarks>
internal static class Program
{
    private const BindingFlags Any =
        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;

    private static readonly Assembly Lt = typeof(PanelConfig).Assembly;

    private const string ProgramJson = """
        {"name":"冒烟动作","steps":[{"unit":"ui.toast","in":{"text":"hi"}}]}
        """;

    private static int _pass, _fail;

    [STAThread]
    private static int Main()
    {
        Console.OutputEncoding = Encoding.UTF8;

        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/LTools;component/Themes/Modern.xaml", UriKind.Absolute),
        });

        string root = Path.Combine(Path.GetTempPath(), "ltools-stash-adopt-" + Guid.NewGuid().ToString("N")[..8]);
        string configPath = Path.Combine(root, "LTools.json");
        Directory.CreateDirectory(Path.GetDirectoryName(configPath)!);

        var configStore = Lt.GetType("LTools.Features.ConfigStore", true)!;
        var actionStore = Lt.GetType("LTools.Core.Storage.ActionStore", true)!;
        var panels = Lt.GetType("LTools.Features.Panel.PanelLibrary", true)!;
        var drafts = Lt.GetType("LTools.Core.Ai.DraftStore", true)!;
        var stashOps = Lt.GetType("LTools.Features.Panel.StashOps", true)!;
        var registry = Lt.GetType("LTools.Features.ActionRegistry", true)!;

        string oldConfig = (string)configStore.GetProperty("ConfigPath")!.GetValue(null)!;
        string oldAnchor = (string)actionStore.GetProperty("Anchor")!.GetValue(null)!;

        var createdDrafts = new List<string>();

        try
        {
            SetStatic(actionStore, "Anchor", configPath);
            Call(configStore, "Initialize", configPath);
            Call(panels, "Initialize", configPath);

            Run(root, configPath, panels, drafts, stashOps, registry, createdDrafts);
        }
        catch (Exception ex)
        {
            Check("没抛异常", false, ex.ToString());
        }
        finally
        {
            foreach (string id in createdDrafts)
            {
                try { Call(drafts, "Delete", id, false); } catch { /* 删不掉不影响结论 */ }
            }

            SetStatic(configStore, "ConfigPath", oldConfig);
            SetStatic(actionStore, "Anchor", oldAnchor);
            try { Directory.Delete(root, recursive: true); } catch { /* 临时目录 */ }
        }

        Console.WriteLine();
        Console.WriteLine($"通过 {_pass} 条 · 失败 {_fail} 条");
        return _fail == 0 ? 0 : 1;
    }

    private static void Run(string root, string configPath, Type panels, Type drafts, Type stashOps,
        Type registry, List<string> createdDrafts)
    {
        // ---- 夹具：一个全局场景 + 两个分组 ----
        var panel = (PanelConfig)Get<object?>(panels, "Current")!;
        if (panel.Global.Scenes.Count == 0)
            panel.Global.Scenes.Add(new PanelSceneDto { Id = NewId(), Name = "全局" });

        var scene = panel.Global.Scenes[0];
        while (scene.Groups.Count < 2)
            scene.Groups.Add(new PanelGroupDto { Id = NewId(), Name = "分组" + (scene.Groups.Count + 1) });

        var g1 = scene.Groups[0];
        var g2 = scene.Groups[1];
        Call(panels, "Save");

        // ---- 草稿 ----
        string draftId = CreateDraft(drafts, createdDrafts, "冒烟动作", copyFromActionId: null);

        // ---- ① 采纳到场景：进动作库 + 插进分组末尾 ----
        Call(stashOps, "Promote", draftId, "new", g1.Id, false);
        int actions = CountActions(root, configPath);
        Check(actions == 1, "采纳到场景：新建了一个动作（实际 " + actions + "）");
        Check(g1.Actions.Count == 1, "采纳到场景：分组里多了一颗磁贴");

        string actionId = g1.Actions[0];
        Check(ActionName(registry, actionId) == "冒烟动作", "磁贴上挂的是这份草稿采纳出来的动作");
        Check(PanelJsonContains(configPath, actionId), "面板结构已经落盘（panel.json 里能看到它）");

        object meta = Call(drafts, "Find", draftId)!;
        Check(Get<string?>(meta, "PromotedActionId") == actionId, "草稿记下了「已采纳到哪个动作」");

        // ---- ② 再采纳到另一个场景：复用那一份，不多造同名动作 ----
        Call(stashOps, "Promote", draftId, "new", g2.Id, false);
        Check(CountActions(root, configPath) == 1, "第二次采纳到场景：没有再新建动作");
        Check(g2.Actions.Count == 1 && g2.Actions[0] == actionId, "第二个分组里插的是同一颗动作的引用");
        Check(g1.Actions.Count == 1, "第一个分组里的引用还在");

        // ---- ③ 只「采纳」：不带分组，不应该动面板 ----
        int tilesBefore = g1.Actions.Count + g2.Actions.Count;
        Call(stashOps, "Promote", draftId, "new", null!, false);
        Check(CountActions(root, configPath) == 2, "不带场景的「采纳」照旧新建动作（另存为新动作）");
        Check(g1.Actions.Count + g2.Actions.Count == tilesBefore, "不带场景的「采纳」不往面板插磁贴");

        // ---- ④ 卡片菜单：三项平级（用一份没采纳过的草稿看第一项） ----
        var pane = new StashPane();

        string freshId = CreateDraft(drafts, createdDrafts, "菜单草稿", copyFromActionId: null);
        ContextMenu menu = BuildMenu(pane, drafts, freshId);
        var headers = Headers(menu);
        Check(headers.Contains("采纳"), "菜单有「采纳」");
        Check(headers.Contains("采纳到场景"), "菜单有「采纳到场景」");
        Check(!headers.Any(h => h.Contains("采纳为新动作")), "旧的「采纳为新动作…」已经拆掉");
        Check(!headers.Any(h => h.StartsWith("覆盖", StringComparison.Ordinal)), "没有来源动作时不出现「覆盖…」");

        var adoptNode = menu.Items.OfType<MenuItem>().First(i => (string)i.Header! == "采纳到场景");
        Check(adoptNode.Items.Count == 1, "「采纳到场景」下只有一个全局场景");
        var sceneNode = adoptNode.Items.OfType<MenuItem>().First();
        Check(sceneNode.Header as string == scene.Name, "子菜单一级是场景名");
        Check(sceneNode.Items.Count == 2, "子菜单二级是两个分组");
        Check(sceneNode.Items.OfType<MenuItem>().All(i => i.Header as string != "上下文"), "只列全局场景");

        // ---- ⑤ 已采纳过的草稿：第一项改叫「另存为新动作…」 ----
        var promotedHeaders = Headers(BuildMenu(pane, drafts, draftId));
        Check(promotedHeaders.Contains("另存为新动作"), "已采纳过：第一项叫「另存为新动作」");

        // ---- ⑥ 有来源动作：第三项是「覆盖「X」…」 ----
        string copyId = CreateDraft(drafts, createdDrafts, "副本草稿", copyFromActionId: actionId);
        var copyHeaders = Headers(BuildMenu(pane, drafts, copyId));
        Check(copyHeaders.Any(h => h == "覆盖「冒烟动作」"), "有来源动作时出现「覆盖「X」」");
        Check(copyHeaders.IndexOf("采纳") < copyHeaders.FindIndex(h => h.StartsWith("覆盖", StringComparison.Ordinal)),
            "覆盖排在采纳之后（破坏性操作不靠前）");

        // ---- ⑦ 复制动作 → 草稿：files/ 真复制过来；来源后来改过就拒绝覆盖 ----
        string actionFiles = Path.Combine(root, "actions", actionId, "files");
        Directory.CreateDirectory(actionFiles);
        File.WriteAllText(Path.Combine(actionFiles, "run.py"), "print(1)\n", new UTF8Encoding(false));

        string fileCopyId = CreateDraft(drafts, createdDrafts, "带文件副本", copyFromActionId: actionId);
        string draftFiles = (string)Call(drafts, "FilesDir", fileCopyId)!;
        Check(File.Exists(Path.Combine(draftFiles, "run.py")), "复制动作到草稿时 files/ 一起带过来");
        Check(!string.Equals(Path.GetFullPath(Path.Combine(draftFiles, "run.py")),
                Path.GetFullPath(Path.Combine(actionFiles, "run.py")), StringComparison.OrdinalIgnoreCase),
            "草稿文件是独立副本，不是指回正式动作");

        // 改了来源动作的脚本（program 不变），来源哈希含 files 变化 → 覆盖必须拦住。
        File.WriteAllText(Path.Combine(actionFiles, "run.py"), "print(2)\n", new UTF8Encoding(false));
        var promoter = Lt.GetType("LTools.Core.Ai.DraftPromoter", true)!;
        string changed = Rejects(() => Call(promoter, "Promote", fileCopyId, "replace", null!));
        Check(changed.Contains("已被修改"), "来源动作的 files 改过之后拒绝覆盖：" + changed);

        // ---- ⑧ 带生成 DLL 的草稿 → 采纳 → .ltact 导出（资产整条链路） ----
        string generated = Path.Combine(actionFiles, "generated", "assemblies");
        Directory.CreateDirectory(generated);
        File.WriteAllBytes(Path.Combine(generated, "chain.dll"), new byte[] { 0x4D, 0x5A, 1, 2, 3 });

        string dllDraftId = CreateDraft(drafts, createdDrafts, "带 DLL 的草稿", copyFromActionId: actionId);
        string draftDll = Path.Combine((string)Call(drafts, "FilesDir", dllDraftId)!,
            "generated", "assemblies", "chain.dll");
        Check(File.Exists(draftDll), "复制动作到草稿时生成 DLL 一起带过来");

        var handlers = Lt.GetType("LTools.Core.Ai.AiToolHandlers", true)!;
        var check = (Dictionary<string, object?>)Call(handlers, "StagingCheck", dllDraftId, true)!;
        Check(check.TryGetValue("ok", out object? ok) && ok is true,
            "带 DLL 的草稿过 staging_check");

        Call(stashOps, "Promote", dllDraftId, "new", null!, false);
        object dllMeta = Call(drafts, "Find", dllDraftId)!;
        string promotedId = Get<string?>(dllMeta, "PromotedActionId")!;
        string promotedDll = Path.Combine(root, "actions", promotedId,
            "files", "generated", "assemblies", "chain.dll");
        Check(File.Exists(promotedDll), "采纳后生成 DLL 跟进了正式动作");

        var backup = Lt.GetType("LTools.Core.BackupService", true)!;
        string dest = Path.Combine(root, "chain.ltact");
        Call(backup, "ExportActionAt", configPath, promotedId, dest);
        using (var zip = System.IO.Compression.ZipFile.OpenRead(dest))
        {
            Check(zip.GetEntry("action.json") != null, ".ltact 导出包含 action.json");
            Check(zip.GetEntry("files/generated/assemblies/chain.dll") != null,
                ".ltact 导出包含生成 DLL");
        }

        // ---- ⑨ 产品导入路径：ActionWrites.Import 落到动作库，素材一并搬过去 ----
        var writes = Lt.GetType("LTools.Features.ActionWrites", true)!;
        int beforeImport = CountActions(root, configPath);
        object? imported = Call(writes, "Import", dest, null!);
        Check(imported != null, "ActionWrites.Import 返回导入后的动作");
        Check(CountActions(root, configPath) == beforeImport + 1, "导入后动作数 +1");
        if (imported != null)
        {
            string importedId = Get<string>(imported, "Id");
            Check(importedId != promotedId, "导入换新 Id");
            Check(File.Exists(Path.Combine(root, "actions", importedId,
                    "files", "generated", "assemblies", "chain.dll")),
                "导入动作带着生成 DLL");
        }

        // ---- ⑩ 导出「tt」→ 删掉 → 导入：本机没重名就该还原成「tt」，不是「tt 副本」 ----
        var tt = new ActionDto
        {
            Name = "tt",
            Icon = "app",
            Program = new ActionProgram { Name = "tt", Icon = "app" },
        };
        object? addedTt = Call(writes, "Add", tt, null!);
        Check(addedTt is true, "先建一个叫 tt 的动作");
        string ttId = Get<string>(tt, "Id");
        string ttPack = Path.Combine(root, "tt.ltact");
        Call(backup, "ExportActionAt", configPath, ttId, ttPack);
        Call(writes, "Delete", ttId, null!);

        object? importedTt = Call(writes, "Import", ttPack, null!);
        Check(importedTt != null && Get<string>(importedTt, "Name") == "tt",
            "删掉源动作后导入保留原名（实际 " + (importedTt == null ? "(失败)" : Get<string>(importedTt, "Name")) + "）");

        // ---- ⑪ 设置「动作 · 暂存区」页：一行一份草稿的列表 + 完整行菜单 + 删除后刷新 ----
        string settingsDraftId = CreateDraft(drafts, createdDrafts, "设置页草稿", copyFromActionId: actionId);
        object subMeta = Call(drafts, "CreateSubAction", "设置页子动作", null, null!, "user")!;
        string settingsSubId = Get<string>(subMeta, "Id");
        createdDrafts.Add(settingsSubId);

        var stashView = new StashSettingsView();
        stashView.Reload();
        var stashGrid = (DataGrid)stashView.FindName("DraftList")!;
        Check(stashGrid.Columns.Count == 7, "设置暂存区页：列表 7 列（含批量勾选列；实际 " + stashGrid.Columns.Count + "）");
        Check(stashGrid.Columns.Select(c => c.Header?.ToString() ?? "").SequenceEqual(
                new[] { "", "草稿", "类型", "状态", "来源", "更新时间", "操作" }),
            "设置暂存区页：列标题与顺序");

        object? settingsRow = RowOf(stashGrid, settingsDraftId);
        object? settingsSubRow = RowOf(stashGrid, settingsSubId);
        Check(settingsRow != null, "设置暂存区页：动作草稿出现在列表里");
        Check(settingsSubRow != null, "设置暂存区页：子动作草稿出现在列表里");

        if (settingsRow != null)
        {
            var rowMenu = BuildRowMenu(stashView, settingsRow);
            var rowHeaders = Headers(rowMenu);
            Check(rowHeaders.Contains("在编辑器中打开"), "设置暂存区页：行菜单有「在编辑器中打开」");
            Check(rowHeaders.Contains("试运行"), "设置暂存区页：行菜单有「试运行」");
            Check(rowHeaders.Contains("采纳"), "设置暂存区页：行菜单有「采纳」");
            Check(rowHeaders.Contains("采纳到场景"), "设置暂存区页：行菜单有「采纳到场景」");
            Check(rowHeaders.Any(h => h == "覆盖「冒烟动作」"), "设置暂存区页：行菜单有「覆盖来源」");
            Check(rowHeaders.Contains("打开草稿目录"), "设置暂存区页：行菜单有「打开草稿目录」");
            Check(rowHeaders.Contains("删除草稿"), "设置暂存区页：行菜单有「删除草稿」");
            Check(rowHeaders.Contains("刷新"), "设置暂存区页：行菜单有「刷新」");
        }
        if (settingsSubRow != null)
        {
            var subHeaders = Headers(BuildRowMenu(stashView, settingsSubRow));
            Check(subHeaders.Contains("采纳为公共子动作"), "设置暂存区页：子动作行菜单有「采纳为公共子动作」");
            Check(subHeaders.Contains("删除草稿"), "设置暂存区页：子动作行菜单有「删除草稿」");
        }

        // ---- ⑫ 设置「动作 · 暂存区」批量管理：进入 / 全选 / 取消不生效 / 批量删除 2 项 ----
        string batchA = CreateDraft(drafts, createdDrafts, "批量草稿甲", copyFromActionId: actionId);
        string batchB = CreateDraft(drafts, createdDrafts, "批量草稿乙", copyFromActionId: actionId);
        stashView.Reload();

        var batchToggle = (Button)stashView.FindName("BatchToggleButton")!;
        var batchBar = (FrameworkElement)stashView.FindName("BatchBar")!;
        var batchCount = (TextBlock)stashView.FindName("BatchCountText")!;
        var batchAll = (Button)stashView.FindName("BatchAllButton")!;
        var batchDelete = (Button)stashView.FindName("BatchDeleteButton")!;
        var pickColumn = stashGrid.Columns[0];
        var countText = (TextBlock)stashView.FindName("CountText")!;

        Check(batchBar.Visibility == Visibility.Collapsed && pickColumn.Visibility == Visibility.Collapsed,
            "暂存区批量管理默认收起（工具栏 / 勾选列不露出）");
        Check(!batchDelete.IsEnabled, "未进入批量管理时「批量删除」禁用");

        ClickButton(batchToggle);
        Check((string)batchToggle.Content == "完成", "点「批量管理」进入后按钮变「完成」");
        Check(batchBar.Visibility == Visibility.Visible && pickColumn.Visibility == Visibility.Visible,
            "进入批量管理后露出批量栏与勾选列");
        Check(batchCount.Text == "已选 0 项" && !batchDelete.IsEnabled, "刚进入：已选 0 项，批量删除禁用");

        int totalRows = stashGrid.Items.Count;
        ClickButton(batchAll);
        Check(batchCount.Text == $"已选 {totalRows} 项" && (string)batchAll.Content == "取消全选",
            "全选当前列表把当前列表全勾上，按钮变「取消全选」");
        ClickButton(batchAll);
        Check(batchCount.Text == "已选 0 项" && (string)batchAll.Content == "全选当前列表",
            "再点一次取消全选");

        Check(stashGrid.Items.Cast<object>().Any(r => Get<string>(r, "Id") == batchA)
              && stashGrid.Items.Cast<object>().Any(r => Get<string>(r, "Id") == batchB),
            "两份批量草稿都在列表里");

        object rowA = RowOf(stashGrid, batchA)!;
        object rowB = RowOf(stashGrid, batchB)!;
        InvokeStashPick(stashView, rowA, true);
        InvokeStashPick(stashView, rowB, true);
        Check(batchCount.Text == "已选 2 项" && batchDelete.IsEnabled, "勾两行：已选 2 项，批量删除可用");

        // 取消确认：一条都不能动，选择也还在。
        AutoConfirm("CancelBtn");
        ClickButton(batchDelete);
        Check(RowOf(stashGrid, batchA) != null && RowOf(stashGrid, batchB) != null,
            "取消确认：两份草稿都还在");
        Check(batchCount.Text == "已选 2 项" && batchBar.Visibility == Visibility.Visible,
            "取消确认：选择与批量态原样保留");

        // 确认删除：两份都删掉，退出批量管理，计数与列表刷新。
        int beforeCount = CountDrafts(drafts);
        AutoConfirm("OkBtn");
        ClickButton(batchDelete);
        Check(RowOf(stashGrid, batchA) == null && RowOf(stashGrid, batchB) == null,
            "批量删除：两份草稿从列表消失");
        Check(!Directory.Exists((string)Call(drafts, "DirectoryOf", batchA)!)
              && !Directory.Exists((string)Call(drafts, "DirectoryOf", batchB)!),
            "批量删除：两份草稿目录也从磁盘删掉");
        Check(batchBar.Visibility == Visibility.Collapsed && (string)batchToggle.Content == "批量管理",
            "删完退出批量管理");
        Check(CountDrafts(drafts) == beforeCount - 2, "批量删除后暂存区草稿数 -2");
        Check(countText.Text.Contains($"共 {beforeCount - 2} 份草稿"), "列表计数跟着刷新：" + countText.Text);
        createdDrafts.Remove(batchA);
        createdDrafts.Remove(batchB);

        Call(drafts, "Delete", settingsDraftId, false);
        createdDrafts.Remove(settingsDraftId);
        Call(drafts, "Delete", settingsSubId, false);
        createdDrafts.Remove(settingsSubId);
        stashView.Reload();
        Check(RowOf(stashGrid, settingsDraftId) == null, "设置暂存区页：删除后刷新，动作草稿行消失");
        Check(RowOf(stashGrid, settingsSubId) == null, "设置暂存区页：删除后刷新，子动作草稿行消失");

        RunMcpAdopt(root, configPath, panels, drafts, stashOps, registry, handlers, createdDrafts,
            scene.Id, g1.Id, actionId);
    }

    /// <summary>
    /// P3 扩展：配置补丁建场景 / 分组 / 移动磁贴，MCP <c>staging_adopt</c> 采纳并落位，
    /// 与用户侧 <c>StashOps.Promote</c> 对照，再用真 WPF 面板分组视图确认新磁贴渲染。
    /// </summary>
    private static void RunMcpAdopt(string root, string configPath, Type panels, Type drafts, Type stashOps,
        Type registry, Type handlers, List<string> created, string existingSceneId, string existingGroupId,
        string sourceActionId)
    {
        // ---- ① ltools_config_patch：新建全局场景（补默认组）+ 再建目标分组，把旧磁贴 move 进来 ----
        Dictionary<string, object?> addedScene = (Dictionary<string, object?>)Call(handlers, "ConfigPatch",
            "panel", Ops("""[{"op":"add","path":"/panel/global/scenes/-","value":{"name":"MCP 冒烟场景"}}]"""),
            null, "stash-mcp-scene")!;
        var sceneAssigned = (List<Dictionary<string, object?>>)addedScene["assigned"]!;
        string newSceneId = (string)sceneAssigned.First(row => (string?)row["kind"] == "scene"
            && ((string?)row["path"] ?? "").StartsWith("/panel/global/scenes/", StringComparison.Ordinal))["id"]!;
        string defaultGroupId = (string)sceneAssigned.First(row => (string?)row["kind"] == "group"
            && (string?)row["parentId"] == newSceneId)["id"]!;
        Check(newSceneId.Length > 0 && defaultGroupId.Length > 0, "config_patch 新建场景并由服务端补默认分组");

        string addGroupOps = "[{\"op\":\"add\",\"path\":\"/panel/global/scenes/@" + newSceneId +
                             "/groups/-\",\"value\":{\"name\":\"MCP 落位分组\"}}," +
                             "{\"op\":\"replace\",\"path\":\"/panel/global/activeSceneId\",\"value\":\"" +
                             newSceneId + "\"}]";
        Dictionary<string, object?> addedGroup = (Dictionary<string, object?>)Call(handlers, "ConfigPatch",
            "panel", Ops(addGroupOps), null, "stash-mcp-group")!;
        var groupAssigned = (List<Dictionary<string, object?>>)addedGroup["assigned"]!;
        string targetGroupId = (string)groupAssigned.First(row => (string?)row["kind"] == "group")["id"]!;
        Check(targetGroupId.Length > 0 && Call(panels, "FindGroup", targetGroupId) != null,
            "config_patch 新建目标分组并重载 PanelLibrary");

        string moveOps = "[{\"op\":\"move\",\"from\":\"/panel/global/scenes/@" + existingSceneId +
                         "/groups/@" + existingGroupId + "/actions/@" + sourceActionId +
                         "\",\"path\":\"/panel/global/scenes/@" + newSceneId +
                         "/groups/@" + defaultGroupId + "/actions/-\"}]";
        Call(handlers, "ConfigPatch", "panel", Ops(moveOps), null, "stash-mcp-move");
        object movedGroup = Call(panels, "FindGroup", defaultGroupId)!;
        object oldGroup = Call(panels, "FindGroup", existingGroupId)!;
        Check(Get<List<string>>(movedGroup, "Actions").Contains(sourceActionId)
              && !Get<List<string>>(oldGroup, "Actions").Contains(sourceActionId)
              && PanelJsonContains(configPath, sourceActionId),
            "config_patch move 把磁贴从旧分组移到新分组场景并落盘");

        // ---- ② ltools_staging_adopt：新建动作并落位到目标分组 ----
        string mcpDraftId = CreateDraft(drafts, created, "MCP 采纳动作", copyFromActionId: null);
        string mcpRevision = (string)Call(drafts, "ComputeRevision", mcpDraftId)!;
        Call(handlers, "StagingSave", mcpDraftId, mcpRevision, null, null);
        int actionsBefore = CountActions(root, configPath);
        Dictionary<string, object?> adopted = (Dictionary<string, object?>)Call(handlers, "StagingAdopt",
            mcpDraftId, "new", null, targetGroupId, "stash-mcp-adopt")!;
        string mcpActionId = (string)adopted["actionId"]!;
        var placed = (Dictionary<string, object?>)adopted["placed"]!;
        Check(adopted["kind"] as string == "action" && adopted["created"] is true
              && (string?)placed["groupId"] == targetGroupId
              && (string?)placed["groupName"] == "MCP 落位分组",
            "staging_adopt(new, groupId) 新建动作并落位到配置补丁建的分组");
        Check(CountActions(root, configPath) == actionsBefore + 1
              && ActionName(registry, mcpActionId) == "冒烟动作"
              && PanelJsonContains(configPath, mcpActionId),
            "MCP 采纳后正式动作进 ActionRegistry 且 panel.json 里有磁贴");
        object mcpMeta = Call(drafts, "Find", mcpDraftId)!;
        Check(Get<string?>(mcpMeta, "PromotedActionId") == mcpActionId
              && Get<string?>(mcpMeta, "PromotedAt") != null,
            "MCP 采纳后草稿记下 PromotedActionId / PromotedAt");
        Check(Get<List<string>>(Call(panels, "FindGroup", targetGroupId)!, "Actions").Contains(mcpActionId),
            "目标分组引用里含 MCP 采纳的动作");

        // 同内容再次 adopt(new) → 复用，不多建动作、不重复插磁贴。
        Dictionary<string, object?> again = (Dictionary<string, object?>)Call(handlers, "StagingAdopt",
            mcpDraftId, "new", null, targetGroupId, null)!;
        Check(again.TryGetValue("reused", out object? againReused) && againReused is true
              && (string?)again["actionId"] == mcpActionId
              && CountActions(root, configPath) == actionsBefore + 1
              && Get<List<string>>(Call(panels, "FindGroup", targetGroupId)!, "Actions")
                  .Count(id => id == mcpActionId) == 1,
            "同内容再次 staging_adopt 复用同一动作且不重复加磁贴");

        // ---- ③ 对照用户侧 StashOps.Promote：产物形态一致（新动作 / 登记 / 落位） ----
        string uiDraftId = CreateDraft(drafts, created, "UI 采纳动作", copyFromActionId: null);
        Call(stashOps, "Promote", uiDraftId, "new", targetGroupId, false);
        object uiMeta = Call(drafts, "Find", uiDraftId)!;
        string uiActionId = Get<string?>(uiMeta, "PromotedActionId") ?? "";
        Check(CountActions(root, configPath) == actionsBefore + 2
              && uiActionId.Length > 0 && uiActionId != mcpActionId
              && ActionName(registry, uiActionId) == "冒烟动作",
            "StashOps.Promote(new) 同样新建独立动作");
        Check(Get<string?>(uiMeta, "PromotedAt") != null
              && Get<List<string>>(Call(panels, "FindGroup", targetGroupId)!, "Actions").Contains(uiActionId)
              && PanelJsonContains(configPath, uiActionId),
            "StashOps.Promote 的登记与落位和 MCP staging_adopt 同形");

        // ---- ④ 真 WPF 面板分组视图：新采纳磁贴真的建出来 ----
        Window? panelWin = null;
        try
        {
            Type panelWinType = Lt.GetType("LTools.Views.SuperPanelWindow", true)!;
            panelWin = (Window)Activator.CreateInstance(panelWinType, Any, null,
                new object?[] { null, 0, 0 }, null)!;
            panelWin.ShowInTaskbar = false;
            panelWin.WindowStartupLocation = WindowStartupLocation.Manual;
            panelWin.Left = 80;
            panelWin.Top = 80;
            panelWin.Width = 760;
            panelWin.Height = 560;
            panelWin.Show();
            Pump(panelWin, 220);

            bool tileRendered = false;
            string? tileName = null;
            if (panelWinType.GetField("_tiles", Any)?.GetValue(panelWin) is System.Collections.IEnumerable tiles)
            {
                foreach (Button button in tiles.OfType<Button>())
                {
                    object? tag = button.Tag;
                    string? actionId = tag?.GetType().GetProperty("ActionId")?.GetValue(tag) as string;
                    object? group = tag?.GetType().GetProperty("Group")?.GetValue(tag);
                    string? groupId = group?.GetType().GetProperty("Id")?.GetValue(group) as string;
                    if (actionId == mcpActionId && groupId == targetGroupId && button.IsVisible)
                    {
                        tileRendered = true;
                        tileName = button.Content?.ToString();
                        break;
                    }
                }
            }
            Check(tileRendered, "真 WPF 面板分组视图渲染出新采纳的磁贴" +
                                (tileName == null ? "（没在 _tiles 里找到目标分组 / 动作的可见磁贴）" : ""));
        }
        finally
        {
            if (panelWin != null)
            {
                panelWin.Close();
                Pump(null, 60);
            }
        }
    }

    private static JsonElement Ops(string json)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    private static void Pump(Window? window, int ms)
    {
        Dispatcher dispatcher = window?.Dispatcher ?? Dispatcher.CurrentDispatcher;
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(ms), DispatcherPriority.Background,
            (_, _) => frame.Continue = false, dispatcher);
        timer.Start();
        Dispatcher.PushFrame(frame);
        timer.Stop();
    }

    private static void ClickButton(Button button) =>
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void InvokeStashPick(StashSettingsView view, object row, bool on)
    {
        var method = view.GetType().GetMethod("StashPick_Click", Any)
                     ?? throw new InvalidOperationException("没找到 StashSettingsView.StashPick_Click");
        var box = new CheckBox { DataContext = row, IsChecked = on };
        method.Invoke(view, new object?[] { box, new RoutedEventArgs() });
    }

    private static void AutoConfirm(string buttonName)
    {
        DispatcherTimer? timer = null;
        timer = new DispatcherTimer(TimeSpan.FromMilliseconds(80), DispatcherPriority.Send, (_, _) =>
        {
            Window? dialog = Application.Current.Windows.OfType<Window>()
                .FirstOrDefault(w => w.GetType().Name == "ConfirmDialog");
            if (dialog == null) return;
            timer!.Stop();
            var target = (Button)dialog.FindName(buttonName);
            target?.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }, Dispatcher.CurrentDispatcher);
        timer.Start();
    }

    private static int CountDrafts(Type drafts)
    {
        object list = Call(drafts, "List")!;
        return ((System.Collections.IEnumerable)list).Cast<object>().Count();
    }

    private static object? RowOf(DataGrid grid, string id) =>
        grid.Items.Cast<object>().FirstOrDefault(r =>
            r.GetType().GetProperty("Id", Any)?.GetValue(r) as string == id);

    private static ContextMenu BuildRowMenu(StashSettingsView view, object row)
    {
        var method = view.GetType().GetMethod("BuildRowMenu", Any)
                     ?? throw new InvalidOperationException("没找到 StashSettingsView.BuildRowMenu");
        return (ContextMenu)method.Invoke(view, new[] { row })!;
    }

    private static string CreateDraft(Type drafts, List<string> created, string title, string? copyFromActionId)
    {
        object meta = Call(drafts, "Create", title, null, copyFromActionId, "user")!;
        string id = Get<string>(meta, "Id");
        created.Add(id);

        // 草稿内容直接写 program.json（revision 从文件内容重算，和 agent 用 fs 改文件是同一条路）。
        File.WriteAllText((string)Call(drafts, "ProgramPath", id)!, ProgramJson, new UTF8Encoding(false));
        return id;
    }

    private static ContextMenu BuildMenu(StashPane pane, Type drafts, string draftId)
    {
        var snapshot = Call(drafts, "Read", draftId)!;
        object? program = Get<object?>(snapshot, "Program");
        object meta = Call(drafts, "Find", draftId)!;

        var method = pane.GetType().GetMethod("BuildCardMenu", Any)
                     ?? throw new InvalidOperationException("没找到 StashPane.BuildCardMenu");
        return (ContextMenu)method.Invoke(pane, new[] { meta, program })!;
    }

    private static List<string> Headers(ContextMenu menu) =>
        menu.Items.OfType<MenuItem>()
            .Select(i => i.Header as string ?? i.Header?.ToString() ?? "")
            .ToList();

    private static int CountActions(string root, string configPath) =>
        Directory.Exists(Path.Combine(root, "actions"))
            ? Directory.GetDirectories(Path.Combine(root, "actions")).Length
            : 0;

    private static string? ActionName(Type registry, string actionId)
    {
        object? action = Call(registry, "FindById", actionId);
        return action == null ? null : Get<string?>(action, "Name");
    }

    private static bool PanelJsonContains(string configPath, string actionId)
    {
        // 锚点是 <root>/LTools.json，域文件在它同级的 configs/ 下。
        string path = Path.Combine(Path.GetDirectoryName(configPath)!, "configs", "panel.json");
        return File.Exists(path) && File.ReadAllText(path).Contains(actionId, StringComparison.Ordinal);
    }

    private static string NewId()
    {
        var factory = Lt.GetType("LTools.Core.IdFactory", true)!;
        var method = factory.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
            .First(m => m.Name == "NewId");
        var args = method.GetParameters().Select(_ => (object?)null).ToArray();
        return (string)method.Invoke(null, args)!;
    }

    // ===== 反射小工具 =====

    private static object? Call(Type type, string name, params object?[] args)
    {
        var methods = type.GetMethods(Any).Where(m => m.Name == name).ToList();
        var method = methods.FirstOrDefault(m => m.GetParameters().Length == args.Length)
                     ?? throw new InvalidOperationException($"{type.Name}.{name} 没有 {args.Length} 个参数的版本");
        return method.Invoke(null, args);
    }

    private static T Get<T>(object target, string property)
    {
        // target 可以是实例，也可以是 Type（取静态属性）；别用 GetType() 去取静态属性——那会拿到 RuntimeType。
        bool isStatic = target is Type;
        Type type = isStatic ? (Type)target : target.GetType();
        return (T)type.GetProperty(property, Any)!.GetValue(isStatic ? null : target)!;
    }

    private static void SetStatic(Type type, string property, object? value) =>
        type.GetProperty(property, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)!
            .SetValue(null, value);

    private static string Rejects(Action action)
    {
        try { action(); }
        catch (TargetInvocationException ex) when (ex.InnerException != null)
        {
            return ex.InnerException.GetType().Name + "：" + ex.InnerException.Message;
        }
        catch (Exception ex) { return ex.GetType().Name + "：" + ex.Message; }
        return "（没有报错）";
    }

    private static void Check(string name, bool ok, string? detail = null)    {
        if (ok) _pass++;
        else _fail++;
        Console.WriteLine((ok ? "[PASS] " : "[FAIL] ") + name + (ok || detail == null ? "" : "：" + detail));
    }

    private static void Check(bool ok, string name) => Check(name, ok);
}
