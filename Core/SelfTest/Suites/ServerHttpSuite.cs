using System.Net;
using System.Net.Sockets;
using System.Text;
using LTools.Core.Actions;
using LTools.Features.Units.Web;

namespace LTools.Core.SelfTest;

/// <summary>
/// <c>server.http</c>：路由解析 + 真实 loopback 收发（口令、分发、404）。
/// </summary>
internal static class ServerHttpSuite
{
    public static void Register(List<SelfTestCase> cases)
    {
        cases.Add(new("server", "路由：路径 / 方法 / 子动作解析", Routes));
        cases.Add(new("server", "回环：口令 / 分发 / 404 / 停止收尾", Loopback));
        cases.Add(new("server", "声明：默认 loopback、口令必填", Declaration));
    }

    private static void Routes()
    {
        var routes = HttpServerUnit.ParseRoutes("""
            # 注释
            ^/hello$:GET,POST:hello
            ^/api/users/\d+$:*:user
            """);

        Check.Equal(2, routes.Count, "应解析两条路由");
        Check.True(routes[0].Path.IsMatch("/hello"), "路径正则命中");
        Check.True(routes[0].Methods.Contains("GET") && routes[0].Methods.Contains("POST"), "方法集合");
        Check.Equal("hello", routes[0].SubAction, "子动作 id");
        Check.Equal(0, routes[1].Methods.Count, "* = 任意方法");
        Check.Equal("user", routes[1].SubAction, "正则里有冒号也不截断子动作");

        foreach (string bad in new[] { "no-colons", "^/x$::sub", "^/x$:GET:" })
        {
            bool threw = false;
            try { HttpServerUnit.ParseRoutes(bad); }
            catch (ActionException ex) { threw = ex.Kind == ActionErrorKind.precondition; }
            Check.True(threw, $"坏路由「{bad}」应报 precondition");
        }
    }

    private static void Declaration()
    {
        UnitSpec spec = StepRegistry.Default.Get("server.http").Spec;
        InputSpec scope = spec.Inputs.Single(input => input.Key == "scope");
        Check.Equal("loopback", scope.Default?.AsText(), "默认只绑 loopback");
        InputSpec password = spec.Inputs.Single(input => input.Key == "password");
        Check.True(password.Required, "口令必填");
        Check.True(spec.RequiresHuman == false, "服务本身不等人工");
        Check.True(spec.Failures.Contains(ActionErrorKind.precondition), "端口占用 / 口令缺失是 precondition");
    }

    private static void Loopback()
    {
        int port = FreePort();
        const string password = "self-test-token";

        var hello = new SubActionDef { Id = "hello", Name = "hello" };
        foreach (string input in new[] { "Path", "Method", "QueryString" })
            hello.Variables.Add(new VariableDef { Key = input, Direction = VariableDirection.input });
        foreach (string output in new[] { "RespBody", "ContentType", "StatusCode" })
            hello.Variables.Add(new VariableDef { Key = output, Direction = VariableDirection.output });
        hello.Steps.Add(Step.Of("flow.set").WithText("name", "RespBody")
            .WithText("value", "hi ${Method} ${Path}"));
        hello.Steps.Add(Step.Of("flow.set").WithText("name", "ContentType")
            .WithText("value", "text/plain; charset=utf-8"));

        var program = new ActionProgram { Name = "server.http 自测" };
        program.SubActions.Add(hello);
        program.Variables.Add(new VariableDef { Key = "requests", Type = ValueKind.number });
        program.Variables.Add(new VariableDef { Key = "port", Type = ValueKind.number });
        program.Steps.Add(Step.Of("server.http")
            .With("port", StepArg.FromNumber(port))
            .WithText("password", password)
            .WithText("routes", "^/hello$:GET:hello")
            .WithText("scope", "loopback")
            .With("timeoutMs", StepArg.FromNumber(1800))
            .Output("requests", "requests")
            .Output("port", "port"));

        ActionRunResult result = default!;
        Exception? failure = null;
        Task task = Task.Run(() =>
        {
            try { result = new ActionEngine(TestRegistry.Create(new HttpServerUnit())).Run(program); }
            catch (Exception ex) { failure = ex; }
        });

        try
        {
            string unauthorized = Request(port, "GET /hello HTTP/1.1\r\nHost: x\r\nConnection: close\r\n\r\n");
            Check.Contains(unauthorized, "401", "没有口令应 401");
            Check.Contains(unauthorized, "X-Token", "401 提示要带口令");

            string ok = Request(port,
                $"GET /hello?x=1 HTTP/1.1\r\nHost: x\r\nX-Token: {password}\r\nConnection: close\r\n\r\n");
            Check.Contains(ok, "200", "带口令应 200");
            Check.Contains(ok, "hi GET /hello", "路由应分发到本地子动作");

            string missing = Request(port,
                $"GET /nope HTTP/1.1\r\nHost: x\r\nX-Token: {password}\r\nConnection: close\r\n\r\n");
            Check.Contains(missing, "404", "未命中路由应 404");
        }
        finally
        {
            task.Wait(TimeSpan.FromSeconds(8));
        }

        Check.True(failure == null, "服务不应抛异常：" + failure);
        Check.True(result.Ok, "服务步骤应正常收尾：" + result.Error);
        Check.Equal(3d, result.Variables["requests"].AsNumber(), "应处理三次请求");
        Check.Equal((double)port, result.Variables["port"].AsNumber(), "输出实际端口");
    }

    private static string Request(int port, string request)
    {
        using var client = new TcpClient();
        Connect(client, port);
        using NetworkStream stream = client.GetStream();
        byte[] bytes = Encoding.ASCII.GetBytes(request);
        stream.Write(bytes, 0, bytes.Length);
        stream.Flush();

        using var reader = new StreamReader(stream, Encoding.UTF8, false, 8192, leaveOpen: true);
        return reader.ReadToEnd();
    }

    private static void Connect(TcpClient client, int port)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(5);
        Exception? last = null;
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                client.Connect(IPAddress.Loopback, port);
                return;
            }
            catch (SocketException ex)
            {
                last = ex;
                Thread.Sleep(30);
            }
        }

        throw last == null
            ? new ActionException($"连不上自测服务 127.0.0.1:{port}")
            : new ActionException($"连不上自测服务 127.0.0.1:{port}", last);
    }

    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }
}
