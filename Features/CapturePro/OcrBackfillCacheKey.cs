using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace LTools.Features.CapturePro;

/// <summary>
/// 背景回填缓存键：源图引用 + 行几何 / 颜色 + 填充样式 + DPR + 容器底色 + 画布尺寸 / 底图模式。
/// </summary>
/// <remarks>
/// 任意一项变化（换图、行框 / sourceLineQuads / 颜色变化、切纯色 / 模糊、换显示器 DPR、主题底色变化）
/// 都不命中旧缓存；文字内容 / 选区变化不影响回填，键不变可以继续用同一张底图。
/// </remarks>
internal sealed class OcrBackfillCacheKey : IEquatable<OcrBackfillCacheKey>
{
    private OcrBackfillCacheKey(BitmapSource? source, string geometry, int width, int height,
        bool useSourceBase, bool fillBackground, string fillStyle, double devicePixelRatio,
        Color container)
    {
        Source = source;
        Geometry = geometry;
        Width = width;
        Height = height;
        UseSourceBase = useSourceBase;
        FillBackground = fillBackground;
        FillStyle = fillStyle;
        DevicePixelRatio = devicePixelRatio;
        Container = container;
    }

    public BitmapSource? Source { get; }
    public string Geometry { get; }
    public int Width { get; }
    public int Height { get; }
    public bool UseSourceBase { get; }
    public bool FillBackground { get; }
    public string FillStyle { get; }
    public double DevicePixelRatio { get; }
    public Color Container { get; }

    public static OcrBackfillCacheKey Create(BitmapSource? source, IReadOnlyList<OcrTextLine> lines,
        int width, int height, bool useSourceBase, bool fillBackground, string? fillStyle,
        double devicePixelRatio, Color container)
    {
        double dpr = double.IsFinite(devicePixelRatio)
            ? Math.Round(devicePixelRatio, 4)
            : 1.0;
        return new OcrBackfillCacheKey(source, GeometryOf(lines), width, height, useSourceBase,
            fillBackground, OcrFillStyle.Normalize(fillStyle), dpr, container);
    }

    /// <summary>影响回填结果的行几何 / 颜色签名（不含文字内容）。</summary>
    public static string GeometryOf(IReadOnlyList<OcrTextLine> lines)
    {
        var sb = new StringBuilder(lines.Count * 96);
        sb.Append(lines.Count).Append('|');
        foreach (OcrTextLine line in lines)
        {
            AppendQuad(sb, line.Quad);
            sb.Append(line.SmartMergeTranslation ? '1' : '0');
            sb.Append(line.HasTextColor ? '1' : '0');
            AppendRgb(sb, line.TextColor);
            AppendRgb(sb, line.BackgroundColor);
            sb.Append(line.SourceLineQuads.Count).Append('[');
            foreach (TextQuad quad in line.SourceLineQuads) AppendQuad(sb, quad);
            sb.Append(']').Append(line.SourceLineInkBounds.Count).Append('[');
            foreach (System.Windows.Rect ink in line.SourceLineInkBounds) AppendRect(sb, ink);
            sb.Append(']').Append(line.SourceLineTextColors.Count).Append('[');
            foreach (Rgb? color in line.SourceLineTextColors)
            {
                if (color is Rgb rgb)
                {
                    sb.Append('1');
                    AppendRgb(sb, rgb);
                }
                else
                {
                    sb.Append('0');
                }
            }

            sb.Append(']').Append(';');
        }

        return sb.ToString();
    }

    public bool Equals(OcrBackfillCacheKey? other)
    {
        if (ReferenceEquals(this, other)) return true;
        if (other is null) return false;
        return ReferenceEquals(Source, other.Source) &&
               string.Equals(Geometry, other.Geometry, StringComparison.Ordinal) &&
               Width == other.Width && Height == other.Height &&
               UseSourceBase == other.UseSourceBase &&
               FillBackground == other.FillBackground &&
               string.Equals(FillStyle, other.FillStyle, StringComparison.Ordinal) &&
               DevicePixelRatio.Equals(other.DevicePixelRatio) &&
               Container == other.Container;
    }

    public override bool Equals(object? obj) => obj is OcrBackfillCacheKey other && Equals(other);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Source == null ? 0 : RuntimeHelpers.GetHashCode(Source));
        hash.Add(Geometry, StringComparer.Ordinal);
        hash.Add(Width);
        hash.Add(Height);
        hash.Add(UseSourceBase);
        hash.Add(FillBackground);
        hash.Add(FillStyle, StringComparer.Ordinal);
        hash.Add(DevicePixelRatio);
        hash.Add(Container);
        return hash.ToHashCode();
    }

    private static void AppendQuad(StringBuilder sb, TextQuad quad)
    {
        AppendPoint(sb, quad.TopLeft);
        AppendPoint(sb, quad.TopRight);
        AppendPoint(sb, quad.BottomRight);
        AppendPoint(sb, quad.BottomLeft);
        sb.Append(';');
    }

    private static void AppendPoint(StringBuilder sb, System.Windows.Point point)
    {
        sb.Append(BitConverter.DoubleToInt64Bits(point.X).ToString("X", CultureInfo.InvariantCulture))
            .Append(',')
            .Append(BitConverter.DoubleToInt64Bits(point.Y).ToString("X", CultureInfo.InvariantCulture))
            .Append(',');
    }

    private static void AppendRect(StringBuilder sb, System.Windows.Rect rect)
    {
        sb.Append(BitConverter.DoubleToInt64Bits(rect.X).ToString("X", CultureInfo.InvariantCulture))
            .Append(',')
            .Append(BitConverter.DoubleToInt64Bits(rect.Y).ToString("X", CultureInfo.InvariantCulture))
            .Append(',')
            .Append(BitConverter.DoubleToInt64Bits(rect.Width).ToString("X", CultureInfo.InvariantCulture))
            .Append(',')
            .Append(BitConverter.DoubleToInt64Bits(rect.Height).ToString("X", CultureInfo.InvariantCulture))
            .Append(';');
    }

    private static void AppendRgb(StringBuilder sb, Rgb color) =>
        sb.Append(color.R).Append(',').Append(color.G).Append(',').Append(color.B).Append(';');
}

/// <summary>一次背景准备的缓存：键相同直接复用，键变化（或清空）就失效。</summary>
internal sealed class OcrBackfillCache
{
    public const int Capacity = 1;

    private readonly object _sync = new();
    private OcrBackfillCacheKey? _key;
    private BitmapSource? _image;

    public int Count
    {
        get
        {
            lock (_sync) return _key != null ? 1 : 0;
        }
    }

    public OcrBackfillCacheKey? Key
    {
        get
        {
            lock (_sync) return _key;
        }
    }

    public BitmapSource? Get(OcrBackfillCacheKey key)
    {
        lock (_sync)
            return _key != null && _key.Equals(key) ? _image : null;
    }

    public void Store(OcrBackfillCacheKey key, BitmapSource? image)
    {
        lock (_sync)
        {
            if (image == null)
            {
                _key = null;
                _image = null;
                return;
            }

            _key = key;
            _image = image;
        }
    }

    public void Clear()
    {
        lock (_sync)
        {
            _key = null;
            _image = null;
        }
    }
}
