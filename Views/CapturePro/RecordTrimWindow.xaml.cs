using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LTools.Core;
using LTools.Features.CapturePro;
using Microsoft.Win32;

namespace LTools.Views.CapturePro;

/// <summary>
/// 录完之后的裁剪 / 倍速窗口：预览 + 一条轨道 + 一条动作栏，剪辑方式照剪映。
/// </summary>
/// <remarks>
/// <para>
/// 轨道上是一段段「保留」的片段（<see cref="TrimTimeline"/>）：点「分割」在游标处切开、
/// 点一段选中、按 Delete 删掉（后面的段接上来）。轨道时长 = 各段之和，被删掉的部分就是
/// 轨道上的缝；导出的 <c>cuts</c> 由 <see cref="TrimTimeline.DeletedRanges"/> 给出。
/// </para>
/// <para>
/// 导出**永远写新文件**，原片不动；导出期间按钮禁用并显示「正在导出…」，
/// 失败只写状态行（不弹模态框，用户可以改一下再试）。
/// </para>
/// </remarks>
public partial class RecordTrimWindow : Window
{
    /// <summary>动作栏上的倍速胶囊；其余档位收在「更多」里。</summary>
    private static readonly double[] Pills = { 0.5, 1.0, 1.5, 2.0 };

    private readonly CaptureEntry _entry;
    private readonly DispatcherTimer _timer;
    private readonly DispatcherTimer _scrubTimer;

    /// <summary>撤销栈（时间轴 + 选中段快照；最多 20 步）。</summary>
    private readonly List<EditState> _undo = new();

    /// <summary>撤销栈里的一步：删段 / 分割会改变段号，撤销要连选中一起还原。</summary>
    private readonly record struct EditState(TrimTimeline Timeline, int Selected);

    private readonly List<Image> _frames = new();

    /// <summary>缩略图缓存：按原片毫秒（50ms 对齐）存，切段 / 删段后不用重取。</summary>
    private readonly Dictionary<int, BitmapSource> _frameCache = new();

    private TrimTimeline _timeline = TrimTimeline.Empty;

    /// <summary>选中的段（-1 = 没选）。</summary>
    private int _selected = -1;

    private double _speed = 1.0;
    private bool _hasAudio;
    private bool _ready;
    private bool _playing;
    private bool _busy;
    private bool _canExport;
    private bool _inUpdate;

    private int _playheadMs;

    /// <summary>等落地的那一帧（毫秒）；null = 没有排队的定位。</summary>
    private int? _scrubTarget;

    /// <summary>预览「打开超时」看门狗：4 秒还没 MediaOpened 就把原因写出来。</summary>
    private DispatcherTimer? _openWatchdog;

    private CancellationTokenSource? _stripCts;

    /// <summary>缩略图刷新代次：切段 / 删段后旧的取帧结果要丢掉。</summary>
    private int _stripGeneration;

    /// <summary>最近碰过的抓手：方向键微调它，而不是播放头。</summary>
    private Thumb? _focusGrip;

    /// <summary>成品尺寸（以文件为准，读不出来退回采集历史里记的）。</summary>
    private int _width;
    private int _height;

    internal RecordTrimWindow(CaptureEntry entry)
    {
        InitializeComponent();

        _entry = entry;

        _timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(50) };
        _timer.Tick += (_, _) => SyncPlayhead();

        // 拖抓手时每 70ms 才把一次定位交给 MediaElement：连续设 Position 会被它丢掉，
        // 最后停在拖之前的那一帧（「抓手拖了但画面不动」）。
        _scrubTimer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(70) };
        _scrubTimer.Tick += (_, _) => FlushScrub();

        foreach (string label in RecordTrim.SizeLabels) SizeBox.Items.Add(label);
        SizeBox.SelectedIndex = 0;

        BuildSpeedUi();

        for (int i = 0; i < RecordFilmstrip.Count; i++)
        {
            var frame = new Image { Stretch = Stretch.UniformToFill, Margin = new Thickness(0, 0, 1, 0) };
            _frames.Add(frame);
            Strip.Children.Add(frame);
        }

        _timeline = TrimTimeline.FromRange(Math.Max(0, entry.DurationMs), 0, Math.Max(0, entry.DurationMs));

        Loaded += Window_Loaded;
        Closed += Window_Closed;
        PreviewKeyDown += Window_PreviewKeyDown;

        SetBusy(false);
    }

    private string PathOfEntry => CaptureCatalog.FilePath(_entry);

    // ============ 打开 ============

    private void Window_Loaded(object sender, RoutedEventArgs e)
    {
        string path = PathOfEntry;
        if (!File.Exists(path))
        {
            PreviewHint.Text = "原片不在了：" + path;
            _canExport = false;
            SetBusy(false);
            ShowStatus("原片不在了，没法裁剪：" + path);
            LayoutTrack();
            return;
        }

        PreviewHint.Text = "正在打开视频…";

        // 必须停在 Manual 上（Pause 状态下 WPF 禁止 Play/Pause/Stop，点「试看」会抛
        // NotSupportedException），但 Manual 下光设 Source 不会去打开文件 —— 得手动踢一脚。
        // 实测：只设 Source 8 秒都不来 MediaOpened；设完再 Pause() 约 285ms 就开，
        // 而且之后 Play() 照常可用。
        Preview.Source = new Uri(path);
        Preview.Volume = 1;
        try { Preview.Pause(); }
        catch (Exception ex) { AppLog.Warn("CapturePro.Trim", "预览起播失败：" + ex.Message); }

        // 4 秒还没打开就说明预览这条路大概走不通（某些容器 / 编码系统放不了），
        // 与其留一块永远空着的画面，不如把原因写出来——导出不受影响。
        _openWatchdog = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
        _openWatchdog.Tick += (_, _) =>
        {
            _openWatchdog?.Stop();
            if (_ready) return;

            PreviewHint.Text = "预览打不开（可能缺系统解码器，例如 HEVC）——裁剪和导出照常可用";
            PreviewHint.Visibility = Visibility.Visible;
        };
        _openWatchdog.Start();

        // 时长 / 音轨：以文件为准（历史里记的可能是「帧数 ÷ 帧率」，抓帧掉过帧时比文件长）
        var media = RecordTrimSession.Probe(_entry);
        int duration = media.DurationMs > 0 ? media.DurationMs : Math.Max(0, _entry.DurationMs);
        if (duration <= 0) duration = 1000;

        _hasAudio = media.HasAudio;
        _width = media.HasVideo && media.Width > 0 ? media.Width : _entry.Width;
        _height = media.HasVideo && media.Height > 0 ? media.Height : _entry.Height;
        _canExport = true;
        _timeline = TrimTimeline.FromRange(duration, 0, duration);

        LayoutTrack();
        Seek(0);
        SetBusy(false);
        RefreshFilmstrip();
    }

    private void Window_Closed(object? sender, EventArgs e)
    {
        _openWatchdog?.Stop();
        _scrubTimer.Stop();
        _timer.Stop();

        try { _stripCts?.Cancel(); } catch (Exception) { /* 已经结束 */ }
        _stripCts?.Dispose();
        _stripCts = null;
    }

    private void Preview_MediaOpened(object sender, RoutedEventArgs e)
    {
        _ready = true;
        _openWatchdog?.Stop();
        PreviewHint.Visibility = Visibility.Collapsed;

        // 媒体自己报的时长最准（采集历史里记的是帧数换算出来的）
        if (Preview.NaturalDuration.HasTimeSpan)
        {
            int real = (int)Preview.NaturalDuration.TimeSpan.TotalMilliseconds;
            if (real > 0 && Math.Abs(real - _timeline.SourceMs) > 500)
            {
                _timeline = TrimTimeline.FromRange(real, 0, real);
                _selected = -1;
                LayoutTrack();
                RefreshFilmstrip();
            }
        }

        Preview.SpeedRatio = _speed;

        // 定格第一帧：Pause 起播不会自己播，先把播放头摆到打开时那个位置
        Seek(_playheadMs);

        UpdateTexts();

        // 预览就绪后必须重算一次按钮：「试看」的可用性挂在 _ready 上，
        // 而 Window_Loaded 那次 SetBusy 是在 MediaOpened 之前跑的（那时它还该是灰的）。
        SetBusy(_busy);
    }

    private void Preview_MediaFailed(object sender, ExceptionRoutedEventArgs e)
    {
        // 预览是「锦上添花」：编码 / 容器系统放不了（HEVC 没装扩展、动图格式…）时
        // 只收起播放，导出照常——否则整扇窗口会因为一个预览而变成死的。
        _ready = false;
        _openWatchdog?.Stop();
        PreviewHint.Text = "这个文件预览放不了（可能缺系统解码器，例如 HEVC）——裁剪和导出照常可用";
        PreviewHint.Visibility = Visibility.Visible;
        AppLog.Warn("CapturePro.Trim", "预览打不开：" + e.ErrorException?.Message);
        SetBusy(false);
    }

    private void Preview_MediaEnded(object sender, RoutedEventArgs e)
    {
        Stop();
        Seek(0);
    }

    // ============ 胶片缩略图 ============

    /// <summary>
    /// 按**轨道时间**取 12 帧（删段之后帧会跟着前移）；已经在缓存里的直接摆，缺的再后台取。
    /// </summary>
    private void RefreshFilmstrip()
    {
        string? ffmpeg = RecordPlan.FindFfmpeg();
        string path = PathOfEntry;
        if (ffmpeg == null || _timeline.DurationMs <= 0 || !File.Exists(path)) return;

        try { _stripCts?.Cancel(); } catch (Exception) { /* 已经结束 */ }
        _stripCts?.Dispose();
        _stripCts = new CancellationTokenSource();

        CancellationToken token = _stripCts.Token;
        int generation = ++_stripGeneration;

        var wanted = new List<(int Slot, int SourceMs)>();
        for (int i = 0; i < _frames.Count; i++)
        {
            int slot = i;
            int timelineMs = (int)((long)_timeline.DurationMs * (2 * slot + 1) / (2 * _frames.Count));
            int sourceMs = RoundTo(_timeline.SourceAt(timelineMs), 50);

            if (_frameCache.TryGetValue(sourceMs, out BitmapSource? cached))
            {
                _frames[slot].Source = cached;
            }
            else
            {
                _frames[slot].Source = null;
                wanted.Add((slot, sourceMs));
            }
        }

        if (wanted.Count == 0) return;

        _ = System.Threading.Tasks.Task.Run(() =>
        {
            foreach (var (slot, sourceMs) in wanted)
            {
                if (token.IsCancellationRequested) return;

                BitmapSource? frame = RecordFilmstrip.Grab(ffmpeg, path, sourceMs);
                if (frame == null) continue;

                Dispatcher.BeginInvoke(() =>
                {
                    if (token.IsCancellationRequested || generation != _stripGeneration) return;
                    if (slot < _frames.Count) _frames[slot].Source = frame;
                    if (_frameCache.Count < 240) _frameCache[sourceMs] = frame;
                });
            }
        });
    }

    private static int RoundTo(int value, int step) => (int)Math.Round(value / (double)step) * step;

    // ============ 文案与可用性 ============

    private void UpdateTexts()
    {
        if (_inUpdate) return;
        _inUpdate = true;
        try
        {
            int durationMs = _timeline.DurationMs;
            int outputMs = _timeline.OutputMs(_speed);
            bool selected = _selected >= 0 && _selected < _timeline.Pieces.Count;
            int selectedMs = selected ? _timeline.Pieces[_selected].LengthMs : 0;

            StartText.Text = RecordTrim.FormatSeconds(0);
            EndText.Text = RecordTrim.FormatSeconds(durationMs);

            RangeText.Foreground = selected
                ? (Brush)FindResource("TextBrush")
                : (Brush)FindResource("HintTextBrush");

            RangeText.Text = durationMs <= 0
                ? "原片还没打开"
                : selected
                    ? $"第 {_selected + 1} / {_timeline.Pieces.Count} 段 · {RecordTrim.FormatSeconds(selectedMs)} · 按 Delete 删掉"
                    : _timeline.Pieces.Count > 1
                        ? $"{_timeline.Pieces.Count} 段 · 轨道 {RecordTrim.FormatSeconds(durationMs)} · 点一段选中"
                        : $"整段 {RecordTrim.FormatSeconds(durationMs)} · 把游标放好点「分割」";

            PreviewTime.Text = $"{RecordTrim.FormatSeconds(_playheadMs)} / "
                + RecordTrim.FormatSeconds(durationMs);
            BadgeText.Text = $"{RecordTrim.SpeedText(_speed)} · {RecordPlan.FormatClock(outputMs)}";
            BadgeBox.Visibility = _canExport ? Visibility.Visible : Visibility.Collapsed;

            OutputText.Text = _canExport
                ? $"成品 {RecordPlan.FormatClock(outputMs)} · {RecordTrim.SpeedText(_speed)}"
                : "";

            bool canFast = CanFast && !_busy;
            FastBox.IsEnabled = canFast;
            if (!canFast && FastBox.IsChecked == true) FastBox.IsChecked = false;

            string extension = RecordTrimSession.ExtensionOf(_entry);
            FormatHint.Text = $"输出跟随源：{extension.ToUpperInvariant()} · {_width} × {_height}"
                + (_hasAudio ? " · 带声音" : " · 无音轨");

            SplitBtn.IsEnabled = !_busy && _canExport && durationMs > 0;
            DeletePieceBtn.IsEnabled = !_busy && _canExport && _timeline.CanRemove(_selected);
            UpdateSpeedUi();
        }
        finally
        {
            _inUpdate = false;
        }
    }

    /// <summary>「快速（不重编码）」勾着没有：没有删除段、同格式 MP4、1.0x、不压体积。</summary>
    private bool FastOn => FastBox.IsChecked == true;

    private bool CanFast => _canExport
        && RecordTrimSession.ExtensionOf(_entry) == "mp4"
        && ExportCuts() == null
        && Math.Abs(_speed - 1.0) < 0.0001
        && TargetMb == 0;

    /// <summary>能不能分段删除：只有 MP4 记录（分段删除走 filter_complex + concat，动图不支持）。</summary>
    private bool CanCut => _canExport && _timeline.SourceMs > 0
        && RecordTrimSession.ExtensionOf(_entry) == "mp4";

    /// <summary>
    /// 按目标体积压：0 = 不压；1 = 压到原片一半；2 = 压到四分之一。
    /// 目标值由原片字节数算出来，原片不在 / 读不到就不压（导出本身也会因此失败）。
    /// </summary>
    private int TargetMb
    {
        get
        {
            if (SizeBox.SelectedIndex <= 0) return 0;

            try
            {
                long bytes = new FileInfo(PathOfEntry).Length;
                if (bytes <= 0) return 0;

                return Math.Max(1,
                    (int)Math.Ceiling(bytes / 1024.0 / 1024.0 * RecordTrim.SizeRatio(SizeBox.SelectedIndex)));
            }
            catch (Exception)
            {
                return 0;
            }
        }
    }

    private void Size_Changed(object sender, SelectionChangedEventArgs e) => UpdateTexts();

    private void Fast_Changed(object sender, RoutedEventArgs e) => UpdateTexts();

    private void ShowStatus(string message)
    {
        StatusText.Text = message;
        StatusBar.Visibility = Visibility.Visible;
    }

    private void ClearStatus()
    {
        StatusText.Text = "";
        StatusBar.Visibility = Visibility.Collapsed;
    }

    // ============ 倍速 ============

    private void BuildSpeedUi()
    {
        foreach (double speed in Pills)
        {
            var pill = new Button
            {
                Content = RecordTrim.SpeedText(speed),
                Style = (Style)FindResource("SpeedPill"),
            };
            pill.Click += (_, _) => SetSpeed(speed);
            SpeedPanel.Children.Add(pill);
        }

        foreach (double speed in RecordTrim.Speeds)
        {
            var item = new Button
            {
                Content = RecordTrim.SpeedText(speed),
                Style = (Style)FindResource("BarButton"),
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 1, 0, 1),
            };
            item.Click += (_, _) =>
            {
                SpeedPopup.IsOpen = false;
                SetSpeed(speed);
            };
            SpeedMoreList.Children.Add(item);
        }
    }

    private void UpdateSpeedUi()
    {
        Brush primary = (Brush)FindResource("PrimaryBrush");
        Brush onPrimary = (Brush)FindResource("OnPrimaryTextBrush");
        Brush border = (Brush)FindResource("BorderBrush");
        Brush text = (Brush)FindResource("TextBrush");
        Brush hover = (Brush)FindResource("HoverBgBrush");
        Brush primaryHover = (Brush)FindResource("PrimaryHoverBrush");

        for (int i = 0; i < SpeedPanel.Children.Count; i++)
        {
            if (SpeedPanel.Children[i] is not Button pill) continue;

            bool on = Math.Abs(Pills[i] - _speed) < 0.0001;
            pill.Background = on ? primary : Brushes.Transparent;
            pill.Foreground = on ? onPrimary : text;
            pill.BorderBrush = on ? primary : border;
            pill.Tag = on ? primaryHover : hover;
        }

        bool other = Pills.All(p => Math.Abs(p - _speed) > 0.0001);
        SpeedMoreBtn.Content = other ? RecordTrim.SpeedText(_speed) : "更多";
        SpeedMoreBtn.Background = other ? primary : Brushes.Transparent;
        SpeedMoreBtn.Foreground = other ? onPrimary : text;
        SpeedMoreBtn.BorderBrush = other ? primary : border;
        SpeedMoreBtn.Tag = other ? primaryHover : hover;

        for (int i = 0; i < SpeedMoreList.Children.Count; i++)
        {
            if (SpeedMoreList.Children[i] is not Button item) continue;

            bool on = Math.Abs(RecordTrim.Speeds[i] - _speed) < 0.0001;
            item.Content = (on ? "✓ " : "") + RecordTrim.SpeedText(RecordTrim.Speeds[i]);
        }
    }

    private void SpeedMore_Click(object sender, RoutedEventArgs e) => SpeedPopup.IsOpen = true;

    private void SetSpeed(double speed)
    {
        if (_busy) return;

        _speed = RecordTrim.Normalize(0, 1000, speed, 1000).Speed;
        if (_ready)
        {
            try { Preview.SpeedRatio = _speed; }
            catch (Exception ex) { AppLog.Warn("CapturePro.Trim", "设置倍速失败：" + ex.Message); }
        }

        UpdateTexts();
    }

    // ============ 播放 ============

    private void Play_Click(object sender, RoutedEventArgs e)
    {
        if (!_ready || _busy) return;

        if (_playing)
        {
            Stop();
            return;
        }

        // 游标停在轨道末尾就从开头放；否则接着游标放
        int start = _playheadMs >= _timeline.DurationMs ? 0 : _playheadMs;

        Seek(start);                      // 暂停状态下定位是可靠的：先把静止帧摆到那儿
        Preview.SpeedRatio = _speed;
        Preview.Play();

        // MediaElement 的定位是异步的：设完 Position 立刻 Play 会被它丢掉，于是从头播。
        // 起播之后再定位一次，落地的是这一帧。
        try { Preview.Position = TimeSpan.FromMilliseconds(_timeline.SourceAt(start)); }
        catch (Exception ex) { AppLog.Warn("CapturePro.Trim", "起播定位失败：" + ex.Message); }

        _playing = true;
        _timer.Start();
        PlayGlyph.Text = "⏸";
        PlayBtn.Content = "⏸ 暂停";
    }

    private void SyncPlayhead()
    {
        if (!_playing || _busy) return;

        int pos = (int)Preview.Position.TotalMilliseconds;

        // 播到轨道末尾：回到开头接着放
        if (pos >= _timeline.LastPieceEnd)
        {
            Seek(0);
            return;
        }

        // 跨过被删掉的部分：跳到下一段的开头（缝里的画面在成品里不存在，不该播）
        if (_timeline.TimelineOf(pos) < 0)
        {
            Seek(_timeline.TimelineOf(_timeline.NextPieceStart(pos)));
            return;
        }

        UpdatePlayhead();
    }

    private void Stop()
    {
        try { Preview.Pause(); } catch { /* 已经停了 */ }

        _playing = false;
        _timer.Stop();
        PlayGlyph.Text = "▶";
        PlayBtn.Content = "▶ 试看";
    }

    // ============ 定位 ============

    private void Seek(int ms)
    {
        _playheadMs = Math.Clamp(ms, 0, Math.Max(0, _timeline.DurationMs));

        // 只有「真能放」的时候才去动 MediaElement；预览放不出来时，
        // 轨道、播放头照样要跟着指针走（否则整扇窗口看起来是死的）
        if (_ready)
        {
            try
            {
                Preview.Position = TimeSpan.FromMilliseconds(_timeline.SourceAt(_playheadMs));
            }
            catch (Exception ex)
            {
                AppLog.Warn("CapturePro.Trim", "预览定位失败：" + ex.Message);
            }
        }

        UpdatePlayhead();
        PreviewTime.Text = $"{RecordTrim.FormatSeconds(_playheadMs)} / "
            + RecordTrim.FormatSeconds(_timeline.DurationMs);
    }

    /// <summary>拖抓手 / 点轨道时的定位节流：连续 SetValue(Position) 会被 MediaElement 丢掉。</summary>
    private void ScrubTo(int ms, bool immediate = false)
    {
        _scrubTarget = Math.Clamp(ms, 0, Math.Max(0, _timeline.DurationMs));
        if (immediate) FlushScrub();
    }

    private void FlushScrub()
    {
        if (_scrubTarget is not int target) return;
        _scrubTarget = null;
        Seek(target);
    }

    // ============ 分割 / 删段 / 撤销 ============

    private void Split_Click(object sender, RoutedEventArgs e) => SplitAtPlayhead();

    /// <summary>在游标处把这一段切成两段，并选中切出来的后半段。</summary>
    private void SplitAtPlayhead()
    {
        if (_busy || !_canExport) return;

        TrimTimeline next = _timeline.Split(_playheadMs);
        if (ReferenceEquals(next, _timeline))
        {
            ShowStatus("游标正好在段的边界上，不用分割");
            return;
        }

        PushUndo();
        _timeline = next;
        _selected = _timeline.PieceIndexAt(_playheadMs);
        ClearStatus();
        LayoutTrack();
    }

    private void DeletePiece_Click(object sender, RoutedEventArgs e) => DeleteSelectedPiece();

    /// <summary>删掉选中的一段；后面的段接上来，游标落到留下的那一段上。</summary>
    private void DeleteSelectedPiece()
    {
        if (_busy || !_canExport) return;

        if (!_timeline.CanRemove(_selected))
        {
            ShowStatus(_timeline.Pieces.Count <= 1
                ? "只剩一段了：先把游标放好点「分割」，再删掉不要的那段"
                : "先在轨道上点一段选中，再按 Delete");
            return;
        }

        // 动图只能裁两头；删掉中间的一段会留下两段以上，要重编码拼接（只有 MP4）
        if (_timeline.Pieces.Count > 2 &&
            RecordTrimSession.ExtensionOf(_entry) != "mp4")
        {
            ShowStatus("动图只能删两头；删中间的一段只支持 MP4");
            return;
        }

        PushUndo();
        _timeline = _timeline.RemoveAt(_selected);

        // 删掉的是最后一段就选中新的最后一段
        _selected = Math.Clamp(_selected, 0, Math.Max(0, _timeline.Pieces.Count - 1));
        _playheadMs = _timeline.TimelineStartOf(_selected);

        ClearStatus();
        LayoutTrack();
        ScrubTo(_playheadMs, immediate: true);
        RefreshFilmstrip();
    }

    private void DeletePressed() => DeleteSelectedPiece();

    private void PushUndo()
    {
        _undo.Add(new EditState(_timeline, _selected));
        if (_undo.Count > 20) _undo.RemoveAt(0);
    }

    private void Undo()
    {
        if (_busy || _undo.Count == 0) return;

        EditState state = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);

        _timeline = state.Timeline;
        _selected = state.Selected;
        _playheadMs = Math.Clamp(_playheadMs, 0, _timeline.DurationMs);

        ClearStatus();
        LayoutTrack();
        ScrubTo(_playheadMs, immediate: true);
        RefreshFilmstrip();
    }

    // ============ 键盘 ============

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            if (OptionsPopup.IsOpen) OptionsPopup.IsOpen = false;
            else if (SpeedPopup.IsOpen) SpeedPopup.IsOpen = false;
            else if (_selected >= 0)
            {
                _selected = -1;
                ClearStatus();
                LayoutTrack();
            }
            else if (!_busy) Close();
            e.Handled = true;
            return;
        }

        if (_busy) return;

        // 导出弹层里的下拉 / 输入框要用方向键，别被游标抢走
        if (Keyboard.FocusedElement is ComboBox or ComboBoxItem or TextBoxBase) return;

        bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
        int step = shift ? 1000 : 100;

        switch (e.Key)
        {
            case Key.Space:
                Play_Click(this, new RoutedEventArgs());
                e.Handled = true;
                break;

            case Key.Left:
            case Key.Right:
                int direction = e.Key == Key.Left ? -1 : 1;
                if (_focusGrip == StartGrip)
                {
                    PushUndo();
                    _timeline = _timeline.WithStart(_timeline.FirstPieceStart + direction * step);
                    _playheadMs = 0;
                    LayoutTrack();
                    ScrubTo(0);
                }
                else if (_focusGrip == EndGrip)
                {
                    PushUndo();
                    _timeline = _timeline.WithEnd(_timeline.LastPieceEnd + direction * step);
                    _playheadMs = _timeline.DurationMs;
                    LayoutTrack();
                    ScrubTo(_playheadMs);
                }
                else
                {
                    Seek(_playheadMs + direction * step);
                }

                e.Handled = true;
                break;

            case Key.S:
                SplitAtPlayhead();
                e.Handled = true;
                break;

            case Key.Delete:
                DeletePressed();
                e.Handled = true;
                break;

            case Key.Z:
                if ((Keyboard.Modifiers & ModifierKeys.Control) != 0)
                {
                    Undo();
                    e.Handled = true;
                }

                break;

            case Key.Enter:
                if (KeepBtn.IsEnabled) Keep_Click(this, new RoutedEventArgs());
                e.Handled = true;
                break;
        }
    }

    // ============ 导出 ============

    /// <summary>导出用的区间：没有真正删掉东西就是普通裁剪，否则按整片 + 删除段。</summary>
    private TrimRange ExportRange()
    {
        var kept = _timeline.KeptRanges;
        if (kept.Count > 0 && ExportCuts() == null)
            return new TrimRange(kept[0].StartMs, kept[^1].EndMs, _speed);

        return new TrimRange(0, _timeline.SourceMs, _speed);
    }

    /// <summary>真的删掉过东西（有缝）才走「分段删除」；只分割、没删的段不算。</summary>
    private IReadOnlyList<(int StartMs, int EndMs)>? ExportCuts()
    {
        var deleted = _timeline.DeletedRanges;
        return deleted.Count > 0 ? deleted : null;
    }

    private void Options_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        UpdateTexts();
        OptionsPopup.IsOpen = true;
    }

    private void KeepMore_Click(object sender, RoutedEventArgs e)
    {
        if (_busy) return;

        KeepMenu.PlacementTarget = KeepMoreBtn;
        KeepMenu.Placement = PlacementMode.Top;
        KeepMenu.IsOpen = true;
    }

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        Export(path =>
        {
            string final = RecordTrimSession.Remember(_entry, path, ExportRange()) ?? path;
            if (RecordTrimSession.CopyToClipboard(final))
                Toast("已复制裁剪结果到剪贴板", "复制成功");
            else
                Toast("复制到剪贴板失败（可以改用「另存为…」）", "复制失败");
        });
    }

    private void SaveAs_Click(object sender, RoutedEventArgs e)
    {
        // 保存格式跟随源记录：动图记录的成品不能落成 .mp4
        string extension = RecordTrimSession.ExtensionOf(_entry);

        var dialog = new SaveFileDialog
        {
            Title = "保存裁剪结果",
            Filter = extension switch
            {
                "gif" => "GIF 动图 (*.gif)|*.gif",
                "apng" => "APNG 动图 (*.apng)|*.apng",
                "webp" => "WebP 动图 (*.webp)|*.webp",
                _ => "MP4 视频 (*.mp4)|*.mp4",
            },
            DefaultExt = "." + extension,
            AddExtension = true,
            OverwritePrompt = true,
            FileName = RecordTrimSession.BaseName(_entry) + "-裁剪." + extension,
            InitialDirectory = CaptureCatalog.RecordsDir,
        };

        if (dialog.ShowDialog(this) != true) return;

        Export(path => Toast("已保存：" + path, "裁剪完成", path), destination: dialog.FileName);
    }

    private void Keep_Click(object sender, RoutedEventArgs e)
    {
        Export(path =>
        {
            string? saved = RecordTrimSession.Remember(_entry, path, ExportRange());
            Toast(saved == null
                    ? "登记失败（写不进 captures/records）"
                    : "已存进采集历史（" + RecordPlan.FormatClock(_timeline.OutputMs(_speed)) + "）",
                "裁剪完成");
        });
    }

    /// <summary>
    /// 导出：<paramref name="destination"/> 为空时先导到临时文件（成功后再交给 <paramref name="done"/> 处置）。
    /// </summary>
    private void Export(Action<string> done, string? destination = null)
    {
        if (_busy || !_canExport) return;

        TrimRange range = ExportRange();
        IReadOnlyList<(int StartMs, int EndMs)>? cuts = ExportCuts();
        bool hasAudio = _hasAudio;
        int targetMb = TargetMb;
        bool fast = FastOn && targetMb == 0;
        int durationMs = _timeline.SourceMs;

        if (cuts != null && RecordTrimSession.ExtensionOf(_entry) != "mp4")
        {
            ShowStatus("分段删除只支持 MP4；动图只能裁两头");
            return;
        }

        string output = destination
            ?? RecordTrimSession.TempOutput(RecordTrimSession.ExtensionOf(_entry));
        SetBusy(true);
        ClearStatus();

        System.Threading.Tasks.Task.Run(() =>
        {
            // 渲染进度窗摆在裁剪窗所在那块屏上（窗口只能在 UI 线程上问坐标）
            Int32Rect anchor = default;
            try
            {
                Dispatcher.Invoke(() =>
                {
                    var center = PointToScreen(new Point(ActualWidth / 2, ActualHeight / 2));
                    anchor = new Int32Rect((int)center.X, (int)center.Y, 0, 0);
                });
            }
            catch (Exception) { /* 窗口已经关了：用主屏 */ }

            bool ok = RecordTrimSession.Export(_entry, output, range, hasAudio, out string error, anchor,
                AppState.Record.LoopAnimated, fast, targetMb, cuts, durationMs);

            Dispatcher.BeginInvoke(() =>
            {
                SetBusy(false);

                if (!ok)
                {
                    ShowStatus("导出失败：" + error);
                    AppLog.Warn("CapturePro.Trim", "导出失败：" + error);
                    Toast("导出失败：" + error, "裁剪失败");
                    try { if (File.Exists(output)) File.Delete(output); } catch { /* 删不掉就算了 */ }
                    return;
                }

                done(output);
            });
        });
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;

        PlayBtn.IsEnabled = !busy && _ready;
        PlayOverlay.IsEnabled = !busy && _ready;
        SplitBtn.IsEnabled = !busy && _canExport && _timeline.DurationMs > 0;
        DeletePieceBtn.IsEnabled = !busy && _canExport && _timeline.CanRemove(_selected);

        StartGrip.IsEnabled = !busy;
        EndGrip.IsEnabled = !busy;

        SpeedPanel.IsEnabled = !busy;
        SpeedMoreBtn.IsEnabled = !busy;
        OptionsBtn.IsEnabled = !busy;
        KeepBtn.IsEnabled = !busy && _canExport;
        KeepMoreBtn.IsEnabled = !busy && _canExport;
        KeepMenu.IsEnabled = !busy && _canExport;
        KeepHost.Opacity = busy || !_canExport ? 0.5 : 1;

        SizeBox.IsEnabled = !busy;
        FastBox.IsEnabled = !busy && CanFast;

        if (busy)
        {
            OutputText.Text = "正在导出…";
            Stop();
        }
        else
        {
            UpdateTexts();
        }
    }

    private static void Toast(string message, string title, string? path = null)
    {
        ToastService.Show(message, title, 3200, ToastKind.success,
            onClick: path == null ? null : () => OpenFolder(Path.GetDirectoryName(path)!),
            actionText: path == null ? null : "打开文件夹");
    }

    private static void OpenFolder(string directory)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe",
                $"\"{directory}\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            AppLog.Warn("CapturePro.Trim", "打开目录失败：" + ex.Message);
        }
    }

}
