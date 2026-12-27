using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LTools.Config;
using LTools.Core;
using LTools.Core.Share;
using LTools.Features;
using LTools.Features.Units.Screen;

namespace LTools.Views;

/// <summary>ShareWindow 的「刷新与行模型」部分。</summary>
public partial class ShareWindow : Window
{
    // ============ 刷新 ============

    private void Refresh()
    {
        if (_closed) return;
        SyncDiskResiduals();

        ShareOptions options = ShareServer.Options;
        bool running = ShareServer.IsRunning;
        string localName = ShareOptions.ResolveDeviceName(options.DeviceName);

        // 所有网卡的地址都列出来（服务绑的是 0.0.0.0，手机连哪块网卡都行）。
        IReadOnlyList<LanEndpoint> endpoints = ShareServer.Endpoints.Count > 0
            ? ShareServer.Endpoints
            : LanAddress.Candidates();
        LanEndpoint? endpoint = endpoints.FirstOrDefault();

        StatusDot.Fill = (Brush)FindResource(running ? "SuccessBrush" : "HintTextBrush");
        if (running)
        {
            StatusText.Text = endpoint != null
                ? $"共享中 · {endpoint.Address}:{options.Port}"
                : $"共享中 · 端口 {options.Port}";
        }
        else
        {
            StatusText.Text = string.IsNullOrWhiteSpace(ShareServer.LastError)
                ? "已关闭"
                : "启动失败：" + ShareServer.LastError;
        }

        LocalNameText.Text = $"主机：{localName}";
        ToggleBtn.Content = running ? "停止共享" : "开始共享";
        SettingsStatusText.Text = running
            ? $"正在共享 · 端口 {options.Port} · 接收方式「{ShareOptions.LabelInbound(options.Inbound)}」"
            : string.IsNullOrWhiteSpace(ShareServer.LastError)
                ? "当前未共享；点击右上角「开始共享」即可在局域网内收发。"
                : "上次启动失败：" + ShareServer.LastError;

        IReadOnlyList<string> fullUrls = Urls(options);
        string tokenPath = options.RequireToken ? "s/" + options.Token : "";
        if (_qrIndex >= endpoints.Count) _qrIndex = 0;

        List<ShareUrlRow> urls = new();
        for (int i = 0; i < endpoints.Count; i++)
        {
            string full = i < fullUrls.Count ? fullUrls[i] : endpoints[i].Url(options.Port) + tokenPath;
            urls.Add(new ShareUrlRow
            {
                Index = i,
                Url = endpoints[i].Url(options.Port),
                Token = tokenPath.Length == 0 ? "" : "/" + tokenPath,
                Full = full,
                Selected = i == _qrIndex,
                Mark = i == _qrIndex ? "●" : "○",
            });
        }

        UrlList.ItemsSource = urls;
        ShareUrlRow? qr = urls.ElementAtOrDefault(_qrIndex);
        UrlHint.Text = urls.Count == 0 ? "当前无局域网连接，请先连接网络。" : "";
        UrlHint.Visibility = urls.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        ConnStatusText.Text = running ? "共享中" : "未共享";
        MainUrlRow.Tag = _qrIndex;
        MainUrlLink.Text = qr?.Full ?? "";
        MainUrlLink.ToolTip = qr == null ? null : $"{qr.Full}\n点击设为此地址的二维码";
        MainUrlOpenBtn.CommandParameter = qr?.Full ?? "";
        MainUrlOpenBtn.IsEnabled = qr != null;
        MainUrlCopyBtn.CommandParameter = qr?.Full ?? "";
        MainUrlCopyBtn.IsEnabled = qr != null;
        BackupToggleBtn.Visibility = urls.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        BackupToggleBtn.Content = urls.Count == 0
            ? ""
            : $"{(options.RequireToken ? "需要访问令牌 · " : "")}{urls.Count} 个备用地址 {(_urlBackupOpen ? "▴" : "▾")}";
        UrlList.Visibility = _urlBackupOpen && urls.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        string qrHint = urls.Count == 0 ? "无局域网地址，请先连接网络。"
            : urls.Count > 1
                ? $"手机扫码打开共享页面 · 第 {_qrIndex + 1}/{urls.Count} 条（{endpoints[_qrIndex].Name}）· 点击切换地址"
                : "手机扫码打开共享页面";
        UpdateQr(qr?.Full ?? "", qrHint);
        UpdateQrZoom(qr?.Full, _qrIndex, urls.Count);

        TokenCheck.IsChecked = options.RequireToken;
        ResetTokenBtn.Visibility = options.RequireToken ? Visibility.Visible : Visibility.Collapsed;
        _syncingInbound = true;
        InboundAllowTab.IsChecked = options.Inbound == ShareInbound.allow;
        InboundConfirmTab.IsChecked = options.Inbound == ShareInbound.confirm;
        InboundBlockTab.IsChecked = options.Inbound == ShareInbound.block;
        _syncingInbound = false;
        InboundHint.Text = ShareOptions.DescribeInbound(options.Inbound);
        SettingsInboundText.Text = $"当前：{ShareOptions.LabelInbound(options.Inbound)}（{ShareOptions.DescribeInbound(options.Inbound)}）";

        // 正在输入时不覆盖输入框内容。
        if (!PortBox.IsKeyboardFocusWithin) PortBox.Text = options.Port.ToString();
        if (!_uploadLoaded)
        {
            SyncUploadInputs(options.MaxUploadBytes, force: true);
            _uploadLoaded = true;
        }
        else if (!_uploadDirty && !UploadEditorHasFocus() && options.MaxUploadBytes != _syncedUploadBytes)
        {
            SyncUploadInputs(options.MaxUploadBytes);
        }
        UploadLimitSummary.Text = options.MaxUploadBytes > 0
            ? $"当前：单文件上限 {ShareOptions.DescribeUploadLimit(options.MaxUploadBytes)}"
            : "当前：单文件大小不限（0 表示不限）";
        DiskFreeText.Text = DescribeInboxDiskFree(_store.InboxDir);

        string local = ShareOptions.ResolveDeviceName(options.DeviceName);
        LocalNameCurrentText.Text = string.IsNullOrWhiteSpace(options.DeviceName)
            ? $"当前：{local}（默认，使用机器名）"
            : $"当前：{local}";
        if (!LocalNameBox.IsKeyboardFocusWithin) LocalNameBox.Text = options.DeviceName;

        bool customInbox = options.InboxDir.Length > 0;
        string shownInbox = customInbox ? _store.InboxDir : "share/inbox";
        InboxKindText.Text = customInbox ? "本机 · 自定义" : "本机 · 默认";
        ResetInboxDirBtn.Visibility = customInbox ? Visibility.Visible : Visibility.Collapsed;
        InboxPathText.Text = shownInbox;
        InboxPathText.ToolTip = _store.InboxDir;
        InboxSettingsPathText.Text = _store.InboxDir;
        InboxSettingsPathText.ToolTip = _store.InboxDir;
        string inboxHint = customInbox
            ? "自定义目录：仅通过共享接收的文件会出现在列表中；目录内其他文件不会暴露给连接端。"
            : "默认位于共享区的 inbox；仅通过共享接收的文件会出现在列表中并被连接端下载。";
        InboxDirHint.Text = inboxHint;
        InboxSettingsHint.Text = inboxHint;

        RefreshLists();
    }

    private bool UploadEditorHasFocus() =>
        UploadBox.IsKeyboardFocusWithin || UploadUnitCombo.IsKeyboardFocusWithin || ApplyUploadBtn.IsKeyboardFocusWithin;

    private void SyncUploadInputs(long bytes, bool force = false)
    {
        if (_syncingLimit) return;
        if (!force && (_uploadDirty || UploadEditorHasFocus())) return;

        _syncingLimit = true;
        try
        {
            var (number, unit) = ShareOptions.FormatUploadEditor(bytes);
            int unitIndex = 0;
            for (int i = 0; i < ShareOptions.UploadUnits.Count; i++)
            {
                if (ShareOptions.UploadUnits[i] != unit) continue;
                unitIndex = i;
                break;
            }
            UploadUnitCombo.SelectedIndex = unitIndex;
            UploadBox.Text = number;
            _syncedUploadBytes = bytes;
            _uploadDirty = false;
        }
        finally
        {
            _syncingLimit = false;
        }
    }

    private static string DescribeInboxDiskFree(string inboxDir)
    {
        try
        {
            string? path = inboxDir;
            while (!string.IsNullOrEmpty(path) && !Directory.Exists(path))
            {
                string? parent = Path.GetDirectoryName(path);
                if (string.IsNullOrEmpty(parent) || string.Equals(parent, path, StringComparison.OrdinalIgnoreCase))
                    break;
                path = parent;
            }

            string? root = string.IsNullOrEmpty(path) ? null : Path.GetPathRoot(Path.GetFullPath(path));
            if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) return "所在磁盘剩余空间：未知";
            var drive = new DriveInfo(root);
            return drive.IsReady
                ? $"所在磁盘剩余空间：{ShareStore.FormatSize(drive.AvailableFreeSpace)}"
                : "所在磁盘剩余空间：未知";
        }
        catch
        {
            return "所在磁盘剩余空间：未知";
        }
    }

    private void RefreshLists()
    {
        IReadOnlyList<ShareItem> items = _store.Items();
        IReadOnlyList<ShareInboxFile> inbox = _store.Inbox();

        string inboxDir = _store.InboxDir;
        if (!string.Equals(_knownInboxDir, inboxDir, StringComparison.OrdinalIgnoreCase))
        {
            _knownInboxDir = inboxDir;
            _knownInbox = null;   // 换目录后重新建基线，不把新目录既有条目当成刚收到
        }

        string signature = inboxDir + "#"
            + string.Join("|", items.Select(i => i.Id + (i.Exists ? "+" : "-")))
            + "#" + string.Join("|", inbox.Select(f => f.Name + f.Size + f.Modified.Ticks + f.FromName + f.FromClientId));
        if (signature == _listSignature) return;
        _listSignature = signature;

        OutTitle.Text = $"发送 {items.Count} 项";
        OutList.ItemsSource = items.Reverse().Select(ToRow).ToList();
        OutEmptyPanel.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        InTitle.Text = $"接收 {inbox.Count} 项";
        InList.ItemsSource = inbox.Reverse().Select(ToInboxRow).ToList();
        InEmptyPanel.Visibility = inbox.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        NoticeNewInbox(inbox);
        SyncPickedRows();
        SyncBatchButtons();
    }

    private void NoticeNewInbox(IReadOnlyList<ShareInboxFile> inbox)
    {
        var keys = new HashSet<string>(
            inbox.Select(f => f.Name + "|" + (f.ReceivedAt ?? f.Modified).Ticks),
            StringComparer.Ordinal);
        if (_knownInbox == null)
        {
            _knownInbox = keys;
            return;
        }

        var fresh = inbox
            .Where(f => !_knownInbox.Contains(f.Name + "|" + (f.ReceivedAt ?? f.Modified).Ticks))
            .Where(f => !ConsumeSuppressedInboxNotice(f.Name))
            .ToList();
        _knownInbox = keys;
        if (fresh.Count == 0) return;

        ShareInboxFile first = fresh[0];
        string message = fresh.Count == 1
            ? $"已接收来自「{first.FromName}」的 {first.Name}"
            : $"已接收 {fresh.Count} 项（来自「{first.FromName}」等），最新：{first.Name}";
        _lastInboxNotice = message;
        ToastService.Show(message, "接收", ToastService.DefaultDurationMs, ToastKind.success,
            key: "share:received", onClick: OpenInboxDir, actionText: "打开接收目录");
    }

    private void UpdateQr(string url, string hint)
    {
        if (string.IsNullOrEmpty(url))
        {
            _qrUrl = "";
            QrImage.Source = null;
            QrZoomImage.Source = null;
            QrHint.Text = "无局域网地址，请先连接网络。";
            return;
        }

        if (url != _qrUrl)
        {
            _qrUrl = url;

            try
            {
                using System.Drawing.Bitmap bitmap = QrCodeAlgorithms.Generate(url, 360, 2, "M");
                using var stream = new MemoryStream();
                bitmap.Save(stream, System.Drawing.Imaging.ImageFormat.Png);
                stream.Position = 0;

                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.StreamSource = stream;
                image.EndInit();
                image.Freeze();

                QrImage.Source = image;
                QrZoomImage.Source = image;
            }
            catch (Exception ex)
            {
                QrImage.Source = null;
                QrZoomImage.Source = null;
                QrHint.Text = "二维码生成失败：" + ex.Message;
                return;
            }
        }

        QrHint.Text = hint;
    }

    private void UpdateQrZoom(string? full, int index, int count)
    {
        QrZoomIndexText.Text = count > 0 ? $"第 {index + 1}/{count} 条" : "";
        QrZoomUrl.Text = string.IsNullOrEmpty(full) ? "当前无局域网地址" : full;
        QrZoomUrl.ToolTip = string.IsNullOrEmpty(full) ? null : full;
        QrZoomSwitchBtn.IsEnabled = count > 1;
        QrZoomOpenBtn.CommandParameter = full ?? "";
        QrZoomOpenBtn.IsEnabled = !string.IsNullOrEmpty(full);
        QrZoomCopyBtn.CommandParameter = full ?? "";
        QrZoomCopyBtn.IsEnabled = !string.IsNullOrEmpty(full);
        QrZoomBtn.IsEnabled = !string.IsNullOrEmpty(full);
    }

    private ShareItemRow ToRow(ShareItem item)
    {
        bool isText = item.Exists && item.Mime.StartsWith("text/", StringComparison.OrdinalIgnoreCase);
        string kind = item.Mime.StartsWith("image/", StringComparison.OrdinalIgnoreCase) ? "图片"
            : item.Mime.StartsWith("text/", StringComparison.OrdinalIgnoreCase) ? "文本"
            : "文件";

        return new ShareItemRow
        {
            Key = "item:" + item.Id,
            Path = item.Path,
            Name = item.Name,
            Glyph = Glyph(item),
            Body = isText ? PreviewOf(item.Path) : "",
            Meta = !item.Exists
                ? "已失效 · 原文件不存在"
                : isText
                    ? $"文本 · {When(item.AddedAt)} · {ShareStore.FormatSize(item.Size)}"
                    : $"{kind} · {When(item.AddedAt)} · {ShareStore.FormatSize(item.Size)} · {(item.Copied ? "副本" : "原地")}",
            Tip = !item.Exists
                ? "原文件已被移动或删除"
                : isText ? "双击查看全文" : "双击打开位置",
            Action1 = isText ? "复制" : "打开文件",
            Action1Tip = !item.Exists ? "原文件不存在"
                : isText ? "复制这段文本到剪贴板" : "使用默认程序打开此文件",
            Action2 = isText ? "查看" : "复制路径",
            Action2Tip = isText ? "打开只读窗口查看全文" : "复制文件的完整路径",
            SaveVisibility = Visibility.Collapsed,
            IsText = isText,
            Stale = !item.Exists,
            IsInbox = false,
            PickVisibility = _batchOut ? Visibility.Visible : Visibility.Collapsed,
        };
    }

    private ShareItemRow ToInboxRow(ShareInboxFile file)
    {
        bool isText = IsTextName(file.Name);
        string path = Path.Combine(_store.InboxDir, file.Name);
        string from = string.IsNullOrWhiteSpace(file.FromName) ? ShareOptions.FallbackPeerName : file.FromName;

        return new ShareItemRow
        {
            Key = "inbox:" + file.Name,
            Path = path,
            Name = file.Name,
            Glyph = Glyph(file.Name),
            Body = isText ? PreviewOf(path) : "",
            Meta = isText
                ? $"来自 {from} · 文本 · {When(file.Modified)} · {ShareStore.FormatSize(file.Size)}"
                : $"来自 {from} · 文件 · {When(file.Modified)} · {ShareStore.FormatSize(file.Size)}",
            Tip = isText ? "双击查看全文" : "双击打开位置",
            Action1 = isText ? "复制" : "打开文件",
            Action1Tip = isText ? "复制这段文本到剪贴板" : "使用默认程序打开此文件",
            Action2 = "查看",
            Action2Tip = "打开只读窗口查看全文",
            Action2Visibility = isText ? Visibility.Visible : Visibility.Collapsed,
            SaveVisibility = Visibility.Visible,
            IsText = isText,
            IsInbox = true,
            PickVisibility = _batchIn ? Visibility.Visible : Visibility.Collapsed,
        };
    }

    /// <summary>时间短写法：今天只给 HH:mm，跨天补 MM-dd（发送 / 接收行共用）。</summary>
    private static string When(DateTime time) =>
        time.Date == DateTime.Today ? time.ToString("HH:mm") : time.ToString("MM-dd HH:mm");

    /// <summary>文字条目的正文预览（只读开头一段，铺两行）。</summary>
    private string PreviewOf(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists) return "";

            if (_previews.TryGetValue(path, out var cached)
                && cached.Stamp == info.LastWriteTimeUtc && cached.Size == info.Length)
            {
                return cached.Text;
            }

            string head;
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var reader = new StreamReader(stream, System.Text.Encoding.UTF8, detectEncodingFromByteOrderMarks: true))
            {
                var buffer = new char[600];
                int read = reader.ReadBlock(buffer, 0, buffer.Length);
                head = new string(buffer, 0, read);
            }

            string text = Collapse(head, 160);
            _previews[path] = (info.LastWriteTimeUtc, info.Length, text);
            return text;
        }
        catch
        {
            return "";
        }
    }

    private static string Collapse(string text, int limit)
    {
        string flat = System.Text.RegularExpressions.Regex.Replace(text, @"\s+", " ").Trim();
        if (flat.Length == 0) return "";
        return flat.Length <= limit ? flat : flat[..limit] + "…";
    }

    private static string Glyph(ShareItem item) =>
        item.Mime.StartsWith("image/", StringComparison.OrdinalIgnoreCase) ? "图"
        : item.Mime.StartsWith("text/", StringComparison.OrdinalIgnoreCase) ? "文"
        : Glyph(item.Name);

    private static string Glyph(string name)
    {
        string ext = Path.GetExtension(name).TrimStart('.');
        return ext.Length == 0 ? "件" : ext[..Math.Min(3, ext.Length)].ToUpperInvariant();
    }
}
