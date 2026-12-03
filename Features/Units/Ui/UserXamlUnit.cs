using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using LTools.Core.Actions;
using LTools.Core.Link;
using LTools.Features.UserUi;

namespace LTools.Features.Units.Ui;

/// <summary>
/// 用用户自己的 XAML 开一扇窗口，并把窗口里的事件交给动作内子动作处理。
/// </summary>
/// <remarks>
/// <para>
/// 窗口在宿主（<c>UiHost.exe</c>，普通权限）渲染，本步骤只发请求、等关闭、收状态；
/// 事件（点击 / 选择 / 文本 / 定时）走宿主的链路回来，由 <c>sub:&lt;slug&gt;</c> 调用同一动作里的
/// 子动作。界面逻辑不进公共子动作库，随动作保存 / 分享。
/// </para>
/// <para>
/// <c>data</c> 是「窗口键 → 变量名」：对象（agent 直接写 JSON）或文本（每行 <c>键=变量名</c>，
/// 也接受 JSON 对象）。留空 = 动作里的变量按同名全部带进窗口。
/// </para>
/// </remarks>
public sealed class UserXamlUnit : IStepUnit
{
    public UnitSpec Spec { get; } = new()
    {
        Key = "ui.xaml",
        Name = "用户界面（XAML）",
        Category = "界面",
        Icon = "window",
        Description = "用一段 XAML 开窗口；按钮 / 列表 / 输入框的事件交给动作内子动作处理",
        Kind = UnitKind.action,
        Inputs = new[]
        {
            new InputSpec("xaml", "XAML", ValueKind.text, InputEditor.code, Required: true, Raw: true,
                Description: "根节点必须是 <Window>。事件写 lt:Att.Action=\"sub:名字\"，"
                    + "支持 close / close:键 / sub:子动作 / set:键=值 四种。"),

            new InputSpec("data", "数据", null, InputEditor.multiline, Raw: true,
                Description: "窗口键=变量名，一行一个；也可以写 JSON 对象 {\"标题\":\"title\"}。"
                    + "留空 = 动作里的变量按同名带进去。"),

            new InputSpec("mode", "模式", ValueKind.text, InputEditor.enumList,
                Default: Value.FromText("wait"),
                Options: new[] { "wait", "show", "close" },
                Labels: new Dictionary<string, string>
                {
                    ["wait"] = "等待窗口关闭",
                    ["show"] = "显示后继续",
                    ["close"] = "关闭同键窗口",
                },
                Description: "wait = 阻塞到关窗；show = 显示后动作继续；close = 只关掉 key 对应的窗口。"),

            new InputSpec("key", "窗口键", ValueKind.text,
                Description: "同一键的窗口只留一扇；留空 = 当前动作 Id。close 模式按它找窗口。"),

            new InputSpec("tickMs", "定时事件（毫秒）", ValueKind.number, InputEditor.number,
                Default: Value.FromNumber(0), Advanced: true,
                Description: "大于 0 时每隔这么久触发一次 tick 事件，交给 tickAction。"),

            new InputSpec("tickAction", "定时子动作", ValueKind.text, Advanced: true,
                Description: "tick 事件调用的动作内子动作 slug（可省略 sub: 前缀）。"),
        },
        Outputs = new[]
        {
            new OutputSpec("result", "窗口状态", ValueKind.@object, "uiResult",
                Description: "关窗时的整份窗口状态（窗口键 → 值）。"),
            new OutputSpec("closed", "已关闭", ValueKind.@bool,
                Description: "wait 关窗后为 true；show 立即继续时为 false。"),
        },
    };

    public void Execute(StepContext ctx, StepArgs args)
    {
        string mode = args.Text("mode").Trim().ToLowerInvariant();
        if (mode is not ("wait" or "show" or "close")) mode = "wait";

        string key = args.Text("key").Trim();
        if (key.Length == 0) key = ctx.State.Program.Id;

        if (mode == "close")
        {
            if (LinkWorker.IsConnected) UiXamlBridge.CloseKey(key, "动作关闭");
            ctx.SetOutput("result", Value.FromObject());
            ctx.SetOutput("closed", Value.FromBool(true));
            return;
        }

        if (ctx.DryRun)
        {
            ctx.SetOutput("result", Value.FromObject());
            ctx.SetOutput("closed", Value.FromBool(false));
            return;
        }

        string xaml = args.Text("xaml");
        if (string.IsNullOrWhiteSpace(xaml))
            throw new ActionException("ui.xaml 需要一段 XAML");

        Dictionary<string, Value> state = BuildState(ctx, args);
        int tickMs = (int)Math.Clamp(args.TryGet("tickMs")?.AsNumber() ?? 0, 0, 3_600_000);
        string tickAction = args.Text("tickAction").Trim();
        if (tickAction.StartsWith("sub:", StringComparison.OrdinalIgnoreCase))
            tickAction = tickAction[4..].Trim();

        string sessionId = Guid.NewGuid().ToString("N");
        bool waiting = mode != "show";
        var session = new UiXamlSession(ctx, sessionId, key, state, tickAction,
            waitForFinish: !waiting);

        // 窗口开着等用户：不计运行时长、不计慢步骤（用户去泡茶也不该报「卡住」）。
        using IDisposable? userWait = waiting ? ctx.State.WaitForUser() : null;

        try
        {
            var request = new UiWindowOpenRequest(sessionId, key, xaml, state, mode, tickMs, tickAction);
            UiWindowReply? reply = UiXamlBridge.Open(request, mode, ctx.Token);
            if (reply == null)
                throw new ActionException("界面宿主没有返回窗口结果");

            if (waiting)
            {
                Dictionary<string, Value> final = reply.State ?? state;
                ctx.SetOutput("result", Value.FromObject(final.Select(pair =>
                    new KeyValuePair<string, Value>(pair.Key, pair.Value))));
                ctx.SetOutput("closed", Value.FromBool(true));
            }
            else
            {
                // show：窗口还在，状态还在变；这一步不给结果，后续步骤继续。
                ctx.SetOutput("result", Value.FromObject());
                ctx.SetOutput("closed", Value.FromBool(false));
            }
        }
        catch
        {
            session.Stop();
            throw;
        }
        finally
        {
            // wait：窗口已经关了（或出错），会话收掉，不再接事件。
            // show：窗口还开着，会话留给按钮 / 定时事件；宿主关窗时由 HandleHostClosed 收，
            //       动作跑完之前事件只排队（见 UiXamlSession 的 waitForFinish）。
            if (waiting) session.Stop();
        }
    }

    /// <summary>把 <c>data</c> 声明的变量读进窗口状态；留空就整份同名带上。</summary>
    private static Dictionary<string, Value> BuildState(StepContext ctx, StepArgs args)
    {
        var state = new Dictionary<string, Value>(StringComparer.OrdinalIgnoreCase);
        Value? data = args.TryGet("data");
        Dictionary<string, string>? mapping = ParseMapping(data);

        if (mapping == null)
        {
            foreach (KeyValuePair<string, Value> pair in ctx.Scope.Flatten())
                state[pair.Key] = pair.Value;
            return state;
        }

        foreach (KeyValuePair<string, string> pair in mapping)
        {
            string windowKey = pair.Key.Trim();
            if (windowKey.Length == 0) continue;
            string variable = pair.Value.Trim();
            if (variable.Length == 0) variable = windowKey;

            state[windowKey] = ctx.Scope.TryGet(variable, out Value? value) ? value : Value.Empty;
        }

        return state;
    }

    private static Dictionary<string, string>? ParseMapping(Value? data)
    {
        if (data == null || data.Kind == ValueKind.text && data.AsText().Trim().Length == 0)
            return null;

        if (data.Kind == ValueKind.@object)
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<string, Value> pair in data.Members)
                map[pair.Key] = pair.Value.AsText();
            return map;
        }

        if (data.Kind != ValueKind.text)
            throw new ActionException("data 要写对象（{\"窗口键\":\"变量名\"}）或每行「键=变量名」");

        string text = data.AsText().Trim();
        if (text.Length == 0) return null;

        if (text.StartsWith('{'))
        {
            try
            {
                var parsed = JsonSerializer.Deserialize<Dictionary<string, string>>(text);
                if (parsed != null) return new Dictionary<string, string>(parsed, StringComparer.OrdinalIgnoreCase);
            }
            catch (JsonException ex)
            {
                throw new ActionException("data 的 JSON 解析失败：" + ex.Message, ex);
            }
        }

        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string raw in text.Split('\n'))
        {
            string line = raw.Trim().TrimEnd('\r');
            if (line.Length == 0 || line.StartsWith('#')) continue;

            int equals = line.IndexOf('=');
            if (equals <= 0)
                throw new ActionException($"data 这一行看不懂：「{line}」（要写 键=变量名）");

            result[line[..equals].Trim()] = line[(equals + 1)..].Trim();
        }

        return result;
    }
}
