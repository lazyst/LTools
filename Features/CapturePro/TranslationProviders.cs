using System;
using System.Collections.Generic;

namespace LTools.Features.CapturePro;

/// <summary>翻译服务目录与元数据：内置 provider 的标签、提示、是否免费与批量/并发上限。</summary>
internal sealed record TranslationProviderInfo(
    string Id,
    string Label,
    string Hint,
    bool IsFree,
    bool RequiresEndpoint,
    bool RequiresKey,
    string? BuiltInEndpoint,
    string? BuiltInModel,
    int DefaultConcurrency,
    int MaxConcurrency,
    int MaxBatchChars,
    int MaxBatchItems);

/// <summary>
/// 翻译 provider 的单一目录：配置、设置页与 <see cref="TranslationClient"/> 都从这里取口径。
/// </summary>
internal static class TranslationProviders
{
    public const string OpenAi = "openai";

    public const string MicrosoftFree = "microsoft-free";

    public static readonly IReadOnlyList<TranslationProviderInfo> All = new[]
    {
        new TranslationProviderInfo(
            OpenAi,
            "OpenAI 兼容端点（自备密钥）",
            "走 OpenAI 兼容的 /chat/completions；端点、模型、密钥自己填。",
            IsFree: false,
            RequiresEndpoint: true,
            RequiresKey: false,
            BuiltInEndpoint: null,
            BuiltInModel: null,
            DefaultConcurrency: TranslationConfig.DefaultConcurrency,
            MaxConcurrency: TranslationConfig.MaxConcurrency,
            MaxBatchChars: 0,
            MaxBatchItems: 0),
        new TranslationProviderInfo(
            MicrosoftFree,
            "微软翻译（免费）",
            "无需密钥，调用 Edge 浏览器的在线翻译端点；文本会发送给 Microsoft；非官方接口，可能限流或失效，失败时请切换其他翻译服务。",
            IsFree: true,
            RequiresEndpoint: false,
            RequiresKey: false,
            BuiltInEndpoint: "https://edge.microsoft.com/translate/translatetext",
            BuiltInModel: "Microsoft Edge Translate",
            DefaultConcurrency: 4,
            MaxConcurrency: 8,
            MaxBatchChars: 1800,
            MaxBatchItems: 50),
    };

    public static TranslationProviderInfo Get(string? id)
    {
        string normalized = Normalize(id);
        foreach (TranslationProviderInfo provider in All)
            if (string.Equals(provider.Id, normalized, StringComparison.Ordinal))
                return provider;

        return All[0];
    }

    public static string Normalize(string? id)
    {
        string text = (id ?? "").Trim();
        foreach (TranslationProviderInfo provider in All)
            if (string.Equals(provider.Id, text, StringComparison.OrdinalIgnoreCase))
                return provider.Id;

        return OpenAi;
    }

    public static bool IsKnown(string? id)
    {
        string text = (id ?? "").Trim();
        if (text.Length == 0) return false;
        foreach (TranslationProviderInfo provider in All)
            if (string.Equals(provider.Id, text, StringComparison.OrdinalIgnoreCase))
                return true;

        return false;
    }

    public static string LabelOf(string? id) => Get(id).Label;

    public static bool IsFree(string? id) => Get(id).IsFree;
}
