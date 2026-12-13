using System;
using System.IO;
using System.Text;
using LTools.Config;
using LTools.Features;

namespace LTools.Core.SelfTest;

/// <summary>
/// 自动触发的写入安全：宿主只读初始化有没有把 <c>configs/triggers.json</c> 的规则读进
/// <see cref="TriggerRegistry"/>，以及设置页整份写回时会不会把磁盘上已有的规则写成空。
/// </summary>
/// <remarks>
/// 这两条都是真缺陷的回归：宿主只读初始化漏了触发规则 → 触发页首次打开是 0 条 →
/// 任何一次保存把 <c>Rules</c> 整份写空（用户规则丢失，重启也找不回来）。
/// 只在临时目录里造配置；用户数据根一个字都不碰。
/// </remarks>
internal static class TriggerSuite
{
    public static void Register(List<SelfTestCase> cases)
    {
        cases.Add(new("triggers", "宿主只读初始化要加载触发规则（页面读到的条数 = 磁盘条数）",
            ReadOnlyInitLoadsRules));
        cases.Add(new("triggers", "页面读到 0 条后保存：拒绝写空，磁盘原有规则仍在", EmptySnapshotSaveKeepsRules));
        cases.Add(new("triggers", "用户逐条删空：来源里有这些规则，允许整份写空", DeleteAllFromLoadedPage));
        cases.Add(new("triggers", "页面来源过期：磁盘上多出页面没见过的规则时拒写", StaleSnapshotRejected));
    }

    /// <summary>一份带 3 条规则的 <c>triggers.json</c>（三种触发方式各一条）。</summary>
    private const string RulesJson = """
        {
          "SchemaVersion": 4,
          "Enabled": true,
          "Rules": [
            { "Id": "r1", "Note": "规则一", "Kind": "event", "EventType": "window.foreground",
              "Params": { "process": "chrome.exe" }, "ActionRef": "act1" },
            { "Id": "r2", "Note": "规则二", "Kind": "timer", "IntervalMs": 60000, "ActionRef": "act2" },
            { "Id": "r3", "Note": "规则三", "Kind": "startup", "DelaySeconds": 5, "ActionRef": "act3" }
          ]
        }
        """;

    private static string TempRoot(string name) =>
        Path.Combine(Path.GetTempPath(), "ltools-selftest", name + "-" + Guid.NewGuid().ToString("N")[..8]);

    /// <summary>造一份只有 <c>triggers.json</c> 的临时配置，返回锚点路径。</summary>
    private static string WriteTempConfig(string root)
    {
        string dir = ConfigBundle.ConfigDir(Path.Combine(root, "LTools.json"));
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "triggers.json"), RulesJson, new UTF8Encoding(false));
        return Path.Combine(root, "LTools.json");
    }

    private static int RulesOnDisk(string anchor) => AppConfig.Load(anchor).Triggers?.Rules.Count ?? 0;

    /// <summary>
    /// 设置页的整份写回（<see cref="TriggerStore.ReplaceRules"/>，TriggersView.Save 走的就是它）：
    /// <paramref name="origin"/> = 页面读到的那份快照，<paramref name="file"/> = 改完要写的这份。
    /// 返回拒绝原因（null = 已写）。
    /// </summary>
    private static string? SaveWholeFile(string anchor, TriggersFile origin, TriggersFile file)
        => TriggerStore.ReplaceRules(anchor, origin, file);

    /// <summary>
    /// 走**真正的**宿主只读初始化（<see cref="ConfigStore.InitializeReadOnly"/>，UiHost 启动那条路径），
    /// 不绕开它、也不手工 Load 一份：页面读什么，这里就断言什么。
    /// </summary>
    private static void ReadOnlyInitLoadsRules()
    {
        string oldPath = ConfigStore.ConfigPath;
        string root = TempRoot("triggers-ro");
        try
        {
            string anchor = WriteTempConfig(root);
            int onDisk = RulesOnDisk(anchor);
            Check.Equal(3, onDisk, "临时配置里确实是 3 条规则");

            ConfigStore.InitializeReadOnly(anchor);

            Check.Equal(onDisk, TriggerRegistry.File.Rules.Count,
                "只读初始化后注册表里的规则条数 = 磁盘条数（0 条会让触发页首开空白，保存把规则写空）");
        }
        finally
        {
            ConfigStore.UsePathOnly(oldPath);
            try { Directory.Delete(root, recursive: true); } catch { /* 临时目录删不掉不影响断言 */ }
        }
    }

    /// <summary>
    /// 复现数据丢失的那一步：页面拿到的是空快照（注册表没装载），用户随手保存一次。
    /// 期望：写被拒绝并给出理由，磁盘上那 3 条原封不动；总开关（磁盘上是开）也不能被这份
    /// 空快照的默认值（关）覆盖。
    /// </summary>
    private static void EmptySnapshotSaveKeepsRules()
    {
        string root = TempRoot("triggers-empty");
        try
        {
            string anchor = WriteTempConfig(root);
            var page = new TriggersFile();          // 页面读到 0 条：Enabled 也是默认的 false
            Check.False(page.Enabled, "空快照的总开关默认值就是关（页面会把它当成用户的选择）");

            string? reason = SaveWholeFile(anchor, new TriggersFile(), page);

            Check.True(reason != null, "空快照整份写回要被拒绝，并给出理由");
            Check.Equal(3, RulesOnDisk(anchor), "磁盘上原有 3 条规则一条没少");
            Check.True(AppConfig.Load(anchor).Triggers!.Enabled, "被拒绝的保存也不把总开关写成默认值（关）");
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    /// <summary>
    /// 反方向：页面读到了这 3 条，用户逐条删空 —— 这是**用户自己的动作**，必须写得下去。
    /// 空列表保护不能把「删掉最后一条」也挡了。
    /// </summary>
    private static void DeleteAllFromLoadedPage()
    {
        string root = TempRoot("triggers-delete");
        try
        {
            string anchor = WriteTempConfig(root);
            var origin = AppConfig.Load(anchor).Triggers!.Clone();   // 页面读到 3 条
            var page = origin.Clone();
            page.Rules.Clear();                                     // 用户逐条删空

            string? reason = SaveWholeFile(anchor, origin, page);

            Check.True(reason == null, "来源快照与磁盘一致时允许写空（用户亲手删的）");
            Check.Equal(0, RulesOnDisk(anchor), "磁盘上确实变成 0 条");
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    /// <summary>页面来源过期：磁盘上有页面没见过的一条（别处刚加），整份写回会把它抹掉 → 拒写。</summary>
    private static void StaleSnapshotRejected()
    {
        string root = TempRoot("triggers-stale");
        try
        {
            string anchor = WriteTempConfig(root);
            var now = AppConfig.Load(anchor).Triggers!.Clone();
            var origin = now.Clone();
            origin.Rules.RemoveAt(2);          // 页面读到的是旧快照（少一条）
            var page = origin.Clone();
            page.Rules[0].Note = "改过";

            string? reason = SaveWholeFile(anchor, origin, page);

            Check.True(reason != null, "页面来源与磁盘不一致时拒写");
            Check.Equal(3, RulesOnDisk(anchor), "磁盘上 3 条仍然完整");
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }
}
