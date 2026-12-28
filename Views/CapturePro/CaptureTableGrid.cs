using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using LTools.Features.CapturePro;
using TableCell = LTools.Features.CapturePro.TableCell;

namespace LTools.Views.CapturePro;

/// <summary>
/// 识别结果里的可编辑表格（照 Snow Shot 的 <c>screenshottableeditor</c>）。
/// </summary>
/// <remarks>
/// <para>
/// 不是一个只读 <see cref="DataGrid"/>：需要**合并格**（跨行 / 跨列）、表头加粗、拖选矩形、
/// 双击 / 单击进编辑、右键菜单、键盘导航，DataGrid 的单元格模型承载不了这些（QTableView 的
/// <c>setSpan</c> 没有对应物）。所以这里自绘：列宽 / 行高按文字量出来，选区与命中有纯函数可断言。
/// </para>
/// <para>
/// 表格数据由宿主（结果窗）持有，本控件只读它、通过事件把「编辑了哪一格 / 要执行哪个命令」抛回去；
/// 撤销栈、文档替换、导出都在宿主，控件不自己改文档。
/// </para>
/// </remarks>
internal sealed class CaptureTableGrid : Panel
{
    private const double Padding = TableGridMetrics.Padding;
    private const double LineWidth = TableGridMetrics.LineWidth;
    private const double DragThreshold = 3;
    private const int FormattedTextCacheLimit = 4096;

    private readonly TextBox _editor;
    private TableDocument _document = TableDocument.Empty;
    private double[] _baseColumnWidths = Array.Empty<double>();
    private double[] _columnWidths = Array.Empty<double>();
    private double[] _rowHeights = Array.Empty<double>();
    private double[] _columnOffsets = { 0 };
    private double[] _rowOffsets = { 0 };
    private double _viewportWidth;
    private double _lineHeight = 20;
    private bool _metricsDirty = true;
    private (string Family, double Size, double Ppd) _metricsStyle;
    private int _maxRowSpan = 1;
    private int _maxColumnSpan = 1;
    private int _measureCount;
    private int _renderCount;
    private int _formattedTextBuilds;
    private readonly Dictionary<(string Text, bool Bold), double> _measureCache = new();
    private readonly Dictionary<CellTextKey, FormattedText> _formattedCache = new();

    private Brush _surfaceBrush = Brushes.White;
    private Brush _headerBrush = Brushes.WhiteSmoke;
    private Brush _hoverBrush = Brushes.WhiteSmoke;
    private Brush _selectionBrush = Brushes.LightBlue;
    private Brush _textBrush = Brushes.Black;
    private Pen _gridPen = new(Brushes.Gray, LineWidth);
    private Pen _focusPen = new(Brushes.DodgerBlue, 2);
    private bool _themeReady;

    private readonly record struct CellTextKey(string Text, bool Bold, double FontSize, double PixelsPerDip,
        double MaxWidth, double MaxHeight);

    private TableRange _selection = TableRange.Empty;
    private (int Row, int Column) _current = (-1, -1);
    private (int Row, int Column) _hover = (-1, -1);
    private (int Row, int Column) _pressCell = (-1, -1);
    private ModifierKeys _pressModifiers = ModifierKeys.None;
    private bool _pressed;
    private bool _dragged;
    private bool _dragAdds;
    private Point _pressPoint;
    private TableRange _selectionBeforeDrag = TableRange.Empty;

    private double _editorRow;
    private double _editorColumn;
    private double _editorRowSpan = 1;
    private double _editorColumnSpan = 1;

    public CaptureTableGrid()
    {
        Background = Brushes.Transparent;   // 透明也要给，否则空白处收不到鼠标
        Focusable = true;
        ClipToBounds = true;
        Cursor = Cursors.Arrow;

        _editor = new TextBox
        {
            Visibility = Visibility.Collapsed,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(Padding),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalContentAlignment = VerticalAlignment.Top,
            MinHeight = 0,
        };
        _editor.SetResourceReference(Control.BackgroundProperty, "SurfaceBrush");
        _editor.SetResourceReference(TextElement.ForegroundProperty, "TextBrush");
        _editor.PreviewKeyDown += Editor_PreviewKeyDown;
        _editor.LostKeyboardFocus += (_, _) => CommitEdit();
        _editor.ContextMenu = BuildEditorMenu(_editor);

        Children.Add(_editor);
        Loaded += (_, _) =>
        {
            _themeReady = false;
            _formattedCache.Clear();
            RefreshTheme();
            InvalidateVisual();
        };

        MouseLeftButtonDown += Grid_MouseLeftButtonDown;
        MouseMove += Grid_MouseMove;
        MouseLeftButtonUp += Grid_MouseLeftButtonUp;
        MouseLeave += (_, _) =>
        {
            if (_hover == (-1, -1)) return;
            _hover = (-1, -1);
            InvalidateVisual();
        };
    }

    // ============ 状态 ============

    public TableDocument Document => _document;

    public TableRange Selection => _selection;

    public (int Row, int Column) Current => _current;

    /// <summary>当前列宽（DIP，供 xlsx 导出用）。</summary>
    public IReadOnlyList<int> ColumnWidths
    {
        get
        {
            var widths = new int[_columnWidths.Length];
            for (int index = 0; index < _columnWidths.Length; index++)
                widths[index] = (int)Math.Round(_columnWidths[index]);
            return widths;
        }
    }

    public bool IsEditing => _editor.Visibility == Visibility.Visible;

    /// <summary>MeasureOverride 调用次数（冒烟断言窗口稳定后不再反复测量）。</summary>
    internal int MeasureCount => _measureCount;

    /// <summary>OnRender 调用次数（冒烟断言空闲无持续重绘）。</summary>
    internal int RenderCount => _renderCount;

    /// <summary>实际构建 FormattedText 的次数（冒烟断言选区 / 悬停移动不重建全表文本）。</summary>
    internal int FormattedTextBuilds => _formattedTextBuilds;

    /// <summary>当前 FormattedText 缓存条数。</summary>
    internal int FormattedTextCacheCount => _formattedCache.Count;

    /// <summary>单元格文字被改过（宿主据此记撤销）。</summary>
    public event Action<int, int, string>? CellEditRequested;

    /// <summary>选区 / 当前格变了（宿主据此刷按钮可用性）。</summary>
    public event Action? SelectionChanged;

    /// <summary>要执行命令：copy / paste / clear / undo / redo / selectAll。</summary>
    public event Action<string>? CommandRequested;

    /// <summary>要弹右键菜单（屏幕坐标）。</summary>
    public event Action<Point>? ContextMenuRequested;

    public void Reload(TableDocument document)
    {
        CancelEdit();
        _document = document ?? TableDocument.Empty;
        if (_document.IsEmpty)
        {
            _selection = TableRange.Empty;
            _current = (-1, -1);
        }
        else
        {
            _selection = _document.BoundedRange(_selection);
            if (!_selection.IsValid) _selection = _document.ExpandedRange(TableRange.Single(0, 0));
            _current = _document.AnchorAt(_current.Row, _current.Column);
            if (_current.Row < 0) _current = (_selection.Top, _selection.Left);
        }

        _metricsDirty = true;
        _measureCache.Clear();
        _formattedCache.Clear();
        InvalidateMeasure();
        InvalidateVisual();
        SelectionChanged?.Invoke();
    }

    public void SetViewportWidth(double width)
    {
        if (width < 0 || double.IsNaN(width) || Math.Abs(width - _viewportWidth) < 0.5) return;
        _viewportWidth = width;
        InvalidateMeasure();
    }

    /// <summary>当前分给网格的视口宽（冒烟断言视口同步稳定）。</summary>
    internal double ViewportWidthForTest => _viewportWidth;

    /// <summary>当前列宽 / 行高（冒烟断言幂等与缩放可回退）。</summary>
    internal double[] ColumnWidthsForTest => (double[])_columnWidths.Clone();

    internal double[] RowHeightsForTest => (double[])_rowHeights.Clone();

    /// <summary>选中一个格子（扩成它整块合并格）；<paramref name="extend"/> = Shift 连选。</summary>
    public void SelectCell(int row, int column, bool extend = false)
    {
        if (_document.IsEmpty || !_document.Contains(row, column)) return;
        TableRange span = _document.ExpandedRange(_document.SpanRangeAt(row, column));
        _current = _document.AnchorAt(row, column);
        SetSelection(extend ? TableRange.Union(_selection, span) : span);
    }

    public void SelectAll()
    {
        if (_document.IsEmpty) return;
        SetSelection(new TableRange(0, 0, _document.RowCount - 1, _document.ColumnCount - 1));
    }

    public void SetSelection(TableRange range)
    {
        TableRange expanded = _document.ExpandedRange(range);
        if (expanded == _selection) return;
        _selection = expanded;
        InvalidateVisual();
        SelectionChanged?.Invoke();
    }

    // ============ 编辑 ============

    /// <summary>进入单元格编辑（<paramref name="replaceWith"/> 非空时用它替换全部文字，照 AnyKeyPressed 的语义）。</summary>
    public void BeginEdit(int row, int column, string? replaceWith = null)
    {
        if (_document.IsEmpty) return;
        (int anchorRow, int anchorColumn) = _document.AnchorAt(row, column);
        if (anchorRow < 0) return;

        TableCell? cell = _document.AnchorCellAt(anchorRow, anchorColumn);
        if (cell == null) return;

        _current = (anchorRow, anchorColumn);
        TableRange span = _document.SpanRangeAt(anchorRow, anchorColumn);
        SetSelection(span);

        _editorRow = anchorRow;
        _editorColumn = anchorColumn;
        _editorRowSpan = span.RowCount;
        _editorColumnSpan = span.ColumnCount;
        _editor.Text = replaceWith ?? cell.Text;
        _editor.Visibility = Visibility.Visible;
        InvalidateArrange();
        InvalidateVisual();

        // 面板刚变可见时布局还没跑，先强制排一次再抢焦点，否则 SelectAll 落在错的位置
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            if (!IsEditing) return;
            _editor.Focus();
            _editor.SelectAll();
        });
    }

    public void CommitEdit()
    {
        if (!IsEditing) return;
        string text = _editor.Text;
        int row = (int)_editorRow;
        int column = (int)_editorColumn;
        CancelEdit();
        if (!_document.IsEmpty && _document.Contains(row, column))
        {
            _current = (row, column);
            SetSelection(_document.SpanRangeAt(row, column));
            CellEditRequested?.Invoke(row, column, text);
        }
    }

    public void CancelEdit()
    {
        if (!IsEditing) return;
        _editor.Visibility = Visibility.Collapsed;
        InvalidateArrange();
        InvalidateVisual();
        Focus();
    }

    /// <summary>
    /// 单元格编辑框的右键菜单（照上游 <c>showCellEditorContextMenu</c>）：复制 / 剪切 / 粘贴 / 删除 / 全选，
    /// 可用性在菜单打开时按当前选区与剪贴板重新算。
    /// </summary>
    private static ContextMenu BuildEditorMenu(TextBox editor)
    {
        var menu = new ContextMenu { PlacementTarget = editor };

        MenuItem Add(string header, string gesture, Action action)
        {
            var item = new MenuItem { Header = header + "\t" + gesture };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
            return item;
        }

        MenuItem copy = Add("复制", "Ctrl+C", () => editor.Copy());
        MenuItem cut = Add("剪切", "Ctrl+X", () => editor.Cut());
        MenuItem paste = Add("粘贴", "Ctrl+V", () => editor.Paste());
        MenuItem delete = Add("删除", "Delete", () =>
        {
            if (editor.SelectionLength > 0) editor.SelectedText = "";
        });
        menu.Items.Add(new Separator());
        MenuItem selectAll = Add("全选", "Ctrl+A", () => editor.SelectAll());

        menu.Opened += (_, _) =>
        {
            bool hasSelection = editor.SelectionLength > 0;
            copy.IsEnabled = hasSelection;
            cut.IsEnabled = hasSelection;
            paste.IsEnabled = ClipboardHasText();
            delete.IsEnabled = hasSelection;
            selectAll.IsEnabled = editor.Text.Length > 0;
        };

        return menu;
    }

    private static bool ClipboardHasText()
    {
        try
        {
            return Clipboard.ContainsText();
        }
        catch (Exception)
        {
            // 剪贴板被别的程序占着时读不了：按「没有」处理，别让右键菜单开不出来
            return false;
        }
    }

    private void Editor_PreviewKeyDown(object sender, KeyEventArgs e)    {
        switch (e.Key)
        {
            case Key.Escape:
                CancelEdit();
                e.Handled = true;
                return;

            case Key.Enter:
                MoveFromEditor(e.KeyboardDevice.Modifiers.HasFlag(ModifierKeys.Shift) ? -1 : 1, 0);
                e.Handled = true;
                return;

            case Key.Tab:
                MoveFromEditor(0, e.KeyboardDevice.Modifiers.HasFlag(ModifierKeys.Shift) ? -1 : 1);
                e.Handled = true;
                return;
        }
    }

    private void MoveFromEditor(int rowDelta, int columnDelta)
    {
        int row = (int)_editorRow;
        int column = (int)_editorColumn;
        TableRange span = _document.SpanRangeAt(row, column);
        CommitEdit();

        int targetRow = rowDelta > 0 ? span.Bottom + 1 : rowDelta < 0 ? span.Top - 1 : row;
        int targetColumn = columnDelta > 0 ? span.Right + 1 : columnDelta < 0 ? span.Left - 1 : column;

        if (columnDelta != 0)
        {
            // 走到行尾就折到下一行（上游 QTableView 的 Tab 行为）
            if (targetColumn >= _document.ColumnCount || targetColumn < 0)
            {
                targetRow += columnDelta > 0 ? 1 : -1;
                targetColumn = columnDelta > 0 ? 0 : _document.ColumnCount - 1;
            }
        }

        targetRow = Math.Clamp(targetRow, 0, _document.RowCount - 1);
        targetColumn = Math.Clamp(targetColumn, 0, _document.ColumnCount - 1);
        SelectCell(targetRow, targetColumn);
        Focus();
    }

    // ============ 鼠标 ============

    private void Grid_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_document.IsEmpty) return;
        Focus();

        (int row, int column) = CellAt(e.GetPosition(this));
        if (row < 0) return;

        _pressed = true;
        _dragged = false;
        _pressPoint = e.GetPosition(this);
        _pressCell = (row, column);
        _selectionBeforeDrag = _selection;
        _pressModifiers = Keyboard.Modifiers;
        _dragAdds = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);

        if (e.ClickCount >= 2)
        {
            _pressed = false;
            BeginEdit(row, column);
            e.Handled = true;
            return;
        }

        bool shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        if (shift && _current is { Row: >= 0 })
        {
            SetSelection(TableRange.Between(_current.Row, _current.Column, row, column));
        }
        else
        {
            _current = _document.AnchorAt(row, column);
            SetSelection(_document.SpanRangeAt(row, column));
        }

        CaptureMouse();
        e.Handled = true;
    }

    private void Grid_MouseMove(object sender, MouseEventArgs e)
    {
        if (_document.IsEmpty) return;
        Point point = e.GetPosition(this);

        if (_pressed)
        {
            if (!_dragged &&
                (Math.Abs(point.X - _pressPoint.X) > DragThreshold ||
                 Math.Abs(point.Y - _pressPoint.Y) > DragThreshold))
            {
                _dragged = true;
            }

            if (_dragged)
            {
                (int row, int column) = CellAt(point);
                if (row >= 0)
                {
                    TableRange drag = TableRange.Between(_pressCell.Row, _pressCell.Column, row, column);
                    SetSelection(_dragAdds ? TableRange.Union(_selectionBeforeDrag, drag) : drag);
                }
            }

            return;
        }

        (int hoverRow, int hoverColumn) = CellAt(point);
        (int, int) anchor = hoverRow >= 0 ? _document.AnchorAt(hoverRow, hoverColumn) : (-1, -1);
        if (anchor == _hover) return;
        _hover = anchor;
        InvalidateVisual();
    }

    private void Grid_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_pressed) return;
        _pressed = false;
        if (IsMouseCaptured) ReleaseMouseCapture();

        if (_dragged) return;
        // 上游 mouseReleaseEvent 要求**没按任何修饰键**才进编辑（Shift / Ctrl 的那一下只是扩选 / 加选）
        if (_pressModifiers != ModifierKeys.None) return;
        (int row, int column) = CellAt(e.GetPosition(this));
        if (row < 0 || (row, column) != _pressCell) return;

        _current = _document.AnchorAt(row, column);
        SetSelection(_document.SpanRangeAt(row, column));

        // 上游 mouseReleaseEvent：没拖过就进编辑
        BeginEdit(row, column);
    }

    protected override void OnMouseRightButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseRightButtonDown(e);
        if (_document.IsEmpty) return;

        (int row, int column) = CellAt(e.GetPosition(this));
        if (row >= 0 && !_selection.Contains(row, column))
        {
            _current = _document.AnchorAt(row, column);
            SetSelection(_document.SpanRangeAt(row, column));
        }

        Focus();
        ContextMenuRequested?.Invoke(PointToScreen(e.GetPosition(this)));
        e.Handled = true;
    }

    // ============ 键盘 ============

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (IsEditing || _document.IsEmpty) return;

        bool ctrl = e.KeyboardDevice.Modifiers.HasFlag(ModifierKeys.Control);
        bool shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);

        if (ctrl)
        {
            switch (e.Key)
            {
                case Key.A:
                    SelectAll();
                    e.Handled = true;
                    return;
                case Key.C:
                    CommandRequested?.Invoke("copy");
                    e.Handled = true;
                    return;
                case Key.V:
                    CommandRequested?.Invoke("paste");
                    e.Handled = true;
                    return;
                case Key.Z:
                    CommandRequested?.Invoke(shift ? "redo" : "undo");
                    e.Handled = true;
                    return;
                case Key.Y:
                    CommandRequested?.Invoke("redo");
                    e.Handled = true;
                    return;
                case Key.Home:
                    SelectCell(0, 0);
                    EnsureVisible(0, 0);
                    e.Handled = true;
                    return;
                case Key.End:
                    SelectCell(_document.RowCount - 1, _document.ColumnCount - 1);
                    EnsureVisible(_document.RowCount - 1, _document.ColumnCount - 1);
                    e.Handled = true;
                    return;
            }

            return;
        }

        switch (e.Key)
        {
            case Key.Delete:
            case Key.Back:
                CommandRequested?.Invoke("clear");
                e.Handled = true;
                return;
            case Key.F2:
            case Key.Enter:
                BeginEdit(_current.Row, _current.Column);
                e.Handled = true;
                return;
            case Key.Left:
                Move(-1, 0, shift);
                e.Handled = true;
                return;
            case Key.Right:
                Move(1, 0, shift);
                e.Handled = true;
                return;
            case Key.Up:
                Move(0, -1, shift);
                e.Handled = true;
                return;
            case Key.Down:
                Move(0, 1, shift);
                e.Handled = true;
                return;
            case Key.Tab:
                Move(shift ? -1 : 1, 0, false, wrap: true);
                e.Handled = true;
                return;
            case Key.Home:
                Move(-_document.ColumnCount, 0, shift);
                e.Handled = true;
                return;
            case Key.End:
                Move(_document.ColumnCount, 0, shift);
                e.Handled = true;
                return;
            case Key.PageUp:
                Move(0, -PageRows(), shift);
                e.Handled = true;
                return;
            case Key.PageDown:
                Move(0, PageRows(), shift);
                e.Handled = true;
                return;
        }
    }

    /// <summary>PageUp / PageDown 一次翻几行：按视口高度和第一行高算（拿不到视口就按 10 行）。</summary>
    private int PageRows()
    {
        if (Parent is ScrollViewer viewer && viewer.ViewportHeight > 0 && _rowHeights.Length > 0)
        {
            double rowHeight = _rowHeights[0];
            if (rowHeight > 0) return Math.Max(1, (int)(viewer.ViewportHeight / rowHeight));
        }

        return 10;
    }

    protected override void OnTextInput(TextCompositionEventArgs e)
    {
        base.OnTextInput(e);
        if (IsEditing || _document.IsEmpty) return;
        if (string.IsNullOrEmpty(e.Text)) return;
        if (char.IsControl(e.Text[0])) return;
        if (_current.Row < 0) return;

        // 上游 EditTriggers::AnyKeyPressed：直接开编辑，敲的字替换整格
        BeginEdit(_current.Row, _current.Column, e.Text);
        e.Handled = true;
    }

    private void Move(int columnDelta, int rowDelta, bool extend, bool wrap = false)
    {
        if (_current.Row < 0) return;
        TableRange span = _document.SpanRangeAt(_current.Row, _current.Column);
        int row = rowDelta < 0 ? span.Top - 1 : rowDelta > 0 ? span.Bottom + 1 : span.Top;
        int column = columnDelta < 0 ? span.Left - 1 : columnDelta > 0 ? span.Right + 1 : span.Left;

        if (wrap && column >= _document.ColumnCount)
        {
            row++;
            column = 0;
        }
        else if (wrap && column < 0)
        {
            row--;
            column = _document.ColumnCount - 1;
        }

        row = Math.Clamp(row, 0, _document.RowCount - 1);
        column = Math.Clamp(column, 0, _document.ColumnCount - 1);

        if (extend)
        {
            SetSelection(TableRange.Between(_current.Row, _current.Column, row, column));
        }
        else
        {
            SelectCell(row, column);
            EnsureVisible(row, column);
        }
    }

    /// <summary>把某格滚进视口（键盘走到看不见的格子时）。</summary>
    private void EnsureVisible(int row, int column)
    {
        if (Parent is not ScrollViewer viewer) return;
        Rect rect = CellRect(row, column, 1, 1);
        viewer.ScrollToVerticalOffset(ClampOffset(viewer.VerticalOffset, viewer.ViewportHeight,
            rect.Top, rect.Bottom, viewer.ScrollableHeight));
        viewer.ScrollToHorizontalOffset(ClampOffset(viewer.HorizontalOffset, viewer.ViewportWidth,
            rect.Left, rect.Right, viewer.ScrollableWidth));
    }

    private static double ClampOffset(double current, double viewport, double start, double end,
        double max)
    {
        if (viewport <= 0) return current;
        if (start < current) return Math.Max(0, start);
        if (end > current + viewport) return Math.Min(max, end - viewport);
        return current;
    }

    // ============ 布局 ============

    protected override Size MeasureOverride(Size availableSize)
    {
        _measureCount++;
        MeasureTable();

        double width = TotalWidth;
        double height = TotalHeight;

        if (IsEditing)
        {
            Rect rect = CellRect((int)_editorRow, (int)_editorColumn, (int)_editorRowSpan,
                (int)_editorColumnSpan);
            _editor.Measure(new Size(Math.Max(1, rect.Width), Math.Max(1, rect.Height)));
        }

        return new Size(width, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (IsEditing)
        {
            int row = Math.Clamp((int)_editorRow, 0, Math.Max(0, _document.RowCount - 1));
            int column = Math.Clamp((int)_editorColumn, 0, Math.Max(0, _document.ColumnCount - 1));
            Rect rect = CellRect(row, column, (int)_editorRowSpan, (int)_editorColumnSpan);
            _editor.Arrange(rect);
        }

        return finalSize;
    }

    private double TotalWidth => _columnWidths.Length == 0 ? 1 : Math.Max(1, _columnWidths.Sum());

    private double TotalHeight => _rowHeights.Length == 0 ? 1 : Math.Max(1, _rowHeights.Sum());

    // ============ 度量 ============

    private Typeface Typeface =>
        new(TextElement.GetFontFamily(this), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);

    private Typeface BoldTypeface =>
        new(TextElement.GetFontFamily(this), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

    private double FontSize => TextElement.GetFontSize(this);

    private double PixelsPerDip
    {
        get
        {
            try
            {
                return VisualTreeHelper.GetDpi(this).PixelsPerDip;
            }
            catch (InvalidOperationException)
            {
                return 1;
            }
        }
    }

    private double MeasureLineHeight(double ppd)
    {
        _formattedTextBuilds++;
        var text = new FormattedText("Ag", CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            Typeface, FontSize, Brushes.Black, ppd);
        return text.Height;
    }

    private double MeasureText(string text, bool bold)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        var key = (text, bold);
        if (_measureCache.TryGetValue(key, out double cached)) return cached;

        double ppd = PixelsPerDip;
        double widest = 0;
        foreach (string line in text.Split('\n'))
        {
            _formattedTextBuilds++;
            var formatted = new FormattedText(line, CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight, bold ? BoldTypeface : Typeface, FontSize, Brushes.Black,
                ppd);
            widest = Math.Max(widest, formatted.WidthIncludingTrailingWhitespace);
        }

        _measureCache[key] = widest;
        return widest;
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        _metricsDirty = true;
        _measureCache.Clear();
        _formattedCache.Clear();
        InvalidateMeasure();
        InvalidateVisual();
    }

    private void RefreshTheme()
    {
        _themeReady = true;
        _surfaceBrush = ThemeBrush("SurfaceBrush", Brushes.White);
        _headerBrush = ThemeBrush("SurfaceAltBrush", Brushes.WhiteSmoke);
        _hoverBrush = ThemeBrush("HoverBgBrush", Brushes.WhiteSmoke);
        _selectionBrush = ThemeBrush("LightAccentBrush", Brushes.LightBlue);
        _textBrush = ThemeBrush("TextBrush", Brushes.Black);
        _gridPen = FrozenPen(ThemeBrush("BorderBrush", Brushes.Gray), LineWidth);
        _focusPen = FrozenPen(ThemeBrush("PrimaryBrush", Brushes.DodgerBlue), 2);
        _formattedCache.Clear();
    }

    private void MeasureTable()
    {
        int rows = _document.RowCount;
        int columns = _document.ColumnCount;
        if (rows == 0 || columns == 0)
        {
            _baseColumnWidths = Array.Empty<double>();
            _columnWidths = Array.Empty<double>();
            _rowHeights = Array.Empty<double>();
            _columnOffsets = new[] { 0d };
            _rowOffsets = new[] { 0d };
            _maxRowSpan = 1;
            _maxColumnSpan = 1;
            _metricsDirty = true;
            return;
        }

        double ppd = PixelsPerDip;
        var style = (TextElement.GetFontFamily(this).Source, FontSize, ppd);
        if (!style.Equals(_metricsStyle))
        {
            _metricsStyle = style;
            _metricsDirty = true;
            _measureCache.Clear();
            _formattedCache.Clear();
        }

        if (_metricsDirty || _baseColumnWidths.Length != columns || _rowHeights.Length != rows)
        {
            _lineHeight = MeasureLineHeight(ppd);
            _baseColumnWidths = TableGridMetrics.MeasureBaseColumns(_document, MeasureText);
            _rowHeights = TableGridMetrics.MeasureRows(_document, _lineHeight);
            _maxRowSpan = 1;
            _maxColumnSpan = 1;
            for (int row = 0; row < rows; row++)
            {
                for (int column = 0; column < columns; column++)
                {
                    TableCell? cell = _document.AnchorCellAt(row, column);
                    if (cell == null) continue;
                    if (cell.RowSpan > _maxRowSpan) _maxRowSpan = Math.Min(rows, cell.RowSpan);
                    if (cell.ColumnSpan > _maxColumnSpan) _maxColumnSpan = Math.Min(columns, cell.ColumnSpan);
                }
            }

            _metricsDirty = false;
        }

        // 每次都从基础列宽克隆再按当前视口均摊：视口变窄列宽能缩回，同输入幂等。
        _columnWidths = TableGridMetrics.ApplyViewport(_baseColumnWidths, _viewportWidth);
        RebuildOffsets();
    }

    private void RebuildOffsets()
    {
        _columnOffsets = new double[_columnWidths.Length + 1];
        for (int i = 0; i < _columnWidths.Length; i++)
            _columnOffsets[i + 1] = _columnOffsets[i] + _columnWidths[i];
        _rowOffsets = new double[_rowHeights.Length + 1];
        for (int i = 0; i < _rowHeights.Length; i++)
            _rowOffsets[i + 1] = _rowOffsets[i] + _rowHeights[i];
    }

    /// <summary>第 row 行、第 column 列（跨 span 行 / 列）在控件里的矩形。</summary>
    public Rect CellRect(int row, int column, int rowSpan = 1, int columnSpan = 1)
    {
        if (_columnOffsets.Length == _columnWidths.Length + 1 &&
            _rowOffsets.Length == _rowHeights.Length + 1)
        {
            int column0 = Math.Clamp(column, 0, _columnWidths.Length);
            int column1 = Math.Clamp(column + columnSpan, column0, _columnWidths.Length);
            int row0 = Math.Clamp(row, 0, _rowHeights.Length);
            int row1 = Math.Clamp(row + rowSpan, row0, _rowHeights.Length);
            double left = _columnOffsets[column0];
            double top = _rowOffsets[row0];
            return new Rect(left, top,
                Math.Max(1, _columnOffsets[column1] - left),
                Math.Max(1, _rowOffsets[row1] - top));
        }

        double fallbackLeft = 0, fallbackTop = 0, fallbackWidth = 0, fallbackHeight = 0;
        for (int i = 0; i < column && i < _columnWidths.Length; i++) fallbackLeft += _columnWidths[i];
        for (int i = 0; i < row && i < _rowHeights.Length; i++) fallbackTop += _rowHeights[i];
        for (int i = column; i < column + columnSpan && i < _columnWidths.Length; i++)
            fallbackWidth += _columnWidths[i];
        for (int i = row; i < row + rowSpan && i < _rowHeights.Length; i++)
            fallbackHeight += _rowHeights[i];
        return new Rect(fallbackLeft, fallbackTop, Math.Max(1, fallbackWidth), Math.Max(1, fallbackHeight));
    }

    /// <summary>坐标 → 行列（表格外返回 (-1, -1)）。</summary>
    public (int Row, int Column) CellAt(Point point)
    {
        if (point.X < 0 || point.Y < 0) return (-1, -1);

        int row = -1, column = -1;
        double y = 0;
        for (int i = 0; i < _rowHeights.Length; i++)
        {
            if (point.Y < y + _rowHeights[i])
            {
                row = i;
                break;
            }

            y += _rowHeights[i];
        }

        double x = 0;
        for (int i = 0; i < _columnWidths.Length; i++)
        {
            if (point.X < x + _columnWidths[i])
            {
                column = i;
                break;
            }

            x += _columnWidths[i];
        }

        return row >= 0 && column >= 0 ? (row, column) : (-1, -1);
    }

    /// <summary>命中所在的合并格锚点（冒烟 / 自检用）。</summary>
    public (int Row, int Column) AnchorAt(Point point)
    {
        (int row, int column) = CellAt(point);
        return row >= 0 ? _document.AnchorAt(row, column) : (-1, -1);
    }

    // ============ 绘制 ============

    protected override void OnRender(DrawingContext dc)
    {
        _renderCount++;
        if (!_themeReady) RefreshTheme();

        dc.DrawRectangle(_surfaceBrush, null, new Rect(0, 0, ActualWidth, ActualHeight));
        if (_document.IsEmpty) return;

        int rows = _document.RowCount;
        int columns = _document.ColumnCount;
        double ppd = PixelsPerDip;

        ScrollViewer? viewer = FindScrollViewer(this);
        double offsetX = 0, offsetY = 0;
        double viewportWidth = double.PositiveInfinity, viewportHeight = double.PositiveInfinity;
        if (viewer != null)
        {
            offsetX = viewer.HorizontalOffset;
            offsetY = viewer.VerticalOffset;
            if (viewer.ViewportWidth > 0 && !double.IsNaN(viewer.ViewportWidth))
                viewportWidth = viewer.ViewportWidth;
            if (viewer.ViewportHeight > 0 && !double.IsNaN(viewer.ViewportHeight))
                viewportHeight = viewer.ViewportHeight;
        }

        int firstRow = 0, lastRow = rows - 1;
        int firstColumn = 0, lastColumn = columns - 1;
        if (double.IsFinite(viewportHeight))
        {
            firstRow = FirstVisible(_rowOffsets, rows, offsetY);
            lastRow = LastVisible(_rowOffsets, rows, offsetY + viewportHeight);
        }

        if (double.IsFinite(viewportWidth))
        {
            firstColumn = FirstVisible(_columnOffsets, columns, offsetX);
            lastColumn = LastVisible(_columnOffsets, columns, offsetX + viewportWidth);
        }

        // 合并格锚点可能在可见区左上方：往前扩最大跨行 / 跨列，保证跨进视口的合并格也画出来。
        int startRow = Math.Max(0, firstRow - Math.Max(1, _maxRowSpan) + 1);
        int startColumn = Math.Max(0, firstColumn - Math.Max(1, _maxColumnSpan) + 1);
        bool clipped = double.IsFinite(viewportWidth) || double.IsFinite(viewportHeight);
        double viewLeft = offsetX, viewTop = offsetY;
        double viewRight = double.IsFinite(viewportWidth) ? offsetX + viewportWidth : double.PositiveInfinity;
        double viewBottom = double.IsFinite(viewportHeight) ? offsetY + viewportHeight : double.PositiveInfinity;

        for (int row = startRow; row <= lastRow; row++)
        {
            for (int column = startColumn; column <= lastColumn; column++)
            {
                TableCell? cell = _document.AnchorCellAt(row, column);
                if (cell == null) continue;

                Rect rect = CellRect(row, column, cell.RowSpan, cell.ColumnSpan);
                if (clipped && (rect.Right < viewLeft || rect.Left > viewRight ||
                                rect.Bottom < viewTop || rect.Top > viewBottom))
                    continue;

                bool selected = false;
                for (int r = row; r < row + cell.RowSpan && !selected; r++)
                    for (int c = column; c < column + cell.ColumnSpan && !selected; c++)
                        selected = _selection.Contains(r, c);

                Brush background = selected ? _selectionBrush
                    : _hover == (row, column) ? _hoverBrush
                    : cell.Header ? _headerBrush
                    : _surfaceBrush;

                dc.DrawRectangle(background, null, rect);
                dc.DrawRectangle(null, _gridPen, Inset(rect, LineWidth / 2));

                string text = cell.Text;
                if (text.Length > 0)
                {
                    double maxWidth = Math.Max(1, rect.Width - Padding * 2 - LineWidth * 2);
                    double maxHeight = Math.Max(1, rect.Height - Padding * 2 - LineWidth * 2);
                    var key = new CellTextKey(text, cell.Header, FontSize, ppd, maxWidth, maxHeight);
                    if (!_formattedCache.TryGetValue(key, out FormattedText? formatted))
                    {
                        if (_formattedCache.Count >= FormattedTextCacheLimit) _formattedCache.Clear();
                        _formattedTextBuilds++;
                        var typeface = cell.Header ? BoldTypeface : Typeface;
                        formatted = new FormattedText(text, CultureInfo.CurrentUICulture,
                            FlowDirection.LeftToRight, typeface, FontSize, _textBrush, ppd)
                        {
                            MaxTextWidth = maxWidth,
                            MaxTextHeight = maxHeight,
                            MaxLineCount = 3,
                            Trimming = TextTrimming.CharacterEllipsis,
                        };
                        _formattedCache[key] = formatted;
                    }

                    double top = rect.Top + Math.Max(Padding, (rect.Height - formatted.Height) / 2);
                    dc.DrawText(formatted, new Point(rect.Left + Padding + LineWidth, top));
                }

                if ((row, column) == _current && !IsEditing)
                    dc.DrawRectangle(null, _focusPen, Inset(rect, 1));
            }
        }
    }

    private static ScrollViewer? FindScrollViewer(DependencyObject start)
    {
        DependencyObject? current = start;
        while (current != null)
        {
            current = VisualTreeHelper.GetParent(current);
            if (current is ScrollViewer viewer) return viewer;
        }

        return null;
    }

    private static int FirstVisible(double[] offsets, int count, double start)
    {
        int index = 0;
        while (index < count - 1 && offsets[index + 1] <= start) index++;
        return index;
    }

    private static int LastVisible(double[] offsets, int count, double end)
    {
        int index = count - 1;
        while (index > 0 && offsets[index] >= end) index--;
        return index;
    }

    private static Rect Inset(Rect rect, double amount) => new(
        rect.X + amount, rect.Y + amount,
        Math.Max(0, rect.Width - amount * 2), Math.Max(0, rect.Height - amount * 2));

    private static Brush ThemeBrush(string key, Brush fallback)
    {
        Brush brush = Application.Current?.TryFindResource(key) as Brush ?? fallback;
        if (brush.IsFrozen) return brush;
        Brush frozen = brush.CloneCurrentValue();
        frozen.Freeze();
        return frozen;
    }

    private static Pen FrozenPen(Brush brush, double thickness)
    {
        var pen = new Pen(brush, thickness);
        pen.Freeze();
        return pen;
    }
}
