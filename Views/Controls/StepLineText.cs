using System;
using System.Collections.Generic;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using LTools.Views;

namespace LTools.Views.Controls;

/// <summary>
/// 步骤行的富文本：按 <see cref="StepSegment"/> 的 <see cref="StepTone"/> 加粗 / 灰阶 / 斜体。
/// </summary>
/// <remarks>
/// <para>
/// 用 <see cref="TextBlock.Inlines"/> 而不是一排放好的 TextBlock：文本要能自然换行，
/// 复制、省略与无障碍读屏也仍然把它当一整行。
/// </para>
/// <para>
/// 正文保持单色（正文 / 次要 / 提示三种灰阶）；只有 <see cref="StepTone.Keyword"/> 用
/// <see cref="KeywordBrush"/> 取流程色。颜色由行模板按 <see cref="FlowKind"/> 绑定，
/// 不在这个控件里判断流程类型。
/// </para>
/// </remarks>
public sealed class StepLineText : TextBlock
{
    public static readonly DependencyProperty SegmentsProperty = DependencyProperty.Register(
        nameof(Segments), typeof(IReadOnlyList<StepSegment>), typeof(StepLineText),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsMeasure,
            (d, _) => ((StepLineText)d).Rebuild()));

    /// <summary>流程关键字的颜色（块头 / 跳出循环等）；null = 正文色。</summary>
    public static readonly DependencyProperty KeywordBrushProperty = DependencyProperty.Register(
        nameof(KeywordBrush), typeof(Brush), typeof(StepLineText),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender,
            (d, _) => ((StepLineText)d).Rebuild()));

    private static readonly Brush TextFallback = Frozen(0x1B, 0x1F, 0x27);
    private static readonly Brush SecondaryFallback = Frozen(0x6B, 0x72, 0x80);
    private static readonly Brush HintFallback = Frozen(0x9A, 0xA3, 0xAF);

    /// <summary>这一行要画的片段；空 / null = 不画内容。</summary>
    public IReadOnlyList<StepSegment>? Segments
    {
        get => (IReadOnlyList<StepSegment>?)GetValue(SegmentsProperty);
        set => SetValue(SegmentsProperty, value);
    }

    /// <summary>流程关键字颜色；由行模板按流程分组绑定。</summary>
    public Brush? KeywordBrush
    {
        get => (Brush?)GetValue(KeywordBrushProperty);
        set => SetValue(KeywordBrushProperty, value);
    }

    private void Rebuild()
    {
        Inlines.Clear();
        if (Segments is not { Count: > 0 } segments)
        {
            AutomationProperties.SetName(this, "");
            return;
        }

        var plain = new StringBuilder();
        foreach (StepSegment segment in segments)
        {
            if (string.IsNullOrEmpty(segment.Text)) continue;
            plain.Append(segment.Text);
            var run = new Run(segment.Text);
            ApplyTone(run, segment.Tone);
            Inlines.Add(run);
        }

        // 读屏 / UI 自动化拿到的是一整行纯文本（Inlines 不设 Text 属性）。
        AutomationProperties.SetName(this, plain.ToString());
    }

    private void ApplyTone(Run run, StepTone tone)
    {
        switch (tone)
        {
            case StepTone.Name:
                run.Foreground = Res("TextBrush", TextFallback);
                run.FontWeight = FontWeights.SemiBold;
                break;
            case StepTone.Keyword:
                run.Foreground = KeywordBrush ?? Res("TextBrush", TextFallback);
                run.FontWeight = FontWeights.SemiBold;
                break;
            case StepTone.Label:
                run.Foreground = Res("SecondaryTextBrush", SecondaryFallback);
                break;
            case StepTone.Text:
                run.Foreground = Res("TextBrush", TextFallback);
                break;
            case StepTone.Number:
            case StepTone.Variable:
            case StepTone.Identifier:
                run.Foreground = Res("TextBrush", TextFallback);
                run.FontWeight = FontWeights.SemiBold;
                break;
            case StepTone.Option:
                run.Foreground = Res("TextBrush", TextFallback);
                break;
            case StepTone.File:
                run.Foreground = Res("SecondaryTextBrush", SecondaryFallback);
                break;
            case StepTone.Comment:
                run.Foreground = Res("SecondaryTextBrush", SecondaryFallback);
                run.FontStyle = FontStyles.Italic;
                break;
            case StepTone.Marker:
                run.Foreground = Res("SecondaryTextBrush", SecondaryFallback);
                break;
            case StepTone.MarkerStrong:
                run.Foreground = Res("TextBrush", TextFallback);
                run.FontWeight = FontWeights.SemiBold;
                break;
            default:
                run.Foreground = Res("HintTextBrush", HintFallback);
                break;
        }
    }

    private Brush Res(string key, Brush fallback) => TryFindResource(key) as Brush ?? fallback;

    private static Brush Frozen(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }
}
