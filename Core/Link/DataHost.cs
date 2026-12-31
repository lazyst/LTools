using System;
using System.Threading.Tasks;
using LTools.Config;
using LTools.Core;
using LTools.Core.Share;
using LTools.Features;
using LTools.Features.Panel;

namespace LTools.Core.Link;

/// <summary>
/// 配置文件写入的**宿主侧**：<c>configs/*.json</c> 的唯一物理写者。
/// </summary>
/// <remarks>
/// <para>
/// 收到执行器转来的域配置就落盘（<see cref="ConfigBundle.TryWriteDomainFile"/>：
/// 临时文件 + 整体替换，名字不在七个域文件白名单里直接拒绝）。
/// </para>
/// <para>
/// **写完要刷宿主自己那份运行期状态**（<see cref="RefreshRuntime"/>）：这些页面的属主已经搬进宿主
/// （设置页 / 面板 / 宏页 / 截图 Pro），文件换了而内存不换，表现就是「托盘里改了，设置页还是旧值」。
/// 反过来执行器那边由 <c>config.changed</c> 自己重读。
/// </para>
/// </remarks>
internal static class DataHost
{
    /// <summary>处理一条配置写入请求；不是该方法时返回 null（调用方回「未知命令」）。</summary>
    public static Task<LinkMessage>? TryHandleAsync(LinkMessage request)
    {
        if (request.Method != DataMethods.Write) return null;

        DataWriteRequest? req = request.Read<DataWriteRequest>();
        if (req == null) return Task.FromResult(LinkMessage.Response(request, error: "缺少参数"));

        bool written;
        try
        {
            written = ConfigBundle.TryWriteDomainFile(ConfigLocator.FindPath(), req.Name, req.Json);
            if (written)
            {
                AppLog.Info("Data", $"已写入 {req.Name}（替主程序落盘）");
                RefreshRuntime(req.Name, fromPeer: true);
            }
            else AppLog.Warn("Data", $"拒绝写入 configs/{req.Name}（不在域文件白名单里）");
        }
        catch (Exception ex)
        {
            AppLog.Warn("Data", $"写入 {req.Name} 失败：{ex.Message}");
            return Task.FromResult(LinkMessage.Response(request, new DataWriteReply(false)));
        }

        return Task.FromResult(LinkMessage.Response(request, new DataWriteReply(written)));
    }

    /// <summary>
    /// 宿主写完 <c>configs/*.json</c> 之后刷一遍**自己**的运行期缓存。
    /// </summary>
    /// <param name="name">被写的域文件名（<c>settings.json</c> 这样）。</param>
    /// <param name="fromPeer">
    /// true = 这条写入是执行器转过来的（<c>data.write</c>）；false = 宿主自己的本地写入。
    /// 两者对面板结构的含义相反，别合并。
    /// </param>
    /// <remarks>
    /// <para>
    /// **执行器那一份不用管**：宿主写完会发 <c>config.changed</c>，它在那边刷。
    /// </para>
    /// <para>
    /// 除了 <see cref="RuntimeRefresh"/> 那批「读一次就记住」的静态缓存，还有几样**宿主内存里的状态**
    /// 要跟上（漏了的表现是「托盘 / 别处改了，设置页还是旧值」）：
    /// </para>
    /// <list type="bullet">
    /// <item><c>settings.json</c> → <see cref="AppState.ApplySettings(Config.SettingsFile)"/>
    /// （延时 / 录屏默认 / 导出场景 / 终端路径）。只读这一个域，别整份 <c>AppConfig.Load</c> 去扫动作目录。</item>
    /// <item><c>panel.json</c> → 超级面板的鼠标弹出开关与阈值（托盘「启用鼠标弹出」就是这条路径）。
    /// 结构上**只有执行器写的那一份要重读**（录完键鼠回放放磁贴 / 删动作清磁贴，它改的是自己那份镜像）；
    /// 宿主自己的写入不重读——那份结构就是它刚改完的，重读反而会把正在拖的磁贴打回去。</item>
    /// </list>
    /// <para>
    /// 新增一个「宿主读一次就记住」的域状态时在这里加一行；动作 / 快捷键的悬空引用走
    /// <c>actions.changed</c> 的整份重读，不在这里。
    /// </para>
    /// </remarks>
    internal static void RefreshRuntime(string? name, bool fromPeer = false)
    {
        try
        {
            if (Same(name, "settings.json"))
            {
                SettingsFile settings = SettingsStore.Read(ConfigStore.ConfigPath);
                AppState.ApplySettings(settings);
                if (AppRole.IsUiHost)
                {
                    try
                    {
                        ShareOptions target = (settings.Share ?? new ShareOptions()).Normalized();
                        if (!ShareServer.Options.SameAs(target)) ShareServer.Apply(target);
                    }
                    catch (Exception ex)
                    {
                        AppLog.Warn("Data", $"同步共享运行状态失败：{ex.Message}");
                    }
                }
            }
            else if (Same(name, "panel.json"))
            {
                AppState.ApplySuperPanel(PanelStore.Read(ConfigStore.ConfigPath).SuperPanel);
                // 执行器改的面板结构（录完键鼠回放放磁贴 / 删动作清磁贴）：宿主这份是权威副本，要跟着换，
                // 否则下一次面板保存会把它刚放进去的磁贴覆盖掉。
                if (fromPeer) Ui.Enqueue(PanelLibrary.Reload);
            }

            RuntimeRefresh.Invalidate(name);
            ConfigStore.NotifyChanged();
        }
        catch (Exception ex)
        {
            AppLog.Warn("Data", $"刷新运行期设置失败：{ex.Message}");
        }
    }

    private static bool Same(string? name, string file) =>
        string.Equals(name, file, StringComparison.OrdinalIgnoreCase);
}
