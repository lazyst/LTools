using LTools.Core.Actions;

namespace LTools.Features.Script;

/// <summary>启动程序、运行命令、进程查询。</summary>
public sealed class LtApps
{
    private readonly LtInvoke _lt;

    internal LtApps(LtInvoke lt) => _lt = lt;

    /// <summary>启动程序，返回进程号（拿不到时为 0）。</summary>
    [LtUnit("app", Operation = "launch", Summary = "启动程序，返回进程号", Returns = "int")]
    public int Run(string target, string? args = null, string? workdir = null) =>
        (int)Math.Round(_lt.Number(_lt.Run("app", ("operation", "launch"),
            ("target", target), ("args", args), ("workdir", workdir)), "pid"));

    /// <summary>运行命令并捕获输出；返回标准输出。</summary>
    [LtUnit("app", Operation = "runCommand", Summary = "运行命令并捕获输出，返回 stdout", Returns = "string")]
    public string Command(string command, string? terminal = null, bool capture = true, string? workdir = null) =>
        _lt.Text(_lt.Run("app", ("operation", "runCommand"),
            ("command", command), ("terminal", terminal), ("capture", capture), ("workdir", workdir)), "stdout");

    /// <summary>列出本机进程（可按名称 / 路径 / 标题过滤）。</summary>
    [LtUnit("app", Operation = "list", Summary = "列出本机进程（可按名称 / 路径 / 标题过滤）", Returns = "IReadOnlyList<LtProcessInfo>")]
    public IReadOnlyList<LtProcessInfo> Processes(string? filter = null, string? sort = null, int? limit = null)
    {
        Value raw = _lt.Raw(_lt.Run("app", ("operation", "list"),
            ("filter", filter), ("sort", sort), ("limit", limit)), "list");
        var result = new List<LtProcessInfo>();
        if (raw.Kind != ValueKind.@object ||
            !raw.Members.TryGetValue("items", out Value? items) || items == null) return result;

        foreach (Value item in items.AsList())
        {
            if (item.Kind != ValueKind.@object) continue;
            string name = item.Members.TryGetValue("name", out Value? n) && n != null ? n.AsText() : "";
            int pid = item.Members.TryGetValue("pid", out Value? p) && p != null
                ? (int)Math.Round(p.AsNumber())
                : 0;
            result.Add(new LtProcessInfo(name, pid, true, result.Count + 1));
        }

        return result;
    }

    /// <summary>按进程名结束进程（含子进程），返回匹配数量。</summary>
    [LtUnit("app", Operation = "kill", Summary = "按进程名结束进程（含子进程）", Returns = "int")]
    public int Kill(string name) =>
        (int)Math.Round(_lt.Number(_lt.Run("app", ("operation", "kill"), ("name", name)), "count"));

    /// <summary>进程是否在运行。</summary>
    [LtUnit("app", Operation = "exists", Summary = "进程是否在运行", Returns = "bool")]
    public bool IsRunning(string name) =>
        _lt.Flag(_lt.Run("app", ("operation", "exists"), ("name", name)), "found");
}
