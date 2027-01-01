using System.IO;
using System.Reflection;
using System.Text;
using LTools.Core.Actions;
using LTools.Features.Script;

namespace LtNotesSmoke;

/// <summary>
/// 速记门面（lt.Notes）的真跑冒烟：写入 → 读正文 → 列出 → 移动分类 → 删除，
/// 每步的返回值与磁盘上的 <c>速记/&lt;分类&gt;/&lt;日期&gt; &lt;标题&gt;.md</c> 对照。
/// </summary>
/// <remarks>
/// 数据根由 <see cref="AppContext.BaseDirectory"/> 决定（这里就是冒烟自己的 bin），
/// 跑完删掉 <c>速记/</c>；不碰用户数据根。只引用 LTools.dll，用真实的 <see cref="ActionEngine"/>。
/// </remarks>
internal static class Program
{
    private static int _pass, _fail;

    private static readonly string DataRoot = AppContext.BaseDirectory;
    private static readonly string NotesRoot = Path.Combine(DataRoot, "速记");

    private const string Title = "门面冒烟";
    private const string Body = "第一行\n第二行";
    private const string ScriptBody = "第一行\\n第二行";
    private const string Category = "工作";
    private const string MovedCategory = "归档";

    private static int Main()
    {
        Console.OutputEncoding = Encoding.UTF8;
        Console.WriteLine($"数据根：{DataRoot}");

        try
        {
            Check("数据根不是用户数据根",
                !Path.GetFullPath(NotesRoot).StartsWith(@"C:\main\APPS\LTools", StringComparison.OrdinalIgnoreCase),
                NotesRoot);
            if (Directory.Exists(NotesRoot)) Directory.Delete(NotesRoot, recursive: true);

            Run();
        }
        catch (Exception ex)
        {
            Check("冒烟未抛异常", false, ex.ToString());
        }
        finally
        {
            try { if (Directory.Exists(NotesRoot)) Directory.Delete(NotesRoot, recursive: true); }
            catch { /* 临时目录 */ }
            Check("结束后没有残留", !Directory.Exists(NotesRoot), NotesRoot);
        }

        Console.WriteLine();
        Console.WriteLine($"结果：pass={_pass} fail={_fail}");
        return _fail == 0 ? 0 : 1;
    }

    private static void Run()
    {
        // 1. 写入：返回路径 = 速记/工作/<日期> 门面冒烟.md，正文一字不差。
        string path = Script($$"""
            return lt.Notes.Write("{{ScriptBody}}", title: "{{Title}}", category: "{{Category}}", stamp: false);
            """);
        string expected = Path.Combine(NotesRoot, Category, $"{DateTime.Now:yyyy-MM-dd} {Title}.md");
        Check("Write 返回速记路径", string.Equals(path, expected, StringComparison.OrdinalIgnoreCase), path);
        Check("写入后磁盘上有文件", File.Exists(path), path);
        Check("文件名是 <日期> <标题>.md", Path.GetFileName(path).EndsWith($" {Title}.md", StringComparison.Ordinal),
            Path.GetFileName(path));
        Check("正文写入磁盘", File.Exists(path) && File.ReadAllText(path) == Body,
            File.Exists(path) ? File.ReadAllText(path) : "缺文件");

        // 2. 按标题读：记录的每个字段都与磁盘一致。
        string[] got = Script($$"""
            var note = lt.Notes.Get("{{Title}}");
            return string.Join("|", note.Found, note.Title, note.Category, note.Path, note.Text);
            """).Split('|');
        Check("Get 五个字段齐全", got.Length == 5, string.Join("|", got));
        if (got.Length == 5)
        {
            Check("Get.Found", got[0] == "True", got[0]);
            Check("Get.Title", got[1] == Title, got[1]);
            Check("Get.Category", got[2] == Category, got[2]);
            Check("Get.Path", string.Equals(got[3], path, StringComparison.OrdinalIgnoreCase), got[3]);
            Check("Get.Text 是正文", got[4] == Body, got[4]);
        }

        // 3. 读最近修改的一篇：正文原样。
        string body = Script($$"""return lt.Notes.Read("{{Category}}");""");
        Check("Read 返回正文", body == Body, body);

        // 4. 列出：一条，字段与文件一致。
        string[] row = Script($$"""
            var rows = lt.Notes.List("{{Category}}");
            return string.Join("|", rows.Count, rows[0].Title, rows[0].Category, rows[0].Path, rows[0].Snippet);
            """).Split('|');
        Check("List 一条", row.Length == 5 && row[0] == "1", string.Join("|", row));
        if (row.Length == 5)
        {
            Check("List.Title", row[1] == Title, row[1]);
            Check("List.Category", row[2] == Category, row[2]);
            Check("List.Path", string.Equals(row[3], path, StringComparison.OrdinalIgnoreCase), row[3]);
            Check("List.Snippet 是首行", row[4] == "第一行", row[4]);
        }

        // 记录的字段名 = 单元真实输出的对象键（反射核，不核个数）。
        string keys = Script("""
            var r = lt.Actions.RunStep("ltools.note", new { operation = "list", category = "工作" });
            var item = r["list"].AsList()[0];
            return string.Join(",", item.Members.Keys);
            """);
        string[] properties = typeof(LtNoteSummary).GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Select(property => property.Name.ToLowerInvariant()).OrderBy(name => name, StringComparer.Ordinal).ToArray();
        Check("LtNoteSummary 字段 = ltools.note list 每项键",
            string.Equals(Sorted(keys), string.Join(",", properties), StringComparison.Ordinal), keys);

        string getKeys = Script("""
            var r = lt.Actions.RunStep("ltools.note", new { operation = "get", target = "门面冒烟" });
            return string.Join(",", r.Keys.Where(key => key != "value"));
            """);
        string[] contentProperties = typeof(LtNoteContent).GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Select(property => property.Name.ToLowerInvariant()).OrderBy(name => name, StringComparer.Ordinal).ToArray();
        Check("LtNoteContent 字段 = ltools.note get 输出键（除 value）",
            string.Equals(Sorted(getKeys), string.Join(",", contentProperties), StringComparison.Ordinal), getKeys);

        // 5. 移动分类：旧文件没了，新文件在同一日期下、正文不变，目录跟着换。
        string moved = Script($$"""
            return lt.Notes.Move("{{Title}}", category: "{{MovedCategory}}");
            """);
        string movedPath = Path.Combine(NotesRoot, MovedCategory, $"{DateTime.Now:yyyy-MM-dd} {Title}.md");
        Check("Move 返回新路径", string.Equals(moved, movedPath, StringComparison.OrdinalIgnoreCase), moved);
        Check("旧分类文件已删", !File.Exists(path), path);
        Check("新分类文件存在", File.Exists(movedPath), movedPath);
        Check("移动后正文不变", File.Exists(movedPath) && File.ReadAllText(movedPath) == Body,
            File.Exists(movedPath) ? File.ReadAllText(movedPath) : "缺文件");
        Check("List 旧分类为空", Script($$"""return lt.Notes.List("{{Category}}").Count.ToString();""") == "0");
        Check("List 新分类一条", Script($$"""return lt.Notes.List("{{MovedCategory}}").Count.ToString();""") == "1");

        // 6. 删除：返回 true，文件与附件目录都不在。
        bool deleted = Script($$"""return lt.Notes.Delete("{{Title}}").ToString();""") == "True";
        Check("Delete 返回 true", deleted);
        Check("删除后文件不在", !File.Exists(movedPath), movedPath);
        Check("删除后 List 为空", Script($$"""return lt.Notes.List("{{MovedCategory}}").Count.ToString();""") == "0");
    }

    /// <summary>跑一段 <c>script.csharp</c>（真实动作引擎 / RunUnit 管线），返回输出的 <c>value</c> 文本。</summary>
    private static string Script(string body)
    {
        var program = new ActionProgram { Id = "lt-notes-smoke", Name = "速记门面冒烟" };
        var step = new Step { Unit = "script.csharp" };
        step.In["code"] = StepArg.FromText(body);
        step.Out["value"] = "result";
        program.Steps.Add(step);

        ActionRunResult result = new ActionEngine().Run(program, new ActionRunOptions());
        if (!result.Ok)
            throw new InvalidOperationException("脚本失败：" + result.Error);
        return result.Variables.TryGetValue("result", out Value? value) ? value?.AsText() ?? "" : "";
    }

    private static void Check(string name, bool ok, string? detail = null)
    {
        if (ok) _pass++;
        else _fail++;
        Console.WriteLine($"{(ok ? "PASS" : "FAIL")} {name}{(string.IsNullOrEmpty(detail) ? "" : $"  [{detail}]")}");
    }

    private static string Sorted(string keys) =>
        string.Join(",", keys.Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(key => key.ToLowerInvariant())
            .OrderBy(key => key, StringComparer.Ordinal));
}
