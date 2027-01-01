using System;
using System.Diagnostics;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using LTools.Core.Actions;
using LTools.Features;

namespace CaptureOverlaySmoke;

/// <summary>
/// 「等出现 / 等消失 / 等区域变化」的真机冒烟：真窗口、真截屏、真跑动作单元。
/// </summary>
/// <remarks>
/// 自测只验得了纯函数（<c>WaitMode</c> / <c>ScreenDiff</c>），这里补「真的在屏幕上等」这一段：
/// 窗口矩形来自 DWM 可见范围，区域变化靠改色块，窗口消失靠真的关窗。
/// </remarks>
internal static partial class Program
{
    private static void WaitSection()
    {
        var swatch = new Border
        {
            Width = 340,
            Height = 120,
            Background = Brushes.IndianRed,
            CornerRadius = new CornerRadius(6),
        };

        var host = new Window
        {
            Title = "LTools 冒烟·等待",
            Width = 400,
            Height = 240,
            Left = 260,
            Top = 240,
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            Topmost = true,
            Background = Brushes.White,
            Content = new Border { Padding = new Thickness(24), Child = swatch },
        };

        host.Show();
        host.Activate();
        Pump(host);
        Thread.Sleep(250);
        Pump(host);

        IntPtr hwnd = new WindowInteropHelper(host).Handle;
        var (x, y, w, h) = ((int X, int Y, int W, int H))InvokeStatic(
            "LTools.Features.WindowFinder", "GetVisibleBounds", hwnd)!;
        Check(w > 10 && h > 10, $"测试窗口拿到了屏幕矩形（{x},{y} · {w}×{h}）");

        // ① 等区域变化：400ms 后把色块换成蓝的
        host.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(async () =>
        {
            await System.Threading.Tasks.Task.Delay(400);
            swatch.Background = Brushes.RoyalBlue;
        }));

        ActionRunResult change = RunWait(
            new[] { ("changed", ValueKind.@bool), ("diff", ValueKind.number), ("elapsed", ValueKind.number) },
            MakeStep("screen",
                ("operation", StepArg.FromText("waitChange")),
                ("region", StepArg.FromText("rect")),
                ("rect", StepArg.FromText($"{x},{y},{w},{h}")),
                ("timeoutMs", StepArg.FromNumber(6000)),
                ("intervalMs", StepArg.FromNumber(150)),
                ("threshold", StepArg.FromNumber(1)))
            .Output("changed", "changed")
            .Output("diff", "diff")
            .Output("elapsed", "elapsed"));

        Check(change.Ok, "等待区域变化：这一步跑成功");
        Check(change.Variables.TryGetValue("changed", out var changedValue) && changedValue.AsBool(),
            "等待区域变化：等到变化");
        Check(change.Variables.TryGetValue("diff", out var diffValue) && diffValue.AsNumber() >= 1,
            "变化比例 ≥ 1%");
        Check(change.Variables.TryGetValue("elapsed", out var elapsedValue) && elapsedValue.AsNumber() < 5000,
            "没有一直等到超时（说明确实是「变了就走」）");

        // ② 窗口还在时：found = done = true
        ActionRunResult here = RunWait(
            new[] { ("found", ValueKind.@bool), ("done", ValueKind.@bool) },
            MakeStep("window", ("operation", StepArg.FromText("wait")),
                ("title", StepArg.FromText("LTools 冒烟·等待")),
                ("timeoutMs", StepArg.FromNumber(3000)))
            .Output("found", "found")
            .Output("done", "done"));
        Check(here.Ok
              && here.Variables.TryGetValue("found", out var hereFound) && hereFound.AsBool()
              && here.Variables.TryGetValue("done", out var hereDone) && hereDone.AsBool(),
            "窗口在的时候：found = done = true");

        // ③ 关掉窗口 → 等它消失
        host.Close();
        Pump(host);
        ActionRunResult gone = RunWait(
            new[] { ("found", ValueKind.@bool), ("done", ValueKind.@bool) },
            MakeStep("window", ("operation", StepArg.FromText("wait")),
                ("title", StepArg.FromText("LTools 冒烟·等待")),
                ("condition", StepArg.FromText("gone")),
                ("timeoutMs", StepArg.FromNumber(3000)))
            .Output("found", "found")
            .Output("done", "done"));
        Check(gone.Ok, "等窗口消失：跑成功（超时也不算失败）");
        Check(gone.Variables.TryGetValue("done", out var goneDone) && goneDone.AsBool(),
            "等窗口消失：等到了");
        Check(gone.Variables.TryGetValue("found", out var goneFound) && !goneFound.AsBool(),
            "等窗口消失：found = false（它确实不在了）");

        // ④ 窗口一直在 → 超时 done = false，但不是失败
        var stuck = new Window
        {
            Title = "LTools 冒烟·不消失",
            Width = 200,
            Height = 120,
            WindowStyle = WindowStyle.None,
            ShowInTaskbar = false,
            Topmost = true,
            Background = Brushes.White,
        };
        stuck.Show();
        Pump(stuck);
        Thread.Sleep(200);
        Pump(stuck);

        ActionRunResult stayed = RunWait(
            new[] { ("found", ValueKind.@bool), ("done", ValueKind.@bool) },
            MakeStep("window", ("operation", StepArg.FromText("wait")),
                ("title", StepArg.FromText("LTools 冒烟·不消失")),
                ("condition", StepArg.FromText("gone")),
                ("timeoutMs", StepArg.FromNumber(500)))
            .Output("found", "found")
            .Output("done", "done"));
        Check(stayed.Ok, "窗口一直在：等不到也不算失败");
        Check(stayed.Variables.TryGetValue("done", out var stayedDone) && !stayedDone.AsBool(),
            "窗口一直在：done = false");
        Check(stayed.Variables.TryGetValue("found", out var stayedFound) && stayedFound.AsBool(),
            "窗口一直在：found = true（能看出它还在）");

        // ④-b 条件扩展：最小化 / 恢复 / 成为前台，以及按进程名定位
        stuck.WindowState = WindowState.Minimized;
        Pump(stuck);
        Thread.Sleep(350);
        Pump(stuck);

        ActionRunResult minimized = RunWait(
            new[] { ("found", ValueKind.@bool), ("done", ValueKind.@bool), ("minimized", ValueKind.@bool) },
            MakeStep("window", ("operation", StepArg.FromText("wait")),
                ("title", StepArg.FromText("LTools 冒烟·不消失")),
                ("condition", StepArg.FromText("minimized")),
                ("timeoutMs", StepArg.FromNumber(3000)))
            .Output("found", "found")
            .Output("done", "done")
            .Output("minimized", "minimized"));
        Check(minimized.Ok, "等窗口最小化：跑成功");
        Check(minimized.Variables.TryGetValue("done", out var minimizedDone) && minimizedDone.AsBool(),
            "等窗口最小化：等到了");
        Check(minimized.Variables.TryGetValue("minimized", out var minimizedFlag) && minimizedFlag.AsBool(),
            "最小化输出 = true");

        stuck.WindowState = WindowState.Normal;
        stuck.Activate();
        Pump(stuck);
        Thread.Sleep(350);
        Pump(stuck);

        ActionRunResult restored = RunWait(
            new[] { ("found", ValueKind.@bool), ("done", ValueKind.@bool), ("minimized", ValueKind.@bool) },
            MakeStep("window", ("operation", StepArg.FromText("wait")),
                ("title", StepArg.FromText("LTools 冒烟·不消失")),
                ("condition", StepArg.FromText("restored")),
                ("timeoutMs", StepArg.FromNumber(3000)))
            .Output("found", "found")
            .Output("done", "done")
            .Output("minimized", "minimized"));
        Check(restored.Ok, "等窗口恢复：跑成功");
        Check(restored.Variables.TryGetValue("done", out var restoredDone) && restoredDone.AsBool(),
            "等窗口恢复：等到了（不是最小化）");
        Check(restored.Variables.TryGetValue("minimized", out var restoredFlag) && !restoredFlag.AsBool(),
            "恢复后最小化输出 = false");

        // 成为前台：拿当前真正的前台窗口来比（冒烟进程不一定抢得到前台，别拿 Activate 赌）。
        IntPtr fgHwnd = (IntPtr)InvokeStatic("LTools.Native.Win32", "GetForegroundWindow")!;
        string fgClass = fgHwnd != IntPtr.Zero
            ? (string)InvokeStatic("LTools.Features.WindowFinder", "GetClass", fgHwnd)!
            : "";
        Check(fgClass.Length > 0, "拿得到当前前台窗口的类名");

        ActionRunResult foreground = RunWait(
            new[] { ("found", ValueKind.@bool), ("done", ValueKind.@bool), ("foreground", ValueKind.@bool) },
            MakeStep("window", ("operation", StepArg.FromText("wait")),
                ("class", StepArg.FromText(fgClass)),
                ("condition", StepArg.FromText("foreground")),
                ("timeoutMs", StepArg.FromNumber(3000)))
            .Output("found", "found")
            .Output("done", "done")
            .Output("foreground", "foreground"));
        Check(foreground.Ok, "等窗口成为前台：跑成功");
        Check(foreground.Variables.TryGetValue("done", out var fgDone) && fgDone.AsBool(),
            "等窗口成为前台：前台窗口本身就匹配，立刻等到");
        Check(foreground.Variables.TryGetValue("foreground", out var fgFlag) && fgFlag.AsBool(),
            "前台输出 = true");

        // 按进程名定位：本进程的窗口能等得到，进程名读回来带 .exe。
        string selfExe = Process.GetCurrentProcess().ProcessName;
        ActionRunResult byExe = RunWait(
            new[] { ("found", ValueKind.@bool), ("exe", ValueKind.text), ("count", ValueKind.number) },
            MakeStep("window", ("operation", StepArg.FromText("wait")),
                ("title", StepArg.FromText("LTools 冒烟·不消失")),
                ("exe", StepArg.FromText(selfExe)),
                ("condition", StepArg.FromText("appear")),
                ("timeoutMs", StepArg.FromNumber(2000)))
            .Output("found", "found")
            .Output("exe", "exe")
            .Output("count", "count"));
        Check(byExe.Ok
              && byExe.Variables.TryGetValue("found", out var exeFound) && exeFound.AsBool(),
            "按进程名定位：找到本进程的窗口");
        Check(byExe.Variables.TryGetValue("exe", out var exeName)
              && string.Equals(exeName.AsText(), selfExe + ".exe", StringComparison.OrdinalIgnoreCase),
            $"输出带 .exe 的进程名（实际「{(byExe.Variables.TryGetValue("exe", out var shown) ? shown.AsText() : "")}」）");
        Check(byExe.Variables.TryGetValue("count", out var exeCount) && exeCount.AsNumber() >= 1,
            "匹配数 ≥ 1");

        ActionRunResult noExe = RunWait(
            new[] { ("done", ValueKind.@bool), ("count", ValueKind.number) },
            MakeStep("window", ("operation", StepArg.FromText("wait")),
                ("exe", StepArg.FromText("ltools-smoke-no-such-process")),
                ("condition", StepArg.FromText("appear")),
                ("timeoutMs", StepArg.FromNumber(0)))
            .Output("done", "done")
            .Output("count", "count"));
        Check(noExe.Ok
              && noExe.Variables.TryGetValue("done", out var noExeDone) && !noExeDone.AsBool()
              && noExe.Variables.TryGetValue("count", out var noExeCount) && noExeCount.AsNumber() == 0,
            "不存在的进程名：done = false、匹配数 0（不是报错）");

        stuck.Close();
        Pump(stuck);

        // ⑤ 等文字消失：窗口里先写「加载中」，识别到之后换成「已完成」
        var label = new TextBlock
        {
            Text = "加载中",
            FontSize = 34,
            Foreground = Brushes.Black,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var textHost = new Window
        {
            Title = "LTools 冒烟·文字",
            Width = 320,
            Height = 160,
            Left = 300,
            Top = 300,
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            Topmost = true,
            Background = Brushes.White,
            Content = label,
        };
        textHost.Show();
        textHost.Activate();
        Pump(textHost);
        Thread.Sleep(250);
        Pump(textHost);

        var (tx, ty, tw, th) = ((int X, int Y, int W, int H))InvokeStatic(
            "LTools.Features.WindowFinder", "GetVisibleBounds",
            new WindowInteropHelper(textHost).Handle)!;

        ActionRunResult textShown = RunWait(
            new[] { ("found", ValueKind.@bool), ("done", ValueKind.@bool) },
            MakeStep("screen",
                ("operation", StepArg.FromText("findText")),
                ("text", StepArg.FromText("加载中")),
                ("region", StepArg.FromText("rect")),
                ("rect", StepArg.FromText($"{tx},{ty},{tw},{th}")),
                ("timeoutMs", StepArg.FromNumber(8000)))
            .Output("found", "found")
            .Output("done", "done"));

        Check(textShown.Ok
              && textShown.Variables.TryGetValue("found", out var textFound) && textFound.AsBool()
              && textShown.Variables.TryGetValue("done", out var textDone) && textDone.AsBool(),
            "等文字出现：找到「加载中」");

        label.Text = "已完成";
        Pump(textHost);
        Thread.Sleep(200);

        ActionRunResult textGone = RunWait(
            new[] { ("found", ValueKind.@bool), ("done", ValueKind.@bool) },
            MakeStep("screen",
                ("operation", StepArg.FromText("findText")),
                ("text", StepArg.FromText("加载中")),
                ("region", StepArg.FromText("rect")),
                ("rect", StepArg.FromText($"{tx},{ty},{tw},{th}")),
                ("gone", StepArg.FromBool(true)),
                ("timeoutMs", StepArg.FromNumber(8000)))
            .Output("found", "found")
            .Output("done", "done"));

        Check(textGone.Ok, "等文字消失：跑成功（超时也不算失败）");
        Check(textGone.Variables.TryGetValue("done", out var goneTextDone) && goneTextDone.AsBool(),
            "等文字消失：等到了（「加载中」已经不在了）");
        Check(textGone.Variables.TryGetValue("found", out var goneTextFound) && !goneTextFound.AsBool(),
            "等文字消失：found = false");

        textHost.Close();
        Pump(textHost);
    }

    private static Step MakeStep(string unit, params (string Key, StepArg Value)[] args)
    {
        var step = new Step { Unit = unit };
        foreach ((string key, StepArg value) in args) step.In[key] = value;
        return step;
    }

    private static ActionRunResult RunWait((string Key, ValueKind Type)[] outputs, params Step[] steps)
    {
        var program = new ActionProgram { Name = "smoke-wait" };
        foreach ((string key, ValueKind type) in outputs)
            program.Variables.Add(new VariableDef { Key = key, Type = type });
        foreach (Step step in steps) program.Steps.Add(step);

        ActionRunResult? result = null;
        using var finished = new ManualResetEventSlim();
        bool started = false;
        long submitStart = Environment.TickCount64;
        while (!started && Environment.TickCount64 - submitStart < 2_000)
        {
            started = (bool)InvokeStatic("LTools.Features.AutomationRunner", "TryRunProgram",
                "smoke-wait", program, null, null,
                (Action<ActionRunResult>)(r => { result = r; finished.Set(); }), null, null, null, null)!;
            if (!started)
            {
                PumpFor(20);
                Thread.Sleep(5);
            }
        }
        if (!started)
            throw new InvalidOperationException("等待冒烟起不来：已有动作在跑");

        // 一边泵 UI 消息（改色块的续体要在 UI 线程上跑），一边等结束信号。
        var clock = Stopwatch.StartNew();
        while (!finished.IsSet && clock.ElapsedMilliseconds < 30_000)
        {
            PumpFor(50);
            Thread.Sleep(5);
        }

        finished.Wait(500);
        return result ?? throw new TimeoutException("等待冒烟：动作 30 秒还没结束");
    }

    /// <summary>调 LTools.dll 里的 internal 静态方法（冒烟工程只投影 public 面）。</summary>
    private static object? InvokeStatic(string typeName, string method, params object?[] args)
    {
        Type type = typeof(Step).Assembly.GetType(typeName)
            ?? throw new InvalidOperationException("找不到类型 " + typeName);
        MethodInfo info = type.GetMethod(method, BindingFlags.Public | BindingFlags.Static)
            ?? throw new InvalidOperationException($"找不到 {typeName}.{method}");

        ParameterInfo[] parameters = info.GetParameters();
        var call = new object?[parameters.Length];
        for (int i = 0; i < parameters.Length; i++)
        {
            object? value = i < args.Length ? args[i] : null;
            if (value == null && parameters[i].ParameterType.IsValueType)
                value = Activator.CreateInstance(parameters[i].ParameterType);
            call[i] = value;
        }

        return info.Invoke(null, call);
    }
}
