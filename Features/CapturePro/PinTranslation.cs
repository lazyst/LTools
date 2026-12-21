using System;
using System.Collections.Generic;
using System.Globalization;

namespace LTools.Features.CapturePro;

/// <summary>贴图翻译的阶段（菜单 / 状态条据此给动作与文案）。</summary>
internal enum PinTranslationPhase
{
    /// <summary>还没翻译过（没有会话）。</summary>
    Idle,

    /// <summary>翻译进行中（识别中 / 流式中）。</summary>
    Running,

    /// <summary>全部单元完成。</summary>
    Completed,

    /// <summary>部分失败 / 取消（有已完成单元，也有未完成单元）。</summary>
    Partial,

    /// <summary>一个都没完成（全部失败）。</summary>
    Failed,

    /// <summary>用户取消（已完成的保留）。</summary>
    Cancelled,
}

/// <summary>贴图翻译的视图：原文文字层 / 译文层。</summary>
internal enum PinTranslationView
{
    Source,
    Translation,
}

/// <summary>贴图翻译菜单的展示状态（纯数据，便于自测与菜单共用一份口径）。</summary>
internal readonly record struct PinTranslationMenuState(
    string PrimaryLabel,
    string StatusText,
    bool PrimaryEnabled,
    bool ShowTranslationVisible,
    bool ShowTranslationChecked,
    bool RetryVisible,
    string RetryLabel,
    bool RestartVisible);

/// <summary>
/// 贴图翻译的纯逻辑状态机：原文 / 译文切换、进行中、失败、重试。
/// </summary>
/// <remarks>
/// 真窗口 <see cref="Views.CapturePro.CapturePinWindow"/> 只负责把
/// <see cref="TranslationSessionSnapshot"/> 喂进 <see cref="Apply"/>，菜单、状态行与「重试未完成」
/// 的可用性都读这里；不碰 WPF / 网络，<c>--selftest</c> 直接断言全部切换路径。
/// </remarks>
internal sealed class PinTranslationState
{
    public PinTranslationPhase Phase { get; private set; } = PinTranslationPhase.Idle;

    public PinTranslationView View { get; private set; } = PinTranslationView.Source;

    /// <summary>文字层（原文或译文）当前是否铺在贴图上。</summary>
    public bool LayerVisible { get; private set; }

    public int Total { get; private set; }

    public int Completed { get; private set; }

    public int Failed { get; private set; }

    public int Cancelled { get; private set; }

    public int Pending { get; private set; }

    public int Streaming { get; private set; }

    /// <summary>还没完成的单元数（失败 / 取消 / 待派发 / 流式中）。</summary>
    public int Unfinished => Math.Max(0, Total - Completed);

    public bool HasSession => Phase != PinTranslationPhase.Idle;

    /// <summary>当前显示译文（原文 / 译文切换的判定）。</summary>
    public bool ViewingTranslation => HasSession && View == PinTranslationView.Translation && LayerVisible;

    /// <summary>有会话就能切到译文层（进行中 / 部分失败也有可看的层，失败单元标红）。</summary>
    public bool CanShowTranslation => HasSession && Total > 0;

    /// <summary>进入一次新的翻译：立刻切到译文视图（流式增量随后来）。</summary>
    public void Begin(int total)
    {
        Total = Math.Max(0, total);
        Completed = Failed = Cancelled = Pending = Streaming = 0;
        Pending = Total;
        Phase = PinTranslationPhase.Running;
        View = PinTranslationView.Translation;
        LayerVisible = true;
    }

    /// <summary>用会话快照推进状态机（运行中 / 完成 / 部分失败 / 全失败 / 取消）。</summary>
    public void Apply(TranslationSessionSnapshot snapshot)
    {
        Total = snapshot.Texts.Count;
        Completed = snapshot.Completed;
        Failed = snapshot.Failed;
        Pending = snapshot.Pending;
        Streaming = snapshot.Streaming;
        Cancelled = snapshot.States.Count - Completed - Failed - Pending - Streaming;
        Phase = snapshot.State switch
        {
            TranslationSessionState.Running => PinTranslationPhase.Running,
            TranslationSessionState.Completed => PinTranslationPhase.Completed,
            TranslationSessionState.Cancelled => PinTranslationPhase.Cancelled,
            TranslationSessionState.Failed => PinTranslationPhase.Failed,
            TranslationSessionState.Partial => Completed > 0 ? PinTranslationPhase.Partial : PinTranslationPhase.Failed,
            _ => PinTranslationPhase.Failed,
        };
    }

    /// <summary>用户取消在途（已完成的保留；没有会话时什么也不做）。</summary>
    public void Cancel()
    {
        if (Phase == PinTranslationPhase.Running) Phase = PinTranslationPhase.Cancelled;
    }

    /// <summary>重试未完成单元：会话已重新派发（仍是 Running，等快照回调推进）。</summary>
    public void MarkRetry()
    {
        if (HasSession) Phase = PinTranslationPhase.Running;
    }

    public void ShowTranslation()
    {
        if (HasSession) View = PinTranslationView.Translation;
    }

    public void ShowSource()
    {
        View = PinTranslationView.Source;
    }

    public void EnterLayer() => LayerVisible = true;

    public void ExitLayer() => LayerVisible = false;

    /// <summary>换图 / 关闭 / 清空：回到没翻译过。</summary>
    public void Reset()
    {
        Phase = PinTranslationPhase.Idle;
        View = PinTranslationView.Source;
        LayerVisible = false;
        Total = Completed = Failed = Cancelled = Pending = Streaming = 0;
    }

    /// <summary>菜单展示状态（主按钮文案 / 状态行 / 切译文 / 重试 / 重新翻译）。</summary>
    public PinTranslationMenuState Menu()
    {
        string primary = Phase switch
        {
            PinTranslationPhase.Running => "取消翻译",
            PinTranslationPhase.Completed => "重新翻译",
            PinTranslationPhase.Partial or PinTranslationPhase.Failed or PinTranslationPhase.Cancelled
                when Unfinished > 0 => string.Format(CultureInfo.CurrentCulture, "重试未完成 ({0})", Unfinished),
            _ => "翻译",
        };

        string status = Phase switch
        {
            PinTranslationPhase.Idle => "还没翻译",
            PinTranslationPhase.Running => string.Format(CultureInfo.CurrentCulture,
                "正在翻译 · 完成 {0}/{1} · 失败 {2}", Completed, Total, Failed),
            PinTranslationPhase.Completed => string.Format(CultureInfo.CurrentCulture,
                "已翻译 {0}/{1}", Completed, Total),
            PinTranslationPhase.Partial => string.Format(CultureInfo.CurrentCulture,
                "完成 {0}/{1} · {2} 个未完成（可重试）", Completed, Total, Unfinished),
            PinTranslationPhase.Failed => string.Format(CultureInfo.CurrentCulture,
                "翻译失败 · {0} 个未完成（可重试）", Unfinished),
            PinTranslationPhase.Cancelled => string.Format(CultureInfo.CurrentCulture,
                "已取消 · 完成 {0}/{1}（可继续）", Completed, Total),
            _ => "",
        };

        bool retry = Phase is PinTranslationPhase.Partial or PinTranslationPhase.Failed or PinTranslationPhase.Cancelled
                     && Unfinished > 0;
        bool restart = Phase is PinTranslationPhase.Completed or PinTranslationPhase.Partial
                       or PinTranslationPhase.Failed or PinTranslationPhase.Cancelled;
        return new PinTranslationMenuState(
            PrimaryLabel: primary,
            StatusText: status,
            PrimaryEnabled: true,
            ShowTranslationVisible: CanShowTranslation,
            ShowTranslationChecked: ViewingTranslation,
            RetryVisible: retry,
            RetryLabel: string.Format(CultureInfo.CurrentCulture, "重试未完成 ({0})", Unfinished),
            RestartVisible: restart);
    }
}
