using System.Reflection;
using System.Text;
using System.Text.Json.Nodes;

namespace LTools.Features.Browser;

/// <summary>
/// BrowserHost、管道与 Native Messaging 共用的帧格式：4 字节小端长度 + UTF-8 JSON。
/// </summary>
/// <remarks>
/// 只依赖 BCL，BrowserHost 通过 <c>Compile Include</c> 链接同一份源码，两边不会出现协议漂移。
/// </remarks>
internal static class BrowserFrames
{
    /// <summary>管道 / 扩展→Host 的单帧上限；Host→扩展方向另有 1 MB 上限（见 BrowserProtocol）。</summary>
    public const int MaxBytes = 64 * 1024 * 1024;

    public static async Task<JsonNode?> ReadAsync(Stream stream, CancellationToken token)
    {
        byte[] header = new byte[4];
        int read = 0;
        while (read < header.Length)
        {
            int n = await stream.ReadAsync(header.AsMemory(read, header.Length - read), token)
                .ConfigureAwait(false);
            if (n == 0) return null;
            read += n;
        }

        int length = BitConverter.ToInt32(header, 0);
        if (length <= 0 || length > MaxBytes)
            throw new InvalidDataException($"帧长度不合法：{length}");

        byte[] payload = new byte[length];
        read = 0;
        while (read < payload.Length)
        {
            int n = await stream.ReadAsync(payload.AsMemory(read, payload.Length - read), token)
                .ConfigureAwait(false);
            if (n == 0) throw new EndOfStreamException("帧正文不完整");
            read += n;
        }

        return JsonNode.Parse(payload);
    }

    public static async Task WriteAsync(Stream stream, JsonNode node, CancellationToken token,
        int maxBytes = MaxBytes)
    {
        string json = node.ToJsonString();
        byte[] payload = Encoding.UTF8.GetBytes(json);
        if (payload.Length == 0 || payload.Length > maxBytes)
            throw new InvalidDataException(
                $"帧正文长度不合法：{payload.Length}（上限 {maxBytes}）");

        byte[] header = BitConverter.GetBytes(payload.Length);
        await stream.WriteAsync(header, token).ConfigureAwait(false);
        await stream.WriteAsync(payload, token).ConfigureAwait(false);
        await stream.FlushAsync(token).ConfigureAwait(false);
    }

    public static JsonObject Request(long id, string method, JsonNode? parameters = null) =>
        new()
        {
            ["id"] = id,
            ["method"] = method,
            // 参数可能来自重试循环里复用的同一个 JsonObject；JsonNode 只能有一个父节点，必须深拷贝。
            ["params"] = parameters?.DeepClone() ?? new JsonObject(),
        };

    public static string Version
    {
        get
        {
            AssemblyName? name = Assembly.GetExecutingAssembly().GetName();
            return name.Version?.ToString(3) ?? "0.0.0";
        }
    }
}
