> 检索别名：ui.xaml 字段 · XAML · Binding · Att.Action · DataContext · 组件库

# 字段：ui.xaml

> 完整写法见 `skills/ui-xaml` 与 `knowledge(name="ui")`。这里只列动作里的形状与硬限制。

## 步骤形状

```json
{
  "unit": "ui.xaml",
  "in": {
    "xaml": "<Window xmlns=\"…\"><StackPanel><TextBlock Text=\"{Binding 标题}\" /></StackPanel></Window>",
    "data": { "标题": "title" },
    "mode": "wait"
  },
  "out": { "result": "uiResult", "closed": "closed" }
}
```

- `xaml` / `data` 是 **Raw**：不解析 `${变量}`；`data` 是「窗口键 → 动作变量名」。
- `xamlFile`：相对动作 `files/`（资源根）的 `.xaml` 文件；与 `xaml` 至少一个，都给时文件优先（会记日志）。
  文件缺失报 `precondition`。
- `mode`：`wait`（等关窗，默认）/ `show`（显示后继续）/ `close`（关同键窗口）。
- `key`：同一键只留一扇；默认动作 Id。
- 输出：`result` 是关窗时的整份窗口状态（对象），`closed` 是布尔。

## XAML 限制

- 根必须是 `<Window>`；不许 `x:Class`、`x:Code`、`x:Static`，不许任意 `clr-namespace`。
- 只放行 WPF 自带类型 + `LTools.Features.UserUi` / `LTools.UiKit`。
- 窗口非模态；停止热键会关窗并中止动作。

## 绑定与事件

- 状态按键取值，直接 `{Binding 名字}`；输入框建议 `UpdateSourceTrigger=PropertyChanged`。
- 事件属性：`lt:Att.Action="sub:子动作"`；也支持 `close` / `close:键` / `set:键=值`。
- `sub:` 与 `tickAction` 认动作内子动作的 **id 或名字**（id 优先）；同名歧义直接报错。公共子动作只按 id 找。
  改名字时按名字写的引用会同步改；按 id 写的不动。
- 事件额外输入（子动作声明了才收得到）：`uiControl` / `uiKind` / `uiValue` / `uiIndex` / `uiFiles` / `uiKey`。
- 子动作 `output` 变量合并回窗口状态；没有输出的子动作不会触发整份状态回发。
- `show` 的动作结束后窗口事件才开始跑（先排队）；`wait` 关窗时丢掉还没开始的事件，只等正在跑的那条。

## 预览

写完先 `ltools_ui_preview(xaml, data?)` 离屏渲染成 PNG 看一眼；它不显示窗口、不执行事件。
