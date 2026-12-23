using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Rendering;
using LTools.Views.Controls;

namespace LTools.Views;

/// <summary>
/// 文本编辑器的查找 / 替换：源码与 Markdown 预览共用一条查找条。
/// </summary>
/// <remarks>
/// 源码用 AvalonEdit 的背景渲染层画全部命中，当前命中额外选中；预览用 RichTextBox + 自绘命中框
/// （与速记预览同一套思路）。查找选项（区分大小写 / 全词 / 正则）对两边都生效；替换只在源码视图。
/// </remarks>
public partial class TextViewWindow
{
    private sealed record SourceMatch(int Start, int Length, Match Match);

    private readonly List<SourceMatch> _sourceMatches = new();
    private readonly List<MarkdownPreviewSearch.Match> _previewMatches = new();
    private SourceFindRenderer? _sourceRenderer;
    private int _findIndex = -1;
    private bool _findInPreview;
    private bool _suppressFindRefresh;

    private const int MaxPreviewHighlightBoxes = 200;

    private bool FindVisible => FindBar.Visibility == Visibility.Visible;

    private void InitializeFind()
    {
        _sourceRenderer = new SourceFindRenderer();
        Body.Editor.TextArea.TextView.BackgroundRenderers.Add(_sourceRenderer);

        var brush = FindResource("EditorSelectionBrush") as SolidColorBrush ?? Brushes.LightBlue;
        _sourceRenderer.AllBrush = new SolidColorBrush(brush.Color) { Opacity = 0.30 };
        _sourceRenderer.CurrentBrush = new SolidColorBrush(brush.Color) { Opacity = 0.65 };
    }

    /// <summary>Ctrl+F / Ctrl+H：打开查找条；替换只对可编辑的源码视图开放。</summary>
    private void OpenFind(bool replace, bool useSelection)
    {
        if (replace && !_editable) replace = false;

        // 替换必须回到源码：预览是只读的
        if (replace && MarkdownView.Visibility == Visibility.Visible)
        {
            PreviewCheck.IsChecked = false;
            ApplyView();
        }

        _findInPreview = IsMarkdown && MarkdownView.Visibility == Visibility.Visible;
        FindBar.Visibility = Visibility.Visible;
        UpdateFindChrome();

        if (useSelection && !_findInPreview && Body.Editor.SelectionLength > 0)
        {
            string selected = Body.Editor.SelectedText;
            if (selected.Length > 0 && !selected.Contains('\n'))
                FindBox.Text = selected.Trim();
        }

        FindBox.Focus();
        FindBox.SelectAll();
        if (FindBox.Text.Length > 0) RunFind(resetIndex: true);
        else ClearFindMatches();


        if (replace) ShowReplaceRow(true);
    }

    private void CloseFind()
    {
        FindBar.Visibility = Visibility.Collapsed;
        ClearFindMatches();
        FindCount.Text = "";
        ReplaceStatus.Text = "";
        if (_findInPreview) MarkdownView.Focus();
        else Body.FocusEditor();
    }

    private void UpdateFindChrome()
    {
        bool preview = IsMarkdown && MarkdownView.Visibility == Visibility.Visible;
        ReplaceToggle.Visibility = _editable && !preview ? Visibility.Visible : Visibility.Collapsed;
        if (!_editable || preview) ShowReplaceRow(false);
    }

    private void ShowReplaceRow(bool show)
    {
        ReplaceRow.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (show) ReplaceBox.Focus();
    }

    private void FindBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!FindVisible) return;
        RunFind(resetIndex: true);
    }

    private void FindOption_Changed(object sender, RoutedEventArgs e)
    {
        if (!FindVisible) return;
        _sourceMatches.Clear();
        _previewMatches.Clear();
        _findIndex = -1;
        RunFind(resetIndex: true);
    }

    private void FindPrev_Click(object sender, RoutedEventArgs e) => StepFind(-1);

    private void FindNext_Click(object sender, RoutedEventArgs e) => StepFind(1);

    private void FindClose_Click(object sender, RoutedEventArgs e) => CloseFind();

    private void FindBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            StepFind((Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? -1 : 1);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            CloseFind();
            e.Handled = true;
        }
    }

    private void ReplaceBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            ReplaceOne_Click(sender, e);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            CloseFind();
            e.Handled = true;
        }
    }

    private void ReplaceToggle_Click(object sender, RoutedEventArgs e)
    {
        if (!_editable) return;
        if (ReplaceRow.Visibility == Visibility.Visible) ShowReplaceRow(false);
        else
        {
            if (_findInPreview)
            {
                PreviewCheck.IsChecked = false;
                ApplyView();
                _findInPreview = false;
            }
            ShowReplaceRow(true);
        }
    }

    private void ReplaceOne_Click(object sender, RoutedEventArgs e)
    {
        if (_findInPreview || !_editable) return;
        if (_sourceMatches.Count == 0) { RunFind(resetIndex: true); return; }
        if (_findIndex < 0 || _findIndex >= _sourceMatches.Count) _findIndex = 0;

        SourceMatch match = _sourceMatches[_findIndex];
        string text = ReplacementFor(match);

        _suppressFindRefresh = true;
        try { Body.Editor.Document.Replace(match.Start, match.Length, text); }
        finally { _suppressFindRefresh = false; }
        RunFind(resetIndex: false, preferOffset: match.Start + text.Length);
        ReplaceStatus.Text = "已替换";
    }

    private void ReplaceAll_Click(object sender, RoutedEventArgs e)
    {
        if (_findInPreview || !_editable) return;
        if (_sourceMatches.Count == 0) { RunFind(resetIndex: true); return; }

        var matches = new List<SourceMatch>(_sourceMatches);
        _suppressFindRefresh = true;
        Body.Editor.Document.BeginUpdate();
        try
        {
            for (int i = matches.Count - 1; i >= 0; i--)
            {
                SourceMatch match = matches[i];
                Body.Editor.Document.Replace(match.Start, match.Length, ReplacementFor(match));
            }
        }
        finally
        {
            Body.Editor.Document.EndUpdate();
            _suppressFindRefresh = false;
        }

        RunFind(resetIndex: true);
        ReplaceStatus.Text = $"已替换 {matches.Count} 处";
    }

    private string ReplacementFor(SourceMatch match)
    {
        string replacement = ReplaceBox.Text ?? "";
        if (!_findRegex) return replacement;
        try { return match.Match.Result(replacement); }
        catch (ArgumentException) { return replacement; }
    }

    // ============ 匹配 ============

    private bool _findCase;
    private bool _findWhole;
    private bool _findRegex;

    private void RunFind(bool resetIndex, int preferOffset = -1, bool select = true)
    {
        ReplaceStatus.Text = "";
        _findCase = FindCase.IsChecked == true;
        _findWhole = FindWhole.IsChecked == true;
        _findRegex = FindRegex.IsChecked == true;

        string query = FindBox.Text ?? "";
        if (query.Length == 0)
        {
            ClearFindMatches();
            FindCount.Text = "";
            return;
        }

        Regex regex;
        try { regex = BuildFindRegex(query); }
        catch (ArgumentException)
        {
            ClearFindMatches();
            FindCount.Text = "正则无效";
            return;
        }

        _findInPreview = IsMarkdown && MarkdownView.Visibility == Visibility.Visible;
        if (_findInPreview) RunPreviewFind(regex, resetIndex, select);
        else RunSourceFind(regex, resetIndex, preferOffset, select);
    }

    private Regex BuildFindRegex(string query)
    {
        string pattern = _findRegex ? query : Regex.Escape(query);
        if (_findWhole)
            pattern = $@"(?<![A-Za-z0-9_]){pattern}(?![A-Za-z0-9_])";

        var options = RegexOptions.Multiline;
        if (!_findCase) options |= RegexOptions.IgnoreCase;
        return new Regex(pattern, options);
    }

    private void RunSourceFind(Regex regex, bool resetIndex, int preferOffset, bool select)
    {
        _sourceMatches.Clear();
        _previewMatches.Clear();
        foreach (Match match in regex.Matches(Body.Text))
        {
            if (match.Length > 0) _sourceMatches.Add(new SourceMatch(match.Index, match.Length, match));
        }

        if (_sourceMatches.Count == 0)
        {
            _findIndex = -1;
            FindCount.Text = "0";
            UpdateSourceHighlights();
            return;
        }

        if (preferOffset >= 0)
        {
            int index = _sourceMatches.FindIndex(m => m.Start >= preferOffset);
            _findIndex = index >= 0 ? index : 0;
        }
        else if (resetIndex || _findIndex < 0 || _findIndex >= _sourceMatches.Count)
        {
            _findIndex = 0;
        }

        if (!select)
        {
            FindCount.Text = (_findIndex + 1) + "/" + _sourceMatches.Count;
            UpdateSourceHighlights();
            return;
        }

        SelectSourceMatch(_findIndex);
    }

    private void RunPreviewFind(Regex regex, bool resetIndex, bool select)
    {
        _sourceMatches.Clear();
        _previewMatches.Clear();
        if (MarkdownView.Document != null)
        {
            foreach (var match in MarkdownPreviewSearch.Find(MarkdownView.Document, regex))
                _previewMatches.Add(match);
        }

        if (_previewMatches.Count == 0)
        {
            _findIndex = -1;
            FindCount.Text = "0";
            DrawPreviewHighlights();
            return;
        }

        if (resetIndex || _findIndex < 0 || _findIndex >= _previewMatches.Count) _findIndex = 0;

        if (!select)
        {
            FindCount.Text = (_findIndex + 1) + "/" + _previewMatches.Count;
            DrawPreviewHighlights();
            return;
        }

        SelectPreviewMatch(_findIndex);
    }

    private void StepFind(int delta)
    {
        if (!FindVisible) return;

        bool preview = IsMarkdown && MarkdownView.Visibility == Visibility.Visible;
        if (preview)
        {
            if (_previewMatches.Count == 0) { RunFind(resetIndex: true); return; }
            _findIndex = (_findIndex + delta + _previewMatches.Count) % _previewMatches.Count;
            SelectPreviewMatch(_findIndex);
        }
        else
        {
            if (_sourceMatches.Count == 0) { RunFind(resetIndex: true); return; }
            _findIndex = (_findIndex + delta + _sourceMatches.Count) % _sourceMatches.Count;
            SelectSourceMatch(_findIndex);
        }
    }

    private void SelectSourceMatch(int index)
    {
        if (index < 0 || index >= _sourceMatches.Count) return;
        SourceMatch match = _sourceMatches[index];

        Body.Editor.Select(match.Start, match.Length);
        var line = Body.Editor.Document.GetLineByOffset(match.Start);
        Body.Editor.ScrollTo(line.LineNumber, match.Start - line.Offset + 1);

        FindCount.Text = (index + 1) + "/" + _sourceMatches.Count;
        _findIndex = index;
        UpdateSourceHighlights();
    }

    private void SelectPreviewMatch(int index)
    {
        if (index < 0 || index >= _previewMatches.Count) return;
        MarkdownPreviewSearch.Match match = _previewMatches[index];

        MarkdownView.Selection.Select(match.Start, match.End);
        FindCount.Text = (index + 1) + "/" + _previewMatches.Count;
        _findIndex = index;
        DrawPreviewHighlights();

        Rect rect = match.Start.GetCharacterRect(LogicalDirection.Forward);
        MarkdownView.ScrollToVerticalOffset(Math.Max(0, MarkdownView.VerticalOffset + rect.Top - 40));
    }

    // ============ 命中高亮 ============

    private void UpdateSourceHighlights()
    {
        if (_sourceRenderer == null) return;
        _sourceRenderer.Matches = _sourceMatches;
        _sourceRenderer.CurrentIndex = _findIndex;
        Body.Editor.TextArea.TextView.InvalidateLayer(KnownLayer.Selection);
    }

    private void ClearFindMatches()
    {
        _sourceMatches.Clear();
        _previewMatches.Clear();
        _findIndex = -1;
        UpdateSourceHighlights();
        HidePreviewHighlights();
    }

    private void HidePreviewHighlights()
    {
        FindLayer.Children.Clear();
        FindLayer.Visibility = Visibility.Collapsed;
    }

    private void DrawPreviewHighlights()
    {
        FindLayer.Children.Clear();
        if (!_findInPreview || _previewMatches.Count == 0 || !FindVisible)
        {
            FindLayer.Visibility = Visibility.Collapsed;
            return;
        }

        var brush = FindResource("EditorSelectionBrush") as Brush ?? Brushes.LightBlue;
        int drawn = 0;
        for (int i = 0; i < _previewMatches.Count && drawn < MaxPreviewHighlightBoxes; i++)
        {
            bool current = i == _findIndex;
            foreach (Rect rect in MarkdownPreviewSearch.Rects(_previewMatches[i]))
            {
                if (rect.Width <= 0 || rect.Height <= 0) continue;
                var box = new Border
                {
                    Background = brush,
                    Opacity = current ? 0.6 : 0.3,
                    CornerRadius = new CornerRadius(2),
                    Width = rect.Width,
                    Height = rect.Height,
                };
                Canvas.SetLeft(box, rect.Left);
                Canvas.SetTop(box, rect.Top);
                FindLayer.Children.Add(box);
                drawn++;
            }
        }
        FindLayer.Visibility = FindLayer.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void MarkdownView_ScrollChanged(object sender, ScrollChangedEventArgs e) => DrawPreviewHighlights();

    private void MarkdownView_SizeChanged(object sender, SizeChangedEventArgs e) => DrawPreviewHighlights();

    private void MarkdownView_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (VisualTree.FindAncestor<Hyperlink>(e.OriginalSource as DependencyObject) != null) return;
        TryJumpFromPreviewPoint(e.GetPosition(MarkdownView));
    }

    /// <summary>双击预览里的某一点：定位到源码行并切回源码，返回是否跳了（冒烟直接调它）。</summary>
    internal bool TryJumpFromPreviewPoint(Point point)
    {
        if (MarkdownView.Visibility != Visibility.Visible || MarkdownView.Document == null) return false;
        TextPointer? position = MarkdownView.GetPositionFromPoint(point, true);
        int? line = position == null ? null : MarkdownPreviewSearch.SourceLineOf(position);
        if (line == null) return false;

        PreviewCheck.IsChecked = false;
        ApplyView();
        JumpToLine(line.Value);
        return true;
    }

    /// <summary>内容换了 / 切了视图：查找条还开着就重算一遍，否则清掉旧命中。</summary>
    /// <remarks>重算时**不动光标 / 选区**：用户可能正一边开着查找条一边改正文，别把光标拽到第一个命中上。</remarks>
    private void RefreshFindAfterChange()
    {
        if (!FindVisible) return;
        _findInPreview = IsMarkdown && MarkdownView.Visibility == Visibility.Visible;
        UpdateFindChrome();
        if (string.IsNullOrEmpty(FindBox.Text)) { ClearFindMatches(); return; }
        RunFind(resetIndex: false, select: false);
    }

    // ============ 源码命中绘制 ============

    private sealed class SourceFindRenderer : IBackgroundRenderer
    {
        public List<SourceMatch> Matches { get; set; } = new();
        public int CurrentIndex { get; set; } = -1;
        public Brush AllBrush { get; set; } = Brushes.Transparent;
        public Brush CurrentBrush { get; set; } = Brushes.Transparent;
        public KnownLayer Layer => KnownLayer.Selection;

        public void Draw(TextView textView, DrawingContext drawingContext)
        {
            if (Matches.Count == 0) return;
            textView.EnsureVisualLines();

            for (int i = 0; i < Matches.Count; i++)
            {
                SourceMatch match = Matches[i];
                foreach (Rect rect in BackgroundGeometryBuilder.GetRectsForSegment(
                             textView, new TextSegment { StartOffset = match.Start, Length = match.Length }))
                {
                    if (rect.Width <= 0 || rect.Height <= 0) continue;
                    drawingContext.DrawRectangle(i == CurrentIndex ? CurrentBrush : AllBrush, null, rect);
                }
            }
        }
    }
}
