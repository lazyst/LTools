using System.Net;
using System.Reflection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace LTools.Core.Ai;

/// <summary>
/// 本机 MCP 服务（HTTP，仅监听 127.0.0.1）。
/// </summary>
/// <remarks>
/// <para>
/// 用官方 <c>ModelContextProtocol.AspNetCore</c> 起一个极简 WebApplication，工具面见 <see cref="AiTools"/>。
/// 服务默认关闭，端口 / 令牌都在 <see cref="AiSettings"/>；用户在设置 → AI 里打开后才启动。
/// </para>
/// <para>
/// 安全边界：
/// <list type="bullet">
/// <item>只绑定回环地址，拒绝非 loopback 的远端地址；</item>
/// <item>每个请求校验 Bearer 令牌（定长时间比较），令牌不写日志；</item>
/// <item>请求体上限 16 MB（容纳 base64 图片）；</item>
/// <item>写操作只能碰暂存区草稿；正式动作与子动作对 AI 只读，采纳只能由用户在面板点。</item>
/// </list>
/// </para>
/// <para>
/// 线程：HTTP 回调线程与 UI 线程是两条线；任何动作库 / WPF 访问都走 <see cref="AiUi"/>，
/// 且绝不在 UI 线程上等 HTTP 结果。
/// </para>
/// </remarks>
internal static class McpServer
{
    private const string Route = "/mcp";
    private const long MaxBodyBytes = 16 * 1024 * 1024;

    private static readonly object Gate = new();

    /// <summary>串行化 <see cref="Apply"/>（相同时刻只允许一个启动 / 重启在跑）。</summary>
    private static readonly object ApplyGate = new();

    private static WebApplication? _app;
    private static int _port;

    /// <summary>正在进行（或已完成）的后台关停任务；新实例启动前要等它释放端口。</summary>
    private static Task _stopTask = Task.CompletedTask;

    /// <summary>服务是否在跑（设置页状态灯 / health 用）。</summary>
    public static bool IsRunning => _app != null;

    /// <summary>正在监听的端口（未运行为 0）。</summary>
    public static int RunningPort => _port;

    /// <summary>最近一次启动 / 运行错误（不含令牌）。</summary>
    public static string? LastError { get; private set; }

    /// <summary>按当前配置启动 / 停止 / 重启。设置页保存后与启动时各调一次（都由后台线程调用）。</summary>
    public static void Apply()
    {
        lock (ApplyGate)
        {
            Task pending;
            lock (Gate)
            {
                StopCore();
                pending = _stopTask;
            }

            // 旧实例要先真正释放端口，新实例才能绑同一个端口。Apply 只在后台线程跑，这里可以等；
            // 有界等待兜底：真卡住也不至于让「改端口」永远没反应（表现为启动失败并写 LastError）。
            try { pending.Wait(TimeSpan.FromSeconds(8)); }
            catch (Exception ex) { AppLog.Warn("Ai", $"等待上一次 MCP 服务关停时出错：{ex.Message}"); }

            lock (Gate)
            {
                var settings = AiSettings.Load();
                LastError = null;
                if (!settings.Enabled) return;

                try
                {
                    StartCore(settings);
                }
                catch (Exception ex)
                {
                    LastError = ex.Message;
                    AppLog.Error("Ai", $"MCP 服务启动失败（端口 {settings.Port}）：{ex.Message}", ex);
                    try
                    {
                        settings.LastError = ex.Message;
                        settings.Save();
                    }
                    catch { /* 写配置失败不再套一层 */ }
                }
            }
        }
    }

    /// <summary>
    /// 停止服务（退出 / 关闭开关 / 改端口）。**绝不在调用线程上等关停**，所以 UI 线程可以直接调。
    /// </summary>
    public static void Stop()
    {
        lock (Gate) StopCore();
    }

    /// <summary>
    /// 摘掉当前实例并把关停排到后台（调用方需持有 <see cref="Gate"/>）。
    /// </summary>
    /// <remarks>
    /// **不能在这里同步等待**：<c>StopAsync</c> / <c>DisposeAsync</c> 内部有 await，在 UI 线程上
    /// <c>GetAwaiter().GetResult()</c> 会让续体排在 Dispatcher 队列里等一个正被阻塞的线程 ——
    /// 开着 MCP 服务从托盘退出会直接卡死（托盘菜单再也点不动）。见 AGENTS.md「退出卡死」。
    /// </remarks>
    private static void StopCore()
    {
        var app = _app;
        _app = null;
        _port = 0;
        if (app == null) return;

        var previous = _stopTask;
        _stopTask = Task.Run(async () =>
        {
            try { await previous.ConfigureAwait(false); }
            catch { /* 上一次关停失败不影响这一次 */ }

            var sw = System.Diagnostics.Stopwatch.StartNew();
            try { await app.StopAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false); }
            catch (Exception ex) { AppLog.Warn("Ai", $"停止 MCP 服务时出错：{ex.Message}"); }
            try { await app.DisposeAsync().ConfigureAwait(false); }
            catch { /* 已释放 */ }

            AppLog.Info("Ai", $"MCP 服务已停止（{sw.ElapsedMilliseconds} ms）");
        });
    }

    private static void StartCore(AiSettings settings)
    {
        string url = $"http://127.0.0.1:{settings.Port}";
        string token = settings.Token;

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            // 用真实程序集名：写 "LTools.Mcp" 会让 ASP.NET 去找同名程序集加载 hosting startup，
            // 每次都往 mcp-debug.log 里记一条假的 Critical（本程序没有这个程序集）。
            ApplicationName = typeof(McpServer).Assembly.GetName().Name ?? "LTools",
            EnvironmentName = Environments.Production,
            Args = Array.Empty<string>(),
        });

        (McpServerPrimitiveCollection<McpServerTool> allTools,
            McpServerPrimitiveCollection<McpServerTool> residentTools) = BuildTools();

        // 控制台日志在 WinExe 里没有意义，还会把 MCP 的 stdout 弄脏（stdio 桥以后要用）。
        // 只把 Warning 以上（MCP SDK 内部错误）写到 ai/mcp-debug.log，正常请求不落盘。
        builder.Logging.ClearProviders();
        builder.Logging.SetMinimumLevel(Microsoft.Extensions.Logging.LogLevel.Warning);
        builder.Logging.AddProvider(new FileLoggerProvider(
            Path.Combine(AppPaths.AiDir, "mcp-debug.log")));
        builder.WebHost.UseUrls(url);

        builder.Services
            .AddMcpServer(options =>
            {
                options.ServerInfo = new Implementation
                {
                    Name = "ltools",
                    Title = "LTools",
                    Version = typeof(McpServer).Assembly.GetName().Version?.ToString(3) ?? "0.0.0",
                };
                options.ServerInstructions =
                    "先调 ltools_guide 取路线。写动作只经草稿：ltools_staging_create 建，ltools_staging_read 看，" +
                    "ltools_staging_edit 改；ltools_staging_check 通过再 ltools_staging_save。" +
                    "正式动作与子动作对你只读，采纳由用户在面板左栏点。" +
                    "ltools_staging_run 要用户先开「允许 AI 真跑」；check 只证明结构与语法。回执带 hint 或 rules 时先读。";
            })
            .WithHttpTransport(options => options.Stateless = true);
        builder.Services.Configure<McpServerOptions>(options =>
        {
            options.ToolCollection = residentTools;
            options.Capabilities ??= new ServerCapabilities();
            options.Capabilities.Tools ??= new ToolsCapability();
            options.Handlers.CallToolHandler = (context, token) => CallAny(allTools, context, token);
        });

        var app = builder.Build();

        app.Use(async (ctx, next) =>
        {
            if (!ctx.Request.Path.StartsWithSegments(Route))
            {
                ctx.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }

            if (ctx.Connection.RemoteIpAddress is { } remote && !IPAddress.IsLoopback(remote))
            {
                ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }

            string host = ctx.Request.Host.Host;
            if (!(host.Equals("127.0.0.1", StringComparison.OrdinalIgnoreCase)
                  || host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
                  || host.Equals("::1", StringComparison.Ordinal)))
            {
                ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }

            if (ctx.Request.ContentLength is > MaxBodyBytes)
            {
                ctx.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
                return;
            }

            if (!AiSettings.TokenEquals(ProvidedToken(ctx), token))
            {
                ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
                await ctx.Response.WriteAsync("unauthorized");
                return;
            }

            await next();
        });

        app.MapMcp(Route);

        // StartAsync 会在端口被占用等情况下同步抛错，便于设置页直接显示原因。
        app.StartAsync().GetAwaiter().GetResult();
        _app = app;
        _port = settings.Port;
        LastError = null;

        // 上次启动失败的原因已经过时，清掉，免得设置页在服务停掉后还显示旧的错误。
        if (!string.IsNullOrWhiteSpace(settings.LastError))
        {
            try
            {
                settings.LastError = null;
                settings.Save();
            }
            catch { /* 写配置失败不影响已启动的服务 */ }
        }

        // 后台等关闭信号；异常（如绑定被系统回收）只记录，不影响主程序。
        _ = app.WaitForShutdownAsync().ContinueWith(t =>
        {
            if (t.IsFaulted) AppLog.Warn("Ai", $"MCP 服务意外结束：{t.Exception?.GetBaseException().Message}");
        }, TaskScheduler.Default);

        AppLog.Info("Ai", $"MCP 服务已启动：{url}{Route}（只读正式库，写草稿）");
    }

    /// <summary>
    /// 常驻工具（定稿 10 个）：知识面 3 个（guide / knowledge / units）+ 写作面 7 个（create / read / write / edit / check / run / save）。
    /// 顺序就是 `tools/list` 的输出顺序。其余 25 个工具仍在全量表里，由 <see cref="CallAny"/> 按名字调用；
    /// <c>knowledge(name="tools")</c> 按组列出它们的名字，agent 按名发现。
    /// </summary>
    private static readonly string[] ResidentToolNames =
    {
        "ltools_guide", "ltools_knowledge", "ltools_units",
        "ltools_staging_create", "ltools_staging_read", "ltools_staging_write", "ltools_staging_edit",
        "ltools_staging_check", "ltools_staging_run", "ltools_staging_save",
    };

    /// <summary>常驻工具名（`tools/list` 只列这些；自测用它守卫体积与顺序）。</summary>
    internal static IReadOnlyList<string> ResidentTools => ResidentToolNames;

    /// <summary>全量工具名（反射一次，未知工具的近似提示与自测共用它）。</summary>
    internal static IReadOnlyList<string> AllToolNames { get; } =
        DiscoverToolMethods().Select(pair => pair.Name).ToList();

    /// <summary>带 <see cref="McpServerToolAttribute"/> 的全部工具方法（工具面只在 <see cref="AiTools"/> 上声明）。</summary>
    private static IEnumerable<(MethodInfo Method, string Name)> DiscoverToolMethods()
    {
        foreach (Type type in typeof(AiTools).Assembly.GetTypes())
        {
            foreach (MethodInfo method in type.GetMethods(
                         BindingFlags.Public | BindingFlags.NonPublic |
                         BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            {
                McpServerToolAttribute? attribute = method.GetCustomAttribute<McpServerToolAttribute>();
                if (attribute?.Name != null) yield return (method, attribute.Name);
            }
        }
    }

    /// <summary>全量工具、常驻工具（`tools/list` 只挂后者）。</summary>
    private static (McpServerPrimitiveCollection<McpServerTool> All,
        McpServerPrimitiveCollection<McpServerTool> Resident) BuildTools()
    {
        var all = new McpServerPrimitiveCollection<McpServerTool>();
        var resident = new McpServerPrimitiveCollection<McpServerTool>();

        foreach ((MethodInfo method, _) in DiscoverToolMethods())
        {
            object? target = method.IsStatic ? null : Activator.CreateInstance(method.DeclaringType!);
            all.Add(McpServerTool.Create(method, target, new McpServerToolCreateOptions()));
        }

        foreach (string name in ResidentToolNames)
            if (all.TryGetPrimitive(name, out McpServerTool? tool) && tool != null)
                resident.Add(tool);

        return (all, resident);
    }

    /// <summary>与给定名字最接近的工具名（编辑距离，命中数不足时给现有的全部）。</summary>
    internal static IReadOnlyList<string> NearestToolNames(string name, int count = 3) =>
        AllToolNames
            .OrderBy(candidate => EditDistance(name, candidate))
            .ThenBy(candidate => candidate, StringComparer.Ordinal)
            .Take(count)
            .ToList();

    /// <summary>未知工具的回执：列出最接近的三个名字，帮 agent 从旧名过渡。</summary>
    internal static string UnknownToolText(string name)
    {
        IReadOnlyList<string> nearest = NearestToolNames(name);
        return nearest.Count == 0
            ? $"未知工具：{name}"
            : $"未知工具：{name}。最接近：{string.Join("、", nearest)}。名单见 tools/list 与 knowledge(name=\"tools\")。";
    }

    /// <summary>编辑距离（忽略大小写）；工具名很短，朴素两行动态规划足够。</summary>
    private static int EditDistance(string left, string right)
    {
        left = left.ToLowerInvariant();
        right = right.ToLowerInvariant();
        var previous = new int[right.Length + 1];
        var current = new int[right.Length + 1];
        for (int j = 0; j <= right.Length; j++) previous[j] = j;

        for (int i = 1; i <= left.Length; i++)
        {
            current[0] = i;
            for (int j = 1; j <= right.Length; j++)
            {
                int cost = left[i - 1] == right[j - 1] ? 0 : 1;
                current[j] = Math.Min(Math.Min(current[j - 1] + 1, previous[j] + 1), previous[j - 1] + cost);
            }

            (previous, current) = (current, previous);
        }

        return previous[right.Length];
    }

    /// <summary>按名字调任意已注册工具（常驻 + 隐藏）；名字不存在时给最接近的三个。</summary>
    private static ValueTask<CallToolResult> CallAny(
        McpServerPrimitiveCollection<McpServerTool> all,
        RequestContext<CallToolRequestParams> context,
        CancellationToken token)
    {
        string name = context.Params?.Name ?? "";
        if (!all.TryGetPrimitive(name, out McpServerTool? tool) || tool == null)
        {
            return ValueTask.FromResult(new CallToolResult
            {
                IsError = true,
                Content = new List<ContentBlock> { new TextContentBlock { Text = UnknownToolText(name) } },
            });
        }

        var call = new RequestContext<CallToolRequestParams>(
            context.Server, context.JsonRpcRequest, context.Params!)
        {
            MatchedPrimitive = tool,
            Services = context.Services,
            User = context.User,
            JsonRpcMessage = context.JsonRpcMessage,
        };
        return tool.InvokeAsync(call, token);
    }

    private static string ProvidedToken(HttpContext ctx)
    {
        string auth = ctx.Request.Headers.Authorization.ToString();
        if (auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            return auth[7..].Trim();

        string header = ctx.Request.Headers["X-LTools-Token"].ToString();
        return header.Length > 0 ? header.Trim() : "";
    }

    /// <summary>MCP 排错用：SDK / ASP.NET 的日志写到 <c>ai/mcp-debug.log</c>（WinExe 没有控制台）。</summary>
    private sealed class FileLoggerProvider : Microsoft.Extensions.Logging.ILoggerProvider
    {
        private readonly string _path;

        public FileLoggerProvider(string path) => _path = path;

        public Microsoft.Extensions.Logging.ILogger CreateLogger(string categoryName) =>
            new FileLogger(_path, categoryName);

        public void Dispose() { }

        private sealed class FileLogger : Microsoft.Extensions.Logging.ILogger
        {
            private readonly string _path;
            private readonly string _category;

            public FileLogger(string path, string category)
            {
                _path = path;
                _category = category;
            }

            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) =>
                logLevel >= Microsoft.Extensions.Logging.LogLevel.Warning;

            public void Log<TState>(Microsoft.Extensions.Logging.LogLevel logLevel,
                Microsoft.Extensions.Logging.EventId eventId, TState state, Exception? exception,
                Func<TState, Exception?, string> formatter)
            {
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
                    if (File.Exists(_path) && new FileInfo(_path).Length > 1024 * 1024)
                    {
                        string old = _path + ".1";
                        try
                        {
                            if (File.Exists(old)) File.Delete(old);
                            File.Move(_path, old);
                        }
                        catch { /* 轮转失败就继续追加 */ }
                    }

                    string line = $"{DateTime.Now:HH:mm:ss.fff} [{logLevel}] {_category}: {formatter(state, exception)}";
                    if (exception != null) line += Environment.NewLine + exception;
                    File.AppendAllText(_path, line + Environment.NewLine);
                }
                catch { /* 排错日志失败不影响服务 */ }
            }
        }
    }
}
