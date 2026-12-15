using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;
using LTools.Core.Actions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Scripting;
using Microsoft.CodeAnalysis.Scripting;

namespace LTools.Features.Script;

/// <summary>一次脚本执行的全部输入；进程内与普通权限宿主共用。</summary>
internal sealed class ScriptExecution
{
    public required string Code { get; init; }

    public IReadOnlyList<string> References { get; init; } = Array.Empty<string>();

    public string? BaseDirectory { get; init; }

    /// <summary>运行公寓：background 跟执行器线程，mta / sta 独立线程，ui 是 STA + WPF。</summary>
    public ScriptApartment Apartment { get; init; } = ScriptApartment.background;

    /// <summary>是否允许把 <c>Marshal.GetActiveObject</c> 重写到 LTools 的 COM 辅助。</summary>
    public bool AllowComRewrite { get; init; } = true;

    public int TimeoutMs { get; init; }

    public required IScriptVariableStore Variables { get; init; }

    public required IScriptServices Services { get; init; }

    public CancellationToken Token { get; init; }

    /// <summary>脚本每次写回变量（值真的变了）时回调；测试面板变量变化页用。</summary>
    public Action<VariableChange>? OnVariableSet { get; init; }
}

/// <summary>
/// 编译并执行一段脚本：诊断、返回值、超时、取消对进程内和宿主保持同一套语义。
/// </summary>
internal static class ScriptExecutor
{
    public static CSharpRunResult Execute(ScriptExecution request)
    {
        var changes = new List<VariableChange>();
        CSharpRunResult result = ExecuteCore(request, changes);
        result.Apartment = ScriptApartments.IsSta(request.Apartment)
            ? "STA"
            : request.Apartment == ScriptApartment.mta
                ? "MTA"
                : Thread.CurrentThread.GetApartmentState().ToString();
        lock (changes) result.VariableChanges = changes.ToArray();
        return result;
    }

    private static CSharpRunResult ExecuteCore(ScriptExecution request, List<VariableChange> changes)
    {
        var host = new CSharpHost(request.Variables, request.Token);
        var context = new CSharpContext(host, request.Services, request.Token);
        var globals = new CSharpGlobals { lt = new LtRoot(context) };
        host.OnSet = change =>
        {
            lock (changes) changes.Add(change);
            request.OnVariableSet?.Invoke(change);
        };
        bool abandoned = false;

        try
        {
            ScriptCompileOptions options = ScriptCompiler.ForCode(
                request.Code, request.References, request.BaseDirectory,
                request.Apartment == ScriptApartment.ui,
                request.AllowComRewrite);
            Script<object?> script = ScriptCompiler.GetOrCreate(options, out _);

            Diagnostic[] errors = script.Compile()
                .Where(d => d.Severity == DiagnosticSeverity.Error)
                .ToArray();
            if (errors.Length > 0)
                return Failure(ScriptCompiler.Describe(errors), host.Printed);

            using var linked = CancellationTokenSource.CreateLinkedTokenSource(request.Token);
            if (request.TimeoutMs > 0) linked.CancelAfter(request.TimeoutMs);

            object? value;
            if (ScriptApartments.IsSta(request.Apartment))
            {
                ScriptThreadResult<object?> run = ScriptThread.Run(
                    async () => await UnwrapAsync(
                        (await script.RunAsync(globals, linked.Token)).ReturnValue, linked.Token),
                    request.TimeoutMs, request.Token);
                if (run.Cancelled)
                    return new CSharpRunResult { Cancelled = true, Error = "已停止", Printed = host.Printed };
                if (run.TimedOut)
                    return Timeout(request.TimeoutMs, host.Printed);
                if (run.Error != null) throw run.Error;
                value = run.Value;
                abandoned = run.Abandoned;
            }
            else if (request.Apartment == ScriptApartment.mta)
            {
                ScriptThreadResult<object?> run = ScriptThread.RunMta(
                    async () => await UnwrapAsync(
                        (await script.RunAsync(globals, linked.Token)).ReturnValue, linked.Token),
                    request.TimeoutMs, request.Token);
                if (run.Cancelled)
                    return new CSharpRunResult { Cancelled = true, Error = "已停止", Printed = host.Printed };
                if (run.TimedOut)
                    return Timeout(request.TimeoutMs, host.Printed);
                if (run.Error != null) throw run.Error;
                value = run.Value;
                abandoned = run.Abandoned;
            }
            else
            {
                Task<ScriptState<object?>> task = script.RunAsync(globals, linked.Token);
                ScriptState<object?> state;
                if (request.TimeoutMs > 0)
                {
                    try
                    {
                        // 用 WaitAsync 而不是 Wait：Wait 会把脚本自己的异常包成 AggregateException，
                        // 停止 / flow.stop 这类控制信号就被吞成普通失败了。
                        task.WaitAsync(TimeSpan.FromMilliseconds(request.TimeoutMs), request.Token)
                            .GetAwaiter().GetResult();
                    }
                    catch (TimeoutException)
                    {
                        linked.Cancel();
                        return Timeout(request.TimeoutMs, host.Printed);
                    }

                    state = task.GetAwaiter().GetResult();
                }
                else
                {
                    state = task.GetAwaiter().GetResult();
                }

                value = state.ReturnValue;
            }

            value = Unwrap(value, request.TimeoutMs, request.Token);
            bool clean = ScriptCompiler.ResetScriptStatics(script);
            return new CSharpRunResult
            {
                Value = ScriptValues.ToValue(value),
                Printed = host.Printed,
                Reusable = clean && !abandoned,
            };
        }
        catch (ActionAbortedException)
        {
            // lt.Actions.CallSub 里的子动作按了停止：停止信号要交回引擎，不能记成脚本失败。
            throw;
        }
        catch (StopSignal)
        {
            // 子动作里执行了 flow.stop：它本来就要结束整个动作。
            throw;
        }
        catch (OperationCanceledException) when (request.Token.IsCancellationRequested)
        {
            return new CSharpRunResult { Cancelled = true, Error = "已停止", Printed = host.Printed };
        }
        catch (OperationCanceledException)
        {
            return Timeout(request.TimeoutMs, host.Printed);
        }
        catch (TimeoutException)
        {
            return Timeout(request.TimeoutMs, host.Printed);
        }
        catch (CompilationErrorException ex)
        {
            return Failure(ScriptCompiler.Describe(ex.Diagnostics), host.Printed);
        }
        catch (ActionException ex)
        {
            // 脚本里的 lt.Actions.CallSub / COM / 前置条件错误要保留性质，别到动作层变成 unknown。
            return Failure(DescribeRuntime(ex), host.Printed, ex.Kind);
        }
        catch (Exception ex)
        {
            return Failure(DescribeRuntime(ex), host.Printed);
        }
    }

    private static CSharpRunResult Failure(
        string message, IReadOnlyList<string> printed, ActionErrorKind kind = ActionErrorKind.unknown) =>
        new() { Error = message, Printed = printed, Kind = kind };

    private static CSharpRunResult Timeout(int timeoutMs, IReadOnlyList<string> printed) =>
        new()
        {
            TimedOut = true,
            Kind = ActionErrorKind.timeout,
            Error = $"脚本执行超时（{timeoutMs} 毫秒）",
            Printed = printed,
        };

    /// <summary>脚本最后一行是 <c>Task</c> / <c>Task&lt;T&gt;</c> 时等它完成再取值。</summary>
    private static object? Unwrap(object? value, int timeoutMs, CancellationToken token)
    {
        if (value is not Task task) return value;

        if (timeoutMs > 0)
        {
            // 与 RunAsync 同理：Wait 会把脚本异常包成 AggregateException。
            task.WaitAsync(TimeSpan.FromMilliseconds(timeoutMs), token).GetAwaiter().GetResult();
        }

        // GetAwaiter().GetResult() 会原样抛出脚本里的异常（不是 AggregateException）。
        task.GetAwaiter().GetResult();
        return ResultOf(task);
    }

    /// <summary>UI 线程版：在同一个 Dispatcher 上等 Task，避免线程关掉后 Task 还挂在消息泵上。</summary>
    private static async Task<object?> UnwrapAsync(object? value, CancellationToken token)
    {
        if (value is not Task task) return value;
        await task.WaitAsync(token);
        return ResultOf(task);
    }

    private static object? ResultOf(Task task)
    {
        PropertyInfo? result = task.GetType().GetProperty("Result", BindingFlags.Public | BindingFlags.Instance);
        return result?.GetValue(task);
    }

    /// <summary>运行时错误：Roslyn 堆栈里通常有 Submission#0.cs:line N，能取就带上。</summary>
    private static string DescribeRuntime(Exception ex)
    {
        string message = ex.InnerException?.Message ?? ex.Message;
        Match match = Regex.Match(ex.StackTrace ?? "", @":line (\d+)");
        return match.Success ? $"第 {match.Groups[1].Value} 行：{message}" : message;
    }
}
