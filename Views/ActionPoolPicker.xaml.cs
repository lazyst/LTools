using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using LTools.Config;
using LTools.Core;
using LTools.Core.Actions;
using LTools.Features;
using LTools.Features.Builtin;
using LTools.Features.Panel;
using LTools.Views.Controls;

namespace LTools.Views;

/// <summary>
/// 动作池选择器：左列表 + 右预览。
/// <para>
/// 左列表一行一个动作（图标 + 名称 + 步数 / 宏），顶部「最近使用」在前；
/// 右侧给出这个动作的步骤与变量——名字叫「2」「清理选中文…」也看得出是什么。
/// 单击选中，双击 / Enter 直接确定；↑↓ 在搜索框里也能换行。
/// </para>
/// <para>供「菜单组」页和「超级面板」槽位共用。</para>
/// </remarks>
public partial class ActionPoolPicker : Window
{
    /// <summary>「最近使用」保留几条。</summary>
    private const int RecentMax = 6;

    /// <summary>预览里最多列几步（太多的动作没必要全铺开）。</summary>
    private const int PreviewSteps = 10;

    private readonly List<ActionRow> _all = new();
    private ListCollectionView? _view;
    private List<string> _recent = new();
    private ActionRow? _current;
    private readonly SearchDebounce _searchDebounce;

    /// <summary>只列符合条件的动作（非 null 时同时不列内置功能）；「再次运行时」选目标动作用。</summary>
    private readonly Func<ActionDto, bool>? _actionFilter;

    /// <summary>多选模式（动作组「添加动作」）：左侧行可勾选，按勾选顺序返回动作 Id 列表。</summary>
    private readonly bool _multi;
    private readonly HashSet<string> _already;
    private readonly List<string> _picked = new();

    /// <summary>打开时指定的动作已不在池里：不自动改选，免得按一次确定就把槽位换掉。</summary>
    private bool _preselectMissing;

    /// <summary>选中的动作 Id；取消（Esc / 关闭）后为 null。</summary>
    public string? Result { get; private set; }

    /// <summary>多选模式下按勾选顺序返回的动作 Id。</summary>
    public IReadOnlyList<string> PickedIds => _picked;

    /// <summary>是否按过「确定」（双击 / Enter 也算）。取消时把 <see cref="Result"/> 清空，调用方只看它。</summary>
    private bool _accepted;

    /// <param name="title">窗口标题。</param>
    /// <param name="actionFilter">非 null 时只列满足条件的动作，且不列内置功能（再次运行目标用）。</param>
    private ActionPoolPicker(string title, string? preselectId = null,
        Func<ActionDto, bool>? actionFilter = null, bool multi = false,
        IReadOnlyCollection<string>? alreadyInGroup = null)
    {
        InitializeComponent();
        _actionFilter = actionFilter;
        _multi = multi;
        _already = new HashSet<string>(alreadyInGroup ?? Array.Empty<string>(), StringComparer.Ordinal);
        WindowChromeHelper.FixMaximize(this);
        Title = title;
        if (_multi)
        {
            NewButton.Visibility = Visibility.Collapsed;
            OkButton.Content = "添加 (0)";
            OkButton.IsEnabled = false;
            HintText.Text = "勾选要加入动作组的动作（按勾选顺序添加）";
        }

        _recent = LoadRecent();
        _searchDebounce = new SearchDebounce(150, ApplySearch);
        Closed += (_, _) => _searchDebounce.Cancel();
        BuildRows();
        ApplyFilter("");

        if (!string.IsNullOrEmpty(preselectId))
        {
            if (_all.Any(r => r.Id == preselectId))
            {
                Result = preselectId;
                SelectById(preselectId!);
            }
            else
            {
                // 动作池里已经没有它了：原样保留 Id（旧行为），但不自动选第一项
                Result = preselectId;
                _preselectMissing = true;
            }
        }

        EnsureSelection();
        UpdateHint();

        Loaded += (_, _) => SearchBox.Focus();
        PreviewKeyDown += OnPreviewKeyDown;
    }

    /// <summary>打开动作选择器；确定返回选中的 Id（含内置功能引用），取消 / 关窗返回 null。</summary>
    public static string? Show(Window? owner, string title, string? preselectId = null,
        Func<ActionDto, bool>? actionFilter = null)
    {
        var picker = new ActionPoolPicker(title, preselectId, actionFilter);
        return WindowDialogs.ShowDialog(picker, owner) == true ? picker.Result : null;
    }

    /// <summary>打开动作多选选择器（动作组添加成员）：只列动作库里的动作，返回按勾选顺序的 Id 列表。</summary>
    public static List<string> ShowMany(Window? owner, string title, IReadOnlyCollection<string> alreadyInGroup)
    {
        var picker = new ActionPoolPicker(title, null, _ => true, multi: true, alreadyInGroup: alreadyInGroup);
        return WindowDialogs.ShowDialog(picker, owner) == true
            ? picker.PickedIds.ToList()
            : new List<string>();
    }

    // ============ 数据 ============

    private void BuildRows()
    {
        _all.Clear();
        foreach (var a in ActionRegistry.All
                     .Where(a => _actionFilter == null || _actionFilter(a))
                     .OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            ActionProgram? program = a.Program;
            bool macro = MacroAction.IsMacro(a);

            bool already = _multi && _already.Contains(a.Id);
            var row = new ActionRow
            {
                Id = a.Id,
                Name = string.IsNullOrWhiteSpace(a.Name) ? a.Id : a.Name,
                IconRef = ActionIconRef.ForAction(a),
                IsMacro = macro,
                TypeLabel = macro ? "键鼠回放" : "动作",
                Description = macro
                    ? MacroAction.SummaryOf(a) ?? "还没有录制数据"
                    : program?.Description ?? "",
                StepCount = program?.Steps.Count ?? 0,
                PickVisibility = _multi ? Visibility.Visible : Visibility.Collapsed,
                PickEnabled = _multi && !already,
                Already = already,
            };

            if (program != null)
            {
                foreach (var step in program.Steps.Take(PreviewSteps))
                    row.Steps.Add((StepSummary.Title(step), StepSummary.Describe(step, program)));
                foreach (var variable in program.Variables) row.Variables.Add(variable.Key);
                row.ParamHint = ActionParams.Describe(a);
            }

            row.RightText = already
                ? "已在本组"
                : macro ? "回放" : row.StepCount > 0 ? $"{row.StepCount} 步" : "";
            row.Summary = BuildSearchText(row);
            _all.Add(row);
        }

        // 内置功能（常用功能 / LTools 功能）：不是动作、不可编辑，选中后直接放进面板 / 快捷键
        if (_actionFilter == null)
        {
            foreach (var def in FeatureCatalog.All)
            {
                string group = FeatureCatalog.GroupName(def.Group);
                var row = new ActionRow
                {
                    Id = def.DefaultReference,
                    Name = def.Name,
                    IconRef = ActionIconRef.FromKey(string.IsNullOrWhiteSpace(def.Icon) ? IconCatalog.Default : def.Icon),
                    TypeLabel = def.Category.Length > 0 ? "功能 · " + def.Category : group,
                    Description = def.Description,
                    IsFeature = true,
                    Section = def.Category.Length > 0 ? group + " · " + def.Category : group,
                };
                foreach (var p in def.Params) row.Params.Add($"{p.Label}：{p.Default}");
                row.RightText = def.HasParams ? $"{def.Params.Length} 个参数" : "";
                row.Summary = BuildSearchText(row);
                _all.Add(row);
            }
        }
    }

    /// <summary>搜索匹配的文本：名称 + 说明 + 类型 + 每步的标题与参数 + 变量名。</summary>
    private static string BuildSearchText(ActionRow row)
    {
        var text = new System.Text.StringBuilder(row.Name);
        text.Append(' ').Append(row.TypeLabel);
        if (row.Description.Length > 0) text.Append(' ').Append(row.Description);
        foreach (var (title, detail) in row.Steps)
            text.Append(' ').Append(title).Append(' ').Append(detail);
        foreach (string key in row.Variables) text.Append(' ').Append(key);
        foreach (string param in row.Params) text.Append(' ').Append(param);
        return text.ToString();
    }

    private void ApplyFilter(string? keyword)
    {
        string kw = (keyword ?? "").Trim();
        var rows = new List<ActionRow>();

        if (kw.Length == 0)
        {
            // 「最近使用」在前，其余进「全部动作」（不在两组里重复出现）
            var recentIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (string id in _recent)
            {
                if (recentIds.Count >= RecentMax) break;
                var row = _all.FirstOrDefault(x => x.Id == id);
                if (row == null) continue;
                row.Group = "最近使用";
                rows.Add(row);
                recentIds.Add(id);
            }

            var rest = _all.Where(x => !recentIds.Contains(x.Id)).ToList();
            int actionCount = rest.Count(x => !x.IsFeature);
            string actionsGroup = $"全部动作 · {actionCount}";
            foreach (var row in rest)
            {
                row.Group = row.IsFeature ? row.Section : actionsGroup;
                rows.Add(row);
            }
        }
        else
        {
            rows = _all
                .Where(x => x.Summary.Contains(kw, StringComparison.CurrentCultureIgnoreCase))
                .ToList();
            string group = $"搜索结果 · {rows.Count}";
            foreach (var row in rows) row.Group = group;
        }

        _view = new ListCollectionView(rows);
        _view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(ActionRow.Group)));
        ActionList.ItemsSource = _view;

        CountText.Text = kw.Length == 0 ? $"{_all.Count} 项" : $"匹配 {rows.Count} / {_all.Count}";
        EmptyHint.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>筛选后保持选中：原选中还在就留着，否则选第一项（没有动作时清空预览）。</summary>
    private void EnsureSelection()
    {
        if (_view == null) return;
        var rows = _view.Cast<ActionRow>().ToList();

        if (_preselectMissing && _current == null)
        {
            UpdatePreview();
            return;
        }

        ActionRow? target = null;
        if (!string.IsNullOrEmpty(Result)) target = rows.FirstOrDefault(r => r.Id == Result);
        target ??= rows.FirstOrDefault();

        if (target == null)
        {
            _current = null;
            UpdatePreview();
            return;
        }

        ActionList.SelectedItem = target;
        ActionList.ScrollIntoView(target);
    }

    private void SelectById(string id)
    {
        var row = _view?.Cast<ActionRow>().FirstOrDefault(r => r.Id == id);
        if (row == null) return;
        ActionList.SelectedItem = row;
        ActionList.ScrollIntoView(row);
    }

    // ============ 预览 ============

    private void UpdatePreview()
    {
        PreviewHost.Children.Clear();

        if (_current == null)
        {
            PreviewHost.Children.Add(new TextBlock
            {
                Text = "在左侧选一个动作，这里会显示它的步骤、变量和已经放到的面板位置。",
                Foreground = Res("HintTextBrush"),
                TextWrapping = TextWrapping.Wrap,
                MaxWidth = 400,
                HorizontalAlignment = HorizontalAlignment.Left,
            });
            return;
        }

        PreviewHost.Children.Add(BuildHeader(_current));

        if (!string.IsNullOrWhiteSpace(_current.Description))
        {
            PreviewHost.Children.Add(new TextBlock
            {
                Text = _current.Description,
                Margin = new Thickness(0, 12, 0, 0),
                TextWrapping = TextWrapping.Wrap,
                Foreground = Res("SecondaryTextBrush"),
            });
        }

        if (_current.IsFeature)
        {
            var def = FeatureCatalog.Find(FeatureRef.IdOf(_current.Id));
            AddSection(def is { HasParams: true } ? $"参数（{def.Params.Length}）" : "参数");
            if (def is not { HasParams: true })
            {
                AddMuted("这个功能没有可调参数，放到面板 / 快捷键后点一下就直接执行。");
            }
            else
            {
                foreach (var p in def.Params)
                {
                    string value = p.Default.Length > 0 ? p.Default : "（空）";
                    string detail = p.Kind switch
                    {
                        FeatureParamKind.Choice => p.Options?
                            .FirstOrDefault(o => o.Value == p.Default)?.Label ?? value,
                        _ => value,
                    };
                    PreviewHost.Children.Add(new TextBlock
                    {
                        Text = $"· {p.Label}：{detail}",
                        Margin = new Thickness(0, 2, 0, 2),
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        ToolTip = p.Hint,
                    });
                }
                AddMuted("加到面板 / 快捷键时会先弹出这个参数表，可以按位置填不同值。");
            }

            AddPickerHint();
            return;
        }

        if (_current.IsMacro)
        {
            // 键鼠回放动作只有一个「键鼠回放」步骤，把时长 / 事件数说清楚比列步骤有用。
            AddSection("键鼠回放");
            AddMuted(_current.Description.Length > 0 ? _current.Description : "还没有录制数据");
            AddPickerHint();
            return;
        }

        AddSection(_current.StepCount > 0 ? $"步骤（{_current.StepCount}）" : "步骤");
        if (_current.Steps.Count == 0)
        {
            AddMuted("这个动作还没有步骤，可以在编辑器里添加。");
        }
        else
        {
            for (int i = 0; i < _current.Steps.Count; i++)
                PreviewHost.Children.Add(BuildStepRow(i + 1, _current.Steps[i]));
            if (_current.StepCount > _current.Steps.Count)
                AddMuted($"…… 还有 {_current.StepCount - _current.Steps.Count} 步");
        }

        if (_current.Variables.Count > 0)
        {
            AddSection("变量");
            var wrap = new WrapPanel { Margin = new Thickness(0, 2, 0, 0) };
            foreach (string key in _current.Variables) wrap.Children.Add(BuildChip("${" + key + "}"));
            PreviewHost.Children.Add(wrap);
        }

        // 「要填参数」得在这页就看得见：放进面板 / 快捷键 / 悬浮之后，每次运行都先问一次
        if (_current.ParamHint.Length > 0)
            AddMuted(_current.ParamHint + "，放进面板 / 快捷键 / 悬浮后每次运行都先问一次");

        AddPickerHint();
    }

    private void AddPickerHint() => PreviewHost.Children.Add(new TextBlock
    {
        Text = _multi ? "点击左侧行勾选 / 取消，按勾选顺序加入动作组" : "双击列表项可直接确定，↑↓ 切换",
        Margin = new Thickness(0, 18, 0, 0),
        FontSize = 11.5,
        Foreground = Res("HintTextBrush"),
    });

    private UIElement BuildHeader(ActionRow row)
    {
        var head = new Grid();
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        // 详情头部预览框：保留轻量框但改白底 + 细描边（不再用浅灰填充块）
        var chip = new Border
        {
            Width = 44,
            Height = 44,
            CornerRadius = new CornerRadius(10),
            Background = Res("SurfaceBrush"),
            BorderBrush = Res("BorderBrush"),
            BorderThickness = new Thickness(1),
            Child = new ActionIconView
            {
                IconRef = row.IconRef,
                Width = 24,
                Height = 24,
                Weight = ActionIconWeight.Regular,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = Res("TextBrush"),
            },
        };
        head.Children.Add(chip);

        var text = new StackPanel
        {
            Margin = new Thickness(12, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        text.Children.Add(new TextBlock
        {
            Text = row.Name,
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        text.Children.Add(new TextBlock
        {
            Text = MetaText(row),
            Margin = new Thickness(0, 3, 0, 0),
            FontSize = 11.5,
            Foreground = Res("SecondaryTextBrush"),
            TextWrapping = TextWrapping.Wrap,
        });
        Grid.SetColumn(text, 1);
        head.Children.Add(text);
        return head;
    }

    /// <summary>「动作 · 已用于 全局 · 常用」——放没放到面板、放在哪，一眼看到。</summary>
    private static string MetaText(ActionRow row)
    {
        var parts = new List<string> { row.TypeLabel };
        List<PanelLibrary.PanelReference> refs;
        try { refs = PanelLibrary.FindReferences(row.Id); }
        catch (Exception) { refs = new List<PanelLibrary.PanelReference>(); }

        if (refs.Count == 0) parts.Add("未放到面板");
        else
        {
            var firstRef = refs[0];
            string one = $"已用于 {firstRef.Area} · {firstRef.SceneName} · {firstRef.GroupName}";
            parts.Add(refs.Count > 1 ? $"{one} 等 {refs.Count} 处" : one);
        }

        return string.Join(" · ", parts);
    }

    private UIElement BuildStepRow(int index, (string Title, string Detail) step)
    {
        var grid = new Grid { Margin = new Thickness(0, 2, 0, 2) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var badge = new Border
        {
            Width = 18,
            Height = 18,
            CornerRadius = new CornerRadius(9),
            Background = Res("SurfaceBrush"),
            BorderBrush = Res("BorderBrush"),
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = index.ToString(),
                FontSize = 10,
                Foreground = Res("HintTextBrush"),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
        grid.Children.Add(badge);

        var line = new TextBlock
        {
            Margin = new Thickness(8, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            ToolTip = step.Detail.Length > 0 ? $"{step.Title} {step.Detail}" : step.Title,
        };
        line.Inlines.Add(new Run(step.Title) { Foreground = Res("TextBrush") });
        if (step.Detail.Length > 0)
        {
            line.Inlines.Add(new Run(" " + step.Detail) { Foreground = Res("SecondaryTextBrush") });
        }
        Grid.SetColumn(line, 1);
        grid.Children.Add(line);
        return grid;
    }

    private Border BuildChip(string text) => new()
    {
        Background = Res("SurfaceAltBrush"),
        BorderBrush = Res("BorderBrush"),
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(4),
        Padding = new Thickness(6, 1, 6, 1),
        Margin = new Thickness(0, 0, 6, 6),
        Child = new TextBlock { Text = text, FontSize = 11.5, Foreground = Res("SecondaryTextBrush") },
    };

    private void AddSection(string title) => PreviewHost.Children.Add(new TextBlock
    {
        Text = title,
        Margin = new Thickness(0, 16, 0, 4),
        FontSize = 11,
        Foreground = Res("HintTextBrush"),
    });

    private void AddMuted(string text) => PreviewHost.Children.Add(new TextBlock
    {
        Text = text,
        Foreground = Res("HintTextBrush"),
        TextWrapping = TextWrapping.Wrap,
    });

    private Brush Res(string key) => (Brush)FindResource(key);

    // ============ 事件 ============

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        _searchDebounce.Signal();
    }

    /// <summary>
    /// 防抖落定后才重建 ListCollectionView：每敲一键都 new 一个视图 + 让列表重新分组布局，
    /// 会把光标顶住一下；↑↓ / Enter 由 <c>OnPreviewKeyDown</c> 先 Flush，拿到的仍是最新结果。
    /// </summary>
    private void ApplySearch()
    {
        ApplyFilter(SearchBox.Text);
        EnsureSelection();
    }

    private void ActionList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ActionList.SelectedItem is not ActionRow row) return;
        _current = row;
        Result = row.Id;
        _preselectMissing = false;
        UpdatePreview();
        UpdateHint();
    }

    /// <summary>多选模式：点一行切换勾选（已在本组的动作置灰、不改变）。不在多选模式下无动作。</summary>
    private void ActionList_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_multi) return;
        if (ItemsControl.ContainerFromElement(ActionList, (DependencyObject)e.OriginalSource) is not ListBoxItem item)
            return;
        if (item.DataContext is not ActionRow row) return;
        TogglePick(row);
        e.Handled = true;
    }

    private void TogglePick(ActionRow row)
    {
        if (row.Already || !row.PickEnabled) return;
        if (!_picked.Remove(row.Id)) _picked.Add(row.Id);
        row.Picked = !row.Picked;
        OkButton.Content = $"添加 ({_picked.Count})";
        OkButton.IsEnabled = _picked.Count > 0;
        UpdateHint();
    }

    /// <summary>双击某一行直接确定（点在空白处不动）。</summary>
    private void ActionList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        if (_multi) return;
        if (ItemsControl.ContainerFromElement(ActionList, (DependencyObject)e.OriginalSource) is not ListBoxItem)
            return;
        Confirm();
    }

    /// <summary>搜索框里的 ↑↓ 换选中行，Enter 确定（焦点留在搜索框里可以继续打字）。</summary>
    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        // 防抖可能还没落定：任何按结果导航 / 确定的按键都先把待执行的筛选立刻落下。
        if (e.Key is Key.Down or Key.Up or Key.Enter or Key.Escape) _searchDebounce.Flush();

        if (e.Key is Key.Down or Key.Up && SearchBox.IsKeyboardFocusWithin)
        {
            MoveSelection(e.Key == Key.Down ? 1 : -1);
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Enter && Keyboard.FocusedElement is not Button)
        {
            Confirm();
            e.Handled = true;
        }
    }

    private void MoveSelection(int delta)
    {
        if (_view == null) return;
        var rows = _view.Cast<ActionRow>().ToList();
        if (rows.Count == 0) return;

        int index = _current == null ? -1 : rows.FindIndex(r => ReferenceEquals(r, _current));
        index = index < 0
            ? (delta > 0 ? 0 : rows.Count - 1)
            : Math.Clamp(index + delta, 0, rows.Count - 1);

        ActionList.SelectedItem = rows[index];
        ActionList.ScrollIntoView(rows[index]);
    }

    private void UpdateHint()
    {
        if (_multi)
        {
            HintText.Text = _picked.Count == 0
                ? "勾选要加入动作组的动作（按勾选顺序添加）"
                : $"已勾选 {_picked.Count} 个动作（按勾选顺序添加）";
            return;
        }
        HintText.Text = _current == null
            ? "未选择动作"
            : $"已选：{_current.Name} · {_current.TypeLabel}"
              + (_current.StepCount > 0 ? $" · {_current.StepCount} 步" : "");
    }

    // ============ 新建 / 确定 ============

    private void New_Click(object sender, RoutedEventArgs e)
    {
        string? Persist(ActionDto dto)
        {
            bool exists = ActionRegistry.FindById(dto.Id) != null;
            string? error;
            bool ok = exists ? ActionWrites.Update(dto, out error) : ActionWrites.Add(dto, out error);
            if (!ok) return error ?? "动作没能保存";
            ConfigStore.NotifyChanged();
            return null;
        }

        // 选择器自己就是模态窗口：这里只能用模态编辑器（非模态会跟着一起被禁用）。
        var dto = ActionEditor.ShowModal(this, "新建组合动作", null, autoSave: Persist);
        if (dto == null) return;

        if (Persist(dto) is string error)
        {
            ConfirmDialog.Info(this, "新建组合动作", error);
            return;
        }
        Result = dto.Id;
        _preselectMissing = false;

        BuildRows();
        if (!string.IsNullOrEmpty(SearchBox.Text)) SearchBox.Clear();   // 否则新动作可能被筛掉
        _searchDebounce.Now();   // 立刻把新行投影出来（不等 150ms 防抖），再按 Id 选中
        SelectById(dto.Id);
    }

    private void Ok_Click(object sender, RoutedEventArgs e) => Confirm();

    private void Confirm()
    {
        if (_multi)
        {
            if (_picked.Count == 0)
            {
                ConfirmDialog.Info(this, "添加动作", "请先勾选要添加的动作。");
                return;
            }
            _accepted = true;
            DialogResult = true;
            return;
        }
        if (string.IsNullOrEmpty(Result))
        {
            ConfirmDialog.Info(this, "选择动作", "请先在左侧列表中选择一个动作。");
            return;
        }

        string result = Result!;
        // 内置功能带参数：先让用户确认 / 修改，再作为引用返回（取消就留在选择器里）
        if (FeatureCatalog.IsFeatureRef(result))
        {
            var def = FeatureCatalog.Find(FeatureRef.IdOf(result));
            if (def is { HasParams: true })
            {
                string? updated = FeatureParamsDialog.Show(this, result);
                if (updated == null) return;
                result = updated;
            }
        }

        Result = result;
        SaveRecent(result);
        _accepted = true;
        DialogResult = true;
    }

    protected override void OnClosed(EventArgs e)
    {
        // Esc / 关闭按钮 / 标题栏叉：没按确定就不算选择（否则「打开就自动选中第一项」会被当成结果）
        if (!_accepted) Result = null;
        base.OnClosed(e);
    }

    // ============ 最近使用 ============

    private static List<string> LoadRecent()
    {
        try { return ConfigStore.LoadConfig().RecentActionIds ?? new List<string>(); }
        catch (Exception ex)
        {
            AppLog.Warn("Picker", "读取「最近使用」失败：" + ex.Message);
            return new List<string>();
        }
    }

    private static void SaveRecent(string id)
    {
        try
        {
            UiStore.Modify(ui =>
            {
                var list = ui.RecentActionIds ??= new List<string>();
                list.RemoveAll(x => string.Equals(x, id, StringComparison.Ordinal));
                list.Insert(0, id);
                while (list.Count > RecentMax) list.RemoveAt(list.Count - 1);
            });
        }
        catch (Exception ex)
        {
            // 记不进「最近使用」不影响这次选择
            AppLog.Warn("Picker", "记录「最近使用」失败：" + ex.Message);
        }
    }

    // ============ 数据模型 ============

    private sealed class ActionRow : INotifyPropertyChanged
    {
        private bool _picked;
        public event PropertyChangedEventHandler? PropertyChanged;

        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public ActionIconRef IconRef { get; set; } = ActionIconRef.FromKey(IconCatalog.Default);
        public string TypeLabel { get; set; } = "";
        public string Description { get; set; } = "";
        public string RightText { get; set; } = "";
        public string Summary { get; set; } = "";
        public string Group { get; set; } = "";
        public string Section { get; set; } = "";
        public bool IsMacro { get; set; }
        public bool IsFeature { get; set; }
        public int StepCount { get; set; }
        public List<(string Title, string Detail)> Steps { get; } = new();
        public List<string> Variables { get; } = new();

        /// <summary>动作运行前会要参数（<see cref="ActionParams.Describe(ActionDto?)"/>），空串 = 不问。</summary>
        public string ParamHint { get; set; } = "";
        public List<string> Params { get; } = new();

        public Visibility PickVisibility { get; set; } = Visibility.Collapsed;
        public bool PickEnabled { get; set; }
        public bool Already { get; set; }

        public bool Picked
        {
            get => _picked;
            set
            {
                if (_picked == value) return;
                _picked = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Picked)));
            }
        }
    }
}
