using LTools.Core;
using LTools.Core.Actions;
using LTools.Core.Scripting;
using LTools.Core.Storage;
using LTools.Features.Units.Data;

namespace LTools.Features.Script;

/// <summary>
/// 进程内 C# 脚本层（<c>script.csharp</c>）：编译在 <see cref="ScriptCompiler"/>，
/// 执行在 <see cref="ScriptExecutor"/>；这里只做「运行变量 / 引擎能力」的适配。
/// </summary>
/// <remarks>
/// 普通权限模式走 <see cref="ScriptHostClient"/>，与这一层共用 <see cref="ScriptExecution"/>
/// 语义；两边唯一的差别是 <c>lt.Actions.CallSub</c>（普通权限模式暂不支持）。
/// </remarks>
internal static class CSharpRunner
{
    /// <summary>只编译、不执行脚本（参数对话框的「检查语法」）。</summary>
    public static CSharpCheckResult Check(
        string code, IReadOnlyList<string>? references = null, string? baseDirectory = null,
        bool uiThread = false, bool allowComRewrite = true)
    {
        CSharpCheckResult result = ScriptCompiler.Check(
            ScriptCompiler.ForCode(code, references, baseDirectory, uiThread, allowComRewrite));

        // script.csharp / script.action 的 globals 只有 lt：ctx. / vars. 在 check 阶段直接报 error，
        // 不再等 Roslyn 报「找不到名称」。script.dotnet 没有这套 globals，不按这条规则判。
        if (!allowComRewrite) return result;

        IReadOnlyList<LtIssue> retired = LtUsage.Retired(code);
        if (retired.Count == 0) return result;

        // 退役词已经给出「改用 lt…」的精确替换；Roslyn 对同一位点还会再报一次 CS0103
        // （name 'ctx' / 'vars' does not exist），按行列去掉那条重复，问题页与 errors[] 只留可执行的建议。
        var retiredAt = retired
            .Select(issue => (issue.Line, issue.Column))
            .ToHashSet();

        var diagnostics = new List<CSharpDiagnostic>();
        foreach (LtIssue issue in retired)
            diagnostics.Add(new CSharpDiagnostic("LT2001", "error", issue.Line, issue.Column, issue.Message));
        diagnostics.AddRange(result.Diagnostics.Where(diagnostic =>
            !(string.Equals(diagnostic.Id, "CS0103", StringComparison.OrdinalIgnoreCase) &&
              retiredAt.Contains((diagnostic.Line, diagnostic.Column)))));

        return new CSharpCheckResult
        {
            Ok = false,
            Message = string.Join("；", diagnostics
                .Where(diagnostic => diagnostic.Blocking)
                .Take(5)
                .Select(diagnostic => $"第 {diagnostic.Line} 行：{diagnostic.Message}")),
            Diagnostics = diagnostics,
        };
    }

    public static CSharpRunResult Run(
        string code, VariableScope scope, int timeoutMs, CancellationToken token,
        IReadOnlyList<string>? references = null, string? baseDirectory = null,
        StepContext? context = null, ScriptApartment apartment = ScriptApartment.background,
        Action<VariableChange>? onVariableSet = null)
    {
        string tempDir = CreateTempDirectory();
        try
        {
            IScriptServices services = context != null
                ? new EngineScriptServices(context, tempDir)
                : new MemoryScriptServices(tempDir);

            return ScriptExecutor.Execute(new ScriptExecution
            {
                Code = code,
                References = references ?? Array.Empty<string>(),
                // 相对 #r / #load 按动作的 files/ 解析；没有显式资源根时也别落到程序安装目录。
                BaseDirectory = string.IsNullOrWhiteSpace(baseDirectory)
                    ? services.FilesDir
                    : baseDirectory,
                Apartment = apartment,
                AllowComRewrite = true,
                TimeoutMs = timeoutMs,
                Variables = new ScopeVariableStore(scope),
                Services = services,
                Token = token,
                OnVariableSet = onVariableSet,
            });
        }
        finally
        {
            TryDeleteDirectory(tempDir);
        }
    }

    /// <summary>自测 / 宿主共用的入口：直接给变量表与服务。</summary>
    internal static CSharpRunResult RunCore(ScriptExecution execution) => ScriptExecutor.Execute(execution);

    internal static string CreateTempDirectory()
    {
        string root = Path.Combine(AppPaths.CacheDir, "script", "tmp");
        Directory.CreateDirectory(root);
        SweepOldTempDirectories(root);
        string dir = Path.Combine(root, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static int _sweptTempDirectories;

    /// <summary>
    /// 每个进程只扫一次：上次没删掉的脚本临时目录（文件被占）在这里按一天前的年龄回收，
    /// 当次运行的目录还很新，不会被误删。
    /// </summary>
    private static void SweepOldTempDirectories(string root)
    {
        if (Interlocked.Exchange(ref _sweptTempDirectories, 1) != 0) return;

        try
        {
            DateTime cutoff = DateTime.UtcNow.AddDays(-1);
            foreach (string dir in Directory.EnumerateDirectories(root))
            {
                try
                {
                    if (Directory.GetLastWriteTimeUtc(dir) >= cutoff) continue;
                    Directory.Delete(dir, recursive: true);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // 还被占着：下次进程启动再试。
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 根目录读不到就跳过，不影响脚本运行。
        }
    }

    internal static void TryDeleteDirectory(string? dir)
    {
        if (string.IsNullOrWhiteSpace(dir)) return;
        try
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 脚本可能还占着文件；留着让下次进程启动的清理扫掉，不把失败盖到动作结果上。
            AppLog.Warn("csharp", $"临时目录没删掉：{dir}（{ex.Message}）");
        }
    }
}

/// <summary>把运行作用域适配成脚本变量表（读含父作用域，写本作用域）。</summary>
internal sealed class ScopeVariableStore : IScriptVariableStore
{
    private readonly VariableScope _scope;

    public ScopeVariableStore(VariableScope scope) => _scope = scope;

    public bool TryGet(string name, out Value value) => _scope.TryGet(name, out value);

    public void Set(string name, Value value) => _scope.Set(name, value);
}

/// <summary>没有 <see cref="StepContext"/> 时（自测 / 纯执行）的服务：状态在内存、不能调子动作。</summary>
internal sealed class MemoryScriptServices : IScriptServices
{
    private readonly object _gate = new();
    private readonly Dictionary<string, Value> _state = new(StringComparer.OrdinalIgnoreCase);

    public MemoryScriptServices(string tempDir) => TempDir = tempDir;

    public string DataRoot => Path.GetTempPath();

    public string? FilesDir => null;

    public string? FilesPath => null;

    public string? EnsureFilesDir() => null;

    public string TempDir { get; }

    public bool TryGetState(string key, out Value value)
    {
        lock (_gate) return _state.TryGetValue((key ?? "").Trim(), out value!);
    }

    public void SetState(string key, Value value)
    {
        lock (_gate) _state[(key ?? "").Trim()] = value;
    }

    public bool RemoveState(string key)
    {
        lock (_gate) return _state.Remove((key ?? "").Trim());
    }

    public void Log(string level, string message)
    {
        // 自测不写用户日志。
    }

    public IReadOnlyDictionary<string, Value> Call(
        string subActionId, IReadOnlyDictionary<string, Value> inputs) =>
        throw ActionErrors.Precondition("当前环境没有动作引擎，不能调用子动作");

    public IReadOnlyDictionary<string, Value> CallSub(
        string reference, IReadOnlyDictionary<string, Value> inputs) =>
        throw ActionErrors.Precondition("当前环境没有动作引擎，不能调用子动作");

    public IReadOnlyDictionary<string, Value> RunUnit(
        string key, IReadOnlyDictionary<string, Value> inputs) =>
        throw ActionErrors.Precondition("当前环境没有动作引擎，不能调用动作单元");
}

/// <summary>进程内脚本的真实宿主能力：引擎 / 状态库 / 日志 / 资源根。</summary>
internal sealed class EngineScriptServices : IScriptServices
{
    private readonly StepContext _context;
    private readonly int _ownerThread;

    public EngineScriptServices(StepContext context, string tempDir)
    {
        _context = context;
        _ownerThread = Environment.CurrentManagedThreadId;
        TempDir = tempDir;
    }

    public string DataRoot => AppPaths.DataRoot;

    public string? FilesDir =>
        _context.ResourceRoot ?? ActionStore.ResourceRootFor(_context.State.Program.Id);

    public string? FilesPath =>
        _context.ResourceRoot ?? ActionStore.FilesDirFor(_context.State.Program.Id);

    /// <summary>
    /// 脚本要写 <c>files/data</c> 时按需建出 <c>files/</c>：动作还没有 <c>files/</c> 也能写进自己的目录，
    /// 不再落到运行结束就清的临时目录（草稿的显式资源根优先，不会动到草稿目录结构）。
    /// </summary>
    public string? EnsureFilesDir() =>
        _context.ResourceRoot ?? ActionStore.EnsureResourceRootFor(_context.State.Program.Id);

    public string TempDir { get; }

    public bool TryGetState(string key, out Value value) => ActionStateStore.TryGet(key, out value);

    public void SetState(string key, Value value) => ActionStateStore.Set(key, value);

    public bool RemoveState(string key) => ActionStateStore.Remove(key);

    public void Log(string level, string message)
    {
        switch ((level ?? "").ToLowerInvariant())
        {
            case "warn":
                AppLog.Warn("Script", message);
                break;
            case "error":
                AppLog.Error("Script", message);
                break;
            default:
                AppLog.Info("Script", message);
                break;
        }

        _context.State.Options.Log?.Invoke(message);
    }

    public IReadOnlyDictionary<string, Value> Call(
        string subActionId, IReadOnlyDictionary<string, Value> inputs)
    {
        EnsureOwnerThread("lt.Actions.CallSub");

        string id = (subActionId ?? "").Trim();
        if (id.Length == 0) throw ActionErrors.Precondition("lt.Actions.CallSub 的子动作 id 不能为空");

        bool local = _context.State.Program.SubActions
            .Any(s => string.Equals((s.Id ?? "").Trim(), id, StringComparison.OrdinalIgnoreCase));
        if (!local)
            throw ActionErrors.Precondition(
                $"lt.Actions.CallSub 只能调用当前动作里的子动作：{id}（全局子动作库不开放给脚本）");

        return _context.Engine.RunSubActionWithInputs(_context.State, id, inputs);
    }

    public IReadOnlyDictionary<string, Value> CallSub(
        string reference, IReadOnlyDictionary<string, Value> inputs)
    {
        EnsureOwnerThread("lt.Actions.CallSub");

        string name = (reference ?? "").Trim();
        if (name.Length == 0) throw ActionErrors.Precondition("lt.Actions.CallSub 的子动作名不能为空");

        return _context.Engine.RunSubActionWithInputs(_context.State, name, inputs);
    }

    public IReadOnlyDictionary<string, Value> RunUnit(
        string key, IReadOnlyDictionary<string, Value> inputs)
    {
        EnsureOwnerThread("lt.Actions.RunStep");
        return _context.Engine.RunUnit(_context, key, inputs);
    }

    private void EnsureOwnerThread(string member)
    {
        if (Environment.CurrentManagedThreadId == _ownerThread) return;

        throw ActionErrors.Precondition(
            $"{member} 只能在脚本主线程调用（脚本里另起的线程 / await 续体在 background 模式下可能换了线程）");
    }
}
