using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using LTools.Core;
using LTools.Core.Actions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Emit;

namespace LTools.Features.Script;

/// <summary>一次程序集生成的结果；只给路径，不把活的 Assembly 放进 Value。</summary>
internal sealed class AssemblyBuildResult
{
    public required string Path { get; init; }

    public required string Name { get; init; }

    public required IReadOnlyList<string> Types { get; init; }

    public bool Cached { get; init; }
}

/// <summary>
/// 把 C# 类库编译成 DLL，写进动作 <c>files/</c>（没有 <c>files/</c> 时落到 <c>cache/assemblies/</c>）。
/// </summary>
/// <remarks>
/// <para>
/// 只在主进程编译，不经过 <c>LTools.ScriptHost</c>：生成物引用的是 <c>LTools.dll</c>，
/// 走宿主会变成 <c>LTools.ScriptHost.dll</c>，类型身份对不上。
/// </para>
/// <para>
/// 同名输出按「代码 + 引用 + 编译器版本」的 sidecar 命中缓存；重复生成原子覆盖同一个 DLL，
/// 不按代码 hash 无限堆文件。编译失败不写半成品，旧 DLL 保持原样。
/// </para>
/// </remarks>
internal static class AssemblyCompiler
{
    private const int FormatVersion = 1;
    private const int MaxTypes = 200;
    private const int LockTimeoutMs = 15_000;
    private const string TempPrefix = ".ltools-tmp-";

    private static readonly Regex ReferenceDirective = new(
        @"^\s*#r\s+""(?<path>[^""]+)""", RegexOptions.Multiline | RegexOptions.Compiled);

    private static readonly Regex SafeName = new(
        @"^[A-Za-z_][A-Za-z0-9_.-]{0,99}$", RegexOptions.Compiled);

    private static readonly ConcurrentDictionary<string, object> ProcessLocks =
        new(StringComparer.OrdinalIgnoreCase);

    private static readonly object ReferenceGate = new();
    private static readonly Dictionary<string, MetadataReference> References =
        new(StringComparer.OrdinalIgnoreCase);
    private static readonly Queue<string> ReferenceOrder = new();

    /// <summary>「检查语法」：编译不落盘，契约与运行完全一致。</summary>
    public static CSharpCheckResult Check(
        string code, IReadOnlyList<string>? references, string? baseDirectory)
    {
        try
        {
            string baseDir = BaseDirectoryOf(baseDirectory);
            (string source, List<string> paths) = PrepareSource(code, references, baseDir);
            CSharpCompilation compilation = CreateCompilation(source, paths, "LTools.AssemblyCheck");
            Diagnostic[] errors = compilation.GetDiagnostics()
                .Where(d => d.Severity == DiagnosticSeverity.Error)
                .ToArray();
            return new CSharpCheckResult
            {
                Ok = errors.Length == 0,
                Message = errors.Length == 0 ? "语法没问题" : ScriptCompiler.Describe(errors),
            };
        }
        catch (Exception ex) when (ex is ActionException or IOException or UnauthorizedAccessException
                                       or ArgumentException or NotSupportedException)
        {
            return new CSharpCheckResult { Ok = false, Message = ex.Message };
        }
    }

    /// <summary>编译并原子写入 DLL；命中 sidecar 时不重复 emit。</summary>
    public static AssemblyBuildResult Build(
        string code, IReadOnlyList<string> references, string? baseDirectory,
        string? assemblyName, string? outputPath, string? actionId, string stepPath,
        string? filesRoot, int timeoutMs, CancellationToken token)
    {
        string baseDir = BaseDirectoryOf(baseDirectory);
        (string source, List<string> paths) = PrepareSource(code, references, baseDir);
        string name = ResolveName(assemblyName, actionId, stepPath);
        string directory = ResolveOutputDirectory(outputPath, filesRoot);
        string target = Path.Combine(directory, name + ".dll");
        string stampPath = target + ".json";
        string key = ComputeKey(code, paths, name, target);

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token);
        if (timeoutMs > 0) linked.CancelAfter(timeoutMs);

        try
        {
            Directory.CreateDirectory(directory);
            SweepStaleTemps(directory);
            string lockPath = LockPathFor(target);
            using FileStream fileLock = AcquireLock(lockPath, token);

            lock (ProcessLocks.GetOrAdd(target, _ => new object()))
            {
                if (TryReadStamp(stampPath, key, out IReadOnlyList<string> cachedTypes)
                    && File.Exists(target))
                {
                    return new AssemblyBuildResult
                    {
                        Path = target,
                        Name = name,
                        Types = cachedTypes,
                        Cached = true,
                    };
                }

                CSharpCompilation compilation = CreateCompilation(source, paths, name);
                using var peStream = new MemoryStream();
                EmitResult emit = compilation.Emit(peStream, cancellationToken: linked.Token);
                if (!emit.Success)
                {
                    throw new ActionException(
                        ScriptCompiler.Describe(emit.Diagnostics.Where(
                            d => d.Severity == DiagnosticSeverity.Error)));
                }

                IReadOnlyList<string> types = CollectTypes(compilation);
                WriteAtomic(target, peStream.ToArray());
                WriteAtomic(stampPath, Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new Stamp
                {
                    format = FormatVersion,
                    key = key,
                    name = name,
                    types = types.ToList(),
                })));

                return new AssemblyBuildResult
                {
                    Path = target,
                    Name = name,
                    Types = types,
                    Cached = false,
                };
            }
        }
        catch (OperationCanceledException)
        {
            if (token.IsCancellationRequested)
                throw new ActionAbortedException("已停止", userCancelled: true);

            throw ActionErrors.Timeout($"程序集编译超时（{timeoutMs} 毫秒）");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                                       or ArgumentException or NotSupportedException)
        {
            throw ActionErrors.Precondition($"生成程序集失败：{target}（{ex.Message}）", ex);
        }
    }

    /// <summary>默认名：<c>LTools.Generated.&lt;动作Id&gt;.&lt;步骤路径 hash&gt;</c>。</summary>
    internal static string DefaultName(string? actionId, string? stepPath)
    {
        string id = Regex.Replace((actionId ?? "").Trim(), "[^A-Za-z0-9_-]", "_").Trim('_');
        if (id.Length == 0) id = "action";
        if (id.Length > 40) id = id[..40];

        string hash = Convert.ToHexString(SHA256.HashData(
            Encoding.UTF8.GetBytes(stepPath ?? "")))[..8].ToLowerInvariant();
        return $"LTools.Generated.{id}.{hash}";
    }

    private static string ResolveName(string? assemblyName, string? actionId, string? stepPath)
    {
        string name = (assemblyName ?? "").Trim();
        if (name.Length == 0) return DefaultName(actionId, stepPath);

        if (!SafeName.IsMatch(name)
            || name.EndsWith(".", StringComparison.Ordinal)
            || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            throw ActionErrors.Precondition(
                $"assemblyName 只能由字母 / 数字 / _ / . / - 组成，且以字母或 _ 开头：「{name}」");
        }

        return name;
    }

    private static string ResolveOutputDirectory(string? outputPath, string? filesRoot)
    {
        string files = string.IsNullOrWhiteSpace(filesRoot)
            ? ""
            : Path.GetFullPath(filesRoot);
        // files 为空 = 完全没有动作归属（临时程序 / 自测）：生成物落运行期目录，别写进用户的 resources/。
        string runtime = Path.Combine(AppPaths.CacheDir, "assemblies");
        string raw = (outputPath ?? "").Trim();

        if (raw.Length == 0)
        {
            return files.Length > 0
                ? Path.Combine(files, "generated", "assemblies")
                : runtime;
        }

        if (raw.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
        {
            throw ActionErrors.Precondition(
                "outputPath 只填目录；文件名由 assemblyName（或默认命名）决定");
        }

        if (Path.IsPathRooted(raw))
        {
            string full = Path.GetFullPath(raw);
            if ((files.Length > 0 && Under(full, files)) || Under(full, runtime))
                return full;

            throw ActionErrors.Precondition(
                $"outputPath 只能是动作 files/ 下的目录：「{raw}」");
        }

        string normalized = raw.Replace('\\', '/').TrimStart('/');
        string root;
        string rest;
        if (normalized.StartsWith("files/", StringComparison.OrdinalIgnoreCase))
        {
            if (files.Length == 0)
                throw ActionErrors.Precondition("动作没有 files/ 目录；先用其他步骤生成一个文件，或让 outputPath 留空");

            root = files;
            rest = normalized[6..];
        }
        else if (normalized.StartsWith("resources/", StringComparison.OrdinalIgnoreCase))
        {
            throw ActionErrors.Precondition(
                "resources/ 是用户自己的目录，LTools 不往里写；outputPath 用 files/… 或留空");
        }
        else
        {
            root = files.Length > 0 ? files : runtime;
            rest = normalized;
        }

        string directory = Path.GetFullPath(Path.Combine(
            root, rest.Replace('/', Path.DirectorySeparatorChar)));
        if (!Under(directory, root))
        {
            throw ActionErrors.Precondition(
                $"outputPath 越出动作资源目录：「{raw}」");
        }

        return directory;
    }

    private static bool Under(string path, string root)
    {
        string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        string prefix = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        return full.Equals(prefix, StringComparison.OrdinalIgnoreCase)
               || full.StartsWith(prefix + Path.DirectorySeparatorChar,
                   StringComparison.OrdinalIgnoreCase);
    }

    private static (string Source, List<string> Paths) PrepareSource(
        string? code, IReadOnlyList<string>? references, string baseDir)
    {
        string source = code ?? "";
        foreach (string raw in source.Split('\n'))
        {
            string line = raw.TrimStart();
            if (line.StartsWith("#:", StringComparison.Ordinal))
            {
                throw ActionErrors.Precondition(
                    "script.assembly 不支持 #:package / #:property / #:sdk；需要 NuGet 请用「C# 文件应用」（script.dotnet）");
            }

            if (line.StartsWith("#load", StringComparison.Ordinal))
            {
                throw ActionErrors.Precondition(
                    "script.assembly 不支持 #load；多文件请合入同一个类库源码");
            }
        }

        var paths = new List<string>();
        foreach (string raw in references ?? Array.Empty<string>())
        {
            string path = ResolveReference(raw, baseDir);
            if (path.Length > 0) paths.Add(path);
        }

        foreach (Match match in ReferenceDirective.Matches(source))
        {
            string path = ResolveReference(match.Groups["path"].Value, baseDir);
            if (path.Length > 0) paths.Add(path);
        }

        // 指令不能留在普通编译单元里：用等长空格替换，保留行号与列号。
        string stripped = ReferenceDirective.Replace(source, m => new string(' ', m.Length));

        return (stripped, paths.Distinct(StringComparer.OrdinalIgnoreCase).ToList());
    }

    private static string ResolveReference(string raw, string baseDir)
    {
        string text = Environment.ExpandEnvironmentVariables((raw ?? "").Trim().Trim('"'));
        if (text.Length == 0) return "";
        if (text.StartsWith("nuget:", StringComparison.OrdinalIgnoreCase))
        {
            throw ActionErrors.Precondition(
                "script.assembly 不支持 NuGet；把 DLL 放进动作 files/ 后引用，或改用「C# 文件应用」");
        }

        string path = Path.IsPathRooted(text) ? text : Path.Combine(baseDir, text);
        path = Path.GetFullPath(path);
        if (!File.Exists(path))
            throw ActionErrors.Precondition($"引用不存在：{path}");

        return path;
    }

    private static CSharpCompilation CreateCompilation(
        string source, IReadOnlyList<string> references, string assemblyName)
    {
        var parseOptions = new CSharpParseOptions(LanguageVersion.Latest);
        SyntaxTree tree = CSharpSyntaxTree.ParseText(source, parseOptions);
        if (tree.GetRoot().DescendantNodes().OfType<GlobalStatementSyntax>().Any())
        {
            throw ActionErrors.Precondition(
                "script.assembly 只编译类库，不能有顶层语句；请写进 public class / namespace");
        }

        var options = new CSharpCompilationOptions(
            OutputKind.DynamicallyLinkedLibrary,
            optimizationLevel: OptimizationLevel.Release,
            deterministic: true,
            allowUnsafe: false,
            nullableContextOptions: NullableContextOptions.Disable);

        return CSharpCompilation.Create(
            assemblyName,
            new[] { tree },
            FrameworkReferencePaths()
                .Concat(references)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Select(CreateReference),
            options);
    }

    private static IEnumerable<string> FrameworkReferencePaths()
    {
        var paths = new List<string>();
        if (AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") is string raw)
        {
            paths.AddRange(raw.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries));
        }

        paths.Add(typeof(ActionEngine).Assembly.Location);
        return paths;
    }

    private static MetadataReference CreateReference(string path)
    {
        string key = path;
        try
        {
            var info = new FileInfo(path);
            if (info.Exists)
                key = $"{path}|{info.Length}|{info.LastWriteTimeUtc.Ticks}";
        }
        catch
        {
            // 读不到信息：只用路径作键，编译阶段会报真正的错。
        }

        lock (ReferenceGate)
        {
            if (References.TryGetValue(key, out MetadataReference? cached)) return cached;
        }

        MetadataReference reference = MetadataReference.CreateFromFile(path);
        lock (ReferenceGate)
        {
            References[key] = reference;
            ReferenceOrder.Enqueue(key);
            while (ReferenceOrder.Count > 256)
                References.Remove(ReferenceOrder.Dequeue());
        }

        return reference;
    }

    private static IReadOnlyList<string> CollectTypes(CSharpCompilation compilation)
    {
        var types = new List<string>();
        CollectTypes(compilation.Assembly.GlobalNamespace, types);
        types.Sort(StringComparer.Ordinal);

        if (types.Count > MaxTypes)
        {
            var capped = types.Take(MaxTypes).ToList();
            capped.Add($"…（共 {types.Count} 个公开类型，已截断）");
            return capped;
        }

        return types;
    }

    private static void CollectTypes(INamespaceOrTypeSymbol container, List<string> types)
    {
        foreach (ISymbol member in container.GetMembers())
        {
            if (member is INamespaceSymbol child)
            {
                CollectTypes(child, types);
                continue;
            }

            if (member is INamedTypeSymbol type) CollectType(type, types);
        }
    }

    private static void CollectType(INamedTypeSymbol type, List<string> types)
    {
        if (type.IsImplicitlyDeclared || type.Name.StartsWith("<", StringComparison.Ordinal))
            return;

        if (IsPublic(type)) types.Add(DisplayName(type));
        foreach (INamedTypeSymbol nested in type.GetTypeMembers()) CollectType(nested, types);
    }

    private static bool IsPublic(INamedTypeSymbol type) =>
        type.DeclaredAccessibility == Microsoft.CodeAnalysis.Accessibility.Public
        && (type.ContainingType == null || IsPublic(type.ContainingType));

    private static string DisplayName(INamedTypeSymbol type)
    {
        if (type.ContainingType != null)
            return DisplayName(type.ContainingType) + "." + type.Name;

        return type.ContainingNamespace.IsGlobalNamespace
            ? type.Name
            : type.ContainingNamespace.ToDisplayString() + "." + type.Name;
    }

    private static string ComputeKey(
        string code, IReadOnlyList<string> references, string name, string target)
    {
        var builder = new StringBuilder();
        builder.Append(FormatVersion).Append('\u0001').Append(code)
            .Append('\u0001').Append(name)
            .Append('\u0001').Append(target)
            .Append('\u0001').Append(typeof(AssemblyCompiler).Assembly.GetName().Version)
            .Append('\u0001').Append(Environment.Version)
            .Append('\u0001').Append(RuntimeInformation.FrameworkDescription);

        foreach (string path in references.OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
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
                // 路径不可读：只把路径放进键里。
            }
        }

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(builder.ToString())));
    }

    private static string BaseDirectoryOf(string? baseDirectory)
    {
        if (string.IsNullOrWhiteSpace(baseDirectory)) return AppDirectory();
        try
        {
            return Path.GetFullPath(baseDirectory);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
        {
            return AppDirectory();
        }

        static string AppDirectory() =>
            string.IsNullOrWhiteSpace(AppPaths.ResourceDir)
                ? AppContext.BaseDirectory
                : AppPaths.ResourceDir;
    }

    private static string LockPathFor(string target)
    {
        string hash = Convert.ToHexString(SHA256.HashData(
            Encoding.UTF8.GetBytes(Path.GetFullPath(target))))[..16];
        string root;
        try
        {
            root = Path.Combine(AppPaths.CacheDir, "assembly-locks");
            Directory.CreateDirectory(root);
        }
        catch
        {
            root = Path.Combine(Path.GetTempPath(), "ltools-assembly-locks");
            try { Directory.CreateDirectory(root); } catch { /* 下面打开锁文件会报 */ }
        }

        return Path.Combine(root, hash + ".lock");
    }

    private static FileStream AcquireLock(string path, CancellationToken token)
    {
        var clock = Stopwatch.StartNew();
        while (true)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite,
                    FileShare.None, 1, FileOptions.DeleteOnClose);
            }
            catch (IOException) when (clock.ElapsedMilliseconds < LockTimeoutMs)
            {
                Thread.Sleep(25);
            }
            catch (UnauthorizedAccessException) when (clock.ElapsedMilliseconds < LockTimeoutMs)
            {
                Thread.Sleep(25);
            }

            if (clock.ElapsedMilliseconds >= LockTimeoutMs)
            {
                throw ActionErrors.Precondition(
                    $"另一个进程正在生成同名程序集，等待超时：{Path.GetFileName(path)}");
            }
        }
    }

    private static void WriteAtomic(string path, byte[] bytes)
    {
        string temp = Path.Combine(
            Path.GetDirectoryName(path) ?? AppContext.BaseDirectory,
            TempPrefix + Guid.NewGuid().ToString("N"));
        try
        {
            File.WriteAllBytes(temp, bytes);
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            try
            {
                if (File.Exists(temp)) File.Delete(temp);
            }
            catch
            {
                // 临时文件删不掉：下次运行会覆盖 / 由用户清理。
            }
        }
    }

    /// <summary>上次进程崩溃留下的 <c>.ltools-tmp-*</c>：一天后回收，别让草稿资产校验当成未知文件。</summary>
    private static void SweepStaleTemps(string directory)
    {
        try
        {
            DateTime cutoff = DateTime.UtcNow.AddDays(-1);
            foreach (string file in Directory.EnumerateFiles(directory, TempPrefix + "*"))
            {
                try
                {
                    if (File.GetLastWriteTimeUtc(file) < cutoff) File.Delete(file);
                }
                catch
                {
                    // 还占着：下次再清。
                }
            }
        }
        catch
        {
            // 目录读不到就算了，不影响本次生成。
        }
    }

    private static bool TryReadStamp(string path, string key, out IReadOnlyList<string> types)
    {
        types = Array.Empty<string>();
        try
        {
            if (!File.Exists(path)) return false;
            Stamp? stamp = JsonSerializer.Deserialize<Stamp>(File.ReadAllText(path));
            if (stamp == null || stamp.format != FormatVersion || stamp.key != key) return false;
            types = stamp.types ?? new List<string>();
            return true;
        }
        catch
        {
            return false;
        }
    }

    private sealed class Stamp
    {
        public int format { get; set; }

        public string key { get; set; } = "";

        public string name { get; set; } = "";

        public List<string>? types { get; set; }
    }
}
