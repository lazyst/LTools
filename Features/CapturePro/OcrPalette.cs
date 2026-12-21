using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using Point = System.Windows.Point;
using Vector = System.Windows.Vector;

namespace LTools.Features.CapturePro;

/// <summary>识别文字层用的像素颜色（0–255，无 alpha）。</summary>
internal readonly record struct Rgb(byte R, byte G, byte B)
{
    public static readonly Rgb White = new(255, 255, 255);
    public static readonly Rgb Black = new(0, 0, 0);

    /// <summary>给 WPF 画刷用。</summary>
    public System.Windows.Media.Color ToColor() =>
        System.Windows.Media.Color.FromRgb(R, G, B);

    /// <summary>三通道最大差（上游 <c>rgbDistance</c>）。</summary>
    public int MaxDistance(Rgb other) => Math.Max(Math.Abs(R - other.R),
        Math.Max(Math.Abs(G - other.G), Math.Abs(B - other.B)));

    /// <summary>4 bit / 通道的分箱号（上游 <c>rgbBin</c>）。</summary>
    public int Bin => ((R >> 4) << 8) | ((G >> 4) << 4) | (B >> 4);

    /// <summary>Qt <c>qGray</c>：文字色的灰度范围过滤。</summary>
    public int Gray => (11 * R + 16 * G + 5 * B) / 32;

    /// <summary>感知亮度（只用来在估不出字色时挑黑 / 白）。</summary>
    public double Luma => 0.299 * R + 0.587 * G + 0.114 * B;

    /// <summary>确定性排序键：上游用 <c>QRgb</c> 的大小做并列裁决。</summary>
    public int Key => (R << 16) | (G << 8) | B;
}

/// <summary>
/// 一张解好的 BGRA 位图：识别文字层要逐行采样像素估色，<see cref="Bitmap.GetPixel"/> 太慢，
/// 所以整张一次性摊平成数组（1920×1080 ≈ 8 MB）。
/// </summary>
internal sealed class OcrImage
{
    private readonly uint[] _pixels;

    private OcrImage(int width, int height, uint[] pixels)
    {
        Width = width;
        Height = height;
        _pixels = pixels;
    }

    public int Width { get; }
    public int Height { get; }

    public static OcrImage FromBitmapSource(System.Windows.Media.Imaging.BitmapSource source)
    {
        System.Windows.Media.Imaging.BitmapSource bgra =
            source.Format == System.Windows.Media.PixelFormats.Bgra32
                ? source
                : new System.Windows.Media.Imaging.FormatConvertedBitmap(source,
                    System.Windows.Media.PixelFormats.Bgra32, null, 0);
        int width = bgra.PixelWidth, height = bgra.PixelHeight;
        var bytes = new byte[width * height * 4];
        bgra.CopyPixels(bytes, width * 4, 0);
        var pixels = new uint[width * height];
        for (int i = 0; i < pixels.Length; i++)
        {
            int at = i * 4;
            pixels[i] = ((uint)bytes[at + 3] << 24) | ((uint)bytes[at + 2] << 16) |
                        ((uint)bytes[at + 1] << 8) | bytes[at];
        }

        return new OcrImage(width, height, pixels);
    }

    public static OcrImage From(Bitmap bitmap)
    {
        var rect = new Rectangle(0, 0, bitmap.Width, bitmap.Height);
        BitmapData data = bitmap.LockBits(rect, ImageLockMode.ReadOnly,
            System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        try
        {
            var pixels = new uint[bitmap.Width * bitmap.Height];
            var row = new int[bitmap.Width];
            for (int y = 0; y < bitmap.Height; y++)
            {
                Marshal.Copy(data.Scan0 + y * data.Stride, row, 0, bitmap.Width);
                int at = y * bitmap.Width;
                for (int x = 0; x < bitmap.Width; x++) pixels[at + x] = unchecked((uint)row[x]);
            }

            return new OcrImage(bitmap.Width, bitmap.Height, pixels);
        }
        finally
        {
            bitmap.UnlockBits(data);
        }
    }

    public bool InBounds(int x, int y) => x >= 0 && y >= 0 && x < Width && y < Height;

    public uint Raw(int x, int y) => _pixels[y * Width + x];

    public int Alpha(int x, int y) => (int)(_pixels[y * Width + x] >> 24);

    public Rgb Pixel(int x, int y)
    {
        uint p = _pixels[y * Width + x];
        return new Rgb((byte)(p >> 16), (byte)(p >> 8), (byte)p);
    }
}

/// <summary>
/// 识别文字层的配色估算（对齐 Snow Shot v1.9.2 <c>screenshotocrvisuals.cpp</c>）：
/// 从原图像素里估「这一行的背景色 / 字色」，再把字色压成对比度兜底。
/// </summary>
/// <remarks>
/// <para>
/// 背景：OKLab 坐标细分箱（每箱窄于聚类半径，避免旧 RGB 分箱把纯黑与近黑混成一个中间色）
/// + 4 个种子两步均值漂移 + 观测代表色；外部样本只在内部并列不同色时用来破并列。
/// 纯色回填传入 <c>sourceInk</c> 时把贴近字色的内部样本排除（保留整组例外），避免粗体字被选成底色；
/// 花底 / 照片上按字色方向分族、核心覆盖率与边缘连续分布判断，不把纹理或渐晕当字。
/// </para>
/// <para>
/// 为什么不能「取平均色」：ClearType 的彩边、压缩噪点、双色标题都会把平均值拉成中间色，
/// 于是白字黑底会变成灰糊糊一片。上游的做法是**先分族再取代表色**，这里同样照做。
/// </para>
/// </remarks>
internal static class OcrPalette
{
    private const int SamplesPerSide = 24;
    private const int InteriorGrid = 8;
    private const double ColorRadius = 0.025;
    private const double ColorRadiusSquared = ColorRadius * ColorRadius;

    private const int TextColorSamples = 2048;
    private const int TextColorBins = 4096;
    private const int MaxTextNoise = 24;
    private const int TextBackgroundTolerance = 12;

    internal readonly record struct Lab(double L, double A, double B)
    {
        public double DistanceSquared(Lab other)
        {
            double l = L - other.L, a = A - other.A, b = B - other.B;
            return l * l + a * a + b * b;
        }

        public static bool SameDirection(Lab a, Lab b) => Math.Max(Math.Abs(a.L - b.L),
            Math.Max(Math.Abs(a.A - b.A), Math.Abs(a.B - b.B))) <= 56;
    }

    private readonly record struct Sample(Rgb Rgb, Lab Lab, int Weight);

    private readonly record struct Vec3(int R, int G, int B);

    private readonly record struct TextSample(Rgb Rgb, Vec3 Direction, int Weight, int Band, int EdgeBand,
        int Contrast);

    private sealed class InkFamily
    {
        public Vec3 Direction;
        public int Support;
        public int Samples;
        public int Bands;
        public int Edges;
        public bool Uniform = true;
        public Rgb UniformInk;
    }

    private readonly record struct TextBackground(Rgb Rgb, int Threshold, bool Varied, int MinGray,
        int MaxGray);

    private readonly record struct TextEvidence(int OpaqueCount, int Count, int TotalWeight,
        TextSample[] Samples, int[] Counts, int[] Representatives, int OccupiedBins, int[] Occupied,
        bool Horizontal, bool LongLine);

    /// <summary>四邻域：平坦判定与字色采样共用。</summary>
    private static readonly (int X, int Y)[] Neighbors = { (-1, 0), (1, 0), (0, -1), (0, 1) };

    // ============ 源行墨迹外接框 ============

    /// <summary>
    /// 量这一行在源图像素里的实际墨迹外接框（局部 quad 坐标，0..quad 宽/高）。
    /// 只收与底色差异足够大、且更接近字色的不透明像素；量不到返回 <see cref="Rect.Empty"/>。
    /// </summary>
    public static Rect MeasureInkBounds(OcrImage image, TextQuad box, Rgb background, Rgb? text,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (box.IsEmpty || !OcrPolygon.IntersectsImage(box, image.Width, image.Height)) return Rect.Empty;
        System.Windows.Size size = OcrProjection.QuadSize(box);
        if (!(size.Width >= 1) || !(size.Height >= 1) ||
            !double.IsFinite(size.Width) || !double.IsFinite(size.Height))
        {
            return Rect.Empty;
        }

        OcrProjection localToSource = OcrProjection.FromQuad(box, size.Width, size.Height);
        if (!localToSource.TryInverse(out OcrProjection sourceToLocal)) return Rect.Empty;
        Rect bounds = box.Bounds;
        int left = Math.Max(0, (int)Math.Floor(bounds.Left));
        int top = Math.Max(0, (int)Math.Floor(bounds.Top));
        int right = Math.Min(image.Width - 1, (int)Math.Ceiling(bounds.Right) - 1);
        int bottom = Math.Min(image.Height - 1, (int)Math.Ceiling(bounds.Bottom) - 1);
        if (right < left || bottom < top) return Rect.Empty;

        Rgb ink = text ?? OcrContrast.ContrastingTextColor(background, null);
        int contrast = Math.Max(1, background.MaxDistance(ink));
        int threshold = Math.Max(24, (int)Math.Ceiling(contrast * 0.45));
        bool knownInk = text.HasValue;
        double minX = double.MaxValue, minY = double.MaxValue;
        double maxX = double.MinValue, maxY = double.MinValue;
        int count = 0;
        for (int y = top; y <= bottom; y++)
        {
            token.ThrowIfCancellationRequested();
            for (int x = left; x <= right; x++)
            {
                if (image.Alpha(x, y) != 255) continue;
                Point local = sourceToLocal.Map(new Point(x + 0.5, y + 0.5));
                if (!double.IsFinite(local.X) || !double.IsFinite(local.Y) ||
                    local.X < 0 || local.X > size.Width || local.Y < 0 || local.Y > size.Height)
                {
                    continue;
                }

                Rgb rgb = image.Pixel(x, y);
                int distance = rgb.MaxDistance(background);
                if (distance < threshold) continue;
                if (knownInk && rgb.MaxDistance(ink) >= distance) continue;
                minX = Math.Min(minX, local.X);
                maxX = Math.Max(maxX, local.X);
                minY = Math.Min(minY, local.Y);
                maxY = Math.Max(maxY, local.Y);
                count++;
            }
        }

        if (count < 4) return Rect.Empty;
        double lx = Math.Max(0, minX - 0.5), ty = Math.Max(0, minY - 0.5);
        double rx = Math.Min(size.Width, maxX + 0.5), by = Math.Min(size.Height, maxY + 0.5);
        double width = rx - lx, height = by - ty;
        if (!(width >= 1) || !(height >= 1) || !double.IsFinite(width) || !double.IsFinite(height))
            return Rect.Empty;
        return new Rect(lx, ty, width, height);
    }

    // ============ 背景色 ============

    /// <summary>估这一行的背景色（拿不到采样时返回白色，保证预览一定有个实底）。</summary>
    public static Rgb EstimateBackground(OcrImage image, TextQuad box,
        IReadOnlyList<TextQuad> textRegions, CancellationToken token = default) =>
        EstimateBackground(image, box, textRegions, null, token);

    /// <summary>
    /// 估背景色；<paramref name="sourceInk"/> 有效时按 OKLab 距离与 RGB 容差剔除贴近字色的内部样本，
    /// 但剩余样本不足 1/8 时整体保留（孤立离群值不能决定底色）。
    /// </summary>
    public static Rgb EstimateBackground(OcrImage image, TextQuad box,
        IReadOnlyList<TextQuad> textRegions, Rgb? sourceInk, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        Rect bounds = box.Bounds;
        if (box.IsEmpty || bounds.Width <= 0 || bounds.Height <= 0) return Rgb.White;
        if (!OcrPolygon.IntersectsImage(box, image.Width, image.Height)) return Rgb.White;

        var visited = new HashSet<long>();
        var interior = new List<Sample>(InteriorGrid * InteriorGrid + 16);
        int interiorCount = 0;

        void Sample(double fx, double fy, bool exterior, List<Sample> target)
        {
            if (fx < 0 || fy < 0 || fx >= image.Width || fy >= image.Height) return;
            int x = (int)fx, y = (int)fy;
            if (exterior && InAny(textRegions, x, y)) return;
            long key = ((long)y << 32) | (uint)x;
            if (!visited.Add(key)) return;
            int alpha = image.Alpha(x, y);
            if (alpha == 0) return;
            Rgb rgb = image.Pixel(x, y);
            bool flat = FlatPixel(image, x, y, rgb);
            target.Add(new Sample(rgb, Perceptual(rgb), flat ? 4 : 1));
        }

        // 先采样行内网格：行内样本优先，外界只用于并列裁决。
        bool clipped = bounds.Left < 0 || bounds.Top < 0 || bounds.Right > image.Width ||
                       bounds.Bottom > image.Height;
        OcrPolygonClip(box, image.Width, image.Height, out Rect interiorBounds, out bool hasInterior);
        if (clipped && !hasInterior)
        {
            // 完全在画布外的框：只可能拿到外圈样本（正常已被 IntersectsImage 挡住）。
            return Rgb.White;
        }

        for (int gy = 0; gy < InteriorGrid; gy++)
        {
            token.ThrowIfCancellationRequested();
            for (int gx = 0; gx < InteriorGrid; gx++)
            {
                double xPhase = (Math.Min(gy, InteriorGrid - 1 - gy) + 0.5) / (InteriorGrid / 2.0);
                double yPhase = (Math.Min(gx, InteriorGrid - 1 - gx) + 0.5) / (InteriorGrid / 2.0);
                double u = (gx + (gx < InteriorGrid / 2 ? xPhase : 1 - xPhase)) / InteriorGrid;
                double v = (gy + (gy < InteriorGrid / 2 ? yPhase : 1 - yPhase)) / InteriorGrid;
                Point point = clipped
                    ? new Point(interiorBounds.X + u * interiorBounds.Width,
                        interiorBounds.Y + v * interiorBounds.Height)
                    : box.PointAt(u, v);
                if (!clipped || box.Contains(point))
                    Sample(point.X, point.Y, false, interior);
            }
        }

        interiorCount = interior.Count;
        var interiorRange = interior;
        if (sourceInk is Rgb ink && interiorCount > 0)
        {
            // 粗体说明字可能成为最大一块平坦色，尤其是照片上：检测出的字色与底色的距离
            // 只要超出压缩半径就保留，别把墨迹当底色。
            const double inkRadius = 2 * ColorRadius;
            Lab inkLab = Perceptual(ink);
            var kept = new List<Sample>(interiorCount);
            foreach (Sample sample in interior)
            {
                if (sample.Lab.DistanceSquared(inkLab) > inkRadius * inkRadius ||
                    sample.Rgb.MaxDistance(ink) > TextBackgroundTolerance)
                {
                    kept.Add(sample);
                }
            }

            if (kept.Count * 8 >= interiorCount) interiorRange = kept;
        }

        if (interiorRange.Count > 0)
            return Dominant(interiorRange, () => SampleExterior(image, box, bounds, textRegions,
                visited, token));

        List<Sample> exterior = SampleExterior(image, box, bounds, textRegions, visited, token);
        if (exterior.Count > 0) return Dominant(exterior, null);
        return Rgb.White;
    }

    private static List<Sample> SampleExterior(OcrImage image, TextQuad box, Rect bounds,
        IReadOnlyList<TextQuad> textRegions, HashSet<long> visited, CancellationToken token)
    {
        var samples = new List<Sample>(SamplesPerSide * 12);
        void Add(double fx, double fy)
        {
            if (fx < 0 || fy < 0 || fx >= image.Width || fy >= image.Height) return;
            int x = (int)fx, y = (int)fy;
            if (InAny(textRegions, x, y)) return;
            long key = ((long)y << 32) | (uint)x;
            if (!visited.Add(key)) return;
            int alpha = image.Alpha(x, y);
            if (alpha == 0) return;
            Rgb rgb = image.Pixel(x, y);
            bool flat = FlatPixel(image, x, y, rgb);
            samples.Add(new Sample(rgb, Perceptual(rgb), flat ? 4 : 1));
        }

        double shortEdge = Math.Min(bounds.Width, bounds.Height);
        double bandWidth = Math.Clamp(shortEdge * 0.12, 2.0, 6.0);
        for (int side = 0; side < 4; side++)
        {
            token.ThrowIfCancellationRequested();
            Point a = box.Points[side];
            Point b = box.Points[(side + 1) & 3];
            double length = Distance(a, b);
            if (length <= 0) continue;
            Vector normal = box.InwardNormal(side);
            int positions = (int)Math.Clamp(length / 2.0, 4.0, SamplesPerSide);
            for (int band = 0; band < 3; band++)
            {
                token.ThrowIfCancellationRequested();
                double distance = 1.5 + band * bandWidth / 2.0;
                for (int i = 0; i < positions; i++)
                {
                    double t = (i + 0.5) / positions;
                    Add(a.X + (b.X - a.X) * t + normal.X * distance,
                        a.Y + (b.Y - a.Y) * t + normal.Y * distance);
                }
            }
        }

        return samples;
    }

    private static void OcrPolygonClip(TextQuad box, int imageWidth, int imageHeight,
        out Rect clippedBounds, out bool hasInterior)
    {
        List<Point> clipped = OcrPolygon.ClipToRect(box, imageWidth, imageHeight);
        Rect bounds = OcrPolygon.Bounds(clipped);
        hasInterior = bounds.Width > 0 && bounds.Height > 0;
        clippedBounds = bounds;
    }

    /// <summary>相邻四像素都与自己相近（±18）才算「平坦」，权重 ×4。</summary>
    private static bool FlatPixel(OcrImage image, int x, int y, Rgb rgb)
    {
        foreach ((int dx, int dy) in Neighbors)
        {
            int nx = x + dx, ny = y + dy;
            if (!image.InBounds(nx, ny)) continue;
            if (image.Alpha(nx, ny) != 255) return false;
            Rgb other = image.Pixel(nx, ny);
            if (Math.Abs(rgb.R - other.R) > 18 || Math.Abs(rgb.G - other.G) > 18 ||
                Math.Abs(rgb.B - other.B) > 18)
            {
                return false;
            }
        }

        return true;
    }

    private sealed class ColorCluster
    {
        public int Weight;
        public double SumL, SumA, SumB;

        public void Add(Sample sample)
        {
            Weight += sample.Weight;
            SumL += sample.Lab.L * sample.Weight;
            SumA += sample.Lab.A * sample.Weight;
            SumB += sample.Lab.B * sample.Weight;
        }

        public Lab Center() => new(SumL / Weight, SumA / Weight, SumB / Weight);
    }

    /// <summary>
    /// 上游 <c>dominantColor</c>：OKLab 坐标细分箱（每箱窄于聚类半径，纯黑与近黑不混色）+
    /// 4 种子两步 OKLab 均值漂移 + 观测代表色；外部样本只在并列不同色时破并列。
    /// </summary>
    private static Rgb Dominant(IReadOnlyList<Sample> samples, Func<List<Sample>>? sampleExterior)
    {
        if (samples.Count == 0) return Rgb.White;
        Rgb first = samples[0].Rgb;
        bool allSame = true;
        foreach (Sample sample in samples)
        {
            if (sample.Rgb != first)
            {
                allSame = false;
                break;
            }
        }

        if (allSame) return first;

        double halfRadius = ColorRadius / 2.0;
        uint ChannelBin(double value) =>
            unchecked((uint)(int)Math.Floor(value / halfRadius)) & 0xffu;

        var histogram = new Dictionary<uint, ColorCluster>(samples.Count);
        foreach (Sample sample in samples)
        {
            uint key = (ChannelBin(sample.Lab.L) << 16) | (ChannelBin(sample.Lab.A) << 8) |
                       ChannelBin(sample.Lab.B);
            if (!histogram.TryGetValue(key, out ColorCluster? cluster))
            {
                cluster = new ColorCluster();
                histogram[key] = cluster;
            }

            cluster.Add(sample);
        }

        var seeds = new List<uint>(histogram.Keys);
        seeds.Sort((lhs, rhs) =>
        {
            int left = histogram[lhs].Weight, right = histogram[rhs].Weight;
            return left != right ? right.CompareTo(left) : lhs.CompareTo(rhs);
        });
        if (seeds.Count > 4) seeds.RemoveRange(4, seeds.Count - 4);

        var winners = new List<(Lab Lab, Rgb Rgb)>(4);
        int bestSupport = -1;
        foreach (uint seed in seeds)
        {
            Lab lab = histogram[seed].Center();
            for (int step = 0; step < 2; step++)
            {
                var cluster = new ColorCluster();
                foreach (Sample sample in samples)
                    if (sample.Lab.DistanceSquared(lab) <= ColorRadiusSquared) cluster.Add(sample);
                if (cluster.Weight == 0) break;
                lab = cluster.Center();
            }

            int support = 0;
            double nearestDistance = double.MaxValue;
            Rgb representative = first;
            foreach (Sample sample in samples)
            {
                double distance = sample.Lab.DistanceSquared(lab);
                if (distance > ColorRadiusSquared) continue;
                support += sample.Weight;
                if (distance < nearestDistance ||
                    (distance == nearestDistance && sample.Rgb.Key < representative.Key))
                {
                    nearestDistance = distance;
                    representative = sample.Rgb;
                }
            }

            if (support > bestSupport)
            {
                bestSupport = support;
                winners.Clear();
                winners.Add((lab, representative));
            }
            else if (support == bestSupport)
            {
                winners.Add((lab, representative));
            }
        }

        Rgb bestRgb = winners[0].Rgb;
        bool tiedSameColor = true;
        for (int i = 1; i < winners.Count; i++)
        {
            if (winners[i].Rgb != bestRgb)
            {
                tiedSameColor = false;
                break;
            }
        }

        if (tiedSameColor) return bestRgb;

        List<Sample> exterior = sampleExterior?.Invoke() ?? new List<Sample>();
        int bestExteriorSupport = -1;
        foreach ((Lab lab, Rgb rgb) in winners)
        {
            int support = 0;
            foreach (Sample sample in exterior)
                if (sample.Lab.DistanceSquared(lab) <= ColorRadiusSquared) support += sample.Weight;
            if (support > bestExteriorSupport ||
                (support == bestExteriorSupport && rgb.Key < bestRgb.Key))
            {
                bestExteriorSupport = support;
                bestRgb = rgb;
            }
        }

        return bestRgb;
    }

    // ============ 背景分类 / 配对色板 ============

    /// <summary>
    /// 上游 <c>captionPanel</c>：文字框正好压在一块字幕底板上时，外圈采到的是底板后面的画面。
    /// 只检查两条长边内侧，必要时再沿长边检查同一深度的底板像素，确认后才认底板色。
    /// </summary>
    private static Rgb? CaptionPanel(OcrImage image, TextQuad quad, Rgb? knownBackground)
    {
        const int samplesPerEdge = 16;
        const int allowedOutliers = 4;
        Vector across = quad.Points[1] - quad.Points[0];
        Vector down = quad.Points[3] - quad.Points[0];
        bool vertical = across.X * across.X + across.Y * across.Y < down.X * down.X + down.Y * down.Y;
        Vector shortEdge = vertical ? across : down;
        double shortLength = Math.Sqrt(shortEdge.X * shortEdge.X + shortEdge.Y * shortEdge.Y);
        if (shortLength <= 0) return null;
        double inset = 0.75 / shortLength;
        if (inset >= 0.25) return null;

        var edges = new Rgb[samplesPerEdge * 2];
        int count = 0, matches = 0;
        for (int i = 0; i < samplesPerEdge; i++)
        {
            double t = (i + 0.5) / samplesPerEdge;
            Point a = Lerp(quad.Points[0], quad.Points[vertical ? 3 : 1], t);
            Point b = Lerp(quad.Points[vertical ? 1 : 3], quad.Points[2], t);
            Vector delta = new((b.X - a.X) * inset, (b.Y - a.Y) * inset);
            foreach (Point p in new[] { new Point(a.X + delta.X, a.Y + delta.Y),
                            new Point(b.X - delta.X, b.Y - delta.Y) })
            {
                if (p.X < 0 || p.X >= image.Width || p.Y < 0 || p.Y >= image.Height) return null;
                int px = (int)p.X, py = (int)p.Y;
                if (image.Alpha(px, py) != 255) return null;
                Rgb rgb = image.Pixel(px, py);
                if (knownBackground is Rgb known &&
                    rgb.MaxDistance(known) <= TextBackgroundTolerance &&
                    ++matches > allowedOutliers)
                {
                    return null;
                }

                edges[count++] = rgb;
            }
        }

        int middle = samplesPerEdge;
        Array.Sort(edges, static (a, b) => a.Key.CompareTo(b.Key));
        Rgb panel = edges[middle];
        int support = 0;
        foreach (Rgb rgb in edges)
            if (rgb.MaxDistance(panel) <= TextBackgroundTolerance) support++;
        if (support < samplesPerEdge * 2 - allowedOutliers) return null;

        bool InsidePanel(double u, double v)
        {
            Point a = Lerp(quad.Points[0], quad.Points[vertical ? 3 : 1], u);
            Point b = Lerp(quad.Points[vertical ? 1 : 3], quad.Points[2], u);
            Point point = Lerp(a, b, v);
            if (point.X < 0 || point.X >= image.Width || point.Y < 0 || point.Y >= image.Height)
                return false;
            int px = (int)point.X, py = (int)point.Y;
            return image.Alpha(px, py) == 255 &&
                   image.Pixel(px, py).MaxDistance(panel) <= TextBackgroundTolerance;
        }

        int PanelSupport(double depth)
        {
            int hits = 0;
            for (int i = 0; i < samplesPerEdge; i++)
            {
                double phase = (i % 4 + 0.5) / 4;
                if (InsidePanel((i + phase) / samplesPerEdge, depth)) hits++;
                if (InsidePanel((i + 1 - phase) / samplesPerEdge, 1 - depth)) hits++;
            }

            return hits;
        }

        if (PanelSupport(1.0 / 3) > samplesPerEdge) return panel;

        Vector longEdge = vertical ? down : across;
        double longLength = Math.Sqrt(longEdge.X * longEdge.X + longEdge.Y * longEdge.Y);
        if (longLength <= 0) return null;
        double aspect = shortLength / longLength;
        foreach (double depth in new[] { 0.15, 0.20, 0.25 })
        {
            double margin = depth * aspect;
            foreach (double u in new[] { margin, 1 - margin })
            {
                foreach (double v in new[] { 0.25, 0.5, 0.75 })
                    if (!InsidePanel(u, v)) return null;
            }

            if (PanelSupport(depth) < samplesPerEdge * 2 - allowedOutliers) return panel;
        }

        return null;
    }

    private static TextBackground? ClassifyTextBackground(OcrImage image, TextQuad quad,
        IReadOnlyList<TextQuad> textRegions, CancellationToken token)
    {
        Point center = new((quad.Points[0].X + quad.Points[1].X + quad.Points[2].X + quad.Points[3].X) / 4,
            (quad.Points[0].Y + quad.Points[1].Y + quad.Points[2].Y + quad.Points[3].Y) / 4);
        var exterior = new Rgb[64];
        int exteriorCount = 0;
        var counts = new int[TextColorBins];
        var representatives = new int[TextColorBins];
        int backgroundBin = 0;
        for (int side = 0; side < 4; side++)
        {
            token.ThrowIfCancellationRequested();
            Vector edge = quad.Points[(side + 1) & 3] - quad.Points[side];
            double length = Math.Sqrt(edge.X * edge.X + edge.Y * edge.Y);
            if (length <= 0) continue;
            Vector normal = new(-edge.Y / length, edge.X / length);
            Vector toCenter = new(center.X - quad.Points[side].X, center.Y - quad.Points[side].Y);
            if (normal.X * toCenter.X + normal.Y * toCenter.Y > 0) normal = -normal;
            for (int i = 0; i < 16; i++)
            {
                double tx = (i + 0.5) / 16;
                double px = quad.Points[side].X + edge.X * tx + normal.X * 2;
                double py = quad.Points[side].Y + edge.Y * tx + normal.Y * 2;
                if (px < 0 || py < 0 || px >= image.Width || py >= image.Height) continue;
                int x = (int)px, y = (int)py;
                if (InAny(textRegions, x, y)) continue;
                if (image.Alpha(x, y) != 255) continue;
                Rgb rgb = image.Pixel(x, y);
                exterior[exteriorCount++] = rgb;
                int bin = rgb.Bin;
                counts[bin]++;
                representatives[bin] = exteriorCount - 1;
                if (counts[bin] > counts[backgroundBin]) backgroundBin = bin;
            }
        }

        Rgb bg = exteriorCount >= 8
            ? exterior[representatives[backgroundBin]]
            : EstimateBackground(image, quad, textRegions, token);
        var noiseHistogram = new int[256];
        for (int i = 0; i < exteriorCount; i++)
            noiseHistogram[exterior[i].MaxDistance(bg)]++;
        int noise = exteriorCount >= 8
            ? HistogramQuantile(noiseHistogram, (exteriorCount * 3 + 3) / 4)
            : 0;

        if (CaptionPanel(image, quad, noise > MaxTextNoise ? null : bg) is Rgb panel)
            return new TextBackground(panel, TextBackgroundTolerance, false, 0, 255);
        if (noise <= MaxTextNoise)
            return new TextBackground(bg, Math.Max(TextBackgroundTolerance, noise * 2 + 4), false, 0, 255);

        // 照片 / 双色底：第二块底色相对主色也像墨迹，只把超出整个外圈亮度范围的笔画当字。
        int darkest = 255, lightest = 0;
        for (int i = 0; i < exteriorCount; i++)
        {
            int gray = exterior[i].Gray;
            darkest = Math.Min(darkest, gray);
            lightest = Math.Max(lightest, gray);
        }

        if (darkest <= MaxTextNoise && lightest >= 255 - MaxTextNoise) return null;
        return new TextBackground(bg, MaxTextNoise, true, darkest - MaxTextNoise, lightest + MaxTextNoise);
    }

    // ============ 字色 ============

    /// <summary>
    /// 估字色时的采样框：沿短轴两端各收 0.5 px，避开检测框外沿的底色 / 次像素边。
    /// RapidOcrNet 的检测框通常比 Snow Shot worker 高 2–3 px，不收这半像素时
    /// 下采样截图里的振铃暗边会被当成主色（如灰色副标题 #68686F 被估成 #4B4B53）。
    /// </summary>
    public static TextQuad TextColorSampleQuad(TextQuad quad)
    {
        if (quad.IsEmpty) return quad;
        System.Windows.Size size = OcrProjection.QuadSize(quad);
        if (!(size.Width > 0) || !(size.Height > 0)) return quad;
        Point Lerp(Point a, Point b, double t) => new(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t);
        if (size.Width >= size.Height)
        {
            if (size.Height <= 1.0) return quad;
            double t = 0.5 / size.Height;
            return new TextQuad(
                Lerp(quad.TopLeft, quad.BottomLeft, t),
                Lerp(quad.TopRight, quad.BottomRight, t),
                Lerp(quad.BottomRight, quad.TopRight, t),
                Lerp(quad.BottomLeft, quad.TopLeft, t));
        }

        if (size.Width <= 1.0) return quad;
        double u = 0.5 / size.Width;
        return new TextQuad(
            Lerp(quad.TopLeft, quad.TopRight, u),
            Lerp(quad.TopRight, quad.TopLeft, u),
            Lerp(quad.BottomRight, quad.BottomLeft, u),
            Lerp(quad.BottomLeft, quad.BottomRight, u));
    }

    /// <summary>
    /// 估这一行的字色（对齐 v1.9.2：外圈 / 底板判定 + 方向分族 + 核心覆盖 / 墨水均匀性 + 对比度提纯）；
    /// 没有可靠证据返回 null，由渲染侧按对比度兜底色。
    /// </summary>
    public static Rgb? EstimateTextColor(OcrImage image, TextQuad box, Rgb background,
        IReadOnlyList<TextQuad> textRegions, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        Rect bounds = box.Bounds;
        if (box.IsEmpty || bounds.Width <= 0 || bounds.Height <= 0) return null;
        if (!OcrPolygon.IntersectsImage(box, image.Width, image.Height)) return null;

        TextBackground? classified = ClassifyTextBackground(image, box, textRegions, token);
        if (classified is not TextBackground backgroundInfo) return null;

        Rect imageBounds = new(0, 0, image.Width, image.Height);
        bool clipped = !imageBounds.Contains(bounds);
        Rect clippedBounds = Rect.Intersect(bounds, imageBounds);
        double width = clipped
            ? clippedBounds.Width
            : Distance(box.Points[0], box.Points[1]);
        double height = clipped
            ? clippedBounds.Height
            : Distance(box.Points[0], box.Points[3]);
        if (width < 1 || height < 1) return null;

        // ---- 采样网格（稠密时固定半格相位；稀疏时用非周期相位，避开重复字形间隙） ----
        int columns = Math.Clamp(
            (int)Math.Min(Math.Ceiling(width), Math.Sqrt(TextColorSamples * width / height)),
            1, TextColorSamples);
        int rows = Math.Clamp(
            (int)Math.Min(Math.Ceiling(height), (double)(TextColorSamples / columns)),
            1, TextColorSamples / columns);
        bool dense = columns >= Math.Ceiling(width) && rows >= Math.Ceiling(height);
        var phaseX = new double[rows];
        for (int y = 0; y < rows; y++)
            phaseX[y] = dense ? 0.5 : 0.15 + 0.7 * ((y + 1) * 0.61803398875 % 1.0);
        var phaseY = new double[columns];
        for (int x = 0; x < columns; x++)
            phaseY[x] = dense ? 0.5 : 0.15 + 0.7 * ((x + 1) * 0.75487766625 % 1.0);

        var candidates = new List<(int X, int Y, Rgb Rgb, int Band)>(TextColorSamples);
        int opaqueCount = 0;
        for (int y = 0; y < rows; y++)
        {
            token.ThrowIfCancellationRequested();
            double xPhase = phaseX[y];
            for (int x = 0; x < columns; x++)
            {
                double u = (x + xPhase) / columns;
                double v = (y + phaseY[x]) / rows;
                Point p = clipped
                    ? new Point(clippedBounds.X + u * clippedBounds.Width,
                        clippedBounds.Y + v * clippedBounds.Height)
                    : Bilinear(box, u, v);
                if (p.X < 0 || p.Y < 0 || p.X >= image.Width || p.Y >= image.Height ||
                    (clipped && !box.Contains(p)))
                {
                    continue;
                }

                int px = (int)p.X, py = (int)p.Y;
                if (image.Alpha(px, py) != 255) continue;
                opaqueCount++;
                Rgb rgb = image.Pixel(px, py);
                int band = 1 << Math.Min(7, (int)Math.Min(7, (width >= height ? u : v) * 8));
                candidates.Add((px, py, rgb, band));
            }
        }

        Point[] corners = box.Points;
        Vector axis = corners[width >= height ? 1 : 3] - corners[0];
        bool horizontal = Math.Abs(axis.X) >= Math.Abs(axis.Y);
        bool longLine = Math.Max(width, height) >= 48;
        var counts = new int[TextColorBins];
        var representatives = new int[TextColorBins];
        var samples = new TextSample[TextColorSamples];
        int sampleCount = 0, totalWeight = 0, occupied = 0;
        var occupiedBins = new int[TextColorSamples];

        void AddSample(int x, int y, Rgb rgb, int band)
        {
            int distance = rgb.MaxDistance(backgroundInfo.Rgb);
            if (distance <= backgroundInfo.Threshold) return;
            int neighbors = 0, edgeBand = 0;
            Rgb Neighbor(int nx, int ny, bool alongText)
            {
                if (!image.InBounds(nx, ny)) return rgb;
                Rgb other = image.Pixel(nx, ny);
                if (image.Alpha(nx, ny) != 255) return rgb;
                if (rgb.MaxDistance(other) <= 24) neighbors++;
                else if (alongText && backgroundInfo.Varied) edgeBand = band;
                return other;
            }

            Rgb leftRgb = Neighbor(x - 1, y, horizontal);
            Rgb rightRgb = Neighbor(x + 1, y, horizontal);
            bool needVertical = backgroundInfo.Varied && !horizontal;
            if (neighbors < 2 || needVertical) Neighbor(x, y - 1, !horizontal);
            if (neighbors < 2 || needVertical) Neighbor(x, y + 1, !horizontal);

            int weight = (neighbors >= 2 ? 2 : 1) * (distance >= 64 ? 2 : 1);
            // 三像素水平滤波只用于「分族」；输出与核心统计仍用原始像素。
            Rgb directionRgb = new(
                (byte)((leftRgb.R + 2 * rgb.R + rightRgb.R + 2) / 4),
                (byte)((leftRgb.G + 2 * rgb.G + rightRgb.G + 2) / 4),
                (byte)((leftRgb.B + 2 * rgb.B + rightRgb.B + 2) / 4));
            int directionDistance = directionRgb.MaxDistance(backgroundInfo.Rgb);
            if (directionDistance <= backgroundInfo.Threshold / 2) return;
            var direction = new Vec3(
                (directionRgb.R - backgroundInfo.Rgb.R) * 255 / directionDistance,
                (directionRgb.G - backgroundInfo.Rgb.G) * 255 / directionDistance,
                (directionRgb.B - backgroundInfo.Rgb.B) * 255 / directionDistance);
            int bin = (((direction.R + 255) >> 5) << 8) | (((direction.G + 255) >> 5) << 4) |
                      ((direction.B + 255) >> 5);
            if (counts[bin] == 0) occupiedBins[occupied++] = bin;
            counts[bin] += weight;
            representatives[bin] = sampleCount;
            samples[sampleCount++] = new TextSample(rgb, direction, weight, band, edgeBand, 0);
            totalWeight += weight;
        }

        if (backgroundInfo.Varied)
        {
            // 花底先筛「超出外圈灰度范围」的候选：只保留可能是墨迹的样本，再做邻域读取。
            var possible = new List<(int X, int Y, Rgb Rgb, int Band)>(candidates.Count);
            int bands = 0;
            foreach ((int x, int y, Rgb rgb, int band) in candidates)
            {
                int gray = rgb.Gray;
                if (gray >= backgroundInfo.MinGray && gray <= backgroundInfo.MaxGray) continue;
                possible.Add((x, y, rgb, band));
                bands |= band;
            }

            if (possible.Count < 8 || possible.Count * 16 < opaqueCount ||
                BitOperations.PopCount((uint)bands) < 6)
            {
                return null;
            }

            foreach ((int x, int y, Rgb rgb, int band) in possible)
                AddSample(x, y, rgb, band);
        }
        else
        {
            foreach ((int x, int y, Rgb rgb, int band) in candidates)
                AddSample(x, y, rgb, band);
        }

        // 采样点里绝大多数都「不像字」：说明这不是一格文字，或底色本身有纹理。
        if (sampleCount < 8 || sampleCount * 5 > opaqueCount * 4) return null;

        var evidence = new TextEvidence(opaqueCount, sampleCount, totalWeight, samples, counts,
            representatives, occupied, occupiedBins, horizontal, longLine);
        return SelectColor(evidence, backgroundInfo);
    }

    private static int SameDirection(Vec3 a, Vec3 b) =>
        Math.Max(Math.Abs(a.R - b.R), Math.Max(Math.Abs(a.G - b.G), Math.Abs(a.B - b.B)));

    private static bool EnoughCoverage(TextBackground background, int opaqueCount, int coreCount,
        int coreBands, int coreEdges) =>
        !background.Varied ||
        (coreCount * 16 >= opaqueCount && BitOperations.PopCount((uint)coreBands) >= 6 &&
         BitOperations.PopCount((uint)coreEdges) >= 3);

    private static InkFamily? DominantFamily(TextEvidence evidence)
    {
        var seeds = new int[evidence.OccupiedBins];
        Array.Copy(evidence.Occupied, seeds, evidence.OccupiedBins);
        Array.Sort(seeds, (a, b) =>
        {
            int left = evidence.Counts[a], right = evidence.Counts[b];
            return left != right ? right.CompareTo(left) : a.CompareTo(b);
        });
        int seedLimit = Math.Min(8, seeds.Length);
        var directions = new Vec3[4];
        int directionCount = 0;
        InkFamily? best = null;
        for (int si = 0; si < seedLimit; si++)
        {
            if (directionCount == 4) break;
            TextSample representative = evidence.Samples[evidence.Representatives[seeds[si]]];
            Vec3 direction = representative.Direction;
            bool seen = false;
            for (int i = 0; i < directionCount; i++)
            {
                if (SameDirection(directions[i], direction) <= 56)
                {
                    seen = true;
                    break;
                }
            }

            if (seen) continue;
            directions[directionCount++] = direction;
            var family = new InkFamily { Direction = direction, UniformInk = representative.Rgb };
            for (int i = 0; i < evidence.Count; i++)
            {
                TextSample sample = evidence.Samples[i];
                if (evidence.OccupiedBins != 1 && SameDirection(sample.Direction, direction) > 56)
                    continue;
                family.Samples++;
                family.Support += sample.Weight;
                family.Bands |= sample.Band;
                family.Edges |= sample.EdgeBand;
                if (sample.Rgb != family.UniformInk) family.Uniform = false;
            }

            if (family.Support == evidence.TotalWeight) return family;
            if (best == null || family.Support > best.Support) best = family;
        }

        return best;
    }

    private static int ProjectContrast(TextEvidence evidence, TextBackground background,
        InkFamily family, Vec3 direction)
    {
        var histogram = new int[256];
        int projectionScale = Math.Abs(direction.R) + Math.Abs(direction.G) + Math.Abs(direction.B);
        if (projectionScale <= 0) projectionScale = 1;
        for (int i = 0; i < evidence.Count; i++)
        {
            TextSample sample = evidence.Samples[i];
            if (SameDirection(sample.Direction, direction) <= 56)
            {
                int projection = ((sample.Rgb.R - background.Rgb.R) * direction.R +
                                  (sample.Rgb.G - background.Rgb.G) * direction.G +
                                  (sample.Rgb.B - background.Rgb.B) * direction.B) / projectionScale;
                int contrast = Math.Clamp(projection, 0, 255);
                evidence.Samples[i] = sample with { Contrast = contrast };
                histogram[contrast] += sample.Weight;
            }
            else
            {
                evidence.Samples[i] = sample with { Contrast = -1 };
            }
        }

        return HistogramQuantile(histogram, (family.Support * 3 + 3) / 4);
    }

    private static Rgb? StrokeColor(TextEvidence evidence, TextBackground background, InkFamily family,
        int coreThreshold)
    {
        var counts = new int[TextColorBins];
        var representatives = new int[TextColorBins];
        int bestBin = 0;
        for (int i = 0; i < evidence.Count; i++)
        {
            TextSample sample = evidence.Samples[i];
            if (sample.Contrast < coreThreshold) continue;
            int bin = sample.Rgb.Bin;
            counts[bin] += sample.Weight;
            representatives[bin] = i;
            if (counts[bin] > counts[bestBin]) bestBin = bin;
        }

        Rgb seed = evidence.Samples[representatives[bestBin]].Rgb;
        int support = 0, red = 0, green = 0, blue = 0;
        int coreCount = 0, coreBands = 0, coreEdges = 0;
        for (int i = 0; i < evidence.Count; i++)
        {
            TextSample sample = evidence.Samples[i];
            if (sample.Contrast < coreThreshold || sample.Rgb.MaxDistance(seed) > 24) continue;
            coreCount++;
            coreBands |= sample.Band;
            coreEdges |= sample.EdgeBand;
            support += sample.Weight;
            red += sample.Rgb.R * sample.Weight;
            green += sample.Rgb.G * sample.Weight;
            blue += sample.Rgb.B * sample.Weight;
        }

        if (support < 6 ||
            !EnoughCoverage(background, evidence.OpaqueCount, coreCount, coreBands, coreEdges))
        {
            return null;
        }
        var mean = new Rgb((byte)((red + support / 2) / support),
            (byte)((green + support / 2) / support), (byte)((blue + support / 2) / support));
        if (mean == seed) return seed;
        Rgb representative = seed;
        int nearest = 256;
        for (int i = 0; i < evidence.Count; i++)
        {
            TextSample sample = evidence.Samples[i];
            if (sample.Contrast < coreThreshold) continue;
            int distance = sample.Rgb.MaxDistance(mean);
            if (distance < nearest ||
                (distance == nearest && sample.Rgb.Key < representative.Key))
            {
                nearest = distance;
                representative = sample.Rgb;
            }
        }

        return representative;
    }

    private static Rgb? SelectColor(TextEvidence evidence, TextBackground background)
    {
        InkFamily? family = DominantFamily(evidence);
        if (family == null || family.Support < 12 || family.Support * 5 < evidence.TotalWeight ||
            (evidence.LongLine && BitOperations.PopCount((uint)family.Bands) < 2))
        {
            return null;
        }

        // 整族同色：所有族成员都属于核心，跨多个方向分箱也保持同一颜色。
        if (family.Uniform)
        {
            return EnoughCoverage(background, evidence.OpaqueCount, family.Samples, family.Bands,
                family.Edges)
                ? family.UniformInk
                : null;
        }

        int coreThreshold = ProjectContrast(evidence, background, family, family.Direction);
        return StrokeColor(evidence, background, family, coreThreshold);
    }

    // ============ 逐源行字色 ============

    /// <summary>
    /// 按每个源行 quad 估字色（<c>prepareScreenshotOcrTextColors</c> 口径）：每个源行先估自己的背景，
    /// 再用同一份排除区域估字色；某行估不出就是 <c>null</c>，不拿别行颜色硬填。
    /// </summary>
    public static IReadOnlyList<Rgb?> EstimateSourceLineTextColors(OcrImage image,
        IReadOnlyList<TextQuad> sourceLineQuads, IReadOnlyList<TextQuad> textRegions,
        CancellationToken token = default)
    {
        var result = new Rgb?[sourceLineQuads.Count];
        for (int i = 0; i < sourceLineQuads.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            TextQuad quad = sourceLineQuads[i];
            Rgb background = EstimateBackground(image, quad, textRegions, token);
            result[i] = EstimateTextColor(image, quad, background, textRegions, token);
        }

        return result;
    }

    /// <summary>
    /// 段落的代表字色：有效且外接框面积最大的源行；面积并列取先出现的源行（不取首行、不混色）。
    /// </summary>
    public static Rgb? RepresentativeTextColor(IReadOnlyList<TextQuad> sourceLineQuads,
        IReadOnlyList<Rgb?> sourceLineTextColors)
    {
        Rgb? best = null;
        double bestArea = -1;
        int count = Math.Min(sourceLineQuads.Count, sourceLineTextColors.Count);
        for (int i = 0; i < count; i++)
        {
            if (sourceLineTextColors[i] is not Rgb color) continue;
            Rect bounds = sourceLineQuads[i].Bounds;
            double area = bounds.Width * bounds.Height;
            if (area > bestArea)
            {
                bestArea = area;
                best = color;
            }
        }

        return best;
    }

    // ============ 小工具 ============

    private static bool InAny(IReadOnlyList<TextQuad> regions, int x, int y)
    {
        for (int i = 0; i < regions.Count; i++)
            if (regions[i].ContainsPixel(x, y)) return true;

        return false;
    }

    private static Point Lerp(Point a, Point b, double t) =>
        new(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t);

    private static Point Bilinear(TextQuad quad, double u, double v)
    {
        Point left = Lerp(quad.Points[0], quad.Points[3], v);
        Point right = Lerp(quad.Points[1], quad.Points[2], v);
        return Lerp(left, right, u);
    }

    private static double Distance(Point a, Point b)
    {
        double dx = b.X - a.X, dy = b.Y - a.Y;
        return Math.Sqrt(dx * dx + dy * dy);
    }

    private static int HistogramQuantile(int[] histogram, int rank)
    {
        for (int i = 0; i < histogram.Length; i++)
        {
            rank -= histogram[i];
            if (rank <= 0) return i;
        }

        return histogram.Length - 1;
    }

    /// <summary>OKLab（上游 <c>perceptualColor</c>）：暗底与高饱和面板也能分开亮度 / 彩度。</summary>
    internal static Lab Perceptual(Rgb rgb)
    {
        double Linear(byte channel)
        {
            double value = channel / 255.0;
            return value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
        }

        double r = Linear(rgb.R), g = Linear(rgb.G), b = Linear(rgb.B);
        double l = Math.Cbrt(0.4122214708 * r + 0.5363325363 * g + 0.0514459929 * b);
        double m = Math.Cbrt(0.2119034982 * r + 0.6806995451 * g + 0.1073969566 * b);
        double s = Math.Cbrt(0.0883024619 * r + 0.2817188376 * g + 0.6299787005 * b);
        return new Lab(
            0.2104542553 * l + 0.7936177850 * m - 0.0040720468 * s,
            1.9779984951 * l - 2.4285922050 * m + 0.4505937099 * s,
            0.0259040371 * l + 0.7827717662 * m - 0.8086757660 * s);
    }
}
