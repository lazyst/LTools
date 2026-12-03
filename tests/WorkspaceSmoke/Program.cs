using System.Linq;
using System.Reflection;
using System.Text;

namespace WorkspaceSmoke;

/// <summary>
/// 「草稿目录就是工作区」冒烟：脚本进 files/、相对工作目录认动作目录、输出按 UTF-8 解。
/// 用反射驱动 LTools.dll 里的 internal 类型（DraftStore / CommandRunner / AppPaths）。
/// </summary>
internal static class Program
{
    private static int _pass, _fail;

    private static readonly Assembly Core = typeof(LTools.Core.Actions.ActionEngine).Assembly;

    private static int Main()
    {
        Console.OutputEncoding = Encoding.UTF8;

        try
        {
            Assets();
        }
        catch (Exception ex)
        {
            Fail("冒烟本身抛异常：" + ex);
        }

        Console.WriteLine();
        Console.WriteLine($"通过 {_pass} · 失败 {_fail}");
        return _fail == 0 ? 0 : 1;
    }

    private static void Assets()
    {
        var draftStore = Type("LTools.Core.Ai.DraftStore");
        string id = "";

        try
        {
            // —— ① 草稿 files/ 收脚本与文本数据 ——
            object meta = Call(draftStore, "Create", "workspace-smoke", null, null, "mcp")!;
            id = Get<string>(meta, "Id");
            string filesDir = (string)Call(draftStore, "FilesDir", id)!;

            string py = Path.Combine(filesDir, "run.py");
            Call(draftStore, "WriteFile", id, "run.py",
                Encoding.UTF8.GetBytes("print('中文')\nopen('out.txt', 'w', encoding='utf-8').write('ok')\n"));
            Check(File.Exists(py), "files/run.py 写得进去（脚本不再被拒）");

            Call(draftStore, "WriteFile", id, "data.csv", Encoding.UTF8.GetBytes("a,b\n1,2\n"));
            Check(File.Exists(Path.Combine(filesDir, "data.csv")), "files/data.csv 写得进去（文本数据）");

            string exeError = Rejects(() => Call(draftStore, "WriteFile", id, "tool.exe", new byte[] { 1 }));
            Check(exeError.Contains("只接受"), "exe 被拒：" + exeError);

            string bigError = Rejects(() => Call(draftStore, "WriteFile", id, "big.txt", new byte[5 * 1024 * 1024]));
            Check(bigError.Contains("上限"), "超过 4 MB 被拒：" + bigError);

            // staging_open 给出绝对目录，agent 用自带 fs 直写会绕过 WriteFile；check / 采纳前的资产审计要能补拦。
            string bypass = Path.Combine(filesDir, "tool.exe");
            File.WriteAllBytes(bypass, new byte[] { 1, 2, 3 });
            var issues = ((IEnumerable<object>)Call(draftStore, "ValidateAssets", id)!).ToList();
            bool blocked = issues.Any(issue =>
                Get<object>(issue, "Severity").ToString() == "error"
                && Get<string>(issue, "Message").Contains("不允许的文件类型"));
            Check(blocked, "绕过 WriteFile 直写 exe，资产审计仍报 error");
            File.Delete(bypass);

            // —— ② 「运行命令」的相对工作目录先认动作自己的目录 ——
            string actionDir = Path.GetDirectoryName(filesDir)!;
            var appPaths = Type("LTools.Core.AppPaths");
            object basis = Enum.Parse(Type("LTools.Core.WorkdirBase"), "auto");
            string resolved = (string)Call(appPaths, "ResolveWorkdir", "files", actionDir, basis)!;
            Check(string.Equals(Path.GetFullPath(resolved), Path.GetFullPath(filesDir), StringComparison.OrdinalIgnoreCase),
                "workdir=files 解析到草稿自己的 files/");

            string? python = FindOnPath("python");
            if (python == null)
            {
                Console.WriteLine("  --   PATH 上没有 python，跳过真实执行");
            }
            else
            {
                var outcome = RunCommand("python -X utf8 run.py", actionDir, "files");
                Check(Get<int>(outcome, "ExitCode") == 0, "脚本退出码 0");
                Check(Get<string>(outcome, "Stdout").Trim() == "中文", "中文输出不乱码：" + Get<string>(outcome, "Stdout").Trim());
                Check(File.Exists(Path.Combine(filesDir, "out.txt")),
                    "脚本在工作目录（files/）里写文件，落到动作目录里");
            }

            // —— ③ 工作目录不存在要明确报错，别在默认目录里跑 ——
            string missing = Rejects(() => RunCommand("echo hi", actionDir, "no-such-dir"));
            Check(missing.Contains("工作目录不存在"), "不存在的工作目录报错：" + missing);

            // —— ④ staging_check 预检脚本语法（checkScripts 可关） ——
            if (python != null)
            {
                string programPath = (string)Call(draftStore, "ProgramPath", id)!;
                File.WriteAllText(programPath,
                    "{\"name\":\"脚本检查\",\"steps\":[{\"unit\":\"script.python\",\"in\":{\"code\":\"def broken(:\\n  pass\"}}]}",
                    new UTF8Encoding(false));

                var handlers = Type("LTools.Core.Ai.AiToolHandlers");
                var checkedAll = (Dictionary<string, object?>)Call(handlers, "StagingCheck", id, true)!;
                bool scriptError = ((IEnumerable<Dictionary<string, object?>>)checkedAll["issues"]!)
                    .Any(issue => ((string)issue["message"]!).Contains("脚本语法检查失败"));
                Check(!(bool)checkedAll["ok"]! && scriptError, "staging_check 拦住语法错误");

                var structural = (Dictionary<string, object?>)Call(handlers, "StagingCheck", id, false)!;
                bool scriptErrorSkipped = !((IEnumerable<Dictionary<string, object?>>)structural["issues"]!)
                    .Any(issue => ((string)issue["message"]!).Contains("脚本语法检查失败"));
                Check((bool)structural["ok"]! && scriptErrorSkipped, "checkScripts=false 只做结构校验");
            }
        }
        finally
        {
            if (id.Length > 0)
            {
                try { Call(draftStore, "Delete", id); } catch { /* 清理失败不影响结论 */ }
            }
        }
    }

    // ============ 反射小工具 ============

    private static Type Type(string name) =>
        Core.GetType(name, throwOnError: true)!;

    private static object? Call(Type type, string method, params object?[] args)
    {
        var info = type.GetMethods(BindingFlags.Public | BindingFlags.Static)
            .FirstOrDefault(m => m.Name == method && m.GetParameters().Length == args.Length)
            ?? throw new InvalidOperationException($"找不到 {type.Name}.{method}/{args.Length}");

        try
        {
            return info.Invoke(null, args);
        }
        catch (TargetInvocationException ex) when (ex.InnerException != null)
        {
            throw ex.InnerException;
        }
    }

    /// <summary>跑一次「运行命令」，返回内部 CommandOutcome（用反射读字段）。</summary>
    private static object RunCommand(string command, string actionDir, string workdir)
    {
        var requestType = Type("LTools.Features.CommandRequest");
        object request = Activator.CreateInstance(requestType)!;
        Set(request, "Command", command);
        Set(request, "Terminal", "cmd");
        Set(request, "Workdir", workdir);
        Set(request, "ActionDir", actionDir);
        Set(request, "Capture", true);
        Set(request, "Label", "smoke");

        return Call(Type("LTools.Features.CommandRunner"), "Run", request, null)!;
    }

    private static void Set(object target, string property, object? value) =>
        target.GetType().GetProperty(property, BindingFlags.Public | BindingFlags.Instance)!
            .SetValue(target, value);

    private static T Get<T>(object target, string property) =>
        (T)target.GetType().GetProperty(property, BindingFlags.Public | BindingFlags.Instance)!
            .GetValue(target)!;

    private static string Rejects(Action action)
    {
        try { action(); }
        catch (Exception ex) { return ex.GetType().Name + "：" + ex.Message; }
        return "（没有报错）";
    }

    private static string? FindOnPath(string name)
    {
        foreach (string dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            foreach (string ext in new[] { ".exe", ".cmd", ".bat", "" })
            {
                try
                {
                    string candidate = Path.Combine(dir.Trim('"'), name + ext);
                    if (File.Exists(candidate)) return candidate;
                }
                catch { /* 非法 PATH 片段 */ }
            }
        }
        return null;
    }

    // ============ 断言 ============

    private static void Check(bool ok, string what)
    {
        if (ok)
        {
            _pass++;
            Console.WriteLine("  ok   " + what);
        }
        else
        {
            _fail++;
            Console.WriteLine("  FAIL " + what);
        }
    }

    private static void Fail(string what)
    {
        _fail++;
        Console.WriteLine("  FAIL " + what);
    }
}
