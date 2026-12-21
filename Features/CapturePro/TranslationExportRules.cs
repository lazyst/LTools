using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace LTools.Features.CapturePro;

/// <summary>
/// 译文导出 / 复制的完成度规则（纯逻辑，结果窗与贴图共用同一口径）：
/// 全部翻译单元完成才允许复制 / 导出译文图片；文本复制可复制当前已完成 / 可见部分，缺失单元时明确提示。
/// </summary>
internal static class TranslationExportRules
{
    /// <summary>译文是否全部单元完成（快照必须是 Completed 且会话已停）。</summary>
    public static bool IsComplete(TranslationSessionSnapshot? snapshot, bool running) =>
        snapshot is { Complete: true } && !running;

    /// <summary>译文图片不可复制 / 导出的原因（空串 = 可以）。</summary>
    public static string ImageBlockReason(TranslationSessionSnapshot? snapshot, bool running, bool hasTranslation)
    {
        if (!hasTranslation) return "还没有译文";
        if (IsComplete(snapshot, running)) return "";
        if (running || snapshot == null || snapshot.State == TranslationSessionState.Running)
            return "翻译尚未全部完成，暂不能复制 / 保存译文图片";
        int missing = snapshot != null ? Math.Max(0, snapshot.Texts.Count - snapshot.Completed) : 0;
        return missing > 0
            ? string.Format(CultureInfo.CurrentCulture,
                "还有 {0} 个翻译单元未完成或失败，暂不能复制 / 保存译文图片（可重试失败项）", missing)
            : "翻译尚未全部完成，暂不能复制 / 保存译文图片";
    }

    /// <summary>文本复制缺单元时的提示（完整 / 没有会话 = 空串）。</summary>
    public static string MissingHint(TranslationSessionSnapshot? snapshot)
    {
        if (snapshot == null || snapshot.Complete) return "";
        int missing = Math.Max(0, snapshot.Texts.Count - snapshot.Completed);
        return missing > 0
            ? string.Format(CultureInfo.CurrentCulture, "已复制可见译文（还有 {0} 个单元未完成或失败）", missing)
            : "已复制可见译文（翻译尚未全部完成）";
    }

    /// <summary>当前可见 / 已完成译文拼成纯文本（跳过空单元，不留下空行）。</summary>
    public static string VisibleText(IReadOnlyList<string>? lines) =>
        lines == null ? "" : string.Join("\r\n", lines.Where(line => !string.IsNullOrEmpty(line)));
}
