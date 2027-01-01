using System.Globalization;
using LTools.Core.Actions;

namespace LTools.Features.Units;

/// <summary>一个带透明通道的 RGB 颜色；输入没写透明通道时 <see cref="HasAlpha"/> 为假、<see cref="A"/> 记 255。</summary>
internal readonly record struct RgbColor(byte R, byte G, byte B, byte A, bool HasAlpha)
{
    /// <summary><c>#RRGGBB</c>（不含透明通道）。</summary>
    public string Hex => $"#{R:X2}{G:X2}{B:X2}";
}

/// <summary>颜色文本的解析与换算：只认十六进制与 <c>rgb()</c> / <c>rgba()</c> 两种写法。</summary>
/// <remarks>
/// 两个单元共用：<c>screen#findColor</c> 只取 RGB 比较，<c>data</c> 的 colorConvert 还要 HSL 与透明通道。
/// 写法只在这里定，别在单元里各写一套。
/// </remarks>
internal static class ColorText
{
    /// <summary>解析颜色；写法不认识时抛 <c>precondition</c>。</summary>
    public static RgbColor Parse(string? text)
    {
        string value = (text ?? "").Trim();
        if (value.Length == 0) throw ActionErrors.Precondition("颜色为空");

        if (value.StartsWith("rgba(", StringComparison.OrdinalIgnoreCase) ||
            value.StartsWith("rgb(", StringComparison.OrdinalIgnoreCase))
            return ParseRgbFunction(value);

        if (value[0] == '#') value = value[1..];
        if (value.Length is not (6 or 8))
            throw Bad(text);

        return new RgbColor(Hex(value, 0), Hex(value, 2), Hex(value, 4),
            value.Length == 8 ? Hex(value, 6) : (byte)255, value.Length == 8);
    }

    /// <summary>转 HSL：色相 0–360 度、饱和度与亮度按百分比；各保留一位小数。</summary>
    public static (double H, double S, double L) ToHsl(RgbColor color)
    {
        double r = color.R / 255.0, g = color.G / 255.0, b = color.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b));
        double min = Math.Min(r, Math.Min(g, b));
        double l = (max + min) / 2;
        double h = 0, s = 0;

        if (max > min)
        {
            double d = max - min;
            s = l > 0.5 ? d / (2 - max - min) : d / (max + min);
            h = max == r ? (g - b) / d + (g < b ? 6 : 0)
                : max == g ? (b - r) / d + 2
                : (r - g) / d + 4;
            h *= 60;
        }

        h = Math.Round(h, 1);
        if (h >= 360) h = 0;
        return (h, Math.Round(s * 100, 1), Math.Round(l * 100, 1));
    }

    private static RgbColor ParseRgbFunction(string value)
    {
        int open = value.IndexOf('(');
        int close = value.LastIndexOf(')');
        if (open < 0 || close <= open) throw Bad(value);

        bool hasAlpha = value.StartsWith("rgba(", StringComparison.OrdinalIgnoreCase);
        string[] parts = value[(open + 1)..close]
            .Split(new[] { ',', ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != (hasAlpha ? 4 : 3))
            throw Bad(value);

        byte Channel(string part)
        {
            if (byte.TryParse(part, NumberStyles.Integer, CultureInfo.InvariantCulture, out byte channel))
                return channel;
            throw Bad(value);
        }

        return new RgbColor(Channel(parts[0]), Channel(parts[1]), Channel(parts[2]),
            hasAlpha ? Channel(parts[3]) : (byte)255, hasAlpha);
    }

    private static byte Hex(string value, int offset)
    {
        if (int.TryParse(value.AsSpan(offset, 2), NumberStyles.HexNumber,
                CultureInfo.InvariantCulture, out int pair) && pair is >= 0 and <= 255)
            return (byte)pair;

        throw Bad(value);
    }

    private static ActionException Bad(string? text) =>
        ActionErrors.Precondition(
            $"颜色写法不认识：{text}（支持 #RRGGBB / RRGGBB / #RRGGBBAA / rgb(255,136,0) / rgba(255,136,0,128)）");
}
