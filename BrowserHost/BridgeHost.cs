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
        WriteHostFile();
        _ = Task.Run(AcceptLoopAsync);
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
            // 管道断了：LTools 会重连，帧丢掉就好。
            lock (_gate)
            {
                if (ReferenceEquals(_connected, pipe)) _connected = null;
            }
        }
    }

    private async Task AcceptLoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            var server = new NamedPipeServerStream(
                _pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);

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
            }
        }
    }

    private async Task<bool> AuthenticateAsync(NamedPipeServerStream server)
    {
        JsonNode? frame;
        try
        {
            frame = await BrowserFrames.ReadAsync(server, _cts.Token).ConfigureAwait(false);
        }
        catch
        {
            return false;
        }

        long id = frame?["id"]?.GetValue<long>() ?? 0;
        string method = frame?["method"]?.GetValue<string>() ?? "";
        string token = frame?["params"]?["token"]?.GetValue<string>() ?? "";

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

    private async Task ReadPipeLoopAsync(Stream pipe)
    {
        while (!_cts.IsCancellationRequested)
        {
            JsonNode? command = await BrowserFrames.ReadAsync(pipe, _cts.Token).ConfigureAwait(false);
            if (command == null) return;
            await _io.SendAsync(command, _cts.Token).ConfigureAwait(false);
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

        File.WriteAllText(_hostFile, node.ToJsonString());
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
