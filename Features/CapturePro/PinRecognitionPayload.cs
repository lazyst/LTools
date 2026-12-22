using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Windows;
using LTools.Features;

namespace LTools.Features.CapturePro;

/// <summary>
/// 贴图 OCR / 翻译载荷的可见视图：<c>source</c> = 原文文字层（显示文字 / 译文里的原文），
/// <c>translation</c> = 译文层。
/// </summary>
internal enum PinRecognitionView
{
    Source,
    Translation,
}

/// <summary>
/// 贴图 OCR 结果 + 翻译结果的持久化载荷（存进 <c>pins/pins.json</c> 的 <c>PinRecord.Recognition</c>）。
/// </summary>
/// <remarks>
/// <para>
/// 这是 <c>pins.json</c> 的格式 v2：顶层带 <see cref="FormatVersion"/> 与 <see cref="View"/>，
/// 只写当前字段、不认旧别名、不写迁移器。载荷本身是一段 JSON 文本（便于按
/// <see cref="PinStore.MaxRecognitionPayloadBytes"/> 限制单条体积并在读写时只解析一次）。
/// </para>
/// <para>
/// 两个指纹决定「能不能信这份载荷」：
/// <list type="bullet">
/// <item><see cref="SourceFingerprint"/>：源图像素（宽 / 高 + 像素哈希）——换图 / 改图即不匹配丢弃。</item>
/// <item><see cref="ConfigFingerprint"/>：翻译配置（端点 / 模型 / 源 / 目标 / 断行 / 第二目标 / 门槛）——
/// 改了配置后旧译文不再冒充当前配置的结果。</item>
/// </list>
/// 另外 OCR 指纹（行文本 + 行框 + 方向）与译文指纹（单元源文本 + 译文文本 + 状态）再兜一层：
/// 识别结果 / 交付单元对不上就整份丢弃，宁可不恢复，也不把旧结果画到别的字上。
/// </para>
/// <para>
/// 纯数据、不碰 WPF / 磁盘：序列化往返、指纹校验、大小限制都在 <c>--selftest</c> 直接断言；
/// 落盘由 <see cref="PinStore"/> 负责。
/// </para>
/// </remarks>
internal sealed class PinRecognitionPayload
{
    /// <summary>载荷格式版本（每次改字段形状就加一；版本不对 = 丢弃）。</summary>
    public const int Version = 2;

    public int? FormatVersion { get; set; } = Version;

    /// <summary>贴图当前可见的文字层：<c>source</c> / <c>translation</c>。</summary>
    public string View { get; set; } = "source";

    /// <summary>源图像素指纹（宽 / 高 + 像素哈希；见 <see cref="SourceFingerprintOf(BitmapSource)"/> / <see cref="SourceFingerprintFromPixels"/>）。</summary>
    public string SourceFingerprint { get; set; } = "";

    /// <summary>翻译配置指纹（见 <see cref="ConfigFingerprintOf"/>；没翻译时为空串）。</summary>
    public string ConfigFingerprint { get; set; } = "";

    /// <summary>OCR 源结果指纹（见 <see cref="OcrFingerprintOf"/>）。</summary>
    public string OcrFingerprint { get; set; } = "";

    /// <summary>翻译结果指纹（见 <see cref="TranslationFingerprintOf"/>；没翻译时为空串）。</summary>
    public string TranslationFingerprint { get; set; } = "";

    /// <summary>翻译目标语言（如 <c>zh-CN</c> / <c>en</c>；没翻译时为空串）。</summary>
    public string TargetLang { get; set; } = "";

    /// <summary>翻译版面处理（<c>smart_merge</c> / <c>original</c>；没翻译时为空串）。</summary>
    public string Layout { get; set; } = "";

    /// <summary>OCR 原始行（按阅读顺序）。</summary>
    public List<PinRecognitionLine> OcrLines { get; set; } = new();

    /// <summary>翻译单元（源文本 + 译文 + 状态）；只翻译过才有。</summary>
    public List<PinRecognitionTranslationUnit> Units { get; set; } = new();

    /// <summary>OCR 阶段（<c>Ready</c> = 有结果；载荷只在有 OCR 结果时写）。</summary>
    public string Phase { get; set; } = "Ready";

    /// <summary>关闭时文字层（原文 / 译文）是否铺在贴图上（false = 只留识别缓存，贴图仍是纯原图）。</summary>
    public bool Visible { get; set; } = true;

    /// <summary>解析后的视图（认不出当 <see cref="PinRecognitionView.Source"/>）。</summary>
    public PinRecognitionView ViewKind => string.Equals(View, "translation", StringComparison.Ordinal)
        ? PinRecognitionView.Translation
        : PinRecognitionView.Source;

    /// <summary>有没有可恢复的 OCR 结果。</summary>
    public bool HasOcr => OcrLines is { Count: > 0 };

    /// <summary>有没有可恢复的译文（全部单元完成才算「完整」；部分失败时照常恢复已完成部分）。</summary>
    public bool HasTranslation => Units is { Count: > 0 };

    /// <summary>译文是否全部单元完成（与结果窗同一口径：只有全部完成才能把译文当成品）。</summary>
    public bool TranslationComplete =>
        HasTranslation && Units.All(unit => unit.State == (int)TranslationUnitState.Completed);

    /// <summary>已完成的翻译单元数（用于状态行 / 自测）。</summary>
    public int CompletedCount => Units?.Count(unit => unit.State == (int)TranslationUnitState.Completed) ?? 0;

    // ============ 指纹 ============

    /// <summary>源图像素指纹：宽 / 高 + BGRA32 字节哈希（SHA-256 前 16 字节十六进制）。</summary>
    public static string SourceFingerprintFromPixels(int width, int height, ReadOnlySpan<byte> bgra32)
    {
        using var hash = System.Security.Cryptography.IncrementalHash.CreateHash(
            System.Security.Cryptography.HashAlgorithmName.SHA256);
        Span<byte> header = stackalloc byte[8];
        BitConverter.TryWriteBytes(header[..4], width);
        BitConverter.TryWriteBytes(header[4..], height);
        hash.AppendData(header);
        hash.AppendData(bgra32);
        return Convert.ToHexString(hash.GetHashAndReset(), 0, 16).ToLowerInvariant();
    }

    /// <summary>
    /// 源图指纹（直接读 <see cref="System.Windows.Media.Imaging.BitmapSource"/> 的像素；不依赖具体像素格式）。
    /// </summary>
    public static string SourceFingerprintOf(System.Windows.Media.Imaging.BitmapSource? image)
    {
        if (image == null) return "";
        int width = image.PixelWidth, height = image.PixelHeight;
        if (width <= 0 || height <= 0) return "";
        try
        {
            System.Windows.Media.Imaging.FormatConvertedBitmap? converted = image.Format == System.Windows.Media.PixelFormats.Bgra32
                ? null
                : new System.Windows.Media.Imaging.FormatConvertedBitmap(image, System.Windows.Media.PixelFormats.Bgra32, null, 0);
            System.Windows.Media.Imaging.BitmapSource source = converted ?? image;
            int stride = width * 4;
            byte[] pixels = new byte[stride * height];
            source.CopyPixels(pixels, stride, 0);
            return SourceFingerprintFromPixels(width, height, pixels);
        }
        catch (Exception)
        {
            return "";
        }
    }

    /// <summary>翻译配置指纹：服务 / 端点 / 模型 / 源语言 / 目标语言 / 断行 / 第二目标 / 门槛 / 并发。</summary>
    public static string ConfigFingerprintOf(TranslationConfig config, string layout)
    {
        string raw = string.Join("\u001e",
            TranslationProviders.Normalize(config.Provider),
            (config.Endpoint ?? "").Trim().TrimEnd('/'),
            (config.Model ?? "").Trim(),
            TranslationLanguages.NormalizeSource(config.Source),
            TranslationLanguages.Normalize(config.Target),
            TranslationLayout.Normalize(layout),
            TranslationStore.SecondaryTarget,
            TranslationStore.DetectionThreshold.ToString(System.Globalization.CultureInfo.InvariantCulture),
            TranslationConfig.NormalizeConcurrency(config.Concurrency, config.Provider)
                .ToString(System.Globalization.CultureInfo.InvariantCulture));
        return ShortHash(raw);
    }

    /// <summary>OCR 走的内容指纹：行数 + 每行文本 / quad / 方向。</summary>
    public static string OcrFingerprintOf(IReadOnlyList<PinRecognitionLine> lines)
    {
        var builder = new StringBuilder();
        builder.Append(lines.Count).Append('\u001f');
        foreach (PinRecognitionLine line in lines)
        {
            builder.Append(line.Text ?? "").Append('\u001f')
                .Append(line.Direction).Append('\u001f')
                .Append(line.Quad?.Length == 8
                    ? string.Join(",", line.Quad.Select(v => Math.Round(v, 3).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)))
                    : "")
                .Append('\u001e');
        }

        return ShortHash(builder.ToString());
    }

    /// <summary>翻译结果指纹：单元源文本 + 译文文本 + 状态 + 目标语言 + 版面。</summary>
    public static string TranslationFingerprintOf(IReadOnlyList<PinRecognitionTranslationUnit> units, string targetLang,
        string layout)
    {
        if (units == null || units.Count == 0) return "";
        var builder = new StringBuilder();
        builder.Append(units.Count).Append('\u001f').Append(targetLang ?? "").Append('\u001f')
            .Append(layout ?? "").Append('\u001e');
        foreach (PinRecognitionTranslationUnit unit in units)
        {
            builder.Append(unit.Source ?? "").Append('\u001f').Append(unit.Text ?? "").Append('\u001f')
                .Append(unit.State).Append('\u001e');
        }

        return ShortHash(builder.ToString());
    }

    private static string ShortHash(string raw)
    {
        byte[] bytes = System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(raw ?? ""));
        return Convert.ToHexString(bytes, 0, 16).ToLowerInvariant();
    }

    // ============ 构造 ============

    /// <summary>从 OCR 结果（原始行 + 分层结果）生成载荷；不填翻译。</summary>
    public static PinRecognitionPayload FromOcr(IReadOnlyList<OcrLineBox> lines, IReadOnlyList<OcrTextLine> layer,
        string sourceFingerprint, PinRecognitionView view = PinRecognitionView.Source)
    {
        var payload = new PinRecognitionPayload
        {
            FormatVersion = Version,
            View = view == PinRecognitionView.Translation ? "translation" : "source",
            SourceFingerprint = sourceFingerprint ?? "",
            Phase = "Ready",
        };

        for (int i = 0; i < layer.Count; i++)
        {
            OcrTextLine line = layer[i];
            OcrLineBox? raw = i < lines.Count ? lines[i] : null;
            payload.OcrLines.Add(PinRecognitionLine.From(line, raw));
        }

        payload.OcrFingerprint = OcrFingerprintOf(payload.OcrLines);
        return payload;
    }

    /// <summary>从已分层结果（没有原始 <see cref="OcrLineBox"/>）生成载荷。</summary>
    public static PinRecognitionPayload FromLayer(IReadOnlyList<OcrTextLine> layer, string sourceFingerprint,
        PinRecognitionView view = PinRecognitionView.Source)
    {
        var raw = new List<OcrLineBox>(layer.Count);
        foreach (OcrTextLine line in layer)
        {
            raw.Add(new OcrLineBox
            {
                Text = line.Text ?? "",
                Quad = line.Quad,
                Direction = line.Direction,
                Score = line.Score,
                ConfidenceKnown = line.ConfidenceKnown,
            });
        }

        return FromOcr(raw, layer, sourceFingerprint, view);
    }

    // ============ 序列化 ============

    private static readonly System.Text.Json.JsonSerializerOptions Json = new()
    {
        WriteIndented = false,
        PropertyNameCaseInsensitive = false,
    };

    /// <summary>序列化成 JSON 文本；超过 <see cref="PinStore.MaxRecognitionPayloadBytes"/> 返回空串（不写超大载荷）。</summary>
    public string ToPayload()
    {
        string json = System.Text.Json.JsonSerializer.Serialize(this, Json);
        return Encoding.UTF8.GetByteCount(json) <= PinStore.MaxRecognitionPayloadBytes ? json : "";
    }

    /// <summary>
    /// 从 JSON 文本恢复：空串 / 坏数据 / 版本不对 / 越界 / 不一致一律返回 <c>false</c> 且不改动。
    /// </summary>
    public bool TryParse(string? payload)
    {
        if (string.IsNullOrWhiteSpace(payload)) return false;
        if (Encoding.UTF8.GetByteCount(payload) > PinStore.MaxRecognitionPayloadBytes) return false;

        PinRecognitionPayload? parsed;
        try
        {
            parsed = System.Text.Json.JsonSerializer.Deserialize<PinRecognitionPayload>(payload, Json);
        }
        catch (System.Text.Json.JsonException)
        {
            return false;
        }
        catch (NotSupportedException)
        {
            return false;
        }

        if (parsed == null) return false;
        if (parsed.FormatVersion != Version) return false;
        if (!string.Equals(parsed.Phase ?? "", "Ready", StringComparison.Ordinal)) return false;
        if (parsed.OcrLines == null || parsed.OcrLines.Count == 0) return false;
        foreach (PinRecognitionLine line in parsed.OcrLines)
        {
            if (line == null) return false;
            if (line.Quad != null && line.Quad.Length != 8) return false;
        }

        parsed.View = parsed.ViewKind == PinRecognitionView.Translation ? "translation" : "source";
        parsed.TargetLang ??= "";
        parsed.Layout ??= "";
        parsed.SourceFingerprint ??= "";
        parsed.ConfigFingerprint ??= "";
        parsed.OcrFingerprint ??= "";
        parsed.TranslationFingerprint ??= "";
        parsed.Units ??= new List<PinRecognitionTranslationUnit>();
        foreach (PinRecognitionTranslationUnit unit in parsed.Units)
        {
            if (unit == null) return false;
            if (unit.State is < (int)TranslationUnitState.Pending or > (int)TranslationUnitState.Cancelled)
                return false;
            unit.Source ??= "";
            unit.Text ??= "";
        }

        // 指纹必须与内容相符（改坏一处就整份丢弃）
        if (parsed.OcrFingerprint.Length > 0 &&
            !string.Equals(parsed.OcrFingerprint, OcrFingerprintOf(parsed.OcrLines), StringComparison.Ordinal))
        {
            return false;
        }

        if (parsed.HasTranslation && parsed.TranslationFingerprint.Length > 0 &&
            !string.Equals(parsed.TranslationFingerprint,
                TranslationFingerprintOf(parsed.Units, parsed.TargetLang, parsed.Layout), StringComparison.Ordinal))
        {
            return false;
        }

        FormatVersion = parsed.FormatVersion;
        View = parsed.View;
        Visible = parsed.Visible;
        SourceFingerprint = parsed.SourceFingerprint;
        ConfigFingerprint = parsed.ConfigFingerprint;
        OcrFingerprint = parsed.OcrFingerprint;
        TranslationFingerprint = parsed.TranslationFingerprint;
        TargetLang = parsed.TargetLang;
        Layout = parsed.Layout;
        OcrLines = parsed.OcrLines;
        Units = parsed.Units;
        Phase = parsed.Phase!;
        return true;
    }

    /// <summary>
    /// 校验这份载荷能不能用于当前贴图：源图指纹 + 配置指纹 + OCR 指纹 + 译文指纹（给了才比）。
    /// 任何一项不匹配都返回 <c>false</c>（调用方丢弃，不恢复）。
    /// </summary>
    /// <summary>清掉译文，只留 OCR（重新识别 / 换配置后旧译文作废）。</summary>
    public PinRecognitionPayload WithoutTranslation()
    {
        Units = new List<PinRecognitionTranslationUnit>();
        ConfigFingerprint = "";
        TranslationFingerprint = "";
        TargetLang = "";
        Layout = "";
        if (ViewKind == PinRecognitionView.Translation) View = "source";
        return this;
    }

    /// <summary>贴上翻译结果（从当前会话快照与单元落点生成）。</summary>
    public PinRecognitionPayload WithTranslation(IReadOnlyList<string> sources, IReadOnlyList<string> texts,
        IReadOnlyList<TranslationUnitState> states, string targetLang, string layout, string configFingerprint,
        PinRecognitionView view)
    {
        int count = Math.Min(sources.Count, Math.Min(texts.Count, states.Count));
        Units = new List<PinRecognitionTranslationUnit>(count);
        for (int i = 0; i < count; i++)
        {
            Units.Add(new PinRecognitionTranslationUnit
            {
                Source = sources[i] ?? "",
                Text = texts[i] ?? "",
                State = (int)states[i],
            });
        }

        TargetLang = targetLang ?? "";
        Layout = TranslationLayout.Normalize(layout);
        ConfigFingerprint = configFingerprint ?? "";
        TranslationFingerprint = TranslationFingerprintOf(Units, TargetLang, Layout);
        View = view == PinRecognitionView.Translation ? "translation" : "source";
        return this;
    }

    /// <summary>把载荷里的 OCR 行转回可识别的 <see cref="RecognizeResult"/>（原始行 + 文字层）。</summary>
    public RecognizeResult ToRecognizeResult()
    {
        var raw = new OcrLineBox[OcrLines.Count];
        for (int i = 0; i < OcrLines.Count; i++)
            raw[i] = OcrLines[i].ToLineBox(i);

        var layer = new List<OcrTextLine>(OcrLines.Count);
        for (int i = 0; i < OcrLines.Count; i++)
            layer.Add(OcrLines[i].ToTextLine(i, raw));

        return new RecognizeResult
        {
            Text = string.Join("\n", OcrLines.Select(line => line.Text ?? "")),
            Lines = raw,
            TextLayer = layer,
        };
    }

    /// <summary>
    /// 校验这份载荷能不能用于当前贴图：源图指纹 + OCR 指纹不匹配整份丢弃（返回 false）；
    /// 翻译配置指纹不匹配 / 当前没配时只丢译文、保留 OCR（<see cref="WithoutTranslation"/>）。
    /// </summary>
    public bool Validate(string sourceFingerprint, string? currentConfigFingerprint)
    {
        if (string.IsNullOrEmpty(sourceFingerprint) || string.IsNullOrEmpty(SourceFingerprint)) return false;
        if (!string.Equals(SourceFingerprint, sourceFingerprint, StringComparison.Ordinal)) return false;
        if (OcrFingerprint.Length > 0 &&
            !string.Equals(OcrFingerprint, OcrFingerprintOf(OcrLines), StringComparison.Ordinal))
        {
            return false;
        }

        if (HasTranslation)
        {
            bool configOk = !string.IsNullOrEmpty(currentConfigFingerprint) &&
                            string.Equals(ConfigFingerprint, currentConfigFingerprint, StringComparison.Ordinal);
            bool translationOk = TranslationFingerprint.Length > 0 &&
                                 string.Equals(TranslationFingerprint,
                                     TranslationFingerprintOf(Units, TargetLang, Layout), StringComparison.Ordinal);
            if (!configOk || !translationOk) WithoutTranslation();
        }

        return true;
    }
}

/// <summary>载荷里的一行 OCR（文本 + 四边 quad + 方向 + 颜色 + 段落映射）。</summary>
internal sealed class PinRecognitionLine
{
    public string? Text { get; set; } = "";
    public string? Direction { get; set; } = "Unknown";
    public double Score { get; set; }
    public bool ConfidenceKnown { get; set; }

    /// <summary>8 个数：TL(x,y) TR(x,y) BR(x,y) BL(x,y)（源图像素，顺时针）。</summary>
    public double[]? Quad { get; set; }

    /// <summary>段落合并标记（<c>SmartMerge</c>）。</summary>
    public bool Smart { get; set; }

    /// <summary>合并来源行下标。</summary>
    public int[]? Sources { get; set; }

    /// <summary>合并段落的源行 quad（每项 8 个数；空 = 没有）。</summary>
    public double[][]? SourceQuads { get; set; }

    /// <summary>逐源行字色（<c>RRGGBB</c> 或 null；与 SourceQuads 对齐）。</summary>
    public string?[]? SourceColors { get; set; }

    public string? TextColor { get; set; }
    public bool HasTextColor { get; set; }
    public string? BackgroundColor { get; set; }

    public static PinRecognitionLine From(OcrTextLine line, OcrLineBox? raw)
    {
        Point[] points = line.Quad.Points;
        var quad = new double[8];
        for (int i = 0; i < 4; i++)
        {
            quad[i * 2] = points[i].X;
            quad[i * 2 + 1] = points[i].Y;
        }

        double[][]? sourceQuads = null;
        if (line.SourceLineQuads is { Count: > 0 } sourceLineQuads)
        {
            sourceQuads = new double[sourceLineQuads.Count][];
            for (int i = 0; i < sourceLineQuads.Count; i++)
            {
                Point[] sp = sourceLineQuads[i].Points;
                var item = new double[8];
                for (int j = 0; j < 4; j++)
                {
                    item[j * 2] = sp[j].X;
                    item[j * 2 + 1] = sp[j].Y;
                }

                sourceQuads[i] = item;
            }
        }

        string?[]? sourceColors = null;
        if (line.SourceLineTextColors is { Count: > 0 } sourceLineColors)
        {
            sourceColors = new string?[sourceLineColors.Count];
            for (int i = 0; i < sourceLineColors.Count; i++)
                sourceColors[i] = FormatRgb(sourceLineColors[i]);
        }

        return new PinRecognitionLine
        {
            Text = line.Text ?? raw?.Text ?? "",
            Direction = line.Direction.ToString(),
            Score = raw?.Score ?? line.Score,
            ConfidenceKnown = raw?.ConfidenceKnown ?? line.ConfidenceKnown,
            Quad = quad,
            Smart = line.SmartMergeTranslation,
            Sources = line.SourceLineIndices?.ToArray() ?? Array.Empty<int>(),
            SourceQuads = sourceQuads,
            SourceColors = sourceColors,
            TextColor = FormatRgb(line.HasTextColor ? line.TextColor : null),
            HasTextColor = line.HasTextColor,
            BackgroundColor = FormatRgb(line.BackgroundColor),
        };
    }

    private static string? FormatRgb(Rgb? color) =>
        color is { } c ? $"{c.R:X2}{c.G:X2}{c.B:X2}" : null;

    private static Rgb? ParseRgb(string? hex)
    {
        if (string.IsNullOrEmpty(hex) || hex.Length != 6) return null;
        if (!int.TryParse(hex, System.Globalization.NumberStyles.HexNumber,
                System.Globalization.CultureInfo.InvariantCulture, out int value)) return null;
        return new Rgb((byte)((value >> 16) & 0xFF), (byte)((value >> 8) & 0xFF), (byte)(value & 0xFF));
    }

    private static TextQuad QuadOf(double[]? values)
    {
        if (values is not { Length: 8 }) return TextQuad.Empty;
        return TextQuad.FromPoints(new Point(values[0], values[1]), new Point(values[2], values[3]),
            new Point(values[4], values[5]), new Point(values[6], values[7]));
    }

    public OcrLineBox ToLineBox(int index)
    {
        return new OcrLineBox
        {
            Text = Text ?? "",
            Quad = QuadOf(Quad),
            Direction = Enum.TryParse<OcrTextDirection>(Direction, true, out var dir) ? dir : OcrTextDirection.Unknown,
            Score = Score,
            ConfidenceKnown = ConfidenceKnown,
        };
    }

    public OcrTextLine ToTextLine(int index, IReadOnlyList<OcrLineBox> raw)
    {
        TextQuad quad = index < raw.Count && !raw[index].Quad.IsEmpty ? raw[index].Quad : QuadOf(Quad);
        Rgb? textColor = ParseRgb(TextColor);
        Rgb background = ParseRgb(BackgroundColor) ?? Rgb.White;

        var sourceQuads = new List<TextQuad>();
        if (SourceQuads != null)
        {
            foreach (double[] values in SourceQuads)
            {
                TextQuad sourceQuad = QuadOf(values);
                if (!sourceQuad.IsEmpty) sourceQuads.Add(sourceQuad);
            }
        }

        var sourceColors = new List<Rgb?>();
        if (SourceColors != null)
        {
            foreach (string? color in SourceColors) sourceColors.Add(ParseRgb(color));
        }

        return new OcrTextLine
        {
            Index = index,
            Text = Text ?? "",
            Quad = quad,
            Direction = Enum.TryParse<OcrTextDirection>(Direction, true, out var dir) ? dir : OcrTextDirection.Unknown,
            Score = Score,
            ConfidenceKnown = ConfidenceKnown,
            SourceLineIndices = Sources ?? new[] { index },
            SourceLineQuads = sourceQuads,
            SourceLineTextColors = sourceColors,
            SmartMergeTranslation = Smart,
            BackgroundColor = background,
            TextColor = textColor ?? (background.Luma > 150 ? Rgb.Black : Rgb.White),
            HasTextColor = HasTextColor && textColor != null,
        };
    }
}

/// <summary>载荷里的一个翻译单元（源文本 + 译文 + 状态）。</summary>
internal sealed class PinRecognitionTranslationUnit
{
    public string? Source { get; set; } = "";
    public string? Text { get; set; } = "";
    public int State { get; set; }
}
