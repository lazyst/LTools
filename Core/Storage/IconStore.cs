using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml;
using System.Xml.Linq;
using LTools.Core.Actions;
using LTools.Features;
using SkiaSharp;
using Svg.Skia;

namespace LTools.Core.Storage;

/// <summary>图标库里的一个自定义图标文件（<c>icons/&lt;slug&gt;-&lt;sha16&gt;.png</c>）。</summary>
internal sealed record IconFile(
    string Sha16,
    string Path,
    string FileName,
    string DisplayName,
    long Bytes,
    DateTime ModifiedUtc);

/// <summary>上传 / 导入前规范化好的图标预览：尚未写入 <c>icons/</c>，用户确认「设为图标」后才 <see cref="IconStore.Save"/>。</summary>
internal sealed class IconImportResult
{
    public string SourceName { get; init; } = "";
    public string SourceFormat { get; init; } = "";
    public string DisplayName { get; init; } = "";
    public string Sha16 { get; init; } = "";
    public byte[] Png { get; init; } = Array.Empty<byte>();
    public int Width { get; init; }
    public int Height { get; init; }
    public long InputBytes { get; init; }
    public string? Note { get; init; }

    public string Reference => IconStore.ReferencePrefix + Sha16;
    public string FileName => IconStore.BuildFileName(DisplayName, Sha16);
}

/// <summary>
/// 自定义动作图标库（数据根 <c>icons/</c>）：把 SVG / PNG / ICO 统一规范化为 ≤256×256 透明 PNG，
/// 以内容 SHA-256 前 16 位（小写 hex）去重命名，动作里只存 <c>custom:&lt;sha16&gt;</c>。
/// </summary>
/// <remarks>
/// <para>
/// 共享给宿主（上传 / 删除）与执行器（.ltact 导入 / 校验）；写盘先落临时文件再原子替换。
/// 不接入 <c>OrphanFiles</c>：图标是用户资产，不随动作删除自动回收；用户主动删除时先扫描动作 / 子动作引用，
/// 未被引用才移入 <c>trash/&lt;时间戳&gt;/icons/</c>。
/// </para>
/// <para>
/// 映射扫描按目录 mtime 缓存，两进程各自失效；读取失败不缓存坏结果。
/// </para>
/// </remarks>
internal static class IconStore
{
    public const string ReferencePrefix = "custom:";
    public const int MaxFileBytes = 512 * 1024;
    public const int MaxInputSide = 512;
    public const int MaxOutputSide = 256;
    public const int MaxDisplayNameLength = 40;
    public const int MaxCustomIcons = 200;
    public const int RecommendedIcoSide = 32;

    private static readonly Regex Sha16Pattern = new("^[0-9a-f]{16}$", RegexOptions.Compiled);
    private static readonly Regex FileShaPattern = new(@"-([0-9a-f]{16})\.png$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex CssUrlPattern = new(@"url\s*\(\s*(['""]?)(.*?)\1\s*\)", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.Singleline);

    private static readonly string[] RejectedSvgElements =
    {
        "script", "foreignobject", "iframe", "object", "embed",
    };

    private static string? _directoryOverride;

    /// <summary>图标库目录（测试可临时换到别的目录）。</summary>
    public static string IconsDir => _directoryOverride ?? AppPaths.IconsDir;

    /// <summary>回收站根：生产等于 <see cref="AppPaths.TrashDir"/>；自测覆盖时取图标库同级的 <c>trash/</c>。</summary>
    private static string TrashRoot =>
        Path.Combine(Path.GetDirectoryName(IconsDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))!, "trash");

    /// <summary>自测用：把图标库临时换到另一个目录（调用方负责清理）。</summary>
    internal static IDisposable UseDirectoryForTests(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        string full = Path.GetFullPath(directory);
        Directory.CreateDirectory(full);
        _directoryOverride = full;
        Invalidate();
        return new DirectoryScope();
    }

    private sealed class DirectoryScope : IDisposable
    {
        public void Dispose()
        {
            _directoryOverride = null;
            Invalidate();
        }
    }

    // ============ 引用解析 / 校验 ============

    /// <summary>解析 <c>custom:&lt;sha16&gt;</c>；只接受 16 位小写十六进制。</summary>
    public static bool TryParse(string? icon, out string sha16)
    {
        sha16 = "";
        string text = (icon ?? "").Trim();
        if (!text.StartsWith(ReferencePrefix, StringComparison.Ordinal)) return false;
        string hex = text[ReferencePrefix.Length..];
        if (!Sha16Pattern.IsMatch(hex)) return false;
        sha16 = hex;
        return true;
    }

    /// <summary>是否以 <c>custom:</c> 开头（含格式不合法的残留，供校验 / 回退区分）。</summary>
    public static bool IsCustomLike(string? icon)
    {
        string text = (icon ?? "").Trim();
        return text.StartsWith(ReferencePrefix, StringComparison.OrdinalIgnoreCase);
    }

    public static string ReferenceOf(string sha16) => ReferencePrefix + sha16;

    // ============ 映射与缓存 ============

    private static readonly object Gate = new();
    private static string? _cacheDir;
    private static long _cacheStamp = long.MinValue;
    private static Dictionary<string, IconFile> _cacheMap = new(StringComparer.Ordinal);
    private static List<IconFile> _cacheList = new();

    /// <summary>丢掉内存里的 <c>sha16 → 文件</c> 映射缓存。</summary>
    public static void Invalidate()
    {
        lock (Gate)
        {
            _cacheDir = null;
            _cacheStamp = long.MinValue;
            _cacheMap = new(StringComparer.Ordinal);
            _cacheList = new();
        }
    }

    private static (Dictionary<string, IconFile> Map, List<IconFile> List) Index()
    {
        string dir = Path.GetFullPath(IconsDir);
        if (!Directory.Exists(dir)) return (new(StringComparer.Ordinal), new());

        long stamp = Directory.GetLastWriteTimeUtc(dir).Ticks;
        lock (Gate)
        {
            if (string.Equals(_cacheDir, dir, StringComparison.OrdinalIgnoreCase) && _cacheStamp == stamp)
                return (_cacheMap, _cacheList);

            var map = new Dictionary<string, IconFile>(StringComparer.Ordinal);
            var list = new List<IconFile>();
            try
            {
                foreach (string path in Directory.EnumerateFiles(dir, "*.png", SearchOption.TopDirectoryOnly))
                {
                    string name = Path.GetFileName(path);
                    if (name.StartsWith(".tmp-", StringComparison.OrdinalIgnoreCase)) continue;
                    Match match = FileShaPattern.Match(name);
                    if (!match.Success) continue;
                    string sha = match.Groups[1].Value.ToLowerInvariant();
                    if (map.ContainsKey(sha)) continue;

                    string stem = ShaStemOf(name, sha);
                    var info = new FileInfo(path);
                    if (!info.Exists) continue;
                    var file = new IconFile(
                        sha,
                        path,
                        name,
                        string.IsNullOrWhiteSpace(stem) ? sha : stem,
                        info.Length,
                        info.LastWriteTimeUtc);
                    map[sha] = file;
                    list.Add(file);
                }
            }
            catch (Exception ex)
            {
                AppLog.Warn("Icons", $"扫描图标目录失败（{dir}）：{ex.Message}");
            }

            list.Sort((a, b) =>
            {
                int byName = string.Compare(a.DisplayName, b.DisplayName, StringComparison.CurrentCultureIgnoreCase);
                return byName != 0 ? byName : string.CompareOrdinal(a.Sha16, b.Sha16);
            });

            _cacheDir = dir;
            _cacheStamp = stamp;
            _cacheMap = map;
            _cacheList = list;
            return (map, list);
        }
    }

    private static string ShaStemOf(string fileName, string sha)
    {
        string suffix = "-" + sha + ".png";
        return fileName.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)
            ? fileName[..^suffix.Length]
            : Path.GetFileNameWithoutExtension(fileName);
    }

    /// <summary>全部可用的自定义图标（按显示名排序）。</summary>
    public static IReadOnlyList<IconFile> List() => Index().List;

    public static IconFile? Find(string? sha16)
    {
        if (string.IsNullOrWhiteSpace(sha16)) return null;
        return Index().Map.TryGetValue(sha16.Trim(), out IconFile? found) ? found : null;
    }

    public static string? FindPath(string? sha16) => Find(sha16)?.Path;

    public static bool Exists(string? sha16) => Find(sha16) != null;

    /// <summary>显示名：文件存在取 slug，缺失时返回 sha16；无效引用返回空串。</summary>
    public static string DisplayNameOf(string? icon, out bool missing)
    {
        missing = false;
        if (!TryParse(icon, out string sha16)) return "";
        IconFile? file = Find(sha16);
        if (file != null) return file.DisplayName;
        missing = true;
        return sha16;
    }

    // ============ 规范化导入 ============

    /// <summary>校验并规范化单个源文件（不写入图标库）；失败抛带用户文案的 <see cref="InvalidDataException"/>。</summary>
    public static IconImportResult PrepareImport(string sourcePath)
    {
        if (string.IsNullOrWhiteSpace(sourcePath))
            throw new InvalidDataException("没有选择图标文件。");
        string name = Path.GetFileName(sourcePath);
        if (!File.Exists(sourcePath))
            throw new InvalidDataException($"找不到图标文件：{name}");

        string extension = Path.GetExtension(sourcePath).ToLowerInvariant();
        EnsureSupportedExtension(extension, name);

        var info = new FileInfo(sourcePath);
        if (info.Length > MaxFileBytes)
            throw new InvalidDataException(TooLargeMessage(name, info.Length));
        if (info.Length == 0)
            throw new InvalidDataException($"文件已损坏：{name} 是空文件，请换一个文件。");

        byte[] bytes;
        try
        {
            bytes = File.ReadAllBytes(sourcePath);
        }
        catch (Exception ex)
        {
            throw new InvalidDataException($"读取图标文件失败：{name}（{ex.Message}）", ex);
        }

        return PrepareImport(bytes, name);
    }

    /// <summary>按扩展名 + 内容解码并规范化为 PNG 预览（不写盘）。</summary>
    public static IconImportResult PrepareImport(byte[] bytes, string fileName)
    {
        if (bytes == null) throw new ArgumentNullException(nameof(bytes));
        string name = string.IsNullOrWhiteSpace(fileName) ? "icon" : Path.GetFileName(fileName);
        string extension = Path.GetExtension(name).ToLowerInvariant();
        EnsureSupportedExtension(extension, name);
        if (bytes.Length > MaxFileBytes)
            throw new InvalidDataException(TooLargeMessage(name, bytes.Length));
        if (bytes.Length == 0)
            throw new InvalidDataException($"文件已损坏：{name} 是空文件，请换一个文件。");

        string stem = Path.GetFileNameWithoutExtension(name);
        string slug = SanitizeSlug(stem);

        switch (extension)
        {
            case ".png":
            {
                using var stream = new MemoryStream(bytes, writable: false);
                return FromWic(name, bytes.Length, slug, ".png", extension, stream, isIcon: false);
            }
            case ".ico":
            {
                using var stream = new MemoryStream(bytes, writable: false);
                return FromWic(name, bytes.Length, slug, ".ico", extension, stream, isIcon: true);
            }
            case ".svg":
                return FromSvg(name, bytes, slug);
            default:
                throw new InvalidDataException(UnsupportedMessage(name, extension));
        }
    }

    private static IconImportResult FromWic(string fileName, int inputBytes, string slug, string normalizedFileName,
        string format, Stream stream, bool isIcon)
    {
        BitmapFrame frame;
        int sourceWidth;
        int sourceHeight;
        string? note = null;
        try
        {
            BitmapDecoder decoder = isIcon
                ? new IconBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad)
                : new PngBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            if (decoder.Frames.Count == 0)
                throw new InvalidDataException($"文件已损坏：{fileName} 解码后没有图像帧。");

            BitmapFrame best = decoder.Frames[0];
            int bestScore = 0;
            foreach (BitmapFrame candidate in decoder.Frames)
            {
                int maxSide = Math.Max(candidate.PixelWidth, candidate.PixelHeight);
                int score = maxSide * 1_000_000 + candidate.PixelWidth * candidate.PixelHeight;
                if (score > bestScore)
                {
                    bestScore = score;
                    best = candidate;
                }
            }

            frame = best;
            sourceWidth = frame.PixelWidth;
            sourceHeight = frame.PixelHeight;
            if (isIcon)
            {
                int icoMax = Math.Max(sourceWidth, sourceHeight);
                if (icoMax < RecommendedIcoSide)
                    note = $"最大帧只有 {icoMax}px（建议 ≥ {RecommendedIcoSide}px），仍可使用。";
            }
        }
        catch (InvalidDataException)
        {
            throw;
        }
        catch (Exception ex)
        {
            string kind = isIcon ? "ICO" : "PNG";
            throw new InvalidDataException($"文件已损坏：{fileName} 无法解析为 {kind}（{ex.Message}），请换一个文件或导出为 PNG。", ex);
        }

        if (sourceWidth <= 0 || sourceHeight <= 0)
            throw new InvalidDataException($"文件已损坏：{fileName} 的尺寸无效。");
        if (sourceWidth > MaxInputSide || sourceHeight > MaxInputSide)
            throw new InvalidDataException(
                $"尺寸过大：{fileName} 解码后为 {sourceWidth}×{sourceHeight}，超过 {MaxInputSide}×{MaxInputSide} 上限；请缩小后再上传。");

        byte[] bgra = ToBgra32(frame, sourceWidth, sourceHeight);
        byte[] png = NormalizeRaster(bgra, sourceWidth, sourceHeight, out int outputSide);
        string sha16 = Sha16OfPng(png);
        return new IconImportResult
        {
            SourceName = fileName,
            SourceFormat = format.TrimStart('.').ToUpperInvariant(),
            DisplayName = slug,
            Sha16 = sha16,
            Png = png,
            Width = outputSide,
            Height = outputSide,
            InputBytes = inputBytes,
            Note = note,
        };
    }

    private static byte[] ToBgra32(BitmapSource frame, int width, int height)
    {
        BitmapSource converted = frame.Format == PixelFormats.Bgra32
            ? frame
            : new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
        int stride = width * 4;
        var pixels = new byte[stride * height];
        converted.CopyPixels(pixels, stride, 0);
        return pixels;
    }

    private static byte[] NormalizeRaster(byte[] bgra, int width, int height, out int outputSide)
    {
        int maxSide = Math.Max(width, height);
        outputSide = Math.Min(MaxOutputSide, maxSide);
        double scale = Math.Min(1.0, (double)MaxOutputSide / maxSide);
        int drawWidth = Math.Clamp((int)Math.Round(width * scale), 1, outputSide);
        int drawHeight = Math.Clamp((int)Math.Round(height * scale), 1, outputSide);
        float dx = (outputSide - drawWidth) / 2f;
        float dy = (outputSide - drawHeight) / 2f;

        var sourceInfo = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Unpremul);
        using var source = new SKBitmap(sourceInfo);
        Marshal.Copy(bgra, 0, source.GetPixels(), bgra.Length);

        var destInfo = new SKImageInfo(outputSide, outputSide, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var dest = new SKBitmap(destInfo);
        dest.Erase(SKColors.Transparent);
        using (var sourceImage = SKImage.FromBitmap(source))
        using (var canvas = new SKCanvas(dest))
        using (var paint = new SKPaint { IsAntialias = true })
        {
            canvas.DrawImage(sourceImage, SKRect.Create(dx, dy, drawWidth, drawHeight),
                new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear), paint);
        }

        return EncodePng(dest, outputSide);
    }

    private static IconImportResult FromSvg(string fileName, byte[] bytes, string slug)
    {
        ValidateSvg(fileName, bytes);

        byte[] png;
        try
        {
            using var stream = new MemoryStream(bytes, writable: false);
            using var svg = new SKSvg();
            svg.Load(stream);
            SKPicture? picture = svg.Picture;
            if (picture == null || picture.CullRect.Width <= 0 || picture.CullRect.Height <= 0)
                throw new InvalidDataException($"SVG 解析失败：{fileName} 没有可绘制内容。");

            var info = new SKImageInfo(MaxOutputSide, MaxOutputSide, SKColorType.Bgra8888, SKAlphaType.Premul);
            using var dest = new SKBitmap(info);
            dest.Erase(SKColors.Transparent);
            SKRect cull = picture.CullRect;
            float scale = Math.Min(MaxOutputSide / cull.Width, MaxOutputSide / cull.Height);
            float dx = (MaxOutputSide - cull.Width * scale) / 2f - cull.Left * scale;
            float dy = (MaxOutputSide - cull.Height * scale) / 2f - cull.Top * scale;

            using (var canvas = new SKCanvas(dest))
            using (var paint = new SKPaint { IsAntialias = true })
            {
                canvas.Translate(dx, dy);
                canvas.Scale(scale);
                canvas.DrawPicture(picture, paint);
            }

            png = EncodePng(dest, MaxOutputSide);
        }
        catch (InvalidDataException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new InvalidDataException($"SVG 渲染失败：{fileName}（{ex.Message}）。", ex);
        }

        string sha16 = Sha16OfPng(png);
        return new IconImportResult
        {
            SourceName = fileName,
            SourceFormat = "SVG",
            DisplayName = slug,
            Sha16 = sha16,
            Png = png,
            Width = MaxOutputSide,
            Height = MaxOutputSide,
            InputBytes = bytes.Length,
        };
    }

    private static byte[] EncodePng(SKBitmap bitmap, int side)
    {
        using SKImage image = SKImage.FromBitmap(bitmap);
        using SKData? data = image.Encode(SKEncodedImageFormat.Png, 100);
        if (data == null || data.Size == 0)
            throw new InvalidDataException("PNG 编码失败。");
        return data.ToArray();
    }

    /// <summary>
    /// SVG 安全限制：XML 不允许 DTD / 外部实体；拒绝脚本、foreignObject、外链 href / CSS @import / url()。
    /// 只允许内部片段引用（<c>#id</c>）与 <c>url(#id)</c>。
    /// </summary>
    internal static void ValidateSvg(string fileName, byte[] bytes)
    {
        string text = Encoding.UTF8.GetString(bytes);
        if (text.TrimStart().Length == 0)
            throw new InvalidDataException($"文件已损坏：{fileName} 是空文件。");

        XDocument doc;
        try
        {
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                IgnoreComments = true,
                IgnoreWhitespace = false,
            };
            using var stream = new MemoryStream(bytes, writable: false);
            using var reader = XmlReader.Create(stream, settings);
            doc = XDocument.Load(reader, LoadOptions.None);
        }
        catch (Exception ex)
        {
            throw new InvalidDataException($"SVG 解析失败：{fileName} 不是有效的 XML（{ex.Message}）。", ex);
        }

        if (doc.Root == null || !string.Equals(doc.Root.Name.LocalName, "svg", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"SVG 解析失败：{fileName} 的根节点不是 <svg>。");

        if (doc.Nodes().OfType<XProcessingInstruction>().Any()
            || doc.DescendantNodes().OfType<XProcessingInstruction>().Any())
            throw new InvalidDataException($"SVG 含不安全的外部处理指令，已拒绝：{fileName}。");

        foreach (XElement element in doc.Descendants())
        {
            string local = element.Name.LocalName;
            if (RejectedSvgElements.Contains(local, StringComparer.OrdinalIgnoreCase))
                throw new InvalidDataException($"SVG 含不安全的 <{local}> 元素，已拒绝：{fileName}。");

            foreach (XAttribute attr in element.Attributes())
            {
                string attrName = attr.Name.LocalName;
                string value = attr.Value ?? "";
                string trimmed = value.Trim();

                if (attrName.StartsWith("on", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException(
                        $"SVG 含事件处理属性（{attr.Name.LocalName}），已拒绝：{fileName}。");

                if (string.Equals(attrName, "href", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(attrName, "src", StringComparison.OrdinalIgnoreCase))
                {
                    if (attrName.Equals("src", StringComparison.OrdinalIgnoreCase)
                        || (!trimmed.StartsWith('#') && trimmed.Length > 0))
                    {
                        throw new InvalidDataException(
                            $"SVG 引用了外部资源（{attr.Name.LocalName}=\"{Shorten(trimmed)}\"），已拒绝：{fileName}。");
                    }
                }

                if (trimmed.Length == 0) continue;
                CheckCssText(fileName, trimmed);
            }

            if (element.Name.LocalName.Equals("style", StringComparison.OrdinalIgnoreCase))
                CheckCssText(fileName, element.Value);
        }
    }

    private static void CheckCssText(string fileName, string css)
    {
        if (css.Contains("@import", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"SVG 含外部样式 @import，已拒绝：{fileName}。");
        if (css.Contains("javascript:", StringComparison.OrdinalIgnoreCase)
            || css.Contains("vbscript:", StringComparison.OrdinalIgnoreCase)
            || css.Contains("expression(", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"SVG 含不安全的脚本表达式，已拒绝：{fileName}。");

        foreach (Match match in CssUrlPattern.Matches(css))
        {
            string target = match.Groups[2].Value.Trim();
            if (!target.StartsWith('#') && target.Length > 0)
                throw new InvalidDataException(
                    $"SVG 引用了外部资源（url({Shorten(target)})），已拒绝：{fileName}。");
        }
    }

    private static string Shorten(string text) => text.Length <= 48 ? text : text[..48] + "…";

    private static string Sha16OfPng(byte[] png)
    {
        byte[] hash = SHA256.HashData(png);
        return Convert.ToHexString(hash.AsSpan(0, 8)).ToLowerInvariant();
    }

    /// <summary>给定 PNG 字节（规范化后的文件内容）计算 <c>custom:</c> 的 sha16。</summary>
    public static string Sha16OfContent(byte[] png) => Sha16OfPng(png);

    // ============ 命名 / 安全落盘 ============

    /// <summary>原文件名 → 仅保留字母 / 数字 / 中文 / <c>-</c> / <c>_</c>，截断 ≤40 字符。</summary>
    public static string SanitizeSlug(string? sourceName)
    {
        string raw = (sourceName ?? "").Trim();
        if (raw.Length == 0) return "icon";

        var sb = new StringBuilder(raw.Length);
        bool lastDash = false;
        foreach (char c in raw)
        {
            if (char.IsLetterOrDigit(c) || c == '_')
            {
                sb.Append(c);
                lastDash = false;
            }
            else if (c == '-')
            {
                if (!lastDash && sb.Length > 0) sb.Append('-');
                lastDash = true;
            }
            else
            {
                if (!lastDash && sb.Length > 0) sb.Append('-');
                lastDash = true;
            }
        }

        string slug = sb.ToString().Trim('-', '_');
        if (slug.Length == 0) slug = "icon";
        if (slug.Length > MaxDisplayNameLength) slug = slug[..MaxDisplayNameLength].Trim('-', '_');
        return slug.Length == 0 ? "icon" : slug;
    }

    public static string BuildFileName(string slug, string sha16) =>
        $"{SanitizeSlug(slug)}-{sha16}.png";

    private static string EnsureIconsPath(string fileName)
    {
        string dir = Path.GetFullPath(IconsDir);
        string candidate = Path.GetFullPath(Path.Combine(dir, fileName));
        string prefix = dir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!candidate.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("图标文件路径越界。");
        return candidate;
    }

    /// <summary>把规范化好的 PNG 写入 <c>icons/</c>；同内容复用已有文件。</summary>
    public static IconFile Save(IconImportResult prepared)
    {
        if (prepared == null) throw new ArgumentNullException(nameof(prepared));
        if (!TryParse(prepared.Reference, out string sha16) || !string.Equals(sha16, prepared.Sha16, StringComparison.Ordinal))
            throw new InvalidOperationException("图标引用格式不合法。");
        if (prepared.Png.Length == 0)
            throw new InvalidDataException("没有可写入的图标数据。");
        if (Sha16OfPng(prepared.Png) != sha16)
            throw new InvalidDataException("图标内容与引用哈希不一致。");

        IconFile? existing = Find(sha16);
        if (existing != null) return existing;

        string dir = Path.GetFullPath(IconsDir);
        Directory.CreateDirectory(dir);
        string fileName = BuildFileName(prepared.DisplayName, sha16);
        string target = EnsureIconsPath(fileName);
        string temp = Path.Combine(dir, ".tmp-" + IdFactory.ShortId(6));
        try
        {
            File.WriteAllBytes(temp, prepared.Png);
            try
            {
                File.Move(temp, target, overwrite: false);
            }
            catch (IOException) when (File.Exists(target))
            {
                try { if (File.Exists(temp)) File.Delete(temp); } catch { /* 清理失败忽略 */ }
                IconFile? raced = Find(sha16);
                if (raced != null) return raced;
                throw;
            }
        }
        catch (InvalidDataException)
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch { /* 忽略 */ }
            throw;
        }
        catch (Exception)
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch { /* 忽略 */ }
            throw;
        }

        Invalidate();
        IconFile? saved = Find(sha16);
        if (saved != null) return saved;

        var info = new FileInfo(target);
        return new IconFile(sha16, target, fileName, prepared.DisplayName, info.Length, info.LastWriteTimeUtc);
    }

    /// <summary>规范化并立即写入；失败抛 <see cref="InvalidDataException"/>。</summary>
    public static IconFile Import(string sourcePath) => Save(PrepareImport(sourcePath));

    /// <summary>
    /// 把 <c>.ltact</c> 包内 <c>icons/</c> 里的 PNG 安装到全局图标库（同 hash 已存在则复用）。
    /// 只接受内容哈希与引用一致的文件；返回 true 表示本次新写入。
    /// </summary>
    internal static bool InstallPackaged(string stagedPath, string expectedSha16, out string? fileName)
    {
        fileName = null;
        if (!Sha16Pattern.IsMatch(expectedSha16 ?? "")) return false;
        if (Exists(expectedSha16)) return false;
        if (!File.Exists(stagedPath)) return false;

        byte[] png;
        try
        {
            var info = new FileInfo(stagedPath);
            if (info.Length == 0 || info.Length > MaxFileBytes * 2) return false;
            png = File.ReadAllBytes(stagedPath);
        }
        catch
        {
            return false;
        }

        if (Sha16OfPng(png) != expectedSha16) return false;
        string stagedName = Path.GetFileName(stagedPath);
        string suffix = "-" + expectedSha16 + ".png";
        string slug = stagedName.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)
            ? stagedName[..^suffix.Length]
            : Path.GetFileNameWithoutExtension(stagedName);
        fileName = BuildFileName(slug, expectedSha16);
        string dir = Path.GetFullPath(IconsDir);
        Directory.CreateDirectory(dir);
        string target = EnsureIconsPath(fileName);
        if (File.Exists(target))
        {
            Invalidate();
            return false;
        }

        string temp = Path.Combine(dir, ".tmp-" + IdFactory.ShortId(6));
        try
        {
            File.WriteAllBytes(temp, png);
            File.Move(temp, target, overwrite: false);
        }
        catch (IOException) when (File.Exists(target))
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch { /* 忽略 */ }
            Invalidate();
            return false;
        }
        catch
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch { /* 忽略 */ }
            return false;
        }

        Invalidate();
        return true;
    }

    // ============ 引用检查与删除 ============

    /// <summary>扫描动作（含动作内子动作 / Program.Icon）与公共子动作，返回引用某个自定义图标的数量。</summary>
    public static int CountReferences(string sha16)
    {
        string reference = ReferenceOf(sha16);
        int count = 0;

        foreach (ActionDto action in ActionRegistry.All)
        {
            bool used = string.Equals((action.Icon ?? "").Trim(), reference, StringComparison.Ordinal)
                        || string.Equals((action.Program?.Icon ?? "").Trim(), reference, StringComparison.Ordinal)
                        || (action.Program?.SubActions.Any(sub =>
                            string.Equals((sub.Icon ?? "").Trim(), reference, StringComparison.Ordinal)) ?? false);
            if (used) count++;
        }

        foreach (SubActionDef def in SubActionStore.LoadAll())
        {
            if (string.Equals((def.Icon ?? "").Trim(), reference, StringComparison.Ordinal)) count++;
        }

        return count;
    }

    /// <summary>
    /// 删除自定义图标：仍被引用则抛 <see cref="InvalidOperationException"/>（带数量提示）；
    /// 未被引用则移入 <c>trash/&lt;时间戳&gt;/icons/</c>。
    /// </summary>
    public static IconFile Delete(string sha16)
    {
        string key = (sha16 ?? "").Trim();
        if (!Sha16Pattern.IsMatch(key))
            throw new InvalidDataException("自定义图标引用格式不合法。");

        int refs = CountReferences(key);
        if (refs > 0)
            throw new InvalidOperationException($"正在被 {refs} 个动作使用，先更换这些动作的图标");

        IconFile file = Find(key)
                        ?? throw new FileNotFoundException("图标已经不存在（可能刚被删除）");

        string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        string trashRoot = Path.GetFullPath(TrashRoot);
        string batchDir = Path.GetFullPath(Path.Combine(trashRoot, stamp, "icons"));
        string prefix = trashRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!batchDir.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("回收站路径越界。");

        Directory.CreateDirectory(batchDir);
        string target = Path.Combine(batchDir, file.FileName);
        if (File.Exists(target))
        {
            string stem = Path.GetFileNameWithoutExtension(file.FileName);
            string ext = Path.GetExtension(file.FileName);
            target = Path.Combine(batchDir, $"{stem}-{IdFactory.ShortId(3)}{ext}");
        }

        try
        {
            File.Move(file.Path, target);
        }
        catch (Exception ex)
        {
            throw new IOException("移入回收站失败：" + ex.Message, ex);
        }

        Invalidate();
        AppLog.Info("Icons", $"自定义图标移入回收站：{file.FileName} → {target}");
        return file;
    }

    // ============ 文案 ============

    private static void EnsureSupportedExtension(string extension, string name)
    {
        if (extension is ".svg" or ".png" or ".ico") return;
        throw new InvalidDataException(UnsupportedMessage(name, extension));
    }

    private static string UnsupportedMessage(string name, string extension)
    {
        string shown = string.IsNullOrEmpty(extension) ? "无扩展名" : extension;
        return $"不支持的格式：{name}（{shown}）不是 SVG / PNG / ICO，请换一个文件。";
    }

    private static string TooLargeMessage(string name, long bytes) =>
        $"文件过大：{name}（{FormatBytes(bytes)}），超过 512 KB 上限；请压缩或缩小到 256×256。";

    internal static string FormatBytes(long bytes)
    {
        if (bytes < 1024) return bytes + " B";
        if (bytes < 1024 * 1024) return (bytes / 1024.0).ToString("0.#", CultureInfo.InvariantCulture) + " KB";
        return (bytes / 1024.0 / 1024.0).ToString("0.##", CultureInfo.InvariantCulture) + " MB";
    }
}
