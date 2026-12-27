using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using LTools.Core;
using LTools.Core.Share;

namespace LTools.Views;

/// <summary>传输卡片的一行（绑定到 XAML 的 TransferList）。</summary>
internal sealed class ShareTransferRow : INotifyPropertyChanged
{
    private string _kindGlyph = "收";
    private string _name = "";
    private string _title = "";
    private string _statusLine = "";
    private string _etaLine = "";
    private string _bytesLine = "";
    private double _percent;
    private string _cancelText = "取消";
    private bool _cancelEnabled = true;
    private string _cancelTooltip = "取消此传输任务";
    private string _errorLine = "";
    private Visibility _errorVisibility = Visibility.Collapsed;

    public ShareTransferRow(string id, ShareTransferKind kind)
    {
        Id = id;
        Kind = kind;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Id { get; }
    public ShareTransferKind Kind { get; }

    public string KindGlyph { get => _kindGlyph; private set => Set(ref _kindGlyph, value); }
    public string Name { get => _name; private set => Set(ref _name, value); }
    public string Title { get => _title; private set => Set(ref _title, value); }
    public string StatusLine { get => _statusLine; private set => Set(ref _statusLine, value); }
    public string EtaLine { get => _etaLine; private set => Set(ref _etaLine, value); }
    public string BytesLine { get => _bytesLine; private set => Set(ref _bytesLine, value); }
    public double Percent { get => _percent; private set => Set(ref _percent, value); }
    public string CancelText { get => _cancelText; private set => Set(ref _cancelText, value); }
    public bool CancelEnabled { get => _cancelEnabled; private set => Set(ref _cancelEnabled, value); }
    public string CancelTooltip { get => _cancelTooltip; private set => Set(ref _cancelTooltip, value); }
    public string ErrorLine { get => _errorLine; private set => Set(ref _errorLine, value); }
    public Visibility ErrorVisibility { get => _errorVisibility; private set => Set(ref _errorVisibility, value); }

    public void Update(ShareTransferSnapshot s)
    {
        string kindLabel = s.Kind switch
        {
            ShareTransferKind.Receive => "接收",
            ShareTransferKind.Send => "发送",
            _ => "另存为",
        };
        string action = s.Kind switch
        {
            ShareTransferKind.Receive => "正在接收",
            ShareTransferKind.Send => "正在发送",
            _ => "正在另存为",
        };
        string peer = string.IsNullOrWhiteSpace(s.PeerName) ? ShareOptions.FallbackPeerName : s.PeerName;
        KindGlyph = s.Kind switch
        {
            ShareTransferKind.Receive => "收",
            ShareTransferKind.Send => "发",
            _ => "存",
        };
        Name = s.Name;
        Title = s.Kind switch
        {
            ShareTransferKind.Receive => $"{kindLabel} · {s.Name} · 来自 {peer}",
            ShareTransferKind.Send => $"{kindLabel} · {s.Name} · 发送给 {peer}",
            _ => $"{kindLabel} · {s.Name} · 本机",
        };

        bool cancelling = s.State == ShareTransferState.Cancelling;
        bool cleaning = s.State == ShareTransferState.Cleaning;
        bool residual = s.State == ShareTransferState.Residual;
        bool interrupted = s.State == ShareTransferState.Interrupted;
        if (residual)
            StatusLine = s.DiskResidual ? "残留分片待清理" : "已取消 · 残留文件待删除";
        else if (cleaning)
            StatusLine = s.DiskResidual ? "正在清理残留分片…" : "正在删除残留文件…";
        else if (cancelling)
            StatusLine = "正在取消…";
        else if (interrupted)
        {
            StatusLine = s.Error == "storage"
                ? "接收失败 · 等待续传或清理"
                : s.CancelReason switch
                {
                    ShareTransferCancelReason.Peer => "发送方已取消 · 等待续传或清理",
                    ShareTransferCancelReason.Disconnected => "连接已断开 · 等待续传或清理",
                    ShareTransferCancelReason.Timeout => "长时间未继续传输 · 等待续传或清理",
                    _ => "已中断 · 等待续传或清理",
                };
        }
        else
            StatusLine = $"{action} · {ShareTransferMath.FormatSpeed(s.SpeedBytesPerSec)}";

        EtaLine = cancelling || cleaning || residual || interrupted
            ? ""
            : s.EtaSeconds == null
                ? "计算中"
                : s.EtaSeconds <= 0
                    ? "即将完成"
                    : "还剩 " + ShareTransferMath.FormatEta(s.EtaSeconds);
        BytesLine = FormatBytesRatio(s.DoneBytes, s.TotalBytes);

        Percent = s.Percent;
        if (interrupted)
            CancelText = "清理已传分片";
        else if (residual)
            CancelText = "删除残留文件";
        else if (cleaning)
            CancelText = "正在删除…";
        else
            CancelText = s.State == ShareTransferState.Active ? "取消" : "取消中…";
        CancelEnabled = interrupted || residual || s.State == ShareTransferState.Active;
        CancelTooltip = interrupted
            ? "清理主机上的已传分片；之后连接端需重新发送该文件"
            : residual
                ? "重试删除未完成的残留文件"
                : "取消此传输任务";
        string errorText = interrupted && s.Error == "storage" ? "磁盘写入失败，已保留已传分片" : s.Error;
        ErrorLine = errorText;
        ErrorVisibility = string.IsNullOrWhiteSpace(errorText) ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>已传 / 总量，共用最大单位（如 <c>340 / 500 MB</c>）。</summary>
    private static string FormatBytesRatio(long done, long total)
    {
        if (total <= 0) return ShareStore.FormatSize(done);
        (string Unit, double Factor)[] units =
        [
            ("TB", 1024d * 1024 * 1024 * 1024),
            ("GB", 1024d * 1024 * 1024),
            ("MB", 1024d * 1024),
            ("KB", 1024d),
            ("B", 1d),
        ];
        string unit = "B";
        double factor = 1;
        foreach (var (u, f) in units)
        {
            if (total < f) continue;
            unit = u;
            factor = f;
            break;
        }
        string d = (done / factor).ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
        string t = (total / factor).ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
        return $"{d} / {t} {unit}";
    }

    private void Set<T>(ref T field, T value, [System.Runtime.CompilerServices.CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}

/// <summary>ShareWindow 的「传输任务卡片」部分：进度 / 速度 / 剩余时间 / 取消与终态提示。</summary>
public partial class ShareWindow : Window
{
    private readonly List<ShareTransferRow> _transferRows = new();
    private string _transferSignature = "";
    private readonly object _inboxNoticeLock = new();
    private readonly HashSet<string> _suppressedInboxNames = new(StringComparer.OrdinalIgnoreCase);

    private void HookTransfers()
    {
        SyncDiskResiduals();
        ShareTransfers.Default.Changed += OnTransfersChanged;
        ShareTransfers.Default.Finished += OnTransferFinished;
        UpdateTransferCard();
    }

    private static void SyncDiskResiduals()
    {
        try { ShareTransfers.Default.SyncDiskResiduals(ShareStore.Default.PartialDir); }
        catch { /* 磁盘扫描失败不影响传输卡片 */ }
    }

    private void UnhookTransfers()
    {
        ShareTransfers.Default.Changed -= OnTransfersChanged;
        ShareTransfers.Default.Finished -= OnTransferFinished;
    }

    private void OnTransfersChanged()
    {
        if (_closed) return;
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(UpdateTransferCard));
            return;
        }
        UpdateTransferCard();
    }

    private void UpdateTransferCard()
    {
        if (_closed) return;
        IReadOnlyList<ShareTransferSnapshot> snapshots = ShareTransfers.Default.Snapshot();
        string signature = string.Join("|", snapshots.Select(s => s.Id + ":" + (int)s.Kind));
        if (!string.Equals(signature, _transferSignature, StringComparison.Ordinal))
        {
            _transferSignature = signature;
            _transferRows.Clear();
            foreach (ShareTransferSnapshot snapshot in snapshots)
                _transferRows.Add(new ShareTransferRow(snapshot.Id, snapshot.Kind));
            TransferList.ItemsSource = null;
            TransferList.ItemsSource = _transferRows;
        }

        for (int i = 0; i < snapshots.Count && i < _transferRows.Count; i++)
            _transferRows[i].Update(snapshots[i]);

        bool empty = snapshots.Count == 0;
        int activeCount = snapshots.Count(s => s.State is ShareTransferState.Active or ShareTransferState.Cancelling);
        int interruptedCount = snapshots.Count(s => s.State == ShareTransferState.Interrupted);
        int residualCount = snapshots.Count(s => s.State is ShareTransferState.Residual or ShareTransferState.Cleaning);
        TransferCountText.Text = $"{activeCount} 个进行中";
        var notes = new List<string>();
        if (interruptedCount > 0) notes.Add($"待续传 {interruptedCount} 项");
        if (residualCount > 0) notes.Add($"残留文件待删除 {residualCount} 项");
        TransferResidualText.Text = string.Join(" · ", notes);
        TransferResidualText.Visibility = notes.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        TransferEmptyText.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        TransferScroll.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
    }

    private void CancelTransfer_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { CommandParameter: string id }) return;
        ShareTransferSnapshot? task = ShareTransfers.Default.Snapshot().FirstOrDefault(t => t.Id == id);
        if (task == null) return;
        if (task.State == ShareTransferState.Interrupted)
        {
            if (ShareTransfers.Default.CleanupInterruptedReceive(id))
                ToastService.Show($"正在清理已传分片「{task.Name}」…", "传输", 1800, ToastKind.info, key: "share:tx:" + id);
            return;
        }
        if (task.State == ShareTransferState.Residual)
        {
            if (ShareTransfers.Default.RetryResidualCleanup(id))
                ToastService.Show($"正在删除残留文件「{task.Name}」…", "传输", 1800, ToastKind.info, key: "share:tx:" + id);
            return;
        }
        if (task.State != ShareTransferState.Active) return;
        if (ShareTransfers.Default.Cancel(id))
        {
            ToastService.Show($"正在取消「{task.Name}」…", "传输", 1800, ToastKind.info, key: "share:tx:" + id);
        }
    }

    private void OnTransferFinished(ShareTransferSnapshot task)
    {
        // 另存为任务自行提示（含「打开所在位置」动作），不依赖窗口仍在。
        if (task.Kind == ShareTransferKind.SaveAs) return;

        string name = task.Name;
        string peer = string.IsNullOrWhiteSpace(task.PeerName) ? ShareOptions.FallbackPeerName : task.PeerName;

        if (task.Kind == ShareTransferKind.Receive)
        {
            if (task.State == ShareTransferState.Completed)
            {
                lock (_inboxNoticeLock) _suppressedInboxNames.Add(name);
                ToastService.Show($"已接收来自「{peer}」的 {name}", "接收", 3600, ToastKind.success,
                    key: "share:received", onClick: OpenInboxDir, actionText: "打开接收目录");
            }
            else if (task.State == ShareTransferState.Cancelled)
            {
                string message = task.Error == "split_cleaned"
                    ? $"已清理已传分片「{name}」"
                    : task.Error == "residual_removed"
                        ? $"已删除残留文件「{name}」"
                        : task.CancelReason switch
                        {
                            ShareTransferCancelReason.Peer => $"连接端已取消发送「{name}」",
                            ShareTransferCancelReason.Disconnected => $"连接端连接已断开，已取消接收「{name}」",
                            ShareTransferCancelReason.Timeout => $"连接端长时间未继续传输，已取消接收「{name}」",
                            _ => $"已取消接收「{name}」",
                        };
                ToastService.Show(message, "接收", 3200, ToastKind.warning,
                    key: "share:tx:" + task.Id);
            }
            else if (task.State == ShareTransferState.Interrupted)
            {
                string message = task.Error == "storage"
                    ? $"接收「{name}」失败：磁盘写入失败，已保留已传分片"
                    : task.CancelReason switch
                    {
                        ShareTransferCancelReason.Peer => $"连接端已取消发送「{name}」，已保留已传分片",
                        ShareTransferCancelReason.Disconnected => $"连接端连接已断开，已保留「{name}」的已传分片",
                        ShareTransferCancelReason.Timeout => $"连接端长时间未继续传输，已保留「{name}」的已传分片",
                        _ => $"接收「{name}」已中断，已保留已传分片",
                    };
                ToastService.Show(message, "接收", ToastService.LongMs,
                    task.Error == "storage" ? ToastKind.error : ToastKind.warning, key: "share:tx:" + task.Id);
            }
            else if (task.State == ShareTransferState.Residual)
            {
                string detail = string.IsNullOrWhiteSpace(task.Error) ? "文件仍被占用或无法删除" : task.Error;
                string message = task.DiskResidual
                    ? $"残留分片「{name}」未删除：{detail}，可点击「删除残留文件」重试"
                    : $"接收「{name}」未完成，残留文件未删除：{detail}";
                ToastService.Show(message, "接收", ToastService.LongMs, ToastKind.warning,
                    key: "share:tx:" + task.Id);
            }
            else if (task.State == ShareTransferState.Failed)
            {
                ToastService.Show($"接收「{name}」失败：{DescribeTransferError(task.Error)}", "接收",
                    ToastService.LongMs, ToastKind.error, key: "share:tx:" + task.Id);
            }
            return;
        }

        if (task.Kind == ShareTransferKind.Send)
        {
            if (task.State == ShareTransferState.Completed)
            {
                ToastService.Show($"已发送给 {peer}：{name}", "发送", 2800, ToastKind.success,
                    key: "share:tx:" + task.Id);
            }
            else if (task.State == ShareTransferState.Cancelled)
            {
                string message = task.CancelReason == ShareTransferCancelReason.Disconnected
                    ? $"连接端连接已断开，已取消发送「{name}」"
                    : $"已取消发送「{name}」";
                ToastService.Show(message, "发送", 3200, ToastKind.warning,
                    key: "share:tx:" + task.Id);
            }
            else if (task.State == ShareTransferState.Failed)
            {
                ToastService.Show($"发送「{name}」失败：{DescribeTransferError(task.Error)}", "发送",
                    ToastService.LongMs, ToastKind.error, key: "share:tx:" + task.Id);
            }
        }
    }

    private bool ConsumeSuppressedInboxNotice(string name)
    {
        lock (_inboxNoticeLock) return _suppressedInboxNames.Remove(name);
    }

    private static string DescribeTransferError(string error) => error switch
    {
        "storage" => "磁盘空间不足",
        "size_mismatch" => "文件大小不符",
        "checksum" => "文件校验失败",
        "not_found" => "临时文件不存在",
        "cancelled" => "已取消",
        "" => "未知原因",
        _ => error,
    };
}
