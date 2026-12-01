using System;
using System.Collections.Generic;
using LTools.Features.CapturePro;

namespace LTools.Features;

/// <summary>一档 PP-OCRv6 模型：设置里的档位键、步骤参数里的引擎键、界面上的名字。</summary>
internal sealed record OcrTier(string ModelType, string EngineKey, string Name, PaddleOcr.Tier Tier);

/// <summary>
/// 文字识别引擎的唯一来源：三档 PP-OCRv6 + 系统 OCR + 「跟随全局设置」，
/// 连同下拉顺序、显示名与新建步骤的默认值都在这一份里。
/// </summary>
/// <remarks>
/// <para>
/// 设置页的「模型档」、动作步骤的「识别引擎」（文字识别 / 找文字 / 点击文字 / 表格识别）与
/// 识别结果窗的引擎名全部从这里取；加档位或改叫法只改 <see cref="Tiers"/>。
/// </para>
/// <para>
/// 两套键各自的来历：<c>extra_small</c> / <c>small</c> / <c>medium</c> 是上游
/// <c>text_recognition/model_type</c> 的档位键（存 <c>configs/settings.json</c>）；
/// <c>v6tiny</c> / <c>v6small</c> / <c>v6medium</c> 是步骤参数里的引擎键
/// （存动作库，与 <c>windows</c> 平级）。同一档两套键都指向 <see cref="Tiers"/> 里的同一行。
/// </para>
/// </remarks>
internal static class OcrEngines
{
    /// <summary>跟随设置里的全局模型档：新建步骤的默认值，运行时才落到具体一档。</summary>
    public const string FollowGlobal = "auto";

    /// <summary>系统 OCR（<c>Windows.Media.Ocr</c>），不依赖随包模型。</summary>
    public const string Windows = "windows";

    /// <summary>新建「识别引擎」参数的默认值。</summary>
    public const string Default = FollowGlobal;

    /// <summary>三档 PP-OCRv6，顺序即设置页与步骤下拉里的顺序（由小到大）。</summary>
    public static readonly OcrTier[] Tiers =
    {
        new(TextRecognitionStore.ModelExtraSmall, "v6tiny", "PP-OCRv6 超小", PaddleOcr.Tier.Tiny),
        new(TextRecognitionStore.ModelSmall, "v6small", "PP-OCRv6 小", PaddleOcr.Tier.Small),
        new(TextRecognitionStore.ModelMedium, "v6medium", "PP-OCRv6 中", PaddleOcr.Tier.Medium),
    };

    /// <summary>步骤「识别引擎」下拉的全部取值（<see cref="FollowGlobal"/> 打头）。</summary>
    public static readonly string[] Keys = BuildKeys();

    /// <summary>
    /// 下拉里每个键的中文名，挂到 <c>InputSpec.Labels</c> 上（全局选项表不再重复登记这几个键）。
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string> Labels = BuildLabels();

    /// <summary>引擎键 → 显示名（空 / <c>windows</c> = 系统 OCR；认不出的键原样返回）。</summary>
    public static string Label(string? engine)
    {
        string key = (engine ?? "").Trim();
        if (key.Length == 0) return Labels[Windows];
        return Labels.TryGetValue(key, out string? name) ? name : key;
    }

    /// <summary>
    /// 模型档键 → 设置页下拉的显示名：带「随包 / 需下载」，默认档再标一个「默认」。
    /// </summary>
    public static string ModelLabel(string? modelType)
    {
        OcrTier tier = TierOfModel(modelType) ?? Tiers[1];
        string suffix = OcrModelStore.CanDownload(tier.Tier)
            ? "需下载"
            : string.Equals(tier.ModelType, TextRecognitionStore.DefaultModelType, StringComparison.OrdinalIgnoreCase)
                ? "随包 · 默认"
                : "随包";
        return $"{tier.Name}（{suffix}）";
    }

    /// <summary>档位 → 那一行（认不出按小档）。</summary>
    public static OcrTier TierOfTier(PaddleOcr.Tier tier)
    {
        foreach (OcrTier entry in Tiers)
            if (entry.Tier == tier) return entry;

        return Tiers[1];
    }

    /// <summary>模型档键（<c>extra_small</c> / <c>small</c> / <c>medium</c>）→ 那一行；认不出返回 null。</summary>
    public static OcrTier? TierOfModel(string? modelType)
    {
        string key = (modelType ?? "").Trim();
        foreach (OcrTier entry in Tiers)
            if (entry.ModelType.Equals(key, StringComparison.OrdinalIgnoreCase)) return entry;

        return null;
    }

    /// <summary>
    /// 步骤参数里的引擎键 → 那一行；<c>auto</c> / <c>windows</c> / 认不出的键返回 null
    /// （它们不是某一档模型，由调用方按「跟随全局 / 系统 OCR」处理）。
    /// </summary>
    public static OcrTier? TierOfEngine(string? engine)
    {
        string key = (engine ?? "").Trim();
        foreach (OcrTier entry in Tiers)
        {
            if (entry.EngineKey.Equals(key, StringComparison.OrdinalIgnoreCase)) return entry;
            if (entry.ModelType.Equals(key, StringComparison.OrdinalIgnoreCase)) return entry;
        }

        return null;
    }

    private static string[] BuildKeys()
    {
        var keys = new string[Tiers.Length + 2];
        keys[0] = FollowGlobal;
        keys[1] = Windows;
        for (int i = 0; i < Tiers.Length; i++) keys[i + 2] = Tiers[i].EngineKey;
        return keys;
    }

    private static IReadOnlyDictionary<string, string> BuildLabels()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [FollowGlobal] = "跟随全局设置",
            [Windows] = "系统 OCR",
        };

        foreach (OcrTier tier in Tiers) map[tier.EngineKey] = tier.Name;

        return map;
    }
}
