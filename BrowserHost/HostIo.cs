using System.Text.Json.Nodes;

namespace LTools.BrowserHost;

/// <summary>向浏览器（stdout）写帧。多个线程可能同时发命令响应，必须串行。</summary>
internal sealed class HostIo
{
    private readonly Stream _stdout;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public HostIo(Stream stdout) => _stdout = stdout;

    public async Task SendAsync(JsonNode node, CancellationToken token)
    {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            await LTools.Features.Browser.BrowserFrames.WriteAsync(
                    _stdout, node, token, LTools.Features.Browser.BrowserProtocol.NativeOutMaxBytes)
                .ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }
}
