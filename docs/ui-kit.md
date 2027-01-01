# 用户界面组件 / 样式 / 模板（`ui.xaml`）

一句话：**`ui.xaml` 的组件、主题资源、默认样式与官方模板只在这份文档里列全；完整模板正文在 `Features/UserUi/XamlTemplates.cs`，知识页 `skills/ui.md` 只做速查。**

相关：动作单元契约与事件 DSL 见 [actions.md](actions.md) §5.5；编辑器（校验 / 预览 / 模板 ▾）见 [action-editor.md](action-editor.md)；主题总则见 [wpf.md](wpf.md)。`ui.xaml` 窗口在 `UiHost.exe` 渲染，非模态、不挂 Owner；主题只合并进用户窗口，不改主程序 `Modern.xaml` 的隐式样式。

## 1. 何时用 / 不用

- 用 `ui.xaml`：要按钮事件、列表选择、图片预览 / 裁剪、文件拖入、工具栏或自定义布局。
- 只收一组值（含日期时间、密码）→ `ui.form`（`skills/forms`）。不要用 `PasswordBox` / `DatePicker` 在 `ui.xaml` 里重造表单。
- 只要提示 / 确认 / 进度 → `ui.toast` / `ui.confirm` / `ui.progress`。
- 选文件 / 文件夹 → 按钮事件交给子动作里 `file` 模块的 `select` 操作，不是窗口内文件对话框控件。
- 富文本 / Markdown 编辑 / 只读预览 → `ui.textWindow`；长任务独立进度窗 → `ui.progress`。
- 多选候选 → `ui.selectMany`；窗口内单个布尔开关用 `ui:Switch`（多项独立开关各绑一个布尔变量，或按场景用一组 `CheckBox`）。

## 2. 窗口契约

- 根必须是 `<Window>`；`xaml` 与 `xamlFile` 至少一个，`xamlFile` 相对动作 `files/`，两者都给时文件优先。
- `xaml` / `data` 是 Raw，不解析 `${变量}`；`data` 是窗口键 → 动作变量名，留空按同名带入全部变量。
- `mode`：`wait`（默认，等关窗）/ `show`（显示后动作继续）/ `close`（按 `key` 关同键窗口）；`key` 同键只留一扇。
- 绑定：`DataContext` 是窗口状态对象（`UiObject`），直接 `{Binding 键}`；输入框建议 `UpdateSourceTrigger=PropertyChanged`。
- 事件：`lt:Att.Action="sub:名字"` / `close` / `close:键` / `set:键=值`；`lt:Att.Event="…"` 可选 `click` / `doubleclick` / `selectionchanged` / `textchanged` / `checked` / `unchecked` / `valuechanged` / `loaded` / `keydown` / `keyup` / `drop` / `mousewheel`。默认事件按控件推断：`TextBoxBase → textchanged`、`Selector → selectionchanged`、`RangeBase → valuechanged`、`ButtonBase → click`。
- 子动作：`sub:` 与 `tickAction` 认动作内子动作 id 与唯一名字（id 优先；重名报错）。事件前宿主会把控件值写回状态并带整份窗口状态；子动作 `output` 自动合并并按列表原地补丁回窗口。额外输入（声明了才收）：`uiControl` / `uiKind` / `uiValue` / `uiIndex` / `uiFiles` / `uiKey`。
- `lt:Att.Debounce="300"` 只合并 click / doubleclick / drop / checked / unchecked；`textchanged` / `valuechanged` / `selectionchanged` / `mousewheel` 由执行器侧按同控件同动作只留最新一条；`tick` 让路给点击与输入。
- 图片 / 文件路径由变量传入（`xamlFile` 没有 BaseUri，不依赖相对路径）。
- 附加属性（`xmlns:lt="clr-namespace:LTools.Features.UserUi;assembly=LTools"`）：
  - `lt:Att.Placeholder="搜索名称"`：仅对 `TextBox` 生效，宿主挂接时写入 `TextBoxPlaceholder.Text`，由主题模板的 `PART_Placeholder` 显示；空文本且可编辑时显示，输入后自动收起。其他元素忽略，校验给 warning。
  - `lt:Att.DragMove="True"`：元素上按下左键拖动所属 `Window`（适合 `WindowStyle="None"` 的自定义标题栏）；按下点落在按钮 / 复选框 / 开关 / 输入框 / 滑块 / 滚动条 / 列表 / 页签 / 下拉等交互控件上时不启动拖动。只负责拖动，**不提供**无边框窗口的系统缩放、贴靠、阴影或双击最大化（需要时自行用 `WindowChrome` 或保留系统标题栏）。

## 3. 主题资源（`Themes/Modern.xaml` + `LTools.Ui/Themes/Ui.xaml`）

用户窗口加载前，`UiXamlLoader.InjectTheme` 把两份主题合并到 `Window.Resources` 的显式 `ResourceDictionary` 最前面的 `MergedDictionaries`，所以用户本地 `StaticResource` / `DynamicResource` 都能直接引用主题键；外观建议用 `{DynamicResource …}` 以便跟随主题切换。

### 3.1 颜色与画刷

- 背景 / 表面：`BgBrush`、`SurfaceBrush`、`SurfaceAltBrush`、`HoverBgBrush`、`PressedBgBrush`、`SelectedBgBrush`、`NavHoverBgBrush`、`NavSelectedBgBrush`。
- 边框：`BorderBrush`、`BorderStrongBrush`、`PrimarySoftBorderBrush`、`DangerBorderBrush`、`SuccessBorderBrush`、`WarningBorderBrush`。
- 文字：`TextBrush`、`SecondaryTextBrush`、`HintTextBrush`、`OnPrimaryTextBrush`、`LinkBrush`、导航专用 `NavTextBrush`、`NavSubTextBrush`、`NavSelectedTextBrush`、`NavChevronBrush`。
- 主色 / 交互：`PrimaryBrush`、`PrimaryHoverBrush`、`PrimaryActiveBrush`、`PrimarySoftBrush`、`PrimarySoftHoverBrush`。
- 状态：`DangerBrush`、`DangerHoverBrush`、`DangerBgBrush`、`DangerBorderBrush`、`SuccessBrush`、`SuccessBgBrush`、`WarningBrush`、`WarningBgBrush`。
- 其他：`AccentOnDarkBrush`、`ScrollThumbBrush`、`EditorSelectionBrush` 等完整键见 `Themes/Modern.xaml` 顶部。

### 3.2 字体 / 字号 / 圆角

- `UiFont`（Segoe UI）、`MonoFont`（Consolas）。
- `FontSizeHint`（12）、`FontSizeSecondary`（13）、`FontSizeBody`（14）、`FontSizeTitle`（16）。
- `CornerSm`（4）、`CornerMd`（6）、`CornerLg`（8）；`ChevronDownGeometry`（下拉箭头）、`NavChevronGeometry`（导航 / 折叠头 / 动作编辑器分类箭头，10×5 V）。

### 3.3 键控样式（`Modern.xaml`）

- 按钮：`Btn`、`BtnPrimary`、`BtnDanger`、`BtnGhost`、`BtnGhostDanger`。删除 / 清空 / 移除类按钮用红字红边（`BtnDanger` / `BtnGhostDanger`）。
- 容器 / 文本：`Card`（Border）、`SectionLabel`、`HintLabel`。
- 页签：`PanelTabControl` / `PanelTabItem`（下划线页签，`Tag` 可放右侧工具区）、`CaptureTab`（胶囊 RadioButton）。
- 其他：`SubtleFocusVisual`、`Divider`、`NavRow`、`DateChip`、`ModernWindow`。

### 3.4 隐式默认样式

- `Modern.xaml` 已提供：`TextBlock`、`Label`、`TextBox`、`ComboBox`、`ComboBoxItem`、`CheckBox`、`Slider`、`Expander`、`ListBox`、`ListBoxItem`、`ListView`、`ListViewItem`、`DataGrid` 系列、`ScrollBar`、`ToolTip`、`ContextMenu`、`MenuItem`、`Separator`、`GridSplitter`。
- `LTools.Ui/Themes/Ui.xaml`（只并入用户窗口）提供：隐式 `Button`（`LtButtonTemplate`）、隐式 `TabControl` / `TabItem`（沿用 `PanelTabControl` / `PanelTabItem` 的下划线页签字形与键盘行为，无 `Tag` 也能用，页签换行时头部随 `Auto` 行增高）、隐式 `RadioButton`、隐式 `ProgressBar`（`PART_Track` / `PART_Indicator`）；以及 `LtToolbarButton`、`LtHeading`、`LtMuted`、`LtDanger`、`LtCard`、`LtBadge`。
- 主程序 `Modern.xaml` 的隐式样式不因此改变；用户 XAML 自己写 `Style` 可覆盖默认样式。

### 3.5 本地资源写法与注入

`Window.Resources` 支持三种写法（`UiXamlLoader.InjectTheme` 会先规整）：

```xml
<!-- 1) 隐式资源：直接写 Style / DataTemplate / 转换器 -->
<Window.Resources>
  <BooleanToVisibilityConverter x:Key="B2V"/>
  <Style x:Key="TitleStyle" TargetType="TextBlock">
    <Setter Property="Foreground" Value="{StaticResource TextBrush}"/>
  </Style>
  <DataTemplate x:Key="RowTemplate">
    <TextBlock Text="{Binding name}"/>
  </DataTemplate>
</Window.Resources>

<!-- 2) 显式 ResourceDictionary（可带自己的 MergedDictionaries） -->
<Window.Resources>
  <ResourceDictionary>
    <ResourceDictionary.MergedDictionaries>
      <ResourceDictionary Source="pack://application:,,,/LTools.Ui;component/Themes/Ui.xaml"/>
    </ResourceDictionary.MergedDictionaries>
    <Style x:Key="TitleStyle" TargetType="TextBlock"/>
  </ResourceDictionary>
</Window.Resources>
```

- 注入保证：主题源在 `MergedDictionaries` 最前（用户本地 `StaticResource` 找得到主题键）、用户已有资源 / `MergedDictionaries` 保留、用户已手动合并 `Modern.xaml` 或 `Ui.xaml` 时不重复追加。
- 本地样式只影响本窗口；全局共享请复制写法或用键控样式，不改主题文件。

## 4. 组件库（`LTools.Ui`，`xmlns:ui="clr-namespace:LTools.UiKit;assembly=LTools.Ui"`）

| 组件 | 基类 | 属性 / 用法 | 说明 |
| --- | --- | --- | --- |
| `ui:Card` | `HeaderedContentControl` | `Header` + 内容 | 卡片容器（圆角 / 描边 / 内边距走主题） |
| `ui:Toolbar` | `ItemsControl` | 子项放按钮 | 横向等间距，不换行；长工具条用 `WrapPanel` 或分组 |
| `ui:Badge` | `ContentControl` | `Content`、`Tone`=`neutral/info/success/warning/error` | 状态 / 计数胶囊 |
| `ui:EmptyState` | `ContentControl` | `Title`、`Description`、`Glyph`（默认 `\uE7C3`） | 空状态占位 |
| `ui:Segmented` | `ListBox` | `ItemsSource`、`SelectedIndex`（双向）、`selectionchanged` | 单选项等分整条宽度 |
| `ui:Switch` | `ToggleButton` | `Content`、`IsChecked`（默认双向）、`IsEnabled`、`lt:Att.Action` | 圆角轨道 / 滑块开关；默认事件 `click`（`ButtonBase` 推断），事件前写回 `IsChecked`；可键盘聚焦 / Tab，提供 Toggle 自动化模式；禁用态降低透明度 |
| `ui:Callout` | `ContentControl` | `Title`、`Content`、`Tone`=`neutral/info/success/warning/error`（复用 `BadgeTone`） | 展示型提示条：左侧色条 + 图标 + 可选标题；无事件、不进 Tab；`Content` 里放按钮等元素属于静态逻辑子树，`lt:Att.Action` 正常挂接；长文本用 `<TextBlock TextWrapping="Wrap"/>` 放 `Content` |
| `ui:ImageList` | `ListBox` | `ItemsSource`、`SelectedIndex`、`selectionchanged` | 默认 `ItemTemplate` 的项形状固定为 `{path,name}`（`path` 给 `ImagePreview.Source`，`name` 显示名称）；元素是字符串或别的对象时自己覆盖 `ItemTemplate` |
| `ui:ImagePreview` | `Control` | `Source`（可绑定路径字符串）、`Placeholder`、`Stretch`（`Uniform` 默认 / `UniformToFill` / `Fill` / `None`） | 等比预览；无缩放 / 平移 |
| `ui:CropBox` | `Control` | `Source`、`Crop`（归一化 `Rect`，默认双向绑定；字符串绑定形如 `"x,y,w,h"`，值 0–1）、`Overlay`、`Stroke` | 图上拖框 / 移动 / 缩放；拖空白重新框选；`Crop` 由子动作里按原图裁剪 |
| `ui:Icon` | `Control` | `Data`（Geometry）或 `Glyph`（字体图标）、`Size`（默认 16）、`Foreground` | `Glyph` 字形字体 `Segoe Fluent Icons, Segoe MDL2 Assets`（Win11 优先 Fluent，Win10 回退 MDL2；`Icon.GlyphFont` 与 `EmptyState.Glyph` 共用）；`Data` 几何不受字体影响 |
| `ui:Field` | `HeaderedContentControl` | `Header` + 内容 + `Hint` | 表单字段；`Hint` 是字段下方的次要说明文字，可绑校验错误文案（红字用字段外 `TextBlock` 或 `ui:Callout Tone="error"` 更清楚），提示文字颜色跟随字段样式 |

## 5. 官方模板（编辑器「模板 ▾」）

源码在 `Features/UserUi/XamlTemplates.cs`；编辑器 `XamlArgEditor` 的「模板 ▾」弹出主题菜单，选中后：当前 XAML 非空先确认「当前 XAML 会被替换成「模板名」」，空则直接插入，插入后状态栏提示替换变量名并为占位 `sub:*` 建同名子动作。所有模板统一带 `xmlns:lt` / `xmlns:ui`（用到的命名空间）、`DynamicResource` 主题键、`sub:*` 占位事件，不使用 `x:Class` / `x:Static` / `mc:Ignorable` / `controls:` / 相对路径；`DataTemplate` 里不放逐项 `lt:Att.Action`。

| 名称 | Id | 适用场景 | 占位子动作（示例） |
| --- | --- | --- | --- |
| 信息卡片 / 确认 | `info-card` | 结果反馈、确认操作 | `sub:确认`、`close` |
| 列表选择 + 工具栏 + 空状态 | `list-toolbar` | 列表管理 / 图片列表 | `sub:添加`、`sub:删除`、`sub:选择` |
| 表单卡片 | `form-card` | 少量字段 + `ui:Callout` 错误提示 | `sub:提交`、`close` |
| 设置页（页签 + 单选） | `settings-tabs` | TabControl + RadioButton + 下拉 / 滑块 / `ui:Switch` | `sub:切换页`、`sub:应用`、`close` |
| 主从分栏 + 页签 | `master-detail` | 左列表 + GridSplitter + 右 TabControl | `sub:新建`、`sub:刷新`、`sub:选中` |
| 图片预览 / 裁剪 | `image-crop` | ImageList + ImagePreview + CropBox | `sub:选图`、`sub:旋转`、`sub:裁剪`、`sub:选择`、`sub:打印`、`close` |
| 进度 / 状态反馈 | `progress-status` | 窗口内 ProgressBar + 状态文本 + 取消 | `close`（独立长任务进度窗用 `ui.progress`） |
| 拖放文件 / 快捷键 | `drop-shortcuts` | 文件拖入 + 窗口 `keydown` + EmptyState + 选择文件 | `sub:快捷键`、`sub:选文件`（内部用 `file` 的 `select` 操作）、`sub:清空`、`sub:放入文件`、`sub:选择`、`sub:确定`、`close` |
| 可折叠设置分组 | `collapsible-settings` | Expander 分组（常规 / 高级 / 关于），开关用 `ui:Switch` | `sub:保存`、`close` |
| 空状态 / 首屏 | `empty-start` | 无内容首屏引导 | `sub:开始`、`close` |

模板使用要点：

- 模板里的 `{Binding 标题}` / `{Binding 名称}` 等是占位键，插入后改成动作变量名（或在 `data` 里映射）。
- 每个 `sub:*` 都要在动作里建同名子动作（id 或唯一名字），子动作里把要回写窗口的变量声明为 `output`；否则校验会报「XAML 里引用了 sub:… 但动作里没有这个子动作」。
- 校验只证明 XAML 能解析、净化与引用存在；布局与文案点「预览…」看，预览不执行事件。
- 图片路径通过变量传入；文件选择在子动作里用 `file` 模块的 `select` 操作，不要试图在 XAML 里放文件对话框。

## 6. 事件与数据模板 / 菜单 / 弹层限制

- 窗口构造时只遍历一次逻辑树挂接 `lt:Att.Action`。`DataTemplate`（`ListBox` / `ListView` / `ItemsControl` 的行内容，`DataGrid` 单元格等）、`ContextMenu`、`Popup`、`ToolTip` 里的元素不在构造期逻辑树里，**这些位置里的 `lt:Att.Action` 不保证触发**。
- 列表交互统一放在列表本身：`ListBox` / `ui:ImageList` / `ui:Segmented` 用 `selectionchanged` + `SelectedIndex="{Binding 下标}"`，增删改用列表外按钮或子动作回写列表变量（补丁原地同步，不换 `ItemsSource` 实例）。
- `ContextMenu` / `MenuItem` / `Popup` 不作为交互组件使用；不要做右键菜单式操作。需要提示用窗口内固定文案或 `ui.toast`。
- `DataGrid` 只适合绑定展示 + 选中，不承诺单元格编辑；树、图表库、拖拽排序控件不做。
- `CheckBox` / `RadioButton` / `ToggleButton` / `ui:Switch` 默认事件是 `click`（不是 `checked`）；同一元素只有一个 `Action` / `Event`，要勾选事件写 `lt:Att.Event="checked"` 或 `"unchecked"`，建议默认 `click` 并在子动作里读绑定值（`ui:Switch` 同样走 `IsChecked` 写回）。`TabControl` 是 `Selector`，默认 `selectionchanged`，`SelectedIndex` 绑定可用；`ProgressBar` 只读展示绑定值（`Value` 补丁更新），不需要事件。`ui:Callout` 是展示型、无事件；其 `Content` 内按钮在窗口逻辑树里，可正常挂 `lt:Att.Action`。

## 7. 安全边界（`UiXamlLoader`）

- 只放行 WPF 自带程序集（`PresentationFramework / PresentationCore / WindowsBase / System.Xaml / System.Private.CoreLib / System.Runtime / System.ObjectModel / mscorlib`）+ `LTools` / `LTools.Ui`；命名空间只允许 `presentation`、`x`、`LTools.Features.UserUi`、`LTools.UiKit`。
- 禁止 `x:Class` / `x:Code` / `x:Static` / `x:Reference` / `x:FactoryMethod` / `x:Arguments`；禁止 `ObjectDataProvider` / `XmlDataProvider` / `Code`；禁止 `controls:` / `sys:` / `local:` / `mc:Ignorable` 等命名空间。
- 禁止元素：`WebBrowser`、`Frame`（会加载外部页面 / 导航）、`MediaElement`（媒体播放）、`Hyperlink`（无法拦截跳转，链接用按钮 + 子动作打开）。
- URI 属性（`Source` / `ImageSource` / `UriSource` / `NavigateUri` / `BaseUri` / `Uri` / `Href` / `StreamSource`）上禁止字面 `http:` / `https:` / `file:` / `pack:` 等 scheme、协议相对地址 `//…` 与 UNC `\\…`；图片 / 资源路径用绑定变量传入。`ResourceDictionary Source` 只允许来自 `LTools` / `LTools.Ui` 的 BAML。
- 单份 XAML（UTF-8）上限 **512 KB**（`UiXamlLoader.MaxXamlBytes`），超限错误带当前字节数与来源（内联 XAML / `XAML 文件 <路径>`）；大段文本放变量里，用 `Text="{Binding …}"` 展示。
- XML 解析禁用 DTD 与外部 resolver；加载后再按程序集遍历逻辑树校验一次。
- 安全拒绝与允许项由 `UserUiSuite` 断言；新增禁用项时同步这里、`docs/actions.md` 与 `skills/ui.md`。`lt:Att.Placeholder` 写在非 `TextBox` 上不报错但会被忽略，校验给出 warning。

## 8. 与本仓库其他能力的边界

- 日期 / 时间表单：`ui.form` 的 `dateTime` 字段（`DatePicker` / `Calendar` 不做）。
- 密码：`ui.form` 的 `password` 字段（`PasswordBox` 绑定与事件不完整，不做）。
- 文件 / 目录选择：子动作里用 `file` 模块的 `select` 操作（不做文件选择器控件）。
- 富文本 / Markdown 编辑与预览：`ui.textWindow`（不做 `RichTextBox` 编辑器控件）。
- 长任务百分比进度：`ui.progress`（窗口内短进度用 `ProgressBar` 绑定变量）。
- 模态确认 / 输入：`ui.confirm` / `ui.input` / `ui.select` / `ui.selectMany`；`ui.xaml` 窗口一律非模态，停止热键可关窗。
