using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using LTools.Core.Link;

namespace LTools.Features.Panel;

/// <summary>
/// 宿主侧的最新运行表（动作 Id → 份数）：面板磁贴右上角的绿色角标从这份数据来。
/// </summary>
/// <remarks>
/// 运行表在执行器里，宿主只是镜像：链路推来 <c>run.state</c> 时整份替换，宿主重启 /
/// 断线重连时由 <c>panel.snapshot</c> 的 <see cref="PanelSnapshot.Running"/> 补齐。
/// 面板开着只更新对应磁贴；待命 / 没开时留着，下一次唤起直接用。
/// </remarks>
internal static class PanelRunState
{
    private static RunTileState[] _runs = Array.Empty<RunTileState>();

    /// <summary>最新运行表（不可变快照，可在任意线程读）。</summary>
    public static IReadOnlyList<RunTileState> Current => Volatile.Read(ref _runs);

    /// <summary>整份替换；<c>null</c> / 空表示当前没有任何动作在跑。</summary>
    public static void Set(IEnumerable<RunTileState>? runs) =>
        Volatile.Write(ref _runs, runs?.ToArray() ?? Array.Empty<RunTileState>());
}
