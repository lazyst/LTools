using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LTools.Config;
using LTools.Core;
using LTools.Core.Actions;
using LTools.Core.Storage;
using LTools.Features;
using LTools.Features.Panel;
using LTools.Views;
using LTools.Views.Controls;

namespace LTools.Core.SelfTest;

/// <summary>
/// 自定义图标库（P2）：SVG / PNG / ICO 规范化与安全拒绝、哈希命名与去重、引用检查 / 回收、
/// 解析与渲染回退、ActionValidator、备份域与 <c>.ltact</c> v3 携带 / 缺图提示。
/// </summary>
internal static class IconStoreSuite
{
    private const string SimpleSvg =
        "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 256 256\">" +
        "<rect x=\"32\" y=\"32\" width=\"192\" height=\"192\" rx=\"40\" fill=\"#4D6BFE\"/>" +
        "<circle cx=\"128\" cy=\"128\" r=\"48\" fill=\"#FFFFFF\"/></svg>";

    public static void Register(List<SelfTestCase> cases)
    {
        cases.Add(new("iconStore", "引用解析：custom:<sha16> 只收 16 位小写 hex", ParseRules));
        cases.Add(new("iconStore", "命名：slug 安全化 / 截断 / 文件名与显示名", NamingRules));
        cases.Add(new("iconStore", "PNG：非方形 contain 居中透明（不放大）/ 超尺寸拒绝", PngNormalize));
        cases.Add(new("iconStore", "ICO：取最大帧 / 小于 32px 提示仍可用", IcoNormalize));
        cases.Add(new("iconStore", "SVG：栅格化 256px / 脚本与外部引用拒绝 / 坏 SVG 报错", SvgNormalize));
        cases.Add(new("iconStore", "拒绝：超过 512KB / 不支持格式 / 损坏文件不落盘", Rejections));
        cases.Add(new("iconStore", "写入：哈希去重复用、同内容不同名、缓存失效、原子替换不留 .tmp", SaveAndDedup));
        cases.Add(new("iconStore", "索引：外部快速增删 / 同数量替换 / 目录 mtime 不变仍即时反映磁盘", ExternalIndexChanges));
        cases.Add(new("iconStore", "删除：被动作 / 子动作引用阻止；未引用移入 trash/<时间戳>/icons/", DeleteRules));
        cases.Add(new("iconStore", "解析与渲染：custom 命中冻结位图 / 缺失与坏图回退内置", ResolveAndRender));
        cases.Add(new("iconStore", "ActionValidator：custom 格式非法 / 不存在报错，合法或未知键不报", ValidatorRules));
        cases.Add(new("iconStore", "复制 / 转换 / 另存子动作保留 custom 值，删除动作不动图标文件", PreserveOnCopyConvert));
        cases.Add(new("iconStore", "备份计划包含 icons；.ltact v3：导出携带、导入去重复用、缺图标提示并回退 app、v2 拒绝",
            BackupAndLtact));
    }

    private static void ParseRules()
    {
        Check.True(IconStore.TryParse("custom:0123456789abcdef", out string sha), "合法 custom 引用");
        Check.Equal("0123456789abcdef", sha, "提取 sha16");
        Check.True(IconStore.TryParse("  custom:0123456789abcdef  ", out sha), "两边空白容忍");
        Check.False(IconStore.TryParse("custom:0123456789ABCDEF", out _), "大写 hex 不接受");
        Check.False(IconStore.TryParse("custom:1234", out _), "长度不够不接受");
        Check.False(IconStore.TryParse("custom:0123456789abcdeff", out _), "长度超了不接受");
        Check.False(IconStore.TryParse("custom:", out _), "空哈希不接受");
        Check.False(IconStore.TryParse("custom:../../evil", out _), "路径穿越不接受");
        Check.False(IconStore.TryParse("custom:gggggggggggggggg", out _), "非 hex 不接受");
        Check.False(IconStore.TryParse("app", out _), "内置键不是 custom");
        Check.False(IconStore.TryParse(null, out _), "null 不是 custom");
        Check.True(IconStore.IsCustomLike("custom:BAD"), "custom: 前缀视为自定义类（供校验 / 回退区分）");
        Check.True(IconStore.IsCustomLike("  CUSTOM:0123456789abcdef"), "大小写前缀也按 custom 类识别");
        Check.False(IconStore.IsCustomLike("target"), "target 不是 custom");
    }

    private static void NamingRules()
    {
        Check.Equal("rocket", IconStore.SanitizeSlug("rocket"), "纯字母保留");
        Check.Equal("季度报表", IconStore.SanitizeSlug("季度报表"), "中文保留");
        Check.Equal("my_icon-1", IconStore.SanitizeSlug("my_icon-1"), "下划线 / 连字符保留");
        Check.Equal("my-icon", IconStore.SanitizeSlug("my icon"), "空格转连字符");
        Check.Equal("a-b-c", IconStore.SanitizeSlug("a .. b@@c"), "其它符号折叠为单个连字符");
        Check.Equal("icon", IconStore.SanitizeSlug(""), "空名字回退 icon");
        Check.Equal("icon", IconStore.SanitizeSlug("!!!@@@"), "全符号回退 icon");
        string traversal = IconStore.SanitizeSlug("../../../etc/passwd");
        Check.False(traversal.Contains('/') || traversal.Contains('\\') || traversal.Contains('.'),
            "路径分隔符 / 点被清理（不能当路径用）");
        Check.Equal("etc-passwd", traversal, "路径穿越输入只剩安全字符");
        string longName = new string('a', 60);
        string slug = IconStore.SanitizeSlug(longName);
        Check.Equal(40, slug.Length, "slug 截断到 40 字符");
        Check.Equal("xxxxxx", IconStore.SanitizeSlug("------xxxxxx------"), "首尾连字符去掉");
        Check.Equal("rocket-0123456789abcdef.png", IconStore.BuildFileName("rocket", "0123456789abcdef"),
            "文件名 = slug-sha16.png");
        Check.Equal("icon-0123456789abcdef.png", IconStore.BuildFileName("", "0123456789abcdef"),
            "空 slug 生成 icon-<sha>.png");
    }

    private static void PngNormalize()
    {
        string root = NewRoot();
        try
        {
            using var iconScope = IconStore.UseDirectoryForTests(Path.Combine(root, "icons"));
            string side = Path.Combine(root, "square.png");
            WritePng(side, 300, 200, new SolidColorBrush(Color.FromArgb(255, 77, 107, 254)));
            IconImportResult square = IconStore.PrepareImport(side);
            Check.Equal("PNG", square.SourceFormat, "PNG 格式标记");
            Check.Equal(256, square.Width, "300×200 规范化为 ≤256 方形");
            Check.Equal(256, square.Height, "输出为方形 256（含透明边）");
            Check.Equal("square", square.DisplayName, "显示名来自源文件名");
            Check.Equal(square.Reference, "custom:" + IconStore.Sha16OfContent(square.Png), "sha16 = 规范化 PNG 哈希");
            PixelInfo paddedTop = PixelAt(square.Png, 128, 0);
            PixelInfo paddedBody = PixelAt(square.Png, 128, 128);
            Check.Equal((byte)0, paddedTop.A, "300×200 缩放后上下留透明边");
            Check.True(paddedBody.A > 200, "中间内容不透明");

            string small = Path.Combine(root, "tiny.png");
            WritePng(small, 40, 40, new SolidColorBrush(Color.FromArgb(255, 255, 0, 0)));
            IconImportResult smallResult = IconStore.PrepareImport(small);
            Check.Equal(40, smallResult.Width, "小图不放大（40px 保持 40）");

            string wide = Path.Combine(root, "wide.png");
            WritePng(wide, 128, 64, new SolidColorBrush(Color.FromArgb(255, 0, 200, 0)));
            IconImportResult wideResult = IconStore.PrepareImport(wide);
            Check.Equal(128, wideResult.Width, "128×64 规范化为 128×128");
            Check.Equal(128, wideResult.Height, "宽图补透明边成方形");
            PixelInfo topLeft = PixelAt(wideResult.Png, 0, 0);
            PixelInfo center = PixelAt(wideResult.Png, 64, 64);
            Check.Equal((byte)0, topLeft.A, "非方形四周留透明边（左上 alpha=0）");
            Check.True(center.A > 200 && center.G > 150, "居中内容保留颜色与透明度");
            Check.True(wideResult.Png.Length < IconStore.MaxFileBytes, "输出 PNG 在限额内");

            string big = Path.Combine(root, "big.png");
            WritePng(big, 600, 32, new SolidColorBrush(Colors.Blue));
            InvalidDataException ex = Check.Throws<InvalidDataException>(
                () => IconStore.PrepareImport(big), "解码后超过 512×512 必须拒绝");
            Check.Contains(ex.Message, "512", "超尺寸提示写明上限");
        }
        finally { Cleanup(root); }
    }

    private static void IcoNormalize()
    {
        string root = NewRoot();
        try
        {
            using var iconScope = IconStore.UseDirectoryForTests(Path.Combine(root, "icons"));
            string multi = Path.Combine(root, "multi.ico");
            WriteMultiFrameIco(multi, 16, 48, 64);
            IconImportResult result = IconStore.PrepareImport(multi);
            Check.Equal("ICO", result.SourceFormat, "ICO 格式标记");
            Check.Equal(64, result.Width, "取最大尺寸帧（64 而非 16 / 48）");
            Check.Equal(64, result.Height, "最大帧输出 64×64");
            Check.Equal(null, result.Note, "最大帧 ≥ 32 无提示");

            string tiny = Path.Combine(root, "tiny.ico");
            WriteMultiFrameIco(tiny, 16, 24);
            IconImportResult tinyResult = IconStore.PrepareImport(tiny);
            Check.Equal(24, tinyResult.Width, "小 ICO 取最大 24px 帧");
            Check.True(tinyResult.Note != null && tinyResult.Note.Contains("32"), "最大帧 <32px 给出提示但仍可用");
        }
        finally { Cleanup(root); }
    }

    private static void SvgNormalize()
    {
        string root = NewRoot();
        try
        {
            using var iconScope = IconStore.UseDirectoryForTests(Path.Combine(root, "icons"));
            IconImportResult result = IconStore.PrepareImport(Encoding.UTF8.GetBytes(SimpleSvg), "rocket.svg");
            Check.Equal("SVG", result.SourceFormat, "SVG 格式标记");
            Check.Equal(256, result.Width, "SVG 栅格化 256 宽");
            Check.Equal(256, result.Height, "SVG 栅格化 256 高");
            Check.Equal("rocket", result.DisplayName, "SVG 显示名");
            PixelInfo corner = PixelAt(result.Png, 0, 0);
            PixelInfo middle = PixelAt(result.Png, 128, 128);
            Check.Equal((byte)0, corner.A, "SVG 画布透明背景");
            Check.True(middle.A == 255 && middle.R > 200 && middle.G > 200 && middle.B > 200, "SVG 内容栅格化正确（中心白色圆）");
            PixelInfo inside = PixelAt(result.Png, 60, 128);
            Check.True(inside.B > 200 && inside.R < 120, "SVG 蓝色矩形颜色正确");

            // 安全：脚本 / foreignObject / 外部引用 / @import / javascript: 全部拒绝。
            string[] unsafeSvgs =
            {
                "<svg xmlns=\"http://www.w3.org/2000/svg\"><script>alert(1)</script></svg>",
                "<svg xmlns=\"http://www.w3.org/2000/svg\"><foreignObject><body xmlns=\"http://www.w3.org/1999/xhtml\">x</body></foreignObject></svg>",
                "<svg xmlns=\"http://www.w3.org/2000/svg\"><image href=\"http://example.com/a.png\"/></svg>",
                "<svg xmlns=\"http://www.w3.org/2000/svg\"><image xlink:href=\"https://example.com/a.png\" xmlns:xlink=\"http://www.w3.org/1999/xlink\"/></svg>",
                "<svg xmlns=\"http://www.w3.org/2000/svg\"><image href=\"file:///C:/Windows/a.png\"/></svg>",
                "<svg xmlns=\"http://www.w3.org/2000/svg\"><style>@import url(https://evil.example/a.css);</style></svg>",
                "<svg xmlns=\"http://www.w3.org/2000/svg\"><rect style=\"fill:url(http://evil.example/x)\" width=\"10\" height=\"10\"/></svg>",
                "<svg xmlns=\"http://www.w3.org/2000/svg\"><script>document.write(1)</script><rect width=\"10\" height=\"10\"/></svg>",
                "<svg xmlns=\"http://www.w3.org/2000/svg\" onload=\"alert(1)\"></svg>",
                "<svg xmlns=\"http://www.w3.org/2000/svg\"><rect width=\"10\" height=\"10\" onclick=\"alert(1)\"/></svg>",
                "<?xml-stylesheet type=\"text/css\" href=\"https://evil.example/a.css\"?>" +
                "<svg xmlns=\"http://www.w3.org/2000/svg\"><rect width=\"10\" height=\"10\"/></svg>",
            };
            foreach (string svg in unsafeSvgs)
            {
                Check.Throws<InvalidDataException>(
                    () => IconStore.PrepareImport(Encoding.UTF8.GetBytes(svg), "evil.svg"),
                    "不安全 SVG 必须拒绝：" + ShortSvg(svg));
            }

            // doctype / 外部实体同样拒绝。
            string dtd = "<?xml version=\"1.0\"?><!DOCTYPE svg [<!ENTITY xxe SYSTEM \"file:///C:/Windows/win.ini\">]>" +
                         "<svg xmlns=\"http://www.w3.org/2000/svg\"><text>&xxe;</text></svg>";
            Check.Throws<InvalidDataException>(() => IconStore.PrepareImport(Encoding.UTF8.GetBytes(dtd), "dtd.svg"),
                "带 DOCTYPE / 外部实体的 SVG 拒绝");

            Check.Throws<InvalidDataException>(
                () => IconStore.PrepareImport(Encoding.UTF8.GetBytes("<svg><broken"), "broken.svg"),
                "坏 XML 的 SVG 报错");
            Check.Throws<InvalidDataException>(
                () => IconStore.PrepareImport(Encoding.UTF8.GetBytes("<html><body>x</body></html>"), "notsvg.svg"),
                "根节点不是 <svg> 报错");

            // 内部片段引用 / url(#id) 是允许的。
            string internalRef = "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 10 10\">" +
                                 "<defs><linearGradient id=\"g\"><stop stop-color=\"#f00\"/></linearGradient></defs>" +
                                 "<rect width=\"10\" height=\"10\" fill=\"url(#g)\" stroke=\"url(#g)\"/></svg>";
            IconImportResult ok = IconStore.PrepareImport(Encoding.UTF8.GetBytes(internalRef), "gradient.svg");
            Check.Equal(256, ok.Width, "内部 url(#id) 引用允许");
        }
        finally { Cleanup(root); }
    }

    private static void Rejections()
    {
        string root = NewRoot();
        try
        {
            using var iconScope = IconStore.UseDirectoryForTests(Path.Combine(root, "icons"));

            string huge = Path.Combine(root, "huge.png");
            byte[] pad = new byte[IconStore.MaxFileBytes + 16];
            File.WriteAllBytes(huge, pad);
            InvalidDataException tooBig = Check.Throws<InvalidDataException>(
                () => IconStore.PrepareImport(huge), "超过 512KB 拒绝");
            Check.Contains(tooBig.Message, "512 KB", "超体积提示写明 512 KB");

            string jpg = Path.Combine(root, "photo.jpg");
            File.WriteAllBytes(jpg, new byte[] { 0xFF, 0xD8, 0xFF, 0xE0 });
            InvalidDataException unsupported = Check.Throws<InvalidDataException>(
                () => IconStore.PrepareImport(jpg), ".jpg 不支持");
            Check.Contains(unsupported.Message, "PNG", "不支持格式提示换 PNG");
            Check.Contains(unsupported.Message, "SVG", "提示写清支持格式");

            string webp = Path.Combine(root, "photo.webp");
            File.WriteAllBytes(webp, new byte[8]);
            Check.Throws<InvalidDataException>(() => IconStore.PrepareImport(webp), ".webp 不支持");

            string corruptPng = Path.Combine(root, "corrupt.png");
            File.WriteAllBytes(corruptPng, Encoding.UTF8.GetBytes("not a png"));
            InvalidDataException corrupt = Check.Throws<InvalidDataException>(
                () => IconStore.PrepareImport(corruptPng), "坏 PNG 拒绝");
            Check.Contains(corrupt.Message, "损坏", "坏文件提示损坏");

            string corruptIco = Path.Combine(root, "corrupt.ico");
            File.WriteAllBytes(corruptIco, new byte[] { 1, 2, 3, 4 });
            Check.Throws<InvalidDataException>(() => IconStore.PrepareImport(corruptIco), "坏 ICO 拒绝");

            string empty = Path.Combine(root, "empty.png");
            File.WriteAllBytes(empty, Array.Empty<byte>());
            Check.Throws<InvalidDataException>(() => IconStore.PrepareImport(empty), "空文件拒绝");

            Check.Throws<InvalidDataException>(() => IconStore.PrepareImport(Path.Combine(root, "nope.png")),
                "不存在的文件报错");
            Check.Equal(0, IconStore.List().Count, "校验失败不会写入 icons/");
            Check.False(Directory.EnumerateFiles(IconStore.IconsDir).Any(),
                "图标目录里没有任何残留文件（含 .tmp）");
        }
        finally { Cleanup(root); }
    }

    private static void SaveAndDedup()
    {
        string root = NewRoot();
        try
        {
            using var iconScope = IconStore.UseDirectoryForTests(Path.Combine(root, "icons"));
            byte[] svg = Encoding.UTF8.GetBytes(SimpleSvg);
            IconImportResult first = IconStore.PrepareImport(svg, "rocket.svg");
            IconFile saved = IconStore.Save(first);
            Check.Equal(first.Sha16, saved.Sha16, "落盘返回 sha16");
            Check.Equal($"rocket-{first.Sha16}.png", saved.FileName, "文件名 slug-sha16.png");
            Check.True(File.Exists(saved.Path), "文件真的写入 icons/");
            Check.Equal(1, IconStore.List().Count, "列表里 1 个自定义图标");

            IconFile again = IconStore.Save(IconStore.PrepareImport(svg, "rocket.svg"));
            Check.Equal(saved.Path, again.Path, "同内容同名字复用到同一文件");
            Check.Equal(1, IconStore.List().Count, "没有重复文件");

            IconFile rename = IconStore.Save(IconStore.PrepareImport(svg, "另一个名字.svg"));
            Check.Equal(saved.Sha16, rename.Sha16, "同内容不同名字哈希相同");
            Check.Equal(saved.Path, rename.Path, "同内容不同名字复用同一文件（不另建副本）");
            Check.Equal(saved.FileName, rename.FileName, "复用已有文件名");
            Check.Equal(1, IconStore.List().Count, "按哈希去重（仍是 1 个图标）");
            Check.True(File.Exists(Path.Combine(IconStore.IconsDir, $"rocket-{first.Sha16}.png")),
                "已有图标文件保留原名字");

            Check.False(Directory.EnumerateFiles(IconStore.IconsDir, ".tmp-*").Any(), "没有遗留 .tmp 临时文件");
            IconFile? found = IconStore.Find(first.Sha16);
            Check.Equal("rocket", found?.DisplayName, "显示名取现存文件的 slug（-<sha16> 前部分）");
            Check.Equal("rocket", IconStore.DisplayNameOf(first.Reference, out bool missing), "DisplayNameOf 取显示名");
            Check.False(missing, "存在的图标 missing=false");

            // 写入后列表及时更新。
            byte[] svg2 = Encoding.UTF8.GetBytes(SimpleSvg.Replace("#4D6BFE", "#DC2626"));
            IconImportResult second = IconStore.PrepareImport(svg2, "red.svg");
            Check.NotEqual(first.Sha16, second.Sha16, "内容不同哈希不同");
            IconFile red = IconStore.Save(second);
            Check.Equal(2, IconStore.List().Count, "写入后列表更新到 2 个");
            Check.True(File.Exists(red.Path), "第二个图标落盘");

            // 外部删除文件后索引立即反映磁盘。
            File.Delete(red.Path);
            Check.False(IconStore.Exists(second.Sha16), "外部删除后 Find 不再命中");
            Check.Equal(1, IconStore.List().Count, "列表跟着变 1 个");
        }
        finally { Cleanup(root); }
    }

    private static void ExternalIndexChanges()
    {
        string root = NewRoot();
        try
        {
            using var iconScope = IconStore.UseDirectoryForTests(Path.Combine(root, "icons"));
            DateTime pinned = new(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);

            IconImportResult blue = IconStore.PrepareImport(Encoding.UTF8.GetBytes(SimpleSvg), "blue.svg");
            IconImportResult red = IconStore.PrepareImport(
                Encoding.UTF8.GetBytes(SimpleSvg.Replace("#4D6BFE", "#DC2626")), "red.svg");
            IconImportResult green = IconStore.PrepareImport(
                Encoding.UTF8.GetBytes(SimpleSvg.Replace("#4D6BFE", "#16A34A")), "green.svg");
            Check.NotEqual(blue.Sha16, red.Sha16, "夹具：蓝 / 红哈希不同");
            Check.NotEqual(red.Sha16, green.Sha16, "夹具：红 / 绿哈希不同");

            IconFile blueFile = IconStore.Save(blue);
            Directory.SetLastWriteTimeUtc(IconStore.IconsDir, pinned);
            Check.Equal(1, IconStore.List().Count, "初始列表 1 个");
            Check.True(IconStore.Exists(blue.Sha16), "初始图标命中");

            // 外部新增：目录 mtime 保持不变（模拟 NTFS 目录时间戳更新滞后），索引仍须立即看到。
            string redPath = Path.Combine(IconStore.IconsDir, red.FileName);
            File.WriteAllBytes(redPath, red.Png);
            Directory.SetLastWriteTimeUtc(IconStore.IconsDir, pinned);
            Check.True(IconStore.Exists(red.Sha16), "外部新增后 Exists 立即命中");
            Check.Equal("red", IconStore.DisplayNameOf(red.Reference, out bool addedMissing),
                "外部新增后 DisplayNameOf 取文件名 slug");
            Check.False(addedMissing, "外部新增的图标 missing=false");
            Check.Equal(2, IconStore.List().Count, "外部新增后 List 立即变为 2 个");

            // 同数量替换：删掉红图标、加入绿图标，目录 mtime 仍不变。
            File.Delete(redPath);
            string greenPath = Path.Combine(IconStore.IconsDir, green.FileName);
            File.WriteAllBytes(greenPath, green.Png);
            Directory.SetLastWriteTimeUtc(IconStore.IconsDir, pinned);
            Check.Equal(2, IconStore.List().Count, "同数量替换后 List 仍为 2 个且实时更新");
            Check.False(IconStore.Exists(red.Sha16), "被替换掉的图标不再命中");
            Check.Equal(null, IconStore.Find(red.Sha16), "被替换掉的图标 Find 返回 null");
            Check.True(IconStore.Exists(green.Sha16), "替换后的新图标命中");
            Check.Equal("green", IconStore.List().FirstOrDefault(f => f.Sha16 == green.Sha16)?.DisplayName,
                "同数量替换后列表包含新图标");
            Check.Equal(red.Sha16, IconStore.DisplayNameOf(red.Reference, out bool replacedMissing),
                "被替换图标 DisplayNameOf 回退 sha16");
            Check.True(replacedMissing, "被替换图标 missing=true");

            // 同文件名原地替换：文件元数据（大小）随磁盘更新，不依赖目录 mtime。
            long before = IconStore.Find(green.Sha16)?.Bytes ?? -1;
            byte[] changed = new byte[green.Png.Length + 3];
            Buffer.BlockCopy(green.Png, 0, changed, 0, green.Png.Length);
            File.WriteAllBytes(greenPath, changed);
            Directory.SetLastWriteTimeUtc(IconStore.IconsDir, pinned);
            Check.Equal(before + 3, IconStore.Find(green.Sha16)?.Bytes, "同文件替换后 Find 返回最新大小");

            // 外部删除：目录 mtime 仍不变，索引须立即移除。
            File.Delete(blueFile.Path);
            Directory.SetLastWriteTimeUtc(IconStore.IconsDir, pinned);
            Check.False(IconStore.Exists(blue.Sha16), "外部删除后 Exists 不再命中");
            Check.Equal(1, IconStore.List().Count, "外部删除后 List 立即变为 1 个");
            Check.Equal(green.Sha16, IconStore.List()[0].Sha16, "列表只剩下未删除的图标");
        }
        finally { Cleanup(root); }
    }

    private static void DeleteRules()
    {
        string root = NewRoot();
        try
        {
            using var iconScope = IconStore.UseDirectoryForTests(Path.Combine(root, "icons"));
            using var subs = SubActionStore.UseDirectoryForTests(Path.Combine(root, "subactions"));
            IconFile file = IconStore.Save(IconStore.PrepareImport(Encoding.UTF8.GetBytes(SimpleSvg), "shield.svg"));
            string reference = file.Sha16;

            var action = new ActionDto
            {
                Id = "01jiconselftestaction001",
                Name = "带自定义图标",
                Icon = IconStore.ReferenceOf(reference),
                Program = new ActionProgram { Name = "带自定义图标", Icon = IconStore.ReferenceOf(reference) },
            };
            ActionRegistry.Register(action);
            try
            {
                Check.Equal(1, IconStore.CountReferences(reference), "动作引用计数为 1");
                InvalidOperationException blocked = Check.Throws<InvalidOperationException>(
                    () => IconStore.Delete(reference), "被动作引用时阻止删除");
                Check.Contains(blocked.Message, "1 个动作", "阻止提示写出引用数量");
                Check.Contains(blocked.Message, "先更换", "阻止提示引导先更换图标");
                Check.True(File.Exists(file.Path), "阻止后文件仍在 icons/");

                // 第二个动作也引用 → 数量 2。
                var action2 = new ActionDto
                {
                    Id = "01jiconselftestaction002",
                    Name = "第二个",
                    Icon = IconStore.ReferenceOf(reference),
                    Program = new ActionProgram { Name = "第二个", Icon = IconStore.ReferenceOf(reference) },
                };
                ActionRegistry.Register(action2);
                try
                {
                    Check.Equal(2, IconStore.CountReferences(reference), "两个动作引用计数为 2");
                    InvalidOperationException two = Check.Throws<InvalidOperationException>(
                        () => IconStore.Delete(reference), "两个动作引用同样阻止");
                    Check.Contains(two.Message, "2 个动作", "数量提示为 2");
                }
                finally { ActionRegistry.Remove(action2.Id); }

                // 只有子动作引用也阻止。
                ActionRegistry.Remove(action.Id);
                Check.Equal(0, IconStore.CountReferences(reference), "动作移除后引用为 0");
                var sub = new SubActionDef
                {
                    Id = "sub-custom-icon",
                    Name = "子动作",
                    Icon = IconStore.ReferenceOf(reference),
                };
                SubActionStore.Save(sub, createNew: true);
                Check.Equal(1, IconStore.CountReferences(reference), "公共子动作引用也计数");
                Check.Throws<InvalidOperationException>(() => IconStore.Delete(reference), "子动作引用阻止删除");
                SubActionStore.Delete(sub.Id);
                Check.Equal(0, IconStore.CountReferences(reference), "子动作删掉后引用归零");

                // 未引用 → 移入 trash/<时间戳>/icons/。
                IconStore.Delete(reference);
                Check.False(File.Exists(file.Path), "未引用图标已移出 icons/");
                Check.Equal(0, IconStore.List().Count, "列表里没有了");
                string trashRoot = Path.Combine(root, "trash");
                string[] moved = Directory.Exists(trashRoot)
                    ? Directory.GetFiles(trashRoot, file.FileName, SearchOption.AllDirectories)
                    : Array.Empty<string>();
                Check.Equal(1, moved.Length, "图标出现在 trash/<时间戳>/icons/ 下");
                if (moved.Length == 1)
                {
                    string relative = Path.GetRelativePath(trashRoot, moved[0]).Replace('\\', '/');
                    Check.True(relative.EndsWith("/icons/" + file.FileName, StringComparison.OrdinalIgnoreCase),
                        "回收站相对路径是 <时间戳>/icons/<file>");
                    var entries = TrashStore.List(Path.Combine(root, "LTools.json"));
                    Check.True(entries.Any(e => e.RelativePath.StartsWith("icons/", StringComparison.Ordinal)
                                                && e.Title.Contains(file.DisplayName)),
                        "回收站列表能列出被删的自定义图标");
                }

                Check.Throws<FileNotFoundException>(() => IconStore.Delete(reference), "再删一次报已不存在");
            }
            finally
            {
                ActionRegistry.Remove(action.Id);
            }
        }
        finally { Cleanup(root); }
    }

    private static void ResolveAndRender()
    {
        string root = NewRoot();
        try
        {
            using var iconScope = IconStore.UseDirectoryForTests(Path.Combine(root, "icons"));
            IconFile file = IconStore.Save(IconStore.PrepareImport(Encoding.UTF8.GetBytes(SimpleSvg), "pulse.svg"));
            string reference = IconStore.ReferenceOf(file.Sha16);

            // 解析计划：命中 → CustomPath + 回退 app（非简单动作）。
            ActionIconRef plain = ActionIconRef.FromKey(reference);
            ActionIconTargetPlan plan = ActionIconResolver.Plan(plain);
            Check.Equal(file.Path, plan.CustomPath, "custom 命中的计划带 PNG 路径");
            Check.Equal(file.Sha16, plan.CustomSha16, "计划带 sha16");
            Check.False(plan.TargetRequested, "custom 不是 shell 目标请求");
            Check.Equal("app", plan.FallbackKey, "非简单动作自定义缺失回退 app");
            Check.True(ReferenceEquals(ActionIconResolver.Resolve("app", ActionIconWeight.Bold),
                    ActionIconResolver.Resolve(plain, ActionIconWeight.Bold)),
                "Resolve(ActionIconRef, Bold) returns fallback geometry");
            Check.True(ReferenceEquals(ActionIconResolver.Resolve("app", ActionIconWeight.Regular),
                    ActionIconResolver.Resolve(plain, ActionIconWeight.Regular)),
                "Resolve(ActionIconRef, Regular) returns fallback geometry");

            // 简单动作上下文的 custom：缺失回退其种类内置图标。
            var simple = new ActionDto
            {
                Id = "01jiconselftestcustom01",
                Name = "打开文件 + 自定义",
                Icon = reference,
                SimpleKind = SimpleActions.OpenFile,
                Program = SimpleActions.Build(SimpleActions.Find(SimpleActions.OpenFile)!,
                    new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["path"] = @"C:\Work\a.xlsx" }),
            };
            simple.Program.Icon = reference;
            ActionIconRef simpleRef = ActionIconRef.ForAction(simple);
            Check.Equal(reference, simpleRef.Key, "简单动作 custom 键保留");
            Check.Equal(SimpleActions.OpenFile, simpleRef.TargetKind, "简单动作 custom 带种类上下文");
            Check.Equal(file.Path, ActionIconResolver.Plan(simpleRef).CustomPath, "简单动作 custom 也能找到文件");

            // 缺失 / 格式非法：回退链。
            ActionIconRef missing = ActionIconRef.FromKey("custom:0000000000000000");
            Check.Equal("app", ActionIconResolver.FallbackKey(missing), "缺失 custom 回退 app");
            Check.Equal(null, ActionIconResolver.Plan(missing).CustomPath, "缺失 custom 没有位图路径");
            ActionIconRef badFormat = ActionIconRef.FromKey("custom:NOTHEX");
            Check.Equal("app", ActionIconResolver.FallbackKey(badFormat), "非法 custom 注意回退 app");
            Check.Equal(null, ActionIconResolver.Plan(badFormat).CustomPath, "非法 custom 计划无路径");
            ActionIconRef missingSimple = new("custom:0000000000000000", SimpleActions.OpenFile, "");
            Check.Equal("file", ActionIconResolver.FallbackKey(missingSimple), "简单动作缺失 custom 回退种类内置键");
            ActionIconRef folderSimple = new("custom:0000000000000000", SimpleActions.OpenFolder, "");
            Check.Equal("folder", ActionIconResolver.FallbackKey(folderSimple), "打开文件夹缺失 custom 回退 folder");

            // 渲染：ActionIconView 命中 custom 显示冻结位图；缺失 / 坏图回退内置矢量不崩溃。
            var view = new ActionIconView { IconRef = simpleRef };
            ImageSource? bitmap = FieldBitmap(view);
            Check.True(bitmap != null, "ActionIconView 命中 custom 加载位图");
            Check.True(bitmap?.IsFrozen ?? false, "位图已冻结");
            Check.True(GetBitmap(view) is BitmapSource b && b.PixelWidth == 256, "自定义位图 256px");
            Check.False(view.TargetMissing, "custom 不置 TargetMissing");

            // CustomIconCache：封装成冻结位图且同路径缓存命中。
            ImageSource? cached = CustomIconCache.Load(file.Path);
            Check.True(cached != null && cached.IsFrozen, "CustomIconCache 返回冻结位图");
            Check.True(ReferenceEquals(cached, CustomIconCache.Load(file.Path)), "同路径同 mtime 命中缓存");

            var missingView = new ActionIconView { IconRef = missing };
            Check.Equal(null, FieldBitmap(missingView), "缺失 custom 保持内置回退矢量（无位图）");
            Check.False(missingView.TargetMissing, "缺失 custom 不标 TargetMissing");

            // 坏文件：手动把图标文件写坏，不崩溃、不缓存坏结果 → 返回 null。
            string broken = Path.Combine(root, "broken.png");
            File.WriteAllText(broken, "not png");
            Check.Equal(null, CustomIconCache.Load(broken), "损坏 PNG 回退（返回 null）不崩溃");
            Check.Equal(null, CustomIconCache.Load(Path.Combine(root, "gone.png")), "不存在路径返回 null");
            Check.Equal(null, CustomIconCache.Load(null), "null 路径返回 null");

            // Record.Equatable：ActionIconRef 值相等。
            Check.Equal(plain, ActionIconRef.FromKey(reference), "ActionIconRef 值相等");
        }
        finally { Cleanup(root); }
    }

    private static void ValidatorRules()
    {
        string root = NewRoot();
        try
        {
            using var iconScope = IconStore.UseDirectoryForTests(Path.Combine(root, "icons"));
            IconFile file = IconStore.Save(IconStore.PrepareImport(Encoding.UTF8.GetBytes(SimpleSvg), "ok.svg"));
            string reference = IconStore.ReferenceOf(file.Sha16);

            ActionProgram WithIcon(string icon)
            {
                var program = new ActionProgram { Name = "图标校验", Icon = icon };
                program.Steps.Add(Step.Of("flow.set").WithText("name", "x").WithText("value", "1"));
                return program;
            }

            ActionValidationResult ok = ActionValidator.Validate(WithIcon(reference));
            Check.False(ok.Issues.Any(i => i.Key == "icon" && i.Severity == IssueSeverity.error),
                "存在的 custom 图标校验通过");

            ActionValidationResult missing = ActionValidator.Validate(WithIcon("custom:ffffffffffffffff"));
            ActionIssue? missIssue = missing.Issues.FirstOrDefault(i => i.Key == "icon");
            Check.True(missIssue != null && missIssue.Severity == IssueSeverity.error, "不存在的 custom 报 error");
            Check.Contains(missIssue?.Message, "找不到", "缺失提示说明找不到");
            Check.True(missing.Errors > 0, "缺失 custom 让结果 Ok=false");

            ActionValidationResult badFormat = ActionValidator.Validate(WithIcon("custom:XYZ"));
            ActionIssue? badIssue = badFormat.Issues.FirstOrDefault(i => i.Key == "icon");
            Check.True(badIssue != null && badIssue.Severity == IssueSeverity.error, "格式非法的 custom 报 error");
            Check.Contains(badIssue?.Message, "格式不合法", "格式错误提示");

            ActionValidationResult unknown = ActionValidator.Validate(WithIcon("no-such-key"));
            Check.False(unknown.Issues.Any(i => i.Key == "icon"), "其它未知键仍透传回退 app，不报错");
            ActionValidationResult targetKey = ActionValidator.Validate(WithIcon("target"));
            Check.False(targetKey.Issues.Any(i => i.Key == "icon"), "字符串 target 照旧透传");

            // ActionDto 级：外层 Icon 被 ConfigStore 空串补 app 规则不动，custom 原样保留。
            Check.Equal(reference, IconStore.ReferenceOf(file.Sha16), "custom 字符串透传");

            // 动作内子动作的 custom 也校验。
            var withLocalSub = WithIcon("app");
            withLocalSub.SubActions.Add(new SubActionDef
            {
                Id = "sub1",
                Name = "本地子动作",
                Icon = "custom:1111111111111111",
                Steps = { Step.Of("flow.set").WithText("name", "x").WithText("value", "1") },
            });
            ActionValidationResult subResult = ActionValidator.Validate(withLocalSub);
            Check.True(subResult.Issues.Any(i => i.Key == "icon" && i.Severity == IssueSeverity.error),
                "动作内子动作缺失的 custom 图标也报错");
        }
        finally { Cleanup(root); }
    }

    private static void PreserveOnCopyConvert()
    {
        string root = NewRoot();
        try
        {
            using var iconScope = IconStore.UseDirectoryForTests(Path.Combine(root, "icons"));
            using var subScope = SubActionStore.UseDirectoryForTests(Path.Combine(root, "subactions"));
            IconFile file = IconStore.Save(IconStore.PrepareImport(Encoding.UTF8.GetBytes(SimpleSvg), "keep.svg"));
            string reference = IconStore.ReferenceOf(file.Sha16);

            var openFile = SimpleActions.Find(SimpleActions.OpenFile)!;
            ActionProgram program = SimpleActions.Build(openFile,
                new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["path"] = @"C:\Work\a.xlsx" });
            var action = new ActionDto
            {
                Id = "01jiconselftestkeep0001",
                Name = "保留自定义图标",
                Icon = reference,
                SimpleKind = SimpleActions.OpenFile,
                Program = program,
            };
            action.Program.Icon = reference;

            Check.Equal(reference, SimpleActions.IconForNonSimple(openFile, reference),
                "IconForNonSimple 不改变 custom 值");
            Check.Equal(reference, SimpleActions.IconForEdit(openFile, reference),
                "简单动作编辑归一化保留 custom 值");
            Check.Equal(reference, SimpleActions.IconForEdit(SimpleActions.Find(SimpleActions.OpenUrl)!, reference),
                "非目标类简单动作也保留 custom 值");

            SubActionDef def = SubActionTransfer.FromAction(action, SubActionStore.NewId());
            Check.Equal(reference, def.Icon, "简单动作另存为子动作保留 custom 值");
            ActionDto back = SubActionTransfer.ToAction(new SubActionDef
            {
                Id = "sub-keep",
                Name = "子动作",
                Icon = reference,
            });
            Check.Equal(reference, back.Icon, "子动作转动作保留 custom 值");
            Check.Equal(reference, back.Program?.Icon, "子动作转动作的动作体同步 custom 值");

            ActionDto edited = PanelActionOps.BuildEditedSimple(action, openFile,
                new SimpleActionEdit("保留", new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["path"] = @"C:\Work\a.xlsx",
                }, false, reference));
            Check.Equal(reference, edited.Icon, "EditSimple 保留 custom 值");
            Check.Equal(reference, edited.Program?.Icon, "EditSimple 动作体同步 custom 值");
            ActionDto built = PanelActionOps.BuildSimpleDto(openFile,
                new SimpleActionEdit("保留", new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["path"] = @"C:\Work\a.xlsx",
                }, false, reference));
            Check.Equal(reference, built.Icon, "AddSimple 保留 custom 值");

            ActionRegistry.Register(action);
            try
            {
                ActionDto? copy = ActionDuplicator.Duplicate(Path.Combine(root, "configs", "LTools.json"),
                    action.Id, new[] { action.Name });
                Check.True(copy != null, "复制动作成功");
                Check.Equal(reference, copy?.Icon, "副本共享同一 custom 引用");
                Check.Equal(reference, copy?.Program?.Icon, "副本动作体同步 custom 引用");
                Check.True(File.Exists(file.Path), "复制不复制 / 移动图标文件");
                Check.Equal(1, IconStore.List().Count, "图标库仍只有一份文件");
            }
            finally { ActionRegistry.Remove(action.Id); }

            Check.True(File.Exists(file.Path), "删除动作不影响图标库文件");
        }
        finally { Cleanup(root); }
    }

    private static void BackupAndLtact()
    {
        string root = NewRoot();
        try
        {
            using var iconScope = IconStore.UseDirectoryForTests(Path.Combine(root, "icons"));
            using var subsA = SubActionStore.UseDirectoryForTests(Path.Combine(root, "subactionsA"));
            IconFile file = IconStore.Save(IconStore.PrepareImport(Encoding.UTF8.GetBytes(SimpleSvg), "rocket.svg"));
            string reference = IconStore.ReferenceOf(file.Sha16);

            Check.True(BackupService.PlanIncludesIcons(IconStore.IconsDir), "存在 icons/ 时备份计划包含 icons 域");
            Check.False(BackupService.PlanIncludesIcons(Path.Combine(root, "no-icons-dir")),
                "不存在的 icons/ 不加入备份计划");

            // .ltact 导出携带 custom 图标。
            string anchorA = Path.Combine(root, "A", "configs", "LTools.json");
            const string actionId = "01jiconselftestltact001";
            var program = new ActionProgram { Id = actionId, Name = "带图标动作", Icon = reference };
            program.Steps.Add(Step.Of("flow.set").WithText("name", "x").WithText("value", "1"));
            var dto = new ActionDto { Id = actionId, Name = "带图标动作", Icon = reference, Program = program };
            ActionStore.SaveAll(anchorA, new[] { dto });
            string archive = Path.Combine(root, "rocket.ltact");
            BackupService.ExportActionAt(anchorA, actionId, archive);

            using (ZipArchive zip = ZipFile.OpenRead(archive))
            {
                Check.True(zip.GetEntry($"icons/{file.FileName}") != null, "导出包内带 icons/<file>.png");
                ZipArchiveEntry manifest = zip.GetEntry("manifest.json")!;
                using var reader = new StreamReader(manifest.Open());
                string manifestText = reader.ReadToEnd();
                Check.Contains(manifestText, "\"formatVersion\": 3", "manifest 版本升到 v3");
                Check.Contains(manifestText, "\"icons\"", "manifest includes 含 icons");
            }

            // 导入到全新数据根（icons/ 为空）：复制进全局 icons/，Icon 原样保留。
            string anchorB = Path.Combine(root, "B", "configs", "LTools.json");
            BackupService.ActionImportPreview preview = BackupService.InspectAction(archive);
            try
            {
                Check.Equal(0, preview.MissingCustomIcons.Count, "包里有图标文件 → 预检无缺失");
                ActionDto imported = BackupService.ImportActionAt(anchorB, preview, "01jiconselftestltact002", "导入的");
                Check.Equal(reference, imported.Icon, "导入后 custom 引用原样保留");
                Check.Equal(reference, imported.Program?.Icon, "动作体图标同步保留");
                Check.True(IconStore.Exists(file.Sha16), "包内图标复制进全局 icons/");
                Check.Equal(1, IconStore.List().Count, "只复制一份");
            }
            finally { BackupService.CleanupAction(preview); }

            // 再导一次：同 hash 已存在则复用，不重复写。
            BackupService.ActionImportPreview again = BackupService.InspectAction(archive);
            try
            {
                ActionDto imported2 = BackupService.ImportActionAt(anchorB, again, "01jiconselftestltact003", "导入2");
                Check.Equal(reference, imported2.Icon, "重复导入仍保留 custom 引用");
                Check.Equal(1, IconStore.List().Count, "重复导入复用同 hash 文件");
            }
            finally { BackupService.CleanupAction(again); }

            // 缺图标的包：预检 MissingCustomIcons 有值；导入后回退 app。
            IconStore.Delete(file.Sha16);
            string anchorC = Path.Combine(root, "C", "configs", "LTools.json");
            BackupService.ActionImportPreview missing = BackupService.InspectAction(archive);
            try
            {
                Check.Equal(0, missing.MissingCustomIcons.Count, "包内带图标文件 → 即使本机缺失也不算缺失");
            }
            finally { BackupService.CleanupAction(missing); }

            string stripped = Path.Combine(root, "stripped.ltact");
            using (ZipArchive src = ZipFile.OpenRead(archive))
            using (ZipArchive dst = ZipFile.Open(stripped, ZipArchiveMode.Create))
            {
                foreach (ZipArchiveEntry entry in src.Entries)
                {
                    if (entry.FullName.StartsWith("icons/", StringComparison.OrdinalIgnoreCase)) continue;
                    ZipArchiveEntry copy = dst.CreateEntry(entry.FullName);
                    using Stream from = entry.Open();
                    using Stream to = copy.Open();
                    from.CopyTo(to);
                }
            }

            BackupService.ActionImportPreview noIcon = BackupService.InspectAction(stripped);
            try
            {
                Check.Equal(1, noIcon.MissingCustomIcons.Count, "去掉 icons/ 的包预检报缺");
                ActionDto fallback = BackupService.ImportActionAt(anchorC, noIcon, "01jiconselftestltact004", "缺图导入");
                Check.Equal(IconCatalog.Default, fallback.Icon, "包内缺图标 → 导入后回退 app");
                Check.Equal(IconCatalog.Default, fallback.Program?.Icon, "动作体图标同步回退 app");
                Check.Equal(0, IconStore.List().Count, "缺图标不会凭空写文件");
            }
            finally { BackupService.CleanupAction(noIcon); }

            // 旧版本 v2 包按「不做向后兼容」拒绝。
            string v2 = Path.Combine(root, "old-v2.ltact");
            using (ZipArchive zip = ZipFile.Open(v2, ZipArchiveMode.Create))
            {
                WriteText(zip, "manifest.json",
                    "{\"format\":\"ltools-action\",\"formatVersion\":2,\"appVersion\":\"2.6\",\"createdAt\":\"2026-01-01T00:00:00\",\"includes\":[\"action\"]}");
                WriteText(zip, "action.json", "{\"Id\":\"old\",\"Name\":\"旧动作\",\"Icon\":\"app\"}");
            }

            InvalidDataException old = Check.Throws<InvalidDataException>(
                () => BackupService.InspectAction(v2), "v2 单动作包被拒绝");
            Check.Contains(old.Message, "v3", "拒绝提示当前需要 v3");
        }
        finally { Cleanup(root); }
    }

    // ============ 夹具 ============

    private static string NewRoot()
    {
        string root = Path.Combine(Path.GetTempPath(), "ltools-iconselftest-" + IdFactory.ShortId(4));
        Directory.CreateDirectory(root);
        return root;
    }

    private static void Cleanup(string root)
    {
        try { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); }
        catch { /* 临时目录清理失败忽略 */ }
    }

    private static string ShortSvg(string svg) => svg.Length <= 70 ? svg : svg[..70] + "…";

    private static void WritePng(string path, int width, int height, Brush fill)
    {
        var visual = new DrawingVisual();
        using (DrawingContext dc = visual.RenderOpen())
        {
            dc.DrawRectangle(fill, null, new System.Windows.Rect(0, 0, width, height));
        }

        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using FileStream fs = File.Create(path);
        encoder.Save(fs);
    }

    /// <summary>写一个最小合法 ICO（PNG 帧）：每帧纯色，尺寸用 256 编码为 0。</summary>
    private static void WriteMultiFrameIco(string path, params int[] sizes)
    {
        var frames = new List<byte[]>();
        foreach (int size in sizes)
        {
            var visual = new DrawingVisual();
            Color color = Color.FromRgb((byte)(size * 3 % 255), (byte)(size * 5 % 255), (byte)(size * 7 % 255));
            using (DrawingContext dc = visual.RenderOpen())
                dc.DrawRectangle(new SolidColorBrush(color), null, new System.Windows.Rect(0, 0, size, size));
            var bitmap = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var ms = new MemoryStream();
            encoder.Save(ms);
            frames.Add(ms.ToArray());
        }

        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write);
        using var bw = new BinaryWriter(fs);
        bw.Write((short)0);
        bw.Write((short)1);
        bw.Write((short)frames.Count);
        int offset = 6 + 16 * frames.Count;
        for (int i = 0; i < frames.Count; i++)
        {
            int size = sizes[i];
            bw.Write((byte)(size >= 256 ? 0 : size));
            bw.Write((byte)(size >= 256 ? 0 : size));
            bw.Write((byte)0);
            bw.Write((byte)0);
            bw.Write((short)1);
            bw.Write((short)32);
            bw.Write(frames[i].Length);
            bw.Write(offset);
            offset += frames[i].Length;
        }

        foreach (byte[] frame in frames) bw.Write(frame);
    }

    private static void WriteText(ZipArchive zip, string name, string text)
    {
        ZipArchiveEntry entry = zip.CreateEntry(name);
        using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
        writer.Write(text);
    }

    private sealed record PixelInfo(byte A, byte R, byte G, byte B);

    private static PixelInfo PixelAt(byte[] png, int x, int y)
    {
        using var stream = new MemoryStream(png, writable: false);
        BitmapDecoder decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        BitmapSource frame = decoder.Frames[0];
        BitmapSource converted = frame.Format == PixelFormats.Bgra32 ? frame : new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
        var pixels = new byte[4];
        converted.CopyPixels(new System.Windows.Int32Rect(x, y, 1, 1), pixels, 4, 0);
        return new PixelInfo(pixels[3], pixels[2], pixels[1], pixels[0]);
    }

    private static ImageSource? FieldBitmap(ActionIconView view) =>
        typeof(ActionIconView).GetField("_bitmap",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)?.GetValue(view) as ImageSource;

    private static BitmapSource? GetBitmap(ActionIconView view) => FieldBitmap(view) as BitmapSource;
}
