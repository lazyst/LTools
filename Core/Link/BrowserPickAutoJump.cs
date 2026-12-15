namespace LTools.Core.Link;

/// <summary>
/// 「拾取网页元素」弹窗里「自动跳转」开关的纯状态机：默认关，开关决定何时切到浏览器、结束时是否切回编辑窗口。
/// </summary>
/// <remarks>
/// 规则：打开窗口时按记住的偏好初始化（不立刻切窗口）；拾取真正开始或拾取进行中从关切到开时切浏览器；
/// 任何结束路径只处理一次，按结束时的开关状态决定是否切回编辑窗口（关着就不切回）。
/// </remarks>
internal sealed class BrowserPickAutoJump
{
    /// <summary>当前开关状态（默认关）。</summary>
    public bool Enabled { get; private set; }

    /// <summary>这次拾取是否已经结束。</summary>
    public bool Ended { get; private set; }

    /// <summary>按记住的偏好在打开窗口时初始化。</summary>
    public void Initialize(bool enabled)
    {
        Enabled = enabled;
        Ended = false;
    }

    /// <summary>
    /// 用户切换开关。返回 true = 立刻请求把浏览器切到前台
    /// （仅在拾取未结束且从关切到开时；拾取开始前的开启由 <see cref="OnPickStarted"/> 补发）。
    /// </summary>
    public bool SetEnabled(bool enabled)
    {
        bool was = Enabled;
        Enabled = enabled;
        if (!enabled || Ended || was) return false;
        return true;
    }

    /// <summary>拾取握手成功、真正进入等待点选时调用。返回 true = 请求把浏览器切到前台。</summary>
    public bool OnPickStarted()
    {
        if (Ended) return false;
        return Enabled;
    }

    /// <summary>
    /// 任意结束路径（成功 / 取消 / 失败 / 超时 / 断线 / 关闭窗口）调用。
    /// 返回 true = 按结束时的开关状态请求把编辑窗口切回前台；只返回一次 true。
    /// </summary>
    public bool OnEnded()
    {
        if (Ended) return false;
        Ended = true;
        return Enabled;
    }
}
