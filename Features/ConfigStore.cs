using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using LTools.Config;
using LTools.Core;
using LTools.Core.Actions;
using LTools.Core.Ai;
using LTools.Core.Link;
using LTools.Core.Share;
using LTools.Core.Storage;
using LTools.Features.Floating;
using LTools.Features.Panel;
using LTools.Views;

namespace LTools.Features;

/// <summary>
/// 设置面板的统一配置读写入口：动作管理 / 快捷键 / 面板 / 终端路径都经由此读写
/// <see cref="AppConfig"/>、<see cref="ActionRegistry"/> 与 <see cref="HotkeyRegistry"/>。
/// </summary>
/// <remarks>
/// 动作清单与快捷键各自有属主（<see cref="ActionLibrary"/> 写 <c>actions/</c>，
/// <see cref="HotkeyStore"/> 写 <c>hotkeys.json</c>），这里不再出现「读整份 → 改 → 整份写」。
/// </remarks>
internal static class ConfigStore
{
    /// <summary>当前配置路径（ConfigLocator 解析结果）。</summary>
    public static string ConfigPath { get; private set; } = "";

    /// <summary>
    /// 配置落盘的锚点：初始化过就用它的路径，没初始化才现算（截图 Pro 那批 store 共用）。
    /// </summary>
    public static string Anchor =>
        string.IsNullOrEmpty(ConfigPath) ? ConfigLocator.FindPath() : ConfigPath;

    /// <summary>
    /// 只记路径，不加载动作 / 快捷键 / 面板、也不做修复（给界面宿主进程用）。
    /// </summary>
    /// <remarks>
    /// 助手只读写 settings 域里的 Share 段（SettingsStore 每次现读现写）。它要是也跑一遍
    /// Initialize，就会在主程序之外再扫一遍动作目录、修引用、播种快捷键——两个进程同时改同一批
    /// 文件是没必要的风险。
    /// </remarks>
    internal static void UsePathOnly(string configPath) => ConfigPath = configPath;

    /// <summary>
    /// 只读初始化（普通权限宿主用）：加载动作库 / 面板 / 快捷键，**不修引用、不播种快捷键、
    /// 不清 trash、不写任何文件**；之后的 <see cref="Save"/> 会被拒绝（写入归主程序）。
    /// </summary>
    /// <remarks>
    /// 与 <see cref="UsePathOnly"/> 的区别：那个只记路径（界面宿主只需要 settings 域）；
    /// 这个要真把面板 / 动作 / 快捷键读进内存（宿主显示面板要用），但仍然一个字都不写。
    /// 见 <c>docs/architecture.md</c> 的「一个文件一个写者」。
    /// 启动时放在后台跑（不挡链路），所以**加锁**：用户早于它打开面板 / 设置时，另一条线程会在这里等。
    /// </remarks>
    internal static void InitializeReadOnly(string configPath)
    {
        lock (InitGate)
        {
            ConfigPath = configPath;
            ActionStore.Anchor = configPath;

            AppConfig cfg = AppConfig.Load(configPath);
            ActionLibrary.LoadFrom(cfg);
            HotkeyRegistry.Load(cfg);
            // 触发页只从 TriggerRegistry 读列表（照 HotkeyRegistry）：宿主里漏了这一步，页面首开
            // 就是 0 条，之后任何一次保存都会把 configs/triggers.json 的 Rules 整份写空。
            // 这里不调 TriggerService.Reload：宿主没有排程器与事件源，只装只读快照。
            TriggerRegistry.Load(cfg);
            // 宿主也跑截图 / 录屏：延时秒数、录屏默认开关、导出场景这些「运行期缓存」要跟提权进程同源；
            // 宿主自己写完 settings.json 后再调一次（见 DataHost）。
            AppState.ApplySettings(cfg);
            PanelLibrary.LoadReadOnly(configPath);
                // 宏页（设置 → 键鼠回放，M3-5c-3b 起在宿主里）要显示热键 / 回放默认值，和回放对话框的
            // 「留空 = 跟随默认」提示同源。
            MacroSettings.Load(cfg);
            // 悬浮的**偏好**（设置 → 面板管理要编辑它、并写回 floating.json）。悬浮项本身只在
            // 执行器内存里，所以这边读进来是空的，`SavePreferences` 照常能写。
            FloatingLibrary.Initialize(configPath);
            SubActionStore.Invalidate();   // 导入备份会整份换掉 subactions/（编辑器在宿主里读）
            RuntimeRefresh.Invalidate(null); // 整份重读：截图 / 录屏设置与 state 缓存一并作废
            ReadOnly = true;
        }
    }

    private static readonly object InitGate = new();

    /// <summary>
    /// 宿主里「真的要读配置了」的那一刻（面板 / 设置窗口）：后台那次还没跑完就地补上。
    /// </summary>
    /// <remarks>
    /// 不补的话，主程序刚启动的一两秒内打开设置会看到空列表（<see cref="InitializeReadOnly"/> 还在后台跑）。
    /// 已经读好了就直接返回，不在正常路径上加锁。
    /// </remarks>
    internal static void EnsureReadOnly(string configPath)
    {
        if (ReadOnly && string.Equals(ConfigPath, configPath, StringComparison.OrdinalIgnoreCase)) return;
        InitializeReadOnly(configPath);
    }

    /// <summary>本进程是不是只读（宿主）：<see cref="Save"/> 直接拒绝，避免两个进程抢着写。</summary>
    public static bool ReadOnly { get; private set; }

    /// <summary>加载配置路径并刷新动作清单 / 快捷键 / 面板库。</summary>
    public static void Initialize(string configPath)
    {
        ConfigPath = configPath;
        // 运行时找动作私有资源（actions/<id>/files）要这条锚点；顺手清理过期的 trash。
        ActionStore.Anchor = configPath;
        ActionStore.PruneTrash(configPath);
        ActionStore.SweepEmptyActionDirs(configPath);
        // 外部编辑 / 备份导入 / 中途崩溃可能留下指向已删动作的面板槽位与快捷键：先按磁盘修好。
        ActionRemoval.RepairReferences(configPath);

        var cfg = AppConfig.Load(configPath);
        ActionLibrary.LoadFrom(cfg);
        HotkeyRegistry.Load(cfg);
        HotkeySeeding.Ensure(configPath, cfg);

        PanelLibrary.Initialize(configPath);
        // 旧面板刚迁移出来时 RepairReferences 还看不到（Panel 为 null），按内存动作清单再收一次。
        PanelLibrary.RemoveMissingActions(
            new HashSet<string>(ActionRegistry.All.Select(a => a.Id), StringComparer.Ordinal));
        // 动作目录里没人引用的模板图移进 trash（动态引用的动作整个跳过，只搬不删）。
        OrphanFiles.Collect(configPath, ActionRegistry.All);
        // 上面这轮就是今天的动作库维护：宿主的长驻维护从 24 小时后开始，不重复扫。
        Housekeeping.MarkRun();
    }

    /// <summary>重新从磁盘加载（配置已被外部对话框改写后调用）。</summary>
    public static void Reload()
    {
        var cfg = AppConfig.Load(ConfigPath);
        ApplyRuntime(cfg);
        ApplyLogging(cfg);
        RuntimeRefresh.Invalidate(null);
        PanelLibrary.Reload();
        NotifyChanged();

        // 谁是写者，就通知另一边重读：宿主写完让执行器刷新运行期状态，
        // 执行器整份换过（导入备份 / 重新加载）让宿主的只读副本作废。
        if (AppRole.IsUiHost)
        {
            // 共享服务在宿主里：整份重读（导入备份 / 重新加载）要把 settings.json 的 Share 段同步进服务实例。
            try
            {
                ShareOptions target = (cfg.Share ?? new ShareOptions()).Normalized();
                if (!ShareServer.Options.SameAs(target)) ShareServer.Apply(target);
            }
            catch (Exception ex)
            {
                AppLog.Warn("Config", $"重读后应用共享设置失败：{ex.Message}");
            }
            ConfigChangedBridge.Notify(ReloadReason);
        }
        else ConfigReloadBridge.Notify();
    }

    /// <summary>整份配置被外部替换（导入备份 / 设置页重新加载）时 <c>config.changed</c> 的 Reason。</summary>
    internal const string ReloadReason = "reload";

    /// <summary>
    /// 宿主写过 <c>configs/</c>（<c>config.changed</c>）：执行器从磁盘重读运行期状态。
    /// </summary>
    /// <param name="changedFile">
    /// 被写的域文件名（进日志与「要不要重配日志」的判断）；整份重读时为 null。
    /// </param>
    /// <remarks>
    /// 只刷「执行器自己那份运行期状态」，也不再回头通知宿主（否则就是两个进程互相叫对方重读）。
    /// 读盘在调它的 UI 线程上，几十毫秒，不影响输入。
    /// <para>
    /// **面板结构以宿主那份为准**：<c>panel.json</c> 变了就跟着重读一次（执行器这边只用它做
    /// 「删动作清磁贴 / 宏录完放磁贴 / 悬浮整组」，结构本身不在执行器里编辑）。以前这一步靠
    /// 宿主把整份面板推回来（<c>panel.replace</c>），那条路已经删了。
    /// </para>
    /// </remarks>
    internal static void ReloadRuntime(string? changedFile = null)
    {
        AppConfig cfg = AppConfig.Load(ConfigPath);
        ApplyRuntime(cfg);

        // 宿主整份换过配置（导入备份 / 重新加载）时 Reason 是 reload，
        // 不能当成某个域文件跳过面板与缓存的刷新。
        bool full = IsFullReload(changedFile);

        // 日志设置每改一次就重配会白跑一次日志清理（每次写配置都会走到这里），
        // 所以只在 settings 那个域真变过（或整份重读）时才动。
        if (full
            || string.Equals(changedFile, Path.GetFileName(ConfigBundle.SettingsPath(ConfigPath)),
                StringComparison.OrdinalIgnoreCase))
        {
            ApplyLogging(cfg);
        }

        if (full
            || string.Equals(changedFile, Path.GetFileName(ConfigBundle.PanelPath(ConfigPath)),
                StringComparison.OrdinalIgnoreCase))
        {
            PanelLibrary.Reload();
        }

        // 截图 / 录屏 / 悬浮工具条那些「读一次就记住」的设置：执行器这边也要跟着换。
        RuntimeRefresh.Invalidate(full ? null : changedFile);

        // 导入备份 / 整份重读会换掉 ai/mcp.json 与 api/api.json：按新配置重启本机两个服务（执行器专属）。
        if (full && !AppRole.IsUiHost)
        {
            McpHost.RequestRestart();
            ApiLinkHost.RequestRestart();
        }

        NotifyChanged();
    }

    /// <summary>是否整份配置重读（<c>null</c> / 空串 = 整份；<see cref="ReloadReason"/> = 导入备份 / 重新加载）。</summary>
    internal static bool IsFullReload(string? changedFile) =>
        string.IsNullOrEmpty(changedFile)
        || string.Equals(changedFile, ReloadReason, StringComparison.OrdinalIgnoreCase);

    /// <summary>把一份配置灌进运行期状态（读盘 / 首装 / 只读初始化共用的那几步）。</summary>
    private static void ApplyRuntime(AppConfig cfg)
    {
        ActionLibrary.LoadFrom(cfg);
        HotkeyRegistry.Load(cfg);          // 钩子线程下一次按键就用新组合键
        AppState.ApplySettings(cfg);       // 延时 / 录屏默认 / 导出场景 / 托盘双击…
        TriggerService.Reload(cfg.Triggers ?? new TriggersFile());
        MacroSettings.Load(cfg);
        SubActionStore.Invalidate();       // 导入备份会整份换掉 subactions/
        DraftSubActionIndex.Invalidate();  // 导入备份会整份换掉 staging/

        // 顶部运行提示总开关：执行器里的 RecordingIndicatorWindow 是静态窗口，配置热更新后
        // 立即隐藏 / 按当前状态恢复（宿主里没有这条窗口，不要碰）。
        if (!AppRole.IsUiHost) RecordingIndicatorWindow.ApplySetting();
    }

    /// <summary>
    /// 日志设置（<c>settings.json</c> 的 Logging 段）跟着配置走。
    /// </summary>
    /// <remarks>
    /// **只在执行器里配**：日志是进程级状态，宿主那份由它自己写设置时配（它带 <c>host</c> 文件标签，
    /// 两个进程共用同一个 <c>ltools-*.log</c> 会互相锁成「一行都写不进去」）。文件标签由
    /// <see cref="AppLog.Configure"/> 沿用当前值，所以这里不必知道自己在哪个文件里。
    /// </remarks>
    private static void ApplyLogging(AppConfig cfg)
    {
        if (AppRole.IsUiHost) return;

        LogConfig log = cfg.Logging ?? new LogConfig();
        AppLog.Configure(log.Enabled, log.Level, log.RetentionDays);
    }

    /// <summary>加载当前磁盘配置（不回写）。</summary>
    public static AppConfig LoadConfig() => AppConfig.Load(ConfigPath);

    /// <summary>保存动作清单（只写 actions/）。只读进程（宿主）里直接拒绝。</summary>
    public static void Save()
    {
        if (ReadOnly)
        {
            AppLog.Warn("Config", "宿主进程试图写动作清单，已拒绝（写入归主程序）");
            return;
        }

        ActionLibrary.Save(ConfigPath);
    }

    // —— 动作 CRUD 与变更广播 ——

    /// <summary>
    /// 动作 / 宏数据在设置窗口之外被改动（面板删除、录制完成、AI 采纳、删宏…）。
    /// 一次业务操作只发一次，别在每次落盘 / 切页时发（否则又回到「切页整表重建」）。
    /// 订阅者自行切到 UI 线程；本事件可能从后台线程触发。
    /// </summary>
    internal static event Action? Changed;

    /// <summary>业务操作完成后发一次变更通知（可能在后台线程，订阅端必须走 <c>Ui.Post</c>）。</summary>
    public static void NotifyChanged()
    {
        ActionReferenceIndex.Invalidate();
        Changed?.Invoke();
    }

    /// <summary>新建一个动作（自动生成 Id、图标默认为 app）。</summary>
    public static bool AddAction(ActionDto action)
    {
        if (string.IsNullOrEmpty(action.Id)) action.Id = ActionRegistry.NextId();
        if (string.IsNullOrEmpty(action.Name)) return false;
        if (string.IsNullOrEmpty(action.Icon)) action.Icon = IconCatalog.Default;
        RequireLoadedLibrary();
        ActionLibrary.Add(action);
        NotifyChanged();
        return true;
    }

    /// <summary>用传入的 ActionDto 替换清单中 Id 相同的动作（保留 Id）。</summary>
    public static void UpdateAction(ActionDto action)
    {
        if (string.IsNullOrEmpty(action.Id)) return;
        if (string.IsNullOrEmpty(action.Icon)) action.Icon = IconCatalog.Default;
        RequireLoadedLibrary();
        ActionLibrary.Replace(action);
        NotifyChanged();
    }

    /// <summary>
    /// 动作库没装载（当前进程里一份都没有）却要写：磁盘上已有的动作会被当成「已删除」搬进 trash。
    /// </summary>
    /// <remarks>
    /// 落盘是「按当前清单整目录对齐」（<c>ActionStore.SaveAll</c>），清单为空 = 其它动作全删。
    /// 自测进程、工具进程、还没调用 <c>Initialize</c> 的代码路径都会踩到，所以在写入口直接拒绝。
    /// </remarks>
    private static void RequireLoadedLibrary()
    {
        if (ActionRegistry.All.Count > 0) return;
        if (!ActionStore.HasAnyActionOnDisk(ConfigPath)) return;

        throw new ActionException(
            "动作库没有装载（当前进程里一份动作都没有），拒绝写入：这会把磁盘上已有的动作当成已删除搬进 trash。");
    }

    /// <summary>从清单删除动作（同时清掉快捷键 / 面板 / 触发规则 / 悬浮引用，并回收模板图）。</summary>
    /// <remarks>用 finally 保证通知在 <see cref="ActionRemoval.Remove"/> 全部收尾（含模板图回收）之后发出，
    /// 订阅者读到的才是新数据；回收中途抛异常也别让已建设置页停在旧快照上。</remarks>
    public static bool RemoveAction(string id)
    {
        try { return ActionRemoval.Remove(id); }
        finally { NotifyChanged(); }
    }

    /// <summary>复制动作（新 Id + 名称加「副本」，模板图 / 脚本一并带走）。</summary>
    /// <remarks>
    /// 只复制动作本体：快捷键绑定、悬浮项、触发规则都不跟过去——副本是一份新动作，
    /// 跟着绑会让一个键触发两个动作、桌面上冒出两个一模一样的悬浮按钮。
    /// </remarks>
    public static ActionDto? DuplicateAction(string id)
    {
        var copy = ActionDuplicator.Duplicate(ConfigPath, id, ActionRegistry.All.Select(a => a.Name));
        if (copy == null) return null;
        ActionLibrary.Add(copy);
        NotifyChanged();
        return copy;
    }
}
