# 用户界面（ui.xaml）

> 读法：整篇 ≤3,600 字符；读完再动手，中途只查所指节。
> 适用：卡片/列表/预览/工具栏/事件 ｜ 不适用：只收值 → `skills/forms`；网页 → `skills/browser`。

## 何时用 / 不用

- 用：按钮事件、列表选择、图片预览、拖入、工具栏、自定义布局。
- 不用：只收值（含日期 / 密码）→ `ui.form`；只要提示 / 确认 / 进度 → `ui.toast` / `ui.confirm` / `ui.progress`。

## 形态 {#shape}

```text
ui.xaml xamlFile="card.xaml" data={"标题":"title"} mode="show"
```

- `xaml` / `xamlFile` 至少一个；文件相对 `files/`，缺失 `precondition`，都给时文件优先。
- `xaml` / `data` 是 Raw，不解析 `${变量}`；`data` 是「窗口键 → 变量名」，留空同名带入全部变量。
- `mode`：`wait`（默认等关窗）/ `show`（显示后继续）/ `close`（关同键窗口）；`key` 同键只留一扇。
- 输出 `result`（整份窗口状态）与 `closed`。

## 开工

1. 先写最小窗口（`<Window>` + `StackPanel` + `TextBlock` + 按钮），`data` 映射变量。
2. 事件写 `lt:Att.Action="sub:子动作"`；动作内子动作 id 或唯一名字都认（id 优先）。
3. 写完 `ltools_ui_preview(xaml, data?)` 离屏出 PNG 看一眼。
4. 再补组件、列表、绑定；`staging_create(text=…, check=true)`。编辑器「模板 ▾」10 套。

## 写入参数 {#params}

- 绑定：`{Binding 名字}`；输入框建议 `UpdateSourceTrigger=PropertyChanged`。
- 事件：`sub:名字` / `close` / `close:键` / `set:键=值`；默认：按钮 click、输入框 textchanged、选择器 selectionchanged、滑块 valuechanged。
- 事件前写回控件值并带整份状态；子动作 `output` 自动合并、列表原地补丁。
- 额外输入（声明才收）：`uiControl` / `uiKind` / `uiValue` / `uiIndex` / `uiFiles` / `uiKey`（如 `Ctrl+V`）。
- `show` 的事件等动作结束才跑（先排队）；`wait` 关窗时丢掉还没开始的事件。
- 附加属性：`lt:Att.Placeholder="搜索…"` 仅 TextBox 占位；`lt:Att.DragMove="True"` 拖无边框窗口（仅拖动，无缩放 / 贴靠 / 双击最大化）。

## 组件与样式

- 组件 `xmlns:ui="clr-namespace:LTools.UiKit;assembly=LTools.Ui"`：ui:Card(Header)、ui:Toolbar、ui:Badge(Tone=neutral/info/success/warning/error)、ui:EmptyState(Title/Description/Glyph)、ui:Segmented(ItemsSource/SelectedIndex)、ui:ImageList(默认项 {path,name}；字符串项自覆 ItemTemplate)、ui:ImagePreview(Source)、ui:CropBox(Source/Crop="x,y,w,h")、ui:Icon(Data/Glyph，Fluent→MDL2 回退)、ui:Field(Header/Hint，Hint 可绑错误)、ui:Switch(Content/IsChecked，ToggleButton 回写)、ui:Callout(Title/Tone，展示型，Content 内按钮可挂事件)。
- 原生默认跟随主题：`TextBlock/TextBox/ComboBox/CheckBox/Slider/Expander/ListBox/ListView/Button/RadioButton/TabControl/TabItem/ProgressBar`；按钮样式 `LtToolbarButton`、`BtnPrimary / BtnGhost / BtnDanger`；文字 `LtHeading / LtMuted`。
- 主题键：`{DynamicResource BgBrush}`、`SurfaceBrush`、`SurfaceAltBrush`、`BorderBrush`、`TextBrush`、`SecondaryTextBrush`、`PrimaryBrush`、`DangerBrush`；字体 `UiFont` / `MonoFont`，字号 `FontSizeBody` / `FontSizeTitle`，圆角 `CornerSm` / `CornerMd` / `CornerLg`。
- `Window.Resources` 可直接写 `<Style>` / `<DataTemplate>` / 转换器，也可包 `<ResourceDictionary>` 或手动合并主题；主题引用用 `StaticResource` / `DynamicResource`。

## 模板 {#templates}

编辑器「模板 ▾」10 套：信息卡片 / 确认、列表选择 + 工具栏 + 空状态、表单卡片、设置页（页签 + 单选）、主从分栏 + 页签、图片预览 / 裁剪、进度 / 状态反馈、拖放文件 / 快捷键、可折叠设置分组、空状态 / 首屏。`sub:*` 是占位，插入后建同名子动作并声明输出变量。目录见 `docs/ui-kit.md`。

## 坑与修法 {#fix}

- 根必须是 `<Window>`；禁 `x:Class` / `x:Code` / `x:Static` / `x:Reference` / `mc:Ignorable` / `controls:` / 其它 `clr-namespace`。
- 禁 `WebBrowser` / `Frame` / `MediaElement` / `Hyperlink`；图片 `Source` 等 URI 属性禁字面 `http(s)://` / `file:` / UNC，只走绑定；XAML ≤512 KB。
- 事件只在构造时挂逻辑树：`DataTemplate` / `ContextMenu` / `Popup` 里的 `lt:Att.Action` 不保证触发；列表用列表级 `selectionchanged` + 外部按钮，不要给逐项模板放事件。
- 列表补丁更新后选中会丢：绑 `SelectedIndex`；改的值不声明子动作 `output` 不合并回窗口。
- 日期 / 密码用 `ui.form`；多选用 `ui.selectMany`；选文件用按钮 → `file` 的 select 操作；长任务进度用 `ui.progress`。
- 只做要求的事；不加时钟、剪贴板、菜单、额外提示。

## 试跑 {#run}

- `mode=wait` 会等人关窗，真跑返回 `needs_human`；先 `ui_preview` 看渲染。
- 真窗口用 `ltools_screenshot(source="window", window=句柄)` 看布局；UWP / 硬件加速截白改 `source="region"` + 窗口 `bounds`。
- 坐标：图片像素 ÷ `thumbnail.scale` + `bounds.left/top`；不用 PowerShell `CopyFromScreen`。
- 窗口非模态；停止热键会关窗并中止动作。

## 离开

- 只收参数 → `skills/forms`；网页 → `skills/browser`；自绘 WPF 窗口 → `skills/script`（`normal+ui`）。
- 本页不适用回 `guide`；不值得写脚本就说不支持，不编造。
