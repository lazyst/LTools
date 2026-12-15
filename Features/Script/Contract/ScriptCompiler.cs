using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using LTools.Core.Actions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Scripting;
using Microsoft.CodeAnalysis.Scripting;
using Microsoft.CodeAnalysis.Text;

namespace LTools.Features.Script;

/// <summary>一条编译诊断（行 / 列都是 1 基）。</summary>
internal sealed record CSharpDiagnostic(
    string Id, string Severity, int Line, int Column, string Message, string? Suggestion = null)
{
    /// <summary>error 才拦运行 / 采纳。</summary>
    public bool Blocking => string.Equals(Severity, "error", StringComparison.OrdinalIgnoreCase);
}

/// <summary>语法检查结果；<see cref="Message"/> 只失败时有内容。</summary>
internal sealed class CSharpCheckResult
{
    public bool Ok { get; init; }

    public string Message { get; init; } = "";

    /// <summary>逐条诊断（带行列号，编辑器「问题」页与 MCP 的 errors[] 共用）。</summary>
    public IReadOnlyList<CSharpDiagnostic> Diagnostics { get; init; } = Array.Empty<CSharpDiagnostic>();
}

/// <summary>一次脚本编译需要的材料（不含运行期上下文）。</summary>
internal sealed class ScriptCompileOptions
{
    public required string Code { get; init; }

    public IReadOnlyList<string> References { get; init; } = Array.Empty<string>();

    public string? BaseDirectory { get; init; }

    /// <summary>代码或运行模式需要 WPF 程序集（PresentationFramework / PresentationCore / WindowsBase）。</summary>
    public bool Wpf { get; init; }

    /// <summary>是否把 <c>Marshal.GetActiveObject</c> 重写到 <see cref="ComInterop"/>；只有 script.csharp 打开。</summary>
    public bool AllowComRewrite { get; init; }
}

/// <summary>
/// Roslyn 脚本编译层：默认引用、<c>#r</c>、显式引用、按需框架程序集、内存脚本缓存。
/// </summary>
/// <remarks>
/// <para>
/// 默认引用只放「几乎每个脚本都会碰到」的框架程序集；Http / Xml / WPF 按代码里出现的命名空间
/// 或运行模式按需加，避免把整个 TPA 塞进编译拖慢首次运行。
/// </para>
/// <para>
/// <c>#r</c> 与显式引用列表都在这里解析：DLL 路径相对动作资源根，框架程序集简单名查运行时目录；
/// 路径不存在报「引用不存在」（中文说明两种写法）。解析完的 <c>#r</c> 指令会从源码里抹掉，
/// 避免 Roslyn 再按当前目录找一次、把 <c>#r "System.Diagnostics.Process"</c> 判成找不到。
/// </para>
/// <para>
/// 编译缓存按「代码 + 资源根 + 引用 DLL 的路径 / 修改时间 / 长度」区分；带 <c>#load</c> 的脚本
/// 不缓存（被加载文件的内容不在键里）。
/// </para>
/// </remarks>
internal static class ScriptCompiler
{
    /// <summary>
    /// 编译好的脚本缓存条数上限。一份 <see cref="Script{object}"/> 带着自己的 Compilation（Roslyn 的
    /// 符号表 + 引用元数据），一段大脚本约百 MB；普通权限宿主复用后常驻进程必须设上限。
    /// </summary>
    internal const int MaxCachedScripts = 2;

    /// <summary>缓存源码总字节预算；超出时按 LRU 淘汰，单段超过预算的脚本不缓存。</summary>
    internal const int MaxCachedSourceBytes = 128 * 1024;

    private static readonly string[] Imports =
    {
        "System", "System.Collections", "System.Collections.Generic", "System.Collections.Concurrent",
        "System.Linq", "System.IO", "System.Reflection", "System.Net", "System.Text",
        "System.Text.RegularExpressions", "System.Text.Json", "System.Threading", "System.Threading.Tasks",
        // 进程 / 计时器：`new Process()` / `Stopwatch` 不写 using 也能编译（引用按代码内容补）。
        "System.Diagnostics",
        "LTools.Core.Actions",
        // 脚本动作的 [ActionParameter] / [ActionMenu]：写属性不用再带命名空间。
        "LTools.Scripting",
    };

    /// <summary>代码里出现这些关键字 / 类型名时补的框架程序集（表驱动，新增规则只加一行）。</summary>
    internal static readonly (string Needle, string[] Assemblies)[] ReferenceRules =
    {
        ("System.Net.Http", new[] { "System.Net.Http" }),
        ("HttpClient", new[] { "System.Net.Http" }),
        ("HttpListener", new[] { "System.Net.HttpListener" }),
        ("System.Xml", new[] { "System.Xml.ReaderWriter", "System.Xml.Linq" }),
        ("System.Windows.Forms", new[] { "System.Windows.Forms" }),
        ("System.Drawing", new[] { "System.Drawing.Common", "System.Drawing.Primitives" }),
        ("new Bitmap", new[] { "System.Drawing.Common", "System.Drawing.Primitives" }),
        ("System.Data", new[] { "System.Data.Common" }),
        ("System.Net.Sockets", new[] { "System.Net.Sockets" }),
        ("TcpClient", new[] { "System.Net.Sockets" }),
        ("UdpClient", new[] { "System.Net.Sockets" }),
        // 进程枚举 / 启动 / 结束：`using System.Diagnostics;` 与 `new Process()` 都要能直接编译，
        // 否则用户只能 `Assembly.Load("System.Diagnostics.Process").GetType(...)` 反射着用。
        ("System.Diagnostics", new[] { "System.Diagnostics.Process" }),
        ("Process.GetProcesses", new[] { "System.Diagnostics.Process" }),
        ("Process.GetCurrentProcess", new[] { "System.Diagnostics.Process" }),
        ("ProcessStartInfo", new[] { "System.Diagnostics.Process" }),
        ("new Process", new[] { "System.Diagnostics.Process" }),
    };

    /// <summary>默认 using（顺序固定；自测按集合比较）。</summary>
    internal static IReadOnlyList<string> DefaultImports => Imports;

    private const int MaxCachedReferences = 64;

    private static readonly Regex ReferenceDirective = new(
        @"^\s*#r\s+""(?<path>[^""]+)""", RegexOptions.Multiline | RegexOptions.Compiled);

    /// <summary><c>#load</c> 进来的文件内容不在缓存键里，这种脚本一律不缓存。</summary>
    private static readonly Regex LoadDirective = new(
        @"^\s*#load\s+""", RegexOptions.Multiline | RegexOptions.Compiled);

    private static readonly object CacheGate = new();
    private static readonly Dictionary<string, Script<object?>> ScriptCache = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, int> CacheBytes = new(StringComparer.Ordinal);
    private static readonly List<string> CacheOrder = new();
    private static int _cachedBytes;

    private static readonly Lazy<IReadOnlyDictionary<string, string>> Tpa =
        new(ReadTrustedPlatformAssemblies, LazyThreadSafetyMode.ExecutionAndPublication);

    private static int _compileCount;

    /// <summary>实际编译过多少次（缓存命中不增加）；自测用。</summary>
    internal static int CompileCount => Volatile.Read(ref _compileCount);

    /// <summary>
    /// 检查结果缓存：草稿检查会把同一段源码查两遍（validator 一遍、脚本语法一遍），
    /// 第二次直接命中，别让 Roslyn 再编一次。
    /// </summary>
    private const int MaxCachedChecks = 64;

    private static readonly Dictionary<string, CSharpCheckResult> CheckCache = new(StringComparer.Ordinal);
    private static readonly Queue<string> CheckOrder = new();

    /// <summary>
    /// 编译完一批脚本后回收一次。
    /// </summary>
    /// <remarks>
    /// Roslyn 的语法树 / 绑定结果 / 诊断大多直接进 gen2，空闲时没有新分配就不会触发回收：
    /// 一段脚本几十 MB，十几段就是 GB 级，任务管理器会一直显示峰值（实测检查一个 13 段脚本的草稿到 1.9 GB，
    /// 强制一次 GC 立刻回到 300 MB）。后台回收顶不住连续编译，这里只在堆明显长起来时才阻塞回收一次，
    /// 把峰值压在阈值附近，又不至于每段脚本都停一下。
    /// </remarks>
    internal static void TrimAfterCompile()
    {
        // 连续编译时堆里多数是「编译产物 + 引用元数据的映射」，属于可回收 / 可终结的对象，
        // 只有完整回收 + 跑终结器才放得掉；后台回收和 GetTotalMemory 都看不见这部分。
        GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: false);
        GC.WaitForPendingFinalizers();
        // 终结器只把对象放进待回收队列：再收一次才真的释放（映射 / 句柄都在终结器里放）。
        GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: false);
    }

    /// <summary>
    /// 一次性重活（检查 / 运行）的收尾：回收编译垃圾，再把工作集页交还系统。
    /// 这类操作本来就不是热路径，慢一两百毫秒换任务管理器里立刻回落，值。
    /// </summary>
    internal static void TrimAfterWork()
    {
        TrimAfterCompile();
        try { EmptyWorkingSet(new IntPtr(-1)); }
        catch (DllNotFoundException) { /* 没有 psapi 的系统：跳过，不影响功能 */ }
        catch (EntryPointNotFoundException) { /* 同上 */ }
    }

    /// <summary>把工作集页交还系统：页面进 standby，再用时软缺页取回。</summary>
    [DllImport("psapi.dll")]
    private static extern bool EmptyWorkingSet(IntPtr process);

    internal static void ResetCacheForTests()
    {
        lock (CacheGate)
        {
            ScriptCache.Clear();
            CacheBytes.Clear();
            CacheOrder.Clear();
            _cachedBytes = 0;
            CheckCache.Clear();
            CheckOrder.Clear();
        }

        Interlocked.Exchange(ref _compileCount, 0);
    }


    /// <summary>只编译、不执行脚本（参数对话框的「检查语法」）。结果按键缓存，重复检查不再编译。</summary>
    public static CSharpCheckResult Check(ScriptCompileOptions request)
    {
        string baseDir = BaseDirectoryOf(request.BaseDirectory);
        List<string> paths;
        try
        {
            paths = ResolvePaths(request, baseDir);
        }
        catch (Exception ex)
        {
            return new CSharpCheckResult { Ok = false, Message = ex.Message };
        }

        // 带 #load 的源码内容不在键里（改了文件也还是同一个键），这种不缓存。
        bool cacheable = !LoadDirective.IsMatch(request.Code ?? "");
        string key = cacheable ? CacheKey(request, baseDir, paths) : "";

        if (cacheable)
        {
            lock (CacheGate)
                if (CheckCache.TryGetValue(key, out CSharpCheckResult? hit)) return hit;
        }

        CSharpCheckResult result = CheckCore(request, baseDir, paths);

        if (cacheable)
        {
            lock (CacheGate)
            {
                if (!CheckCache.ContainsKey(key))
                {
                    CheckCache[key] = result;
                    CheckOrder.Enqueue(key);
                    while (CheckOrder.Count > MaxCachedChecks)
                        CheckCache.Remove(CheckOrder.Dequeue());
                }
            }
        }

        TrimAfterCompile();
        return result;
    }

    private static CSharpCheckResult CheckCore(
        ScriptCompileOptions request, string baseDir, IReadOnlyList<string> paths)
    {
        try
        {
            Interlocked.Increment(ref _compileCount);
            Diagnostic[] all = Create(request, baseDir, paths).Compile()
                .Where(d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning)
                .Take(50)
                .ToArray();
            Diagnostic[] errors = all.Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
            return new CSharpCheckResult
            {
                Ok = errors.Length == 0,
                Message = errors.Length == 0 ? "语法没问题" : Describe(errors),
                Diagnostics = all.Select(ToDiagnostic).ToArray(),
            };
        }
        catch (Exception ex)
        {
            return new CSharpCheckResult
            {
                Ok = false,
                Message = ex.Message,
                Diagnostics = new[]
                {
                    new CSharpDiagnostic("LT0000", "error", 1, 1, ex.Message),
                },
            };
        }
    }

    private static CSharpDiagnostic ToDiagnostic(Diagnostic diagnostic)
    {
        FileLinePositionSpan span = diagnostic.Location.GetLineSpan();
        return new CSharpDiagnostic(
            diagnostic.Id,
            diagnostic.Severity == DiagnosticSeverity.Error ? "error" : "warning",
            span.StartLinePosition.Line + 1,
            span.StartLinePosition.Character + 1,
            diagnostic.GetMessage(CultureInfo.InvariantCulture));
    }

    /// <summary>按代码内容 / 运行模式决定要不要补 Http / Xml / WPF 引用。</summary>
    public static ScriptCompileOptions ForCode(
        string code, IReadOnlyList<string>? references, string? baseDirectory, bool uiThread,
        bool allowComRewrite = true)
    {
        string source = code ?? "";
        bool wpf = uiThread
                   || source.Contains("System.Windows", StringComparison.Ordinal)
                   || source.Contains("PresentationFramework", StringComparison.Ordinal);
        bool http = source.Contains("System.Net.Http", StringComparison.Ordinal)
                    || source.Contains("HttpClient", StringComparison.Ordinal);
        bool xml = source.Contains("System.Xml", StringComparison.Ordinal);
        // 本机页面（简单 web 应用）：脚本里 `new HttpListener()` 时补上类型所在程序集，
        // 否则用户得手写 #r 指到运行时目录（见 docs/script.md 的例子）。
        bool listener = source.Contains("HttpListener", StringComparison.Ordinal);

        var extra = new List<string>();
        foreach (var rule in ReferenceRules)
            if (source.Contains(rule.Needle, StringComparison.Ordinal))
                extra.AddRange(rule.Assemblies);

        var all = new List<string>();
        if (references != null) all.AddRange(references);
        all.AddRange(DefaultReferencePaths(wpf, http, xml, listener, extra));

        return new ScriptCompileOptions
        {
            Code = allowComRewrite ? ComSourceRewriter.Rewrite(source) : source,
            References = all,
            BaseDirectory = baseDirectory,
            Wpf = wpf,
            AllowComRewrite = allowComRewrite,
        };
    }

    /// <summary>把步骤上的「引用」多行文本拆成路径列表；空行与 # 开头的注释忽略。</summary>
    public static List<string> ParseReferences(string? text)
    {
        var list = new List<string>();
        foreach (string raw in (text ?? "").Split('\n'))
        {
            string line = raw.Trim().Trim('"');
            if (line.Length == 0 || line.StartsWith("#", StringComparison.Ordinal)) continue;
            list.Add(line);
        }

        return list;
    }

    /// <summary>取（或编译并缓存）脚本；返回的 Script 可重复执行。</summary>
    public static Script<object?> GetOrCreate(ScriptCompileOptions request, out bool cacheHit)
    {
        string baseDir = BaseDirectoryOf(request.BaseDirectory);
        List<string> paths = ResolvePaths(request, baseDir);

        // #load 的文件内容不在键里（改了文件也还是同一个键），所以带 #load 的脚本不缓存。
        bool cacheable = !LoadDirective.IsMatch(request.Code ?? "");
        string key = cacheable ? CacheKey(request, baseDir, paths) : "";

        if (cacheable)
        {
            lock (CacheGate)
            {
                if (ScriptCache.TryGetValue(key, out Script<object?>? cached))
                {
                    TouchLocked(key);
                    cacheHit = true;
                    return cached;
                }
            }
        }

        cacheHit = false;
        Interlocked.Increment(ref _compileCount);
        Script<object?> script = Create(request, baseDir, paths);
        if (!cacheable)
        {
            TrimAfterCompile();
            return script;
        }

        int bytes = Encoding.UTF8.GetByteCount(request.Code ?? "");
        lock (CacheGate)
        {
            if (ScriptCache.TryGetValue(key, out Script<object?>? raced))
            {
                TouchLocked(key);
                TrimAfterCompile();
                return raced;
            }

            if (bytes <= MaxCachedSourceBytes)
            {
                while (CacheOrder.Count > 0
                       && (CacheOrder.Count >= MaxCachedScripts
                           || _cachedBytes + bytes > MaxCachedSourceBytes))
                {
                    string oldest = CacheOrder[0];
                    CacheOrder.RemoveAt(0);
                    if (ScriptCache.Remove(oldest) && CacheBytes.Remove(oldest, out int oldBytes))
                        _cachedBytes -= oldBytes;
                }

                ScriptCache[key] = script;
                CacheBytes[key] = bytes;
                CacheOrder.Add(key);
                _cachedBytes += bytes;
            }
        }

        TrimAfterCompile();
        return script;
    }

    /// <summary>
    /// 重置脚本源码声明的类型里的静态字段（含字段式静态事件订阅与编译器生成的缓存闭包）。
    /// 同一宿主复用编译缓存时，动态程序集不会卸载，静态状态必须每轮清零。
    /// 返回 false 表示有异常，调用方应丢弃宿主。
    /// </summary>
    internal static bool ResetScriptStatics(Script<object?> script)
    {
        try
        {
            Compilation compilation = script.GetCompilation();
            string? assemblyName = compilation.AssemblyName;
            if (string.IsNullOrEmpty(assemblyName)) return true;

            Assembly? runtime = null;
            foreach (Assembly candidate in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (string.Equals(candidate.GetName().Name, assemblyName, StringComparison.Ordinal))
                {
                    runtime = candidate;
                    break;
                }
            }

            if (runtime == null) return true;

            foreach (INamedTypeSymbol symbol in SourceTypes(compilation))
            {
                Type? type = Resolve(runtime, symbol);
                if (type == null) continue;

                foreach (FieldInfo field in type.GetFields(
                             BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic
                             | BindingFlags.DeclaredOnly))
                {
                    if (field.IsLiteral) continue;
                    if (field.IsInitOnly)
                    {
                        // static readonly 引用字段无法用反射改写；用户类型里带可变引用时丢弃宿主。
                        if (!type.Name.StartsWith("<", StringComparison.Ordinal)
                            && field.FieldType != typeof(string)
                            && !field.FieldType.IsValueType)
                            return false;
                        continue;
                    }

                    object? initial = field.FieldType.IsValueType
                        ? Activator.CreateInstance(field.FieldType)
                        : null;
                    field.SetValue(null, initial);
                }
            }

            return true;
        }
        catch
        {
            return false;
        }
    }

    private static IEnumerable<INamedTypeSymbol> SourceTypes(Compilation compilation)
    {
        var stack = new Stack<INamespaceOrTypeSymbol>();
        stack.Push(compilation.Assembly.GlobalNamespace);
        while (stack.Count > 0)
        {
            INamespaceOrTypeSymbol current = stack.Pop();
            foreach (INamedTypeSymbol type in current.GetTypeMembers())
            {
                yield return type;
                foreach (INamedTypeSymbol nested in NestedTypes(type)) yield return nested;
            }

            if (current is INamespaceSymbol ns)
                foreach (INamespaceSymbol child in ns.GetNamespaceMembers())
                    stack.Push(child);
        }
    }

    private static IEnumerable<INamedTypeSymbol> NestedTypes(INamedTypeSymbol type)
    {
        foreach (INamedTypeSymbol nested in type.GetTypeMembers())
        {
            yield return nested;
            foreach (INamedTypeSymbol deeper in NestedTypes(nested)) yield return deeper;
        }
    }

    private static Type? Resolve(Assembly assembly, INamedTypeSymbol symbol)
    {
        var parts = new Stack<string>();
        for (INamedTypeSymbol? current = symbol; current != null; current = current.ContainingType)
            parts.Push(current.MetadataName);

        var namespaceParts = new Stack<string>();
        for (INamespaceSymbol? ns = symbol.ContainingNamespace; ns is { IsGlobalNamespace: false };
             ns = ns.ContainingNamespace)
            namespaceParts.Push(ns.MetadataName);

        string fullName = namespaceParts.Count == 0
            ? parts.Pop()
            : string.Join(".", namespaceParts) + "." + parts.Pop();

        Type? type = assembly.GetType(fullName, throwOnError: false);
        while (type != null && parts.Count > 0)
            type = type.GetNestedType(parts.Pop(), BindingFlags.Public | BindingFlags.NonPublic);
        return type;
    }

    private static Script<object?> Create(ScriptCompileOptions request)
    {
        string baseDir = BaseDirectoryOf(request.BaseDirectory);
        return Create(request, baseDir, ResolvePaths(request, baseDir));
    }

    private static Script<object?> Create(
        ScriptCompileOptions request, string baseDir, IReadOnlyList<string> paths)
    {
        MetadataReference[] references = paths
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(CreateReference)
            .ToArray();

        ScriptOptions options = ScriptOptions.Default
            .WithReferences(references)
            .WithImports(Imports)
            .WithFilePath(Path.Combine(baseDir, "script.csx"))
            .WithMetadataResolver(ScriptMetadataResolver.Default.WithBaseDirectory(baseDir))
            .WithSourceResolver(ScriptSourceResolver.Default.WithBaseDirectory(baseDir));

        // #r 已经在 ResolvePaths 里变成 WithReferences：字面量指令再交给 Roslyn 解析一次，
        // `#r "System.Diagnostics.Process"` 这种框架程序集简单名会按「当前目录下找 dll」失败。
        // 非换行字符换成空格（换行原样保留），行号不变，编译错误仍指用户写的那一行。
        string code = ReferenceDirective.Replace(request.Code ?? "",
            match => new string(match.Value.Select(ch => ch is '\r' or '\n' ? ch : ' ').ToArray()));
        return CSharpScript.Create<object?>(code, options, typeof(CSharpGlobals));
    }

    private static string BaseDirectoryOf(string? baseDirectory)
    {
        if (string.IsNullOrWhiteSpace(baseDirectory)) return AppContext.BaseDirectory;
        try
        {
            return Path.GetFullPath(baseDirectory);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
        {
            return AppContext.BaseDirectory;
        }
    }

    private static List<string> ResolvePaths(ScriptCompileOptions request, string baseDir)
    {
        var paths = new List<string>();
        if (request.References != null) paths.AddRange(request.References);

        foreach (Match match in ReferenceDirective.Matches(request.Code ?? ""))
        {
            string raw = match.Groups["path"].Value.Trim();
            if (raw.StartsWith("nuget:", StringComparison.OrdinalIgnoreCase))
            {
                throw ActionErrors.Precondition(
                    "进程内脚本不支持 NuGet（#r \"nuget:...\"）；把 DLL 放进动作 files/ 后引用，"
                    + "或改用「C# 文件应用」（script.dotnet）");
            }

            paths.Add(raw);
        }

        // 每个引用按资源根解析；找不到再按「框架程序集简单名」查一次运行时目录
        // （#r "System.Diagnostics.Process" 这种写法，用户不用知道 dll 在哪）。
        var resolved = new List<string>();
        foreach (string raw in paths)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            resolved.Add(ResolveReference(raw.Trim().Trim('"'), baseDir));
        }

        return resolved;
    }

    /// <summary>一条引用：绝对/相对路径，或框架程序集的简单名（查运行时目录）。</summary>
    private static string ResolveReference(string raw, string baseDir)
    {
        string path = Environment.ExpandEnvironmentVariables(raw);
        if (!Path.IsPathRooted(path)) path = Path.Combine(baseDir, path);
        path = Path.GetFullPath(path);
        if (File.Exists(path)) return path;

        // 不是路径（没有目录分隔符）就当作程序集名：System.Diagnostics.Process / xxx.dll。
        if (raw.IndexOfAny(new[] { '\\', '/', ':' }) < 0)
        {
            // 先按完整名字找：System.Diagnostics.Process 会被 GetFileNameWithoutExtension
            // 当成「System.Diagnostics + .Process」；只有 xxx.dll 才需要去扩展名再找一次。
            string? fromTpa = FindInTpa(raw) ?? FindInTpa(Path.GetFileNameWithoutExtension(raw));
            if (fromTpa != null) return fromTpa;
        }

        throw ActionErrors.Precondition(
            $"引用不存在：{path}（要么给出 dll 的路径，要么写框架程序集名，如 System.Diagnostics.Process）");
    }

    private static MetadataReference CreateReference(string path)
    {
        // Roslyn 的 CreateFromFile 会当场读文件；按「路径 + mtime + 长度」缓存，DLL 被替换后
        // 下一次编译拿到新的 MetadataReference，而不是旧内容。
        string key = path;
        try
        {
            var info = new FileInfo(path);
            if (info.Exists)
                key = $"{path}|{info.Length}|{info.LastWriteTimeUtc.Ticks}";
        }
        catch
        {
            // 读不到文件信息：只用路径作键，编译阶段会报真正的错。
        }

        lock (ReferenceGate)
        {
            if (MetadataReferences.TryGetValue(key, out MetadataReference? cached)) return cached;
        }

        MetadataReference reference = MetadataReference.CreateFromFile(path);

        lock (ReferenceGate)
        {
            if (MetadataReferences.TryGetValue(key, out MetadataReference? raced)) return raced;

            MetadataReferences[key] = reference;
            ReferenceOrder.Enqueue(key);
            // DLL 每重建一次就多一个键：只留最近用到的几十个，别让长时间运行无限长。
            while (ReferenceOrder.Count > MaxCachedReferences)
                MetadataReferences.Remove(ReferenceOrder.Dequeue());
        }

        return reference;
    }

    private static readonly object ReferenceGate = new();
    private static readonly Dictionary<string, MetadataReference> MetadataReferences =
        new(StringComparer.OrdinalIgnoreCase);
    private static readonly Queue<string> ReferenceOrder = new();

    private static List<string> DefaultReferencePaths(bool wpf, bool http, bool xml, bool listener,
        IReadOnlyList<string>? extra = null)
    {
        var paths = new List<string>
        {
            typeof(object).Assembly.Location,
            typeof(Enumerable).Assembly.Location,
            typeof(Regex).Assembly.Location,
            typeof(System.Text.Json.JsonDocument).Assembly.Location,
            typeof(CSharpHost).Assembly.Location,
        };

        AddIfPresent(paths, "System.Security.Principal.Windows");
        AddIfPresent(paths, "System.Net.Primitives");
        // Quicker 风格的 Office 脚本常用 dynamic excel = Marshal.GetActiveObject(...)；
        // dynamic 除 Microsoft.CSharp 外还要 System.Runtime 的 DynamicAttribute 和表达式树。
        AddIfPresent(paths, "Microsoft.CSharp");
        AddIfPresent(paths, "System.Linq.Expressions");
        AddIfPresent(paths, "System.Runtime");

        if (http) AddIfPresent(paths, "System.Net.Http");
        if (listener) AddIfPresent(paths, "System.Net.HttpListener");
        if (xml)
        {
            AddIfPresent(paths, "System.Xml.ReaderWriter");
            AddIfPresent(paths, "System.Xml.Linq");
        }

        if (extra != null)
            foreach (string name in extra)
                AddIfPresent(paths, name);

        if (wpf)
        {
            foreach (string name in new[]
                     {
                         "PresentationFramework", "PresentationCore", "WindowsBase", "System.Xaml",
                     })
            {
                string? path = FindInTpa(name);
                if (path == null)
                    throw ActionErrors.Precondition(
                        $"找不到 WPF 程序集 {name}：这台机器的 .NET 桌面运行时可能不完整");
                paths.Add(path);
            }
        }

        return paths.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static void AddIfPresent(List<string> paths, string simpleName)
    {
        string? path = FindInTpa(simpleName);
        if (path != null) paths.Add(path);
    }

    private static string? FindInTpa(string simpleName) =>
        Tpa.Value.TryGetValue(simpleName, out string? path) ? path : null;

    /// <summary>运行时目录里的程序集路径（按简单名）；没有就返回 null。检查器补引用用。</summary>
    internal static string? FindAssemblyPath(string simpleName) => FindInTpa(simpleName);

    private static IReadOnlyDictionary<string, string> ReadTrustedPlatformAssemblies()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") is not string raw) return map;

        foreach (string path in raw.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            string name = Path.GetFileNameWithoutExtension(path);
            if (name.Length > 0) map[name] = path;
        }

        return map;
    }

    private static string CacheKey(
        ScriptCompileOptions request, string baseDir, IReadOnlyList<string> paths)
    {
        var builder = new StringBuilder();
        builder.Append(request.Code).Append('\u0001').Append(request.Wpf ? '1' : '0');
        builder.Append('\u0001').Append(request.AllowComRewrite ? '1' : '0')
            .Append(':').Append(ComSourceRewriter.Version);
        // 资源根必须进键：不同动作的 files/ 里可能有同名 DLL / #load 文件，键相同就会拿错脚本。
        builder.Append('\u0001').Append(baseDir);
        builder.Append('\u0001').Append(typeof(CSharpHost).Assembly.GetName().Version);
        builder.Append('\u0001').Append(typeof(object).Assembly.GetName().Version);
        foreach (string path in paths
                     .Where(p => !string.IsNullOrWhiteSpace(p))
                     .Distinct(StringComparer.OrdinalIgnoreCase)
                     .OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
        {
            builder.Append('\u0001').Append(path);
            try
            {
                var info = new FileInfo(path);
                if (info.Exists)
                    builder.Append('|').Append(info.Length).Append('|').Append(info.LastWriteTimeUtc.Ticks);
            }
            catch
            {
                // 路径不可读：只把路径放进键里，编译阶段会报真正的错。
            }
        }

        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(builder.ToString()));
        return Convert.ToHexString(hash);
    }

    private static void TouchLocked(string key)
    {
        CacheOrder.Remove(key);
        CacheOrder.Add(key);
    }

    /// <summary>编译错误文案：Roslyn 直接给脚本行号，不需要 AhkRunner 的 UserLineOffset 换算。</summary>
    internal static string Describe(IEnumerable<Diagnostic> errors)
    {
        var lines = new List<string>();
        foreach (Diagnostic diagnostic in errors
                     .Where(d => d.Severity == DiagnosticSeverity.Error)
                     .Take(5))
        {
            int line = diagnostic.Location.GetLineSpan().StartLinePosition.Line + 1;
            lines.Add($"第 {line} 行：{diagnostic.GetMessage(CultureInfo.InvariantCulture)}");
        }

        return lines.Count == 0 ? "编译失败" : string.Join("；", lines);
    }
}
