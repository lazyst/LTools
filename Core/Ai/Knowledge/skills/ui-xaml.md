# 技能：用户界面（ui.xaml）

> 需要卡片、图片列表、预览、工具栏、拖拽排序这类「像应用一样」的窗口时用 `ui.xaml`。
> 它不是网页，也不是 C# 窗体：写一段 WPF XAML，根必须是 `<Window>`，逻辑放进**动作内子动作**。
> 字段形状见 `fields/ui-xaml`。

## 最小步骤

```json
{
  "unit": "ui.xaml",
  "in": {
    "xaml": "<Window xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" Title=\"示例\" Width=\"420\" Height=\"260\"><StackPanel Margin=\"16\"><TextBlock Text=\"{Binding 标题}\" /><Button Content=\"打印\" lt:Att.Action=\"sub:print\" /></StackPanel></Window>",
    "data": { "标题": "title" },
    "mode": "show"
  }
}
```

- `xaml` 与 `xamlFile` 至少一个：`xamlFile` 相对动作 `files/`（缺失报 `precondition`，`ui.xaml` 与
  `files/ui.xaml` 都认）；两者都给时文件优先。文件里的 `sub:` 与内联一样进引用索引（删子动作 / 导出 / 改名都跟着走）。
- `data`：窗口键 → 动作变量名；不写 = 动作里的变量按同名全部带进窗口。
- `mode`：`wait`（等关窗，默认）/ `show`（显示后继续）/ `close`。
- 输出 `result`（整份窗口状态）与 `closed`。
- `show` 的窗口在动作结束后才跑窗口事件（先排队）；事件子动作改用会话自己的运行状态，不会因动作令牌释放而报错。

## 状态与绑定

- `DataContext` 按键取值，直接 `{Binding 名字}`；输入框建议 `UpdateSourceTrigger=PropertyChanged`。
- 点击 / 选择前会把控件值写回状态；事件带着整份状态过来。
- 子动作输出新键自动写回窗口。
- 列表选中项绑到变量（`SelectedIndex="{Binding 下标}"`），否则补丁更新后选中会丢。

## 事件

```xml
<Button Content="打印" lt:Att.Action="sub:print" />
<Button Content="取消" lt:Att.Action="close" />
<Button Content="关闭预览" lt:Att.Action="close:preview" />
<Button Content="清空" lt:Att.Action="set:标题=" />
```

- `sub:名字` 与 `tickAction` 认动作内子动作的 **id 或名字**（id 优先）；动作内重名 = 歧义，直接报错不猜。
  改名字时按名字写的引用会同步改；按 id 写的不动。公共子动作只按 id 找。
- 默认事件按控件推断；要别的写 `lt:Att.Event`（`doubleclick` / `textchanged` / `keydown` / `drop` …）。
- 事件额外输入：`uiControl` / `uiKind` / `uiValue` / `uiIndex` / `uiFiles` / `uiKey`。
- 拖入：接收区域 `lt:Att.Event="drop"`，子动作声明 `uiFiles`。
- 快捷键：窗口 `lt:Att.Event="keydown"`，子动作用 `uiKey` 判断。

## 组件（`xmlns:ui="clr-namespace:LTools.UiKit;assembly=LTools.Ui"`）

`ui:Card` / `ui:Toolbar` / `ui:Badge` / `ui:EmptyState` / `ui:Segmented` / `ui:ImageList` /
`ui:ImagePreview` / `ui:CropBox` / `ui:Icon` / `ui:Field`。不带 Style 的按钮 / 输入框 / 列表已跟随主题。

## 安全与预览

- 根必须 `<Window>`；不许 `x:Class` / `x:Code` / `x:Static`、任意 `clr-namespace`。
- 写完先 `ltools_ui_preview(xaml, data?)` 离屏渲染成 PNG 看一眼；它不显示窗口、不执行事件。
- `mode=wait` 会等人关窗，MCP 真跑返回 `needs_human`。
- 实操坑：`xaml` / `data` 是 Raw（不解析 `${变量}`，窗口键用 `data` 映射）；列表要绑
  `SelectedIndex="{Binding 下标}"`；事件里改的值只有声明成子动作 `output` 才会合并回窗口；
  连续输入 / 滚轮只留最新一条，tick 让路给点击与输入。
## 何时用 / Checklist / 硬规则 / 模板 / Not for（技能卡固定五节）

- **何时用**：本卡顶部的目标与触发场景；只在这些场景读它。
- **Checklist**：先按本卡正文的编号顺序做完，再开始写草稿。
- **硬规则**：`rules` 优先；不确定的键以 `units_get` 为准，不发明键 / 选项。
- **模板**：改动写 `ltools_staging_patch` 的最小 JSON Pointer，不贴整段动作。
- **Not for**：不属于本卡的任务读相邻技能（`ltools_skill_list`），别把本卡规则套过去。
