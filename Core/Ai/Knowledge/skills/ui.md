# 用户界面（ui.xaml）

> 读法：整篇 ≤3,000 字符；读完再动手，中途只查被指向那一节。
> 适用：卡片 / 列表 / 预览 / 工具栏 / 事件 ｜ 不适用：只收一组值 → `skills/forms`；网页 → `skills/browser`。

## 何时用 / 不用

- 用：要按钮事件、列表选择、图片预览、拖拽排序、工具栏。
- 不用：只在运行时问几个值 → `ui.form`，见 `skills/forms`。
- 不用：只要提示 / 一个输入 / 确认 → `ui.toast` / `ui.input` / `ui.confirm`。

## 形态 {#shape}

```text
ui.xaml xamlFile="card.xaml" data={"标题":"title"} mode="show"
```

- `xaml` / `xamlFile` 至少一个；`xamlFile` 相对动作 `files/`，缺失是 `precondition`，都给时文件优先。
- `xaml` / `data` 是 Raw，不解析 `${变量}`；`data` 是「窗口键 → 动作变量名」，不写就按同名带全部变量。
- `mode`：`wait`（等关窗，默认）/ `show`（显示后继续）/ `close`（关同键窗口）；`key` 同一键只留一扇。
- 输出 `result`（整份窗口状态）与 `closed`。

## 开工

1. 先写最小窗口：`<Window>` + `StackPanel` + 一个 `TextBlock`，用 `data` 映射变量。
2. 事件写 `lt:Att.Action="sub:子动作"`；动作内子动作的 id 或名字都认（id 优先，重名报错）。
3. 写完 `ltools_ui_preview(xaml, data?)` 离屏渲染成 PNG 看一眼；它不显示窗口、不执行事件。
4. 再补组件、列表、绑定；`staging_create(text=…, check=true)`。

## 写入参数 {#params}

- 绑定：`DataContext` 按键取值，直接 `{Binding 名字}`；输入框建议 `UpdateSourceTrigger=PropertyChanged`。
- 事件：`sub:名字` / `close` / `close:键` / `set:键=值`；要别的写 `lt:Att.Event`。
- 事件期间宿主把整份窗口状态带来；点击 / 选择前会把控件值写回状态。
- 子动作 `output` 变量自动合并回窗口；列表选中项绑 `SelectedIndex="{Binding 下标}"`。
- 事件额外输入（子动作声明了才收）：`uiControl` / `uiKind` / `uiValue` / `uiIndex` / `uiFiles` / `uiKey`。
- `show` 的窗口在动作结束后才跑事件（先排队）；`wait` 关窗时丢掉还没开始的事件。

## 写法

```xml
<Window xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
        xmlns:lt="clr-namespace:LTools.Features.UserUi;assembly=LTools"
        Title="示例" Width="420" Height="260">
  <StackPanel Margin="16">
    <TextBlock Text="{Binding 标题}" />
    <Button Content="打印" lt:Att.Action="sub:print" />
    <Button Content="取消" lt:Att.Action="close" />
  </StackPanel>
</Window>
```

- 组件库 `xmlns:ui="clr-namespace:LTools.UiKit;assembly=LTools.Ui"`：`ui:Card` / `Toolbar` / `Badge` / `EmptyState` / `Segmented` / `ImageList` / `ImagePreview` / `CropBox` / `Icon` / `Field`。
- 不带 `Style` 的 `Button` / `TextBox` / `ListBox` 已跟随主题；工具条按钮 `Style="{StaticResource LtToolbarButton}"`。
- 主题色用 `{DynamicResource TextBrush}` / `SurfaceBrush` / `BorderBrush` / `PrimaryBrush`。

## 坑与修法 {#fix}

- 根必须是 `<Window>`；不许 `x:Class` / `x:Code` / `x:Static` / 任意 `clr-namespace`。
- 只放行 WPF 自带类型 + `LTools.Features.UserUi` / `LTools.UiKit`。
- 列表补丁更新后选中会丢：绑 `SelectedIndex`。
- 事件里改的值不声明成子动作 `output` 就不会合并回窗口。
- 连续输入 / 滚轮只留最新一条，tick 让路给点击与输入。
- 只做用户要求的事；不加时钟、剪贴板写入、菜单、额外提示。

## 试跑 {#run}

- `mode=wait` 会等人关窗，真跑返回 `needs_human`；先 `ui_preview` 看渲染。
- 真窗口用 `ltools_screenshot(source="window", window=句柄)` 看布局（句柄来自 `ltools_windows_list`）；UWP / 硬件加速截白改 `source="region"` + 窗口 `bounds`。
- 坐标按回执换算：图片像素 ÷ `thumbnail.scale` + `bounds.left/top`；不用 PowerShell `CopyFromScreen`。
- 窗口非模态；停止热键会关窗并中止动作。

## 自检 / 停

- 先给最小窗口跑通，再加组件；不要一次写满。
- 预览看不出问题再写进草稿。
- 先写能跑的最小版本；warning 留到 check 后逐条看。

## 离开

- 只收参数 → `skills/forms`；网页 → `skills/browser`；自绘 WPF 窗口 → `skills/script`（`normal+ui`）。
- 本页不适用回 `guide`；没有可用单元也不值得写脚本：说不支持，不编造。
