namespace LTools.Core.Share;

/// <summary>浏览器连接端在主机内存里的一次连接登记（临时昵称，重启即清空）。</summary>
internal sealed class SharePeer
{
    public string ClientId { get; init; } = "";
    public string Name { get; set; } = ShareOptions.FallbackPeerName;
    public DateTime FirstSeen { get; init; }
    public DateTime LastSeen { get; set; }
}

/// <summary>
/// 连接端的临时昵称注册表：**只在内存里**（重启服务 / 退出就重置），只用于界面显示「来自谁」，
/// **绝不可作为安全认证依据**。
/// </summary>
internal sealed class SharePeerRegistry
{
    private readonly object _gate = new();
    private readonly Dictionary<string, SharePeer> _peers = new(StringComparer.Ordinal);

    /// <summary>客户端身份最多保留 64 个安全字符。</summary>
    public const int MaxClientIdLength = 64;

    /// <summary>清理持久 clientId：只留字母数字与 <c>-_.</c>，最长 64。</summary>
    public static string CleanClientId(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        var sb = new System.Text.StringBuilder(MaxClientIdLength);
        foreach (char c in raw.Trim())
        {
            if (sb.Length >= MaxClientIdLength) break;
            if (char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.') sb.Append(c);
        }
        return sb.ToString();
    }

    /// <summary>清理临时昵称：与主机端同一口径，空 / 全非法时用「未知连接端」。</summary>
    public static string CleanName(string? raw) => ShareOptions.CleanDeviceName(raw, ShareOptions.FallbackPeerName);

    /// <summary>登记 / 更新一个连接端。同一个 clientId 再来会刷新昵称与最近时间。</summary>
    public SharePeer Register(string? clientId, string? rawName)
    {
        string id = CleanClientId(clientId);
        if (id.Length == 0) id = "anonymous";

        DateTime now = DateTime.Now;
        lock (_gate)
        {
            if (!_peers.TryGetValue(id, out SharePeer? peer))
            {
                peer = new SharePeer { ClientId = id, FirstSeen = now, LastSeen = now, Name = CleanName(rawName) };
                _peers[id] = peer;
                return peer;
            }

            string name = string.IsNullOrWhiteSpace(rawName) ? peer.Name : CleanName(rawName);
            peer.Name = name;
            peer.LastSeen = now;
            return peer;
        }
    }

    /// <summary>按最近活动倒序的连接端快照。</summary>
    public IReadOnlyList<SharePeer> Snapshot()
    {
        lock (_gate)
            return _peers.Values
                .OrderByDescending(p => p.LastSeen)
                .Select(p => new SharePeer
                {
                    ClientId = p.ClientId,
                    Name = p.Name,
                    FirstSeen = p.FirstSeen,
                    LastSeen = p.LastSeen,
                })
                .ToList();
    }

    public SharePeer? Find(string clientId)
    {
        string id = CleanClientId(clientId);
        if (id.Length == 0) return null;
        lock (_gate)
            return _peers.TryGetValue(id, out SharePeer? peer) ? peer : null;
    }

    /// <summary>清空（服务重启 / 停止时调用：临时昵称不跨进程保留）。</summary>
    public void Clear()
    {
        lock (_gate) _peers.Clear();
    }
}
