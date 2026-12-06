namespace LTools.Core.Running;

/// <summary>这次运行为什么结束。只用于收尾与值守判断，不参与引擎控制。</summary>
public enum RunStopReason
{
    none,

    /// <summary>用户按停止 / 面板停止 / 运行列表停止。</summary>
    user,

    /// <summary>动作里的 <c>flow.stop</c>。</summary>
    flowStop,

    /// <summary>步数 / 时长 / 循环轮次预算耗尽。</summary>
    budget,

    /// <summary>父运行停止，级联停止。</summary>
    parent,

    /// <summary>值守托管主动停止（关闭值守 / 重启前清理）。</summary>
    supervisor,

    /// <summary>普通失败。</summary>
    failed,

    /// <summary>线程没启动起来。</summary>
    startFailed,

    /// <summary>应用退出。</summary>
    appExit,

    /// <summary>还没开跑就被撤销。</summary>
    cancelled,
}
