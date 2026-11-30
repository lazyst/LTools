using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using LTools.Core;

namespace LTools.Features.Guide;

/// <summary>
/// 操作指南的落盘：一个指南一个目录 <c>guides/&lt;id&gt;/</c>
/// （<c>guide.json</c> 是真源，<c>guide.md</c> / <c>guide.html</c> / <c>images/</c> 是派生物）。
/// </summary>
/// <remarks>
/// 写者与宏一样是**提权进程**（录制器就在那边跑），宿主只读同一份目录来开结果窗。
/// 图片是用户内容，不参与按引用回收；删指南 = 整个目录移进 <c>trash/&lt;时间戳&gt;/guides/</c>。
/// </remarks>
internal static class GuideStore
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    /// <summary>指南根目录（数据根下的 <c>guides/</c>）。</summary>
    public static string Root => AppPaths.GuidesDir;

    public static string DirOf(string id) => Path.Combine(Root, id);

    public static string JsonPath(string id) => Path.Combine(DirOf(id), "guide.json");

    public static string MarkdownPath(string id) => Path.Combine(DirOf(id), "guide.md");

    public static string HtmlPath(string id) => Path.Combine(DirOf(id), "guide.html");

    public static string ImagesDir(string id) => Path.Combine(DirOf(id), "images");

    /// <summary>第 <paramref name="index"/> 步的图片相对路径（1 起，三位数补零便于排序）。</summary>
    public static string ImageRel(int index) => $"images/{index:000}.png";

    /// <summary>相对路径 → 绝对路径（存盘只存相对路径，整包搬走不断链）。</summary>
    public static string ImagePath(string id, string relative) =>
        Path.Combine(DirOf(id), relative.Replace('/', Path.DirectorySeparatorChar));

    public static void Ensure(string id)
    {
        Directory.CreateDirectory(ImagesDir(id));
    }

    /// <summary>步骤重新编号（1..N）：删步骤后正文与图片顺序始终对得上。</summary>
    public static void Renumber(GuideDto dto)
    {
        for (int i = 0; i < dto.Steps.Count; i++) dto.Steps[i].Index = i + 1;
    }

    /// <summary>整份保存：<c>guide.json</c> + 重写 <c>guide.md</c> / <c>guide.html</c>。</summary>
    public static void Save(GuideDto dto)
    {
        Renumber(dto);
        string dir = DirOf(dto.Id);
        Directory.CreateDirectory(dir);

        AtomicFile.WriteJson(JsonPath(dto.Id), dto, Json);
        AtomicFile.WriteAllText(MarkdownPath(dto.Id), GuideDocument.Markdown(dto));
        AtomicFile.WriteAllText(HtmlPath(dto.Id), GuideDocument.Html(dto));
    }

    /// <summary>读一份；文件不在 / 解析失败返回 null（坏文件留给人看，不静默删除）。</summary>
    public static GuideDto? Load(string id)
    {
        try
        {
            string path = JsonPath(id);
            if (!File.Exists(path)) return null;
            var dto = JsonSerializer.Deserialize<GuideDto>(File.ReadAllText(path), Json);
            if (dto == null) return null;
            dto.Id = id;   // 目录名才是身份，别信文件里那份
            return dto;
        }
        catch (Exception ex)
        {
            AppLog.Warn("Guide", $"读取指南失败（{id}）：{ex.Message}");
            return null;
        }
    }

    /// <summary>列全部指南（新的在前）。读不出来的目录跳过——坏文件留给人看，不静默删。</summary>
    public static List<GuideDto> List()
    {
        var list = new List<GuideDto>();
        if (!Directory.Exists(Root)) return list;

        foreach (string dir in Directory.EnumerateDirectories(Root))
        {
            if (Load(Path.GetFileName(dir)) is { } dto) list.Add(dto);
        }

        // CreatedAt 是 ISO 8601（同一台机器、同一时区），按字符串倒序就是按时间倒序；
        // 缺时间的（手改过）落到最后，别让它挡在最前面。
        list.Sort((a, b) => string.CompareOrdinal(b.CreatedAt, a.CreatedAt));
        return list;
    }

    /// <summary>删除 = 整个目录移进 <c>trash/&lt;时间戳&gt;/guides/</c>（照动作 / 孤儿文件的做法，只搬不删）。</summary>
    public static void Delete(string id)
    {
        string dir = DirOf(id);
        if (!Directory.Exists(dir)) return;

        try
        {
            string target = Path.Combine(AppPaths.TrashDir,
                DateTime.Now.ToString("yyyyMMdd-HHmmss"), "guides");
            Directory.CreateDirectory(target);
            Directory.Move(dir, Path.Combine(target, id));
        }
        catch (Exception ex)
        {
            AppLog.Warn("Guide", $"移进回收站失败，直接删除（{id}）：{ex.Message}");
            try { Directory.Delete(dir, recursive: true); } catch { /* 下次启动还能再试 */ }
        }
    }

    /// <summary>标题 → 可以当文件夹名的名字（导出时用）。</summary>
    public static string SafeFolderName(string title)
    {
        string name = title.Trim();
        foreach (char bad in Path.GetInvalidFileNameChars())
            name = name.Replace(bad, '_');

        name = name.Trim().TrimEnd('.');
        if (name.Length == 0) name = "操作指南";
        return name.Length <= 60 ? name : name[..60];
    }
}
