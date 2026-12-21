using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows;

namespace LTools.Features.CapturePro;

/// <summary>
/// #3110 译文可扩展空间：为每个文字 quad 沿四条边逐像素探测「背景保持均匀 / 不压其它行擦除区」的可扩展范围，
/// 结果全部保存在原 quad 的单位坐标（0..1）里，不保留源位图。
/// </summary>
/// <remarks>
/// <para>
/// 上游 <c>screenshotocrtranslationspace.cpp</c> 的 C# 纯逻辑移植（不做 UI / WPF 位图依赖，自测可直跑）：
/// 8px 图块缓存亮度范围，细节块回退逐像素（含微弱表格线判定）；四条边先单向扩展再组合，保留每一步的
/// 累计亮度变化点，拟合时按文字墨色是否还能保持 3.0 对比度逐段裁回。
/// </para>
/// <para>
/// 邻居预留通过 128px 空间索引计算：只有可扩展范围真正相碰的行才互相成为邻居；
/// 拟合先按原框预留各自的等份额度，再由「更挤的单元」优先借用未使用的空间。
/// </para>
/// </remarks>
internal sealed class OcrTranslationSpace
{
    public const double Clearance = 2.0;
    public static readonly Rect UnitRect = new(0, 0, 1, 1);

    public enum SpaceEdge
    {
        Left,
        Right,
        Top,
        Bottom,
    }

    public readonly record struct Limit(SpaceEdge Edge, double Amount, OcrLuminanceRange Light);

    public sealed class Area
    {
        public Rect Rect = UnitRect;
        public List<Limit> Limits = new();

        /// <summary>按当前墨色亮度裁出这个候选区域里仍保持 3.0 对比度的部分。</summary>
        public Rect ReadableRect(Rect available, double ink)
        {
            Rect result = SpaceRects.Intersect(Rect, available);
            if (!SpaceRects.HasArea(result)) result = UnitRect;
            foreach (Limit limit in Limits)
            {
                if (limit.Light.Readable(ink)) continue;
                switch (limit.Edge)
                {
                    case SpaceEdge.Left:
                        result = SpaceRects.SetLeft(result, Math.Max(result.Left, -limit.Amount));
                        break;
                    case SpaceEdge.Right:
                        result = SpaceRects.SetRight(result, Math.Min(result.Right, 1 + limit.Amount));
                        break;
                    case SpaceEdge.Top:
                        result = SpaceRects.SetTop(result, Math.Max(result.Top, -limit.Amount));
                        break;
                    case SpaceEdge.Bottom:
                        result = SpaceRects.SetBottom(result, Math.Min(result.Bottom, 1 + limit.Amount));
                        break;
                }
            }

            return SpaceRects.Union(result, UnitRect);
        }
    }

    public sealed class Block
    {
        public int Index;
        public OcrProjection ToPixels = OcrProjection.Identity;
        public OcrProjection ToUnit = OcrProjection.Identity;
        public Rect Source;
        public Rect Reach;
        public List<Area> Areas = new();
        public List<int> Neighbors = new();
        public TextQuad Quad = TextQuad.Empty;
        public IReadOnlyList<TextQuad> SourceRows = Array.Empty<TextQuad>();
        public bool SmartMerge;
    }

    private OcrTranslationSpace(int width, int height, IReadOnlyList<Block> blocks)
    {
        Width = width;
        Height = height;
        Blocks = blocks;
    }

    public int Width { get; }
    public int Height { get; }
    public IReadOnlyList<Block> Blocks { get; }

    public bool Matches(IReadOnlyList<OcrTextLine> lines)
    {
        if (lines.Count != Blocks.Count) return false;
        for (int i = 0; i < lines.Count; i++)
        {
            OcrTextLine line = lines[i];
            Block block = Blocks[i];
            if (block.Quad != line.Quad || block.SmartMerge != line.SmartMergeTranslation)
                return false;
            IReadOnlyList<TextQuad> rows = line.SourceLineQuads;
            if (block.SourceRows.Count != rows.Count) return false;
            for (int j = 0; j < rows.Count; j++)
                if (block.SourceRows[j] != rows[j]) return false;
        }

        return true;
    }

    public static OcrTranslationSpace? Analyze(OcrImage image, IReadOnlyList<OcrTextLine> lines,
        CancellationToken token = default)
    {
        if (token.IsCancellationRequested || image.Width < 1 || image.Height < 1 || lines.Count == 0)
            return null;

        var background = new Background(image, token);
        for (int i = 0; i < lines.Count; i++)
        {
            if (token.IsCancellationRequested) return null;
            OcrTextLine line = lines[i];
            if (!FiniteQuad(line.Quad)) return null;
            foreach (TextQuad row in line.SourceLineQuads)
                if (!FiniteQuad(row)) return null;
            background.Reserve(line, i);
        }

        var blocks = new Block[lines.Count];
        var cells = new Dictionary<(int, int), List<int>>();
        var visited = new int[lines.Count];
        Array.Fill(visited, -1);
        for (int i = 0; i < lines.Count; i++)
        {
            if (token.IsCancellationRequested) return null;
            OcrTextLine line = lines[i];
            var block = new Block
            {
                Index = i,
                Quad = line.Quad,
                SourceRows = line.SourceLineQuads,
                SmartMerge = line.SmartMergeTranslation,
            };
            blocks[i] = block;
            FindAreas(background, block, line.Quad, image.Width, image.Height);

            Rect clipped = SpaceRects.Intersect(
                SpaceRects.Adjust(block.Reach, -Clearance, -Clearance, Clearance, Clearance),
                new Rect(0, 0, image.Width, image.Height));
            if (!SpaceRects.HasArea(clipped)) continue;
            int pixelLeft = (int)Math.Floor(clipped.Left);
            int pixelTop = (int)Math.Floor(clipped.Top);
            int pixelRight = Math.Min(image.Width - 1, (int)Math.Ceiling(clipped.Right) - 1);
            int pixelBottom = Math.Min(image.Height - 1, (int)Math.Ceiling(clipped.Bottom) - 1);
            if (pixelRight < pixelLeft || pixelBottom < pixelTop) continue;
            Rect aligned = new(pixelLeft, pixelTop, pixelRight - pixelLeft + 1,
                pixelBottom - pixelTop + 1);
            int leftCell = pixelLeft / 128;
            int rightCell = pixelRight / 128;
            int topCell = pixelTop / 128;
            int bottomCell = pixelBottom / 128;
            for (int cy = topCell; cy <= bottomCell; cy++)
            {
                for (int cx = leftCell; cx <= rightCell; cx++)
                {
                    var key = (cx, cy);
                    if (cells.TryGetValue(key, out List<int>? indices))
                    {
                        foreach (int j in indices)
                        {
                            if (visited[j] == i) continue;
                            visited[j] = i;
                            if (SpaceRects.IntersectsStrict(blocks[j].Reach, aligned))
                            {
                                block.Neighbors.Add(j);
                                blocks[j].Neighbors.Add(i);
                            }
                        }

                        indices.Add(i);
                    }
                    else
                    {
                        cells[key] = new List<int> { i };
                    }
                }
            }
        }

        return token.IsCancellationRequested
            ? null
            : new OcrTranslationSpace(image.Width, image.Height, blocks);
    }

    private static bool FiniteQuad(TextQuad quad)
    {
        Point[] points = quad.Points;
        if (points.Length != 4) return false;
        foreach (Point p in points)
            if (!double.IsFinite(p.X) || !double.IsFinite(p.Y)) return false;
        return true;
    }

    private static bool ConvexQuad(TextQuad quad)
    {
        Point[] points = quad.Points;
        if (points.Length != 4) return false;
        double winding = 0;
        for (int i = 0; i < 4; i++)
        {
            Point a = new(points[(i + 1) % 4].X - points[i].X, points[(i + 1) % 4].Y - points[i].Y);
            Point b = new(points[(i + 2) % 4].X - points[(i + 1) % 4].X,
                points[(i + 2) % 4].Y - points[(i + 1) % 4].Y);
            double lengthSquared = a.X * a.X + a.Y * a.Y;
            double cross = a.X * b.Y - a.Y * b.X;
            if (lengthSquared < 1e-12 || Math.Abs(cross) < 1e-8 ||
                (i > 0 && cross * winding <= 0))
            {
                return false;
            }

            winding = cross;
        }

        return true;
    }

    private static void FindAreas(Background background, Block block, TextQuad quad, int width,
        int height)
    {
        if (!ConvexQuad(quad)) return;
        block.Source = quad.Bounds;
        block.Reach = block.Source;
        if (block.Source.Left < 0 || block.Source.Top < 0 || block.Source.Right > width ||
            block.Source.Bottom > height)
        {
            return;
        }

        Point[] corners = { new(0, 0), new(1, 0), new(1, 1), new(0, 1) };
        if (!OcrProjection.TryQuadToQuad(corners, quad.Points, out OcrProjection toPixels) ||
            !toPixels.IsFinite || !toPixels.TryInverse(out OcrProjection toUnit)) return;
        block.ToPixels = toPixels;
        block.ToUnit = toUnit;
        double w = OcrProjection.EdgeLength(quad.Points[0], quad.Points[1]);
        double h = OcrProjection.EdgeLength(quad.Points[0], quad.Points[3]);
        if (w < 1 || h < 1) return;
        double limit = Math.Min(Math.Max(width, height),
            Math.Max(2 * Math.Max(w, h), 24 * Math.Min(w, h)));
        if (Math.Abs(toPixels.M31) * (1 + limit / w) + Math.Abs(toPixels.M32) * (1 + limit / h) > 0.5)
            return;

        void Extend(Area area, bool horizontal)
        {
            foreach (bool before in new[] { false, true })
                Grow(background, block, toUnit, area, horizontal, before, horizontal ? w : h, limit);
        }

        void Keep(Area area)
        {
            if (area.Rect == UnitRect) return;
            foreach (Area old in block.Areas)
                if (old.Rect == area.Rect) return;
            var copy = new Area { Rect = area.Rect, Limits = new List<Limit>(area.Limits) };
            block.Areas.Add(copy);
            block.Reach = SpaceRects.Union(block.Reach, toPixels.BoundsOf(area.Rect));
        }

        foreach (bool horizontal in new[] { true, false })
        {
            var area = new Area();
            Extend(area, horizontal);
            Keep(area);
            Extend(area, !horizontal);
            Keep(area);
        }
    }

    private static void Grow(Background background, Block block, OcrProjection toUnit, Area area,
        bool horizontal, bool before, double length, double limit)
    {
        Rect start = area.Rect;
        SpaceEdge edge = horizontal
            ? before ? SpaceEdge.Left : SpaceEdge.Right
            : before ? SpaceEdge.Top : SpaceEdge.Bottom;
        OcrLuminanceRange cumulative = OcrLuminanceRange.Empty;
        double distance = 0;
        int step = Background.TileSize;
        while (distance < limit)
        {
            double next = Math.Min(limit, distance + step);
            double offset = before ? -next / length : 1 + distance / length;
            double width = (next - distance) / length;
            Rect strip = horizontal
                ? SpaceRects.Make(offset, start.Top, offset + width, start.Bottom)
                : SpaceRects.Make(start.Left, offset, start.Right, offset + width);
            OcrLuminanceRange light = cumulative;
            if (!background.Clear(strip, block, toUnit, ref light))
            {
                if (step == 1) break;
                step = 1;
                continue;
            }

            if (light != cumulative)
            {
                double safe = Math.Max(0, distance - Clearance) / length;
                area.Limits.Add(new Limit(edge, safe, light));
                cumulative = light;
            }

            distance = next;
        }

        double amount = Math.Max(0, distance - Clearance) / length;
        switch (edge)
        {
            case SpaceEdge.Left:
                area.Rect = SpaceRects.SetLeft(area.Rect, -amount);
                break;
            case SpaceEdge.Right:
                area.Rect = SpaceRects.SetRight(area.Rect, 1 + amount);
                break;
            case SpaceEdge.Top:
                area.Rect = SpaceRects.SetTop(area.Rect, -amount);
                break;
            case SpaceEdge.Bottom:
                area.Rect = SpaceRects.SetBottom(area.Rect, 1 + amount);
                break;
        }
    }

    private sealed class Background
    {
        public const int TileSize = 8;
        private const int CellSize = 64;
        private const int NoiseFloor = 5;
        private const int FaintRuleLimit = 7;

        private readonly OcrImage _image;
        private readonly CancellationToken _token;
        private readonly int _width;
        private readonly int _height;
        private readonly int _columns;
        private readonly int _tileRows;
        private Tile[] _tiles;
        private readonly List<Rect> _reserved = new();
        private readonly Dictionary<(int, int), List<int>> _cells = new();

        private struct Tile
        {
            public OcrLuminanceRange Light;
            public bool Ready;
            public bool Detail;
        }

        public Background(OcrImage image, CancellationToken token)
        {
            _image = image;
            _token = token;
            _width = image.Width;
            _height = image.Height;
            _columns = (_width + TileSize - 1) / TileSize;
            _tileRows = (_height + TileSize - 1) / TileSize;
            _tiles = new Tile[_columns * _tileRows];
        }

        private bool Contains(int x, int y) => x >= 0 && y >= 0 && x < _width && y < _height;

        private Rgb Pixel(int x, int y) => _image.Pixel(x, y);

        private static int Difference(Rgb a, Rgb b) => a.MaxDistance(b);

        private bool FaintRule(int x, int y, int dx, int dy, Rgb a, Rgb b)
        {
            if (Contains(x - dx, y - dy) && Contains(x + 2 * dx, y + 2 * dy) &&
                Difference(Pixel(x - dx, y - dy), Pixel(x + 2 * dx, y + 2 * dy)) >
                2 * Difference(a, b))
            {
                return false;
            }

            foreach (int k in new[] { -1, 1 })
            {
                int i = x + k * dy, j = y + k * dx;
                if (!Contains(i, j) || Pixel(i, j) != a ||
                    _image.Alpha(i, j) != _image.Alpha(x, y) ||
                    Pixel(i + dx, j + dy) != b ||
                    _image.Alpha(i + dx, j + dy) != _image.Alpha(x + dx, y + dy))
                    return false;
            }

            return true;
        }

        private bool Inspect(PixBox bounds, ref OcrLuminanceRange light, OcrProjection? toUnit = null,
            Rect? strip = null)
        {
            for (int y = bounds.Top; y <= bounds.Bottom; y++)
            {
                _token.ThrowIfCancellationRequested();
                for (int x = bounds.Left; x <= bounds.Right; x++)
                {
                    double cx = x + 0.5, cy = y + 0.5;
                    if (toUnit != null && strip is Rect region)
                    {
                        Point mapped = toUnit.Value.Map(cx, cy);
                        if (!SpaceRects.Contains(region, mapped.X, mapped.Y)) continue;
                    }

                    Rgb rgb = Pixel(x, y);
                    if (_image.Alpha(x, y) != 255) return false;
                    light = light.Including(OcrContrast.RelativeLuminance(rgb));
                    bool Edge(int dx, int dy)
                    {
                        int nx = x + dx, ny = y + dy;
                        if (!Contains(nx, ny)) return false;
                        Rgb other = Pixel(nx, ny);
                        if (rgb == other && _image.Alpha(nx, ny) == 255) return false;
                        int delta = Difference(rgb, other);
                        if (_image.Alpha(nx, ny) == 255 &&
                            (delta < NoiseFloor ||
                             (delta <= FaintRuleLimit && !FaintRule(x, y, dx, dy, rgb, other))))
                        {
                            return false;
                        }

                        if (toUnit != null)
                        {
                            Point mapped = toUnit.Value.Map(cx + dx, cy + dy);
                            if (SpaceRects.UnitContains(mapped.X, mapped.Y)) return false;
                        }

                        return true;
                    }

                    if (((toUnit != null || y == bounds.Top) && Edge(0, -1)) ||
                        ((toUnit != null || x == bounds.Left) && Edge(-1, 0)) || Edge(1, 0) ||
                        Edge(0, 1))
                    {
                        return false;
                    }
                }
            }

            return true;
        }

        public void Reserve(OcrTextLine line, int index)
        {
            Rect bounds = line.Quad.Bounds;
            if (line.SmartMergeTranslation && line.SourceLineQuads.Count > 0)
            {
                foreach (TextQuad row in line.SourceLineQuads)
                    bounds = SpaceRects.Union(bounds, OcrBackfillPlanner.EraseQuad(row).Bounds);
            }
            else
            {
                bounds = OcrBackfillPlanner.EraseQuad(line.Quad).Bounds;
            }

            bounds = SpaceRects.Intersect(bounds, new Rect(0, 0, _width, _height));
            _reserved.Add(bounds);
            if (!SpaceRects.HasArea(bounds)) return;
            int leftCell = (int)Math.Floor(bounds.Left / CellSize);
            int rightCell = (int)Math.Floor((bounds.Right - 1e-9) / CellSize);
            int topCell = (int)Math.Floor(bounds.Top / CellSize);
            int bottomCell = (int)Math.Floor((bounds.Bottom - 1e-9) / CellSize);
            for (int cy = topCell; cy <= bottomCell; cy++)
            {
                for (int cx = leftCell; cx <= rightCell; cx++)
                {
                    var key = (cx, cy);
                    if (!_cells.TryGetValue(key, out List<int>? owners))
                    {
                        owners = new List<int>();
                        _cells[key] = owners;
                    }

                    owners.Add(index);
                }
            }
        }

        public bool Clear(Rect strip, Block block, OcrProjection toUnit, ref OcrLuminanceRange light)
        {
            if (_token.IsCancellationRequested) return false;
            Rect bounds = block.ToPixels.BoundsOf(strip);
            if (!double.IsFinite(bounds.Left) || !double.IsFinite(bounds.Top) ||
                !double.IsFinite(bounds.Right) || !double.IsFinite(bounds.Bottom) ||
                bounds.Width <= 0 || bounds.Height <= 0)
            {
                return false;
            }

            if (bounds.Left < 0 || bounds.Top < 0 || bounds.Right > _width ||
                bounds.Bottom > _height)
            {
                return false;
            }

            int left = (int)Math.Floor(bounds.Left);
            int top = (int)Math.Floor(bounds.Top);
            int right = Math.Min(_width - 1, (int)Math.Ceiling(bounds.Right) - 1);
            int bottom = Math.Min(_height - 1, (int)Math.Ceiling(bounds.Bottom) - 1);
            left = Math.Max(0, left);
            top = Math.Max(0, top);
            if (right < left || bottom < top) return false;

            for (int cy = top / CellSize; cy <= bottom / CellSize; cy++)
            {
                for (int cx = left / CellSize; cx <= right / CellSize; cx++)
                {
                    if (!_cells.TryGetValue((cx, cy), out List<int>? owners)) continue;
                    foreach (int owner in owners)
                    {
                        if (owner != block.Index && SpaceRects.IntersectsStrict(_reserved[owner], bounds))
                            return false;
                    }
                }
            }

            for (int ty = top / TileSize; ty <= bottom / TileSize; ty++)
            {
                _token.ThrowIfCancellationRequested();
                for (int tx = left / TileSize; tx <= right / TileSize; tx++)
                {
                    int index = ty * _columns + tx;
                    int tileLeft = tx * TileSize, tileTop = ty * TileSize;
                    var box = new PixBox(tileLeft, tileTop, Math.Min(_width - 1, tileLeft + TileSize - 1),
                        Math.Min(_height - 1, tileTop + TileSize - 1));
                    ref Tile tile = ref _tiles[index];
                    if (!tile.Ready)
                    {
                        tile.Light = OcrLuminanceRange.Empty;
                        tile.Detail = !Inspect(box, ref tile.Light);
                        tile.Ready = true;
                    }

                    if (tile.Detail)
                    {
                        var clipped = new PixBox(Math.Max(box.Left, left), Math.Max(box.Top, top),
                            Math.Min(box.Right, right), Math.Min(box.Bottom, bottom));
                        if (!Inspect(clipped, ref light, toUnit, strip)) return false;
                    }
                    else
                    {
                        light = light.Including(tile.Light.Minimum);
                        light = light.Including(tile.Light.Maximum);
                    }
                }
            }

            return light.Readable(0) || light.Readable(1);
        }
    }

    private readonly record struct PixBox(int Left, int Top, int Right, int Bottom);

    /// <summary>单位坐标 / 像素坐标矩形工具（允许负原点，宽高非负）。</summary>
    internal static class SpaceRects
    {
        public static Rect Make(double left, double top, double right, double bottom) =>
            new(left, top, Math.Max(0, right - left), Math.Max(0, bottom - top));

        public static Rect SetLeft(Rect r, double left) => Make(left, r.Top, left + r.Width, r.Bottom);
        public static Rect SetRight(Rect r, double right) => Make(r.Left, r.Top, right, r.Bottom);
        public static Rect SetTop(Rect r, double top) => Make(r.Left, top, r.Right, top + r.Height);
        public static Rect SetBottom(Rect r, double bottom) => Make(r.Left, r.Top, r.Right, bottom);

        public static Rect Adjust(Rect r, double dl, double dt, double dr, double db) =>
            Make(r.Left + dl, r.Top + dt, r.Right + dr, r.Bottom + db);

        public static Rect Union(Rect a, Rect b)
        {
            if (!HasArea(a)) return b;
            if (!HasArea(b)) return a;
            return Make(Math.Min(a.Left, b.Left), Math.Min(a.Top, b.Top),
                Math.Max(a.Right, b.Right), Math.Max(a.Bottom, b.Bottom));
        }

        public static Rect Intersect(Rect a, Rect b)
        {
            if (!HasArea(a) || !HasArea(b)) return Rect.Empty;
            double left = Math.Max(a.Left, b.Left), top = Math.Max(a.Top, b.Top);
            double right = Math.Min(a.Right, b.Right), bottom = Math.Min(a.Bottom, b.Bottom);
            if (right <= left || bottom <= top) return Rect.Empty;
            return Make(left, top, right, bottom);
        }

        public static bool HasArea(Rect r) => r.Width > 0 && r.Height > 0 &&
            double.IsFinite(r.X) && double.IsFinite(r.Y) && double.IsFinite(r.Width) && double.IsFinite(r.Height);

        public static bool IntersectsStrict(Rect a, Rect b) =>
            HasArea(a) && HasArea(b) && a.Left < b.Right && b.Left < a.Right &&
            a.Top < b.Bottom && b.Top < a.Bottom;

        public static bool Contains(Rect r, double x, double y) =>
            x >= r.Left && x <= r.Right && y >= r.Top && y <= r.Bottom;

        public static bool UnitContains(double x, double y) =>
            x >= 0 && x <= 1 && y >= 0 && y <= 1;

        public static bool IsUnit(Rect r) =>
            Math.Abs(r.X) < 1e-9 && Math.Abs(r.Y) < 1e-9 &&
            Math.Abs(r.Width - 1) < 1e-9 && Math.Abs(r.Height - 1) < 1e-9;

        public static bool ContainsRect(Rect outer, Rect inner) =>
            outer.Left <= inner.Left + 1e-7 && outer.Top <= inner.Top + 1e-7 &&
            outer.Right >= inner.Right - 1e-7 && outer.Bottom >= inner.Bottom - 1e-7;
    }
}

/// <summary>
/// #3110 译文空间拟合（上游 <c>screenshotocrtranslationfitter.cpp</c>）：
/// 逐单元在原 quad 的单位坐标里试候选区域，用 <see cref="OcrTypographyEngine"/> 量字号，
/// 取字号最大的候选（并列取离原框更近 / 面积更小）；先等分预留，再让更挤的标签借用邻居未用空间。
/// </summary>
internal sealed class OcrTranslationFitter
{
    private const double SizeTolerance = 0.001;

    private readonly OcrTranslationSpace _space;
    private IOcrTextMeasurer? _measurer;
    private readonly List<Row> _rows = new();

    public OcrTranslationFitter(OcrTranslationSpace space)
    {
        _space = space;
    }

    private readonly record struct InputKey(string Text, OcrTextDirection Direction, bool Smart, Rgb Ink);

    private struct Fitted
    {
        public Rect Rect;
        public double Size;
        public double Cap;
        public bool Overflowed;
    }

    private sealed class Row
    {
        public InputKey? Input;
        public Fitted Shared;
        public Rect SharedLimit;
        public bool HasBorrowed;
        public Rect BorrowedLimit;
        public Fitted Borrowed;
    }

    public IReadOnlyList<Rect> Fit(IReadOnlyList<OcrTextLine> lines, IReadOnlyList<string> texts,
        IOcrTextMeasurer measurer, HashSet<int>? pending = null, CancellationToken token = default)
    {
        if (!_space.Matches(lines)) return Array.Empty<Rect>();
        if (token.IsCancellationRequested) return Array.Empty<Rect>();
        if (!ReferenceEquals(_measurer, measurer))
        {
            _measurer = measurer;
            _rows.Clear();
        }

        while (_rows.Count < lines.Count) _rows.Add(new Row());
        if (_rows.Count > lines.Count) _rows.RemoveRange(lines.Count, _rows.Count - lines.Count);

        var result = new Rect[lines.Count];
        var placed = new Fitted[lines.Count];
        var borrowers = new List<int>();
        for (int i = 0; i < placed.Length; i++) placed[i] = new Fitted { Rect = OcrTranslationSpace.UnitRect };

        // 先等分预留：未完成 / 流式单元及直接邻居必须留在各自份额里。
        for (int i = 0; i < lines.Count; i++)
        {
            if (token.IsCancellationRequested) return Array.Empty<Rect>();
            OcrTextLine line = lines[i];
            OcrTranslationSpace.Block block = _space.Blocks[i];
            string text = i < texts.Count ? texts[i] ?? "" : line.Text ?? "";
            if (text.Length == 0 || block.Areas.Count == 0) continue;

            Rgb inkColor = ResolveInk(line);
            var key = new InputKey(text, line.Direction, line.SmartMergeTranslation, inkColor);
            Row row = _rows[i];
            if (row.Input != key)
            {
                row.Input = key;
                row.SharedLimit = Available(i, null);
                row.Shared = FitBlock(block, line, text, measurer, row.SharedLimit, inkColor,
                    default, token);
                row.HasBorrowed = false;
                row.BorrowedLimit = Rect.Empty;
                row.Borrowed = default;
            }

            placed[i] = row.Shared;
            bool neighborPending = false;
            if (pending != null)
            {
                foreach (int j in block.Neighbors)
                    if (pending.Contains(j))
                    {
                        neighborPending = true;
                        break;
                    }
            }

            if (row.Shared.Size > 0 && row.Shared.Size < row.Shared.Cap - SizeTolerance &&
                block.Neighbors.Count > 0 && pending?.Contains(i) != true && !neighborPending)
            {
                borrowers.Add(i);
            }
        }

        // 最挤的标签优先借未用空间；阅读顺序破并列。
        var ordered = borrowers
            .OrderBy(i => placed[i].Cap > 0 ? placed[i].Size / placed[i].Cap : 1.0)
            .ThenBy(i => i).ToList();
        foreach (int i in ordered)
        {
            if (token.IsCancellationRequested) return Array.Empty<Rect>();
            Row row = _rows[i];
            Rect limit = Available(i, placed);
            if (limit == row.SharedLimit) continue;
            OcrTextLine line = lines[i];
            string text = i < texts.Count ? texts[i] ?? "" : line.Text ?? "";
            Rgb inkColor = ResolveInk(line);
            if (!row.HasBorrowed || limit != row.BorrowedLimit)
            {
                row.BorrowedLimit = limit;
                row.Borrowed = FitBlock(_space.Blocks[i], line, text, measurer, limit, inkColor,
                    row.Shared, token);
                row.HasBorrowed = true;
            }

            if (row.Borrowed.Size > row.Shared.Size + SizeTolerance) placed[i] = row.Borrowed;
        }

        for (int i = 0; i < placed.Length; i++)
        {
            if (placed[i].Size <= 0 || OcrTranslationSpace.SpaceRects.IsUnit(placed[i].Rect)) continue;
            result[i] = placed[i].Rect;
        }

        return result;
    }

    private static Rgb ResolveInk(OcrTextLine line)
    {
        Rgb? sourceInk = line.HasTextColor ? line.TextColor : null;
        return OcrContrast.ContrastingTextColor(line.BackgroundColor, sourceInk);
    }

    private Rect Available(int index, Fitted[]? placed)
    {
        OcrTranslationSpace.Block block = _space.Blocks[index];
        Rect bounds = block.Reach;
        Rect a = block.Source;
        foreach (int other in block.Neighbors)
        {
            OcrTranslationSpace.Block neighbor = _space.Blocks[other];
            Rect b = neighbor.Source;
            double dx = Math.Max(b.Left - a.Right, a.Left - b.Right);
            double dy = Math.Max(b.Top - a.Bottom, a.Top - b.Bottom);
            if (Math.Max(dx, dy) < 0) return OcrTranslationSpace.UnitRect;
            Rect occupied = placed != null && !OcrTranslationSpace.SpaceRects.IsUnit(placed[other].Rect)
                ? neighbor.ToPixels.BoundsOf(placed[other].Rect)
                : b;
            double gap = placed != null
                ? OcrTranslationSpace.Clearance
                : (Math.Max(dx, dy) + OcrTranslationSpace.Clearance) / 2;
            if (dx >= dy)
            {
                if (b.Left >= a.Right)
                    bounds = OcrTranslationSpace.SpaceRects.SetRight(bounds,
                        Math.Min(bounds.Right, occupied.Left - gap));
                else
                    bounds = OcrTranslationSpace.SpaceRects.SetLeft(bounds,
                        Math.Max(bounds.Left, occupied.Right + gap));
            }
            else if (b.Top >= a.Bottom)
            {
                bounds = OcrTranslationSpace.SpaceRects.SetBottom(bounds,
                    Math.Min(bounds.Bottom, occupied.Top - gap));
            }
            else
            {
                bounds = OcrTranslationSpace.SpaceRects.SetTop(bounds,
                    Math.Max(bounds.Top, occupied.Bottom + gap));
            }
        }

        bounds = OcrTranslationSpace.SpaceRects.Union(bounds, a);
        OcrProjection inverse = block.ToUnit;
        if (Math.Abs(block.ToPixels.M12) < 1e-9 && Math.Abs(block.ToPixels.M21) < 1e-9 &&
            Math.Abs(block.ToPixels.M31) < 1e-9 && Math.Abs(block.ToPixels.M32) < 1e-9)
        {
            return OcrTranslationSpace.SpaceRects.Union(inverse.BoundsOf(bounds),
                OcrTranslationSpace.UnitRect);
        }

        // 旋转 / 透视框：反算包围框不一定安全，逐边收缩到投影后的四角全部落在预留区内。
        Rect limit = OcrTranslationSpace.SpaceRects.Union(inverse.BoundsOf(bounds),
            OcrTranslationSpace.UnitRect);
        Rect result = OcrTranslationSpace.UnitRect;
        for (int step = 0; step < 4; step++)
        {
            Rect trial = result;
            if (step == 0) trial = OcrTranslationSpace.SpaceRects.SetRight(trial, limit.Right);
            if (step == 1) trial = OcrTranslationSpace.SpaceRects.SetBottom(trial, limit.Bottom);
            if (step == 2) trial = OcrTranslationSpace.SpaceRects.SetLeft(trial, limit.Left);
            if (step == 3) trial = OcrTranslationSpace.SpaceRects.SetTop(trial, limit.Top);
            for (int k = 0; k < 12 && !OcrTranslationSpace.SpaceRects.ContainsRect(bounds,
                     block.ToPixels.BoundsOf(trial)); k++)
            {
                trial = OcrTranslationSpace.SpaceRects.Make(
                    (trial.Left + result.Left) / 2, (trial.Top + result.Top) / 2,
                    (trial.Right + result.Right) / 2, (trial.Bottom + result.Bottom) / 2);
            }

            if (OcrTranslationSpace.SpaceRects.ContainsRect(bounds, block.ToPixels.BoundsOf(trial)))
                result = trial;
        }

        return result;
    }

    private Fitted FitBlock(OcrTranslationSpace.Block block, OcrTextLine line, string text,
        IOcrTextMeasurer measurer, Rect limit, Rgb inkColor, Fitted best, CancellationToken token)
    {
        Size box = OcrProjection.QuadSize(line.Quad);
        double width = box.Width, height = box.Height;
        bool vertical = line.Direction == OcrTextDirection.Vertical;
        double ink = OcrContrast.RelativeLuminance(inkColor);

        OcrLayoutPlan Measure(Rect rect) =>
            OcrTypographyEngine.Plan(text,
                OcrTranslationSpace.SpaceRects.IsUnit(rect)
                    ? line.WithTranslationRect(Rect.Empty)
                    : line.WithTranslationRect(rect),
                measurer,
                new OcrLayoutOptions
                {
                    Translated = true,
                    AllowExpandDown = false,
                    ImageWidth = _space.Width,
                    ImageHeight = _space.Height,
                });

        OcrLayoutPlan unitPlan = Measure(OcrTranslationSpace.UnitRect);
        double cap = Math.Max(1, unitPlan.FontSizeCap);
        if (best.Size <= 0)
        {
            best.Cap = cap;
            best.Size = unitPlan.FontSize;
            best.Rect = OcrTranslationSpace.UnitRect;
            best.Overflowed = unitPlan.Overflowed;
        }
        else if (best.Cap <= 0)
        {
            best.Cap = cap;
        }

        if (best.Size <= 0 || best.Size >= best.Cap - SizeTolerance ||
            OcrTranslationSpace.SpaceRects.IsUnit(limit))
        {
            return best;
        }

        double Distance(Rect r) =>
            Math.Abs((vertical ? r.Right - 1 : r.Left) * width) + Math.Abs(r.Top * height);

        OcrProjection unitInverse = block.ToUnit;
        var tried = new List<Rect>();
        foreach (OcrTranslationSpace.Area area in block.Areas)
        {
            if (token.IsCancellationRequested) return best;
            Rect rect = area.ReadableRect(limit, ink);
            if (OcrTranslationSpace.SpaceRects.IsUnit(rect) || tried.Contains(rect)) continue;
            tried.Add(rect);

            OcrLayoutPlan plan = Measure(rect);
            double size = plan.FontSize;
            if (size <= 0 || size < best.Size - SizeTolerance) continue;

            // 折行后实际用的范围可能比候选框小：保持字号的同时逐轮裁掉没用到的空白。
            Rect bounds = rect;
            double minimumSize = size - SizeTolerance;
            for (int pass = 0; pass < 4; pass++)
            {
                double usedWidth = 0, usedHeight = 0;
                if (plan.Lines.Count > 0)
                {
                    Rect union = Rect.Empty;
                    foreach (OcrLayoutLine row in plan.Lines)
                    {
                        Rect normalized = unitInverse.BoundsOf(row.Bounds);
                        union = OcrTranslationSpace.SpaceRects.HasArea(union)
                            ? OcrTranslationSpace.SpaceRects.Union(union, normalized)
                            : normalized;
                    }

                    if (OcrTranslationSpace.SpaceRects.HasArea(union))
                    {
                        usedWidth = union.Width;
                        usedHeight = union.Height;
                    }
                }

                double w = Math.Clamp(usedWidth + 0.25 / Math.Max(1, width), 1.0, rect.Width);
                double h = Math.Clamp(usedHeight + 0.25 / Math.Max(1, height), 1.0, rect.Height);
                OcrTextAlignment alignment = plan.Alignment;
                double anchor = vertical || alignment == OcrTextAlignment.Right
                    ? 1.0
                    : alignment == OcrTextAlignment.Center ? 0.5 : 0.0;
                double x = Math.Clamp((1 - w) * anchor, bounds.Left,
                    Math.Max(bounds.Left, bounds.Right - w));
                double y = Math.Min(0, bounds.Bottom - h);
                Rect trimmed = OcrTranslationSpace.SpaceRects.Make(x, y, x + w, y + h);
                if (trimmed == rect) break;
                OcrLayoutPlan fittedPlan = Measure(trimmed);
                double fitted = fittedPlan.FontSize;
                if (fitted < minimumSize || fitted <= 0) break;
                rect = trimmed;
                plan = fittedPlan;
                size = fitted;
            }

            bool better;
            if (size > best.Size + SizeTolerance)
            {
                better = true;
            }
            else if (size < best.Size)
            {
                better = false;
            }
            else if (plan.Overflowed != best.Overflowed)
            {
                // 同为最小字号时，优先选不再溢出的候选（LTools 最小 6px 下限带来的并列）。
                better = !plan.Overflowed;
            }
            else
            {
                double distance = Distance(rect), bestDistance = Distance(best.Rect);
                better = distance < bestDistance ||
                         (distance == bestDistance &&
                          rect.Width * rect.Height < best.Rect.Width * best.Rect.Height);
            }

            if (better)
                best = new Fitted
                {
                    Rect = rect,
                    Size = size,
                    Cap = best.Cap,
                    Overflowed = plan.Overflowed,
                };

            if (best.Size >= best.Cap - SizeTolerance && Distance(best.Rect) < SizeTolerance)
                break;
        }

        return best;
    }
}
