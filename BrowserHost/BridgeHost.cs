using System.IO.Pipes;
using System.Text.Json.Nodes;
using LTools.Features.Browser;

namespace LTools.BrowserHost;

/// <summary>
/// 管道服务端：等 LTools 连接，校验 token，双向转发。
/// </summary>
/// <remarks>
/// 管道只允许一个 LTools 连接，但允许断开后重连（LTools 重启 / 崩溃恢复）。
/// 扩展消息在没人连着时直接丢弃：命令都是 LTools 发起的，重连后重发即可。
/// </remarks>
internal sealed class BridgeHost : IDisposable
{
    private readonly string _dataRoot;
    private readonly string _browser;
    private readonly string _profile;
    private readonly string _extensionVersion;
    private readonly HostIo _io;

    private readonly string _pipeName;
    private readonly string _token;
    private readonly string _hostFile;

    private readonly CancellationTokenSource _cts = new();
    private readonly object _gate = new();
    private readonly SemaphoreSlim _writeGate = new(1, 1);

    private NamedPipeServerStream? _connected;
    private int _stopped;

    public BridgeHost(string dataRoot, string browser, string profile,
        string extensionVersion, HostIo io)
    {
        _dataRoot = dataRoot;
        _browser = browser;
        _profile = profile;
        _extensionVersion = extensionVersion;
        _io = io;

        _pipeName = BrowserProtocol.PipePrefix + "." + Environment.ProcessId + "." +
            Guid.NewGuid().ToString("N")[..8];
        _token = Guid.NewGuid().ToString("N");
        _hostFile = Path.Combine(dataRoot, BrowserProtocol.HostsFolder, Environment.ProcessId + ".json");
    }

    public void Start()
    {
        Directory.CreateDirectory(Path.Combine(_dataRoot, BrowserProtocol.HostsFolder));
        // 扩展只知道 native port 通不通；把 Host / 浏览器 / LTools 状态回给它，popup 才不是假状态。
        _ = SendStatusAsync("hello.ack");
        // 发现文件由 accept 循环在管道创建之后写：扫描方不会在管道还没监听时连上来。
        _ = Task.Run(AcceptLoopAsync);
    }

    private async Task SendStatusAsync(string method)
    {
        bool ltools;
        lock (_gate) ltools = _connected != null;
        try
        {
            await _io.SendAsync(new JsonObject
            {
                ["method"] = method,
                ["params"] = new JsonObject
                {
                    ["host"] = BrowserProtocol.HostVersion,
                    ["browser"] = _browser,
                    ["profile"] = _profile,
                    ["ltools"] = ltools,
                },
            }, _cts.Token).ConfigureAwait(false);
        }
        catch
        {
            // stdout 已关闭（浏览器退出 / 扩展重载）：状态消息没人收，正常。
        }
    }

    /// <summary>扩展来的帧（stdin 线程）：只转发，不解析。</summary>
    public void ForwardFromExtension(JsonNode frame)
    {
        if (Volatile.Read(ref _stopped) != 0) return;

        NamedPipeServerStream? pipe;
        lock (_gate) pipe = _connected;
        if (pipe == null) return;

        try
        {
            _writeGate.Wait();
            try
            {
                BrowserFrames.WriteAsync(pipe, frame, _cts.Token).GetAwaiter().GetResult();
            }
            finally
            {
                _writeGate.Release();
            }
        }
        catch
        {
            // 管道断了 / 写不出去：清掉连接并关闭它，让 LTools 立刻看到断线并重连，
            // 而不是留着一条「能写进去但回包永远丢失」的假活管道。
            lock (_gate)
            {
                if (ReferenceEquals(_connected, pipe)) _connected = null;
            }
            try { pipe.Dispose(); } catch { /* 已经断了 */ }
        }
    }

    private async Task AcceptLoopAsync()
    {
        bool wroteHostFile = false;
        while (!_cts.IsCancellationRequested)
        {
            var server = new NamedPipeServerStream(
                _pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);

            if (!wroteHostFile)
            {
                try { WriteHostFile(); }
                catch (Exception ex) { Console.Error.WriteLine("[LTools.BrowserHost] 写发现文件失败：" + ex.Message); }
                wroteHostFile = true;
            }

            try
            {
                await server.WaitForConnectionAsync(_cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                server.Dispose();
                break;
            }
            catch (Exception)
            {
                server.Dispose();
                await Task.Delay(200, _cts.Token).ConfigureAwait(false);
                continue;
            }

            if (!await AuthenticateAsync(server).ConfigureAwait(false))
            {
                server.Dispose();
                continue;
            }

            lock (_gate) _connected = server;
            _ = SendStatusAsync("bridge.status");
            try
            {
                await ReadPipeLoopAsync(server).ConfigureAwait(false);
            }
            catch
            {
                // 断开：继续接受下一次连接。
            }
            finally
            {
                lock (_gate)
                {
                    if (ReferenceEquals(_connected, server)) _connected = null;
                }
                server.Dispose();
                _ = SendStatusAsync("bridge.status");
            }
        }
    }

    private async Task<bool> AuthenticateAsync(NamedPipeServerStream server)
    {
        try
        {
            JsonNode? frame = await BrowserFrames.ReadAsync(server, _cts.Token).ConfigureAwait(false);
            if (frame is not JsonObject item) return false;

            long id = item["id"] is JsonValue idValue && idValue.TryGetValue(out long parsedId)
                ? parsedId
                : 0;
            string method = item["method"] is JsonValue methodValue &&
                            methodValue.TryGetValue(out string? parsedMethod)
                ? parsedMethod ?? ""
                : "";
            string token = item["params"] is JsonObject parameters &&
                           parameters["token"] is JsonValue tokenValue &&
                           tokenValue.TryGetValue(out string? parsedToken)
                ? parsedToken ?? ""
                : "";

            if (method != "auth" || token != _token)
            {
                await ReplyAsync(server, new JsonObject
                {
                    ["id"] = id,
                    ["ok"] = false,
                    ["error"] = new JsonObject
                    {
                        ["code"] = "precondition",
                        ["message"] = "浏览器桥认证失败",
                    },
                }).ConfigureAwait(false);
                return false;
            }

            await ReplyAsync(server, new JsonObject
            {
                ["id"] = id,
                ["ok"] = true,
                ["result"] = new JsonObject
                {
                    ["host"] = BrowserProtocol.HostVersion,
                    ["browser"] = _browser,
                    ["profile"] = _profile,
                    ["extension"] = _extensionVersion,
                },
            }).ConfigureAwait(false);
            return true;
        }
        catch
        {
            // 畸形帧 / 客户端提前断开 / 写认证回复失败：只丢这一条连接，accept 循环必须活着。
            return false;
        }
    }

    private async Task ReadPipeLoopAsync(Stream pipe)
    {
        while (!_cts.IsCancellationRequested)
        {
            JsonNode? command = await BrowserFrames.ReadAsync(pipe, _cts.Token).ConfigureAwait(false);
            if (command == null) return;

            try
            {
                await _io.SendAsync(command, _cts.Token).ConfigureAwait(false);
            }
            catch (InvalidDataException ex)
            {
                // host→扩展方向浏览器只收 1 MB：超限时别把 Host 写死，给 LTools 一个明确错误。
                long id = command["id"] is JsonValue value && value.TryGetValue(out long parsed)
                    ? parsed
                    : 0;
                await ReplyAsync(pipe, new JsonObject
                {
                    ["id"] = id,
                    ["ok"] = false,
                    ["error"] = new JsonObject
                    {
                        ["code"] = "precondition",
                        ["message"] = "命令超过浏览器 Native Messaging 1 MB 上限：" + ex.Message,
                    },
                }).ConfigureAwait(false);
            }
        }
    }

    private static Task ReplyAsync(Stream stream, JsonNode node) =>
        BrowserFrames.WriteAsync(stream, node, CancellationToken.None);

    private void WriteHostFile()
    {
        var node = new JsonObject
        {
            ["pid"] = Environment.ProcessId,
            ["pipe"] = _pipeName,
            ["token"] = _token,
            ["browser"] = _browser,
            ["profile"] = _profile,
            ["version"] = BrowserProtocol.HostVersion,
            ["extension"] = _extensionVersion,
            ["started"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
        };

        // 临时文件 + 换名：扫描方永远读不到半截 JSON。
        string temp = _hostFile + ".tmp";
        File.WriteAllText(temp, node.ToJsonString());
        File.Move(temp, _hostFile, overwrite: true);
    }

    public void Stop()
    {
        if (Interlocked.Exchange(ref _stopped, 1) != 0) return;

        try { _cts.Cancel(); } catch { /* 已释放 */ }

        lock (_gate)
        {
            try { _connected?.Dispose(); } catch { /* 已断开 */ }
            _connected = null;
        }

        try { File.Delete(_hostFile); } catch { /* 文件可能已不在 */ }
    }

    public void Dispose()
    {
        Stop();
        _cts.Dispose();
        _writeGate.Dispose();
    }
}
