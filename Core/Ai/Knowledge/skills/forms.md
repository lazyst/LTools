# 技能：声明式表单（ui.form）与自定义界面

> 检索别名：表单 · ui.form · ui.xaml · 收参数 · 卡片 · 列表 · 预览

## 何时用

- 运行时向用户要一组值（姓名 / 年龄 / 套餐 / 同意）：`ui.form` + JSON 字段。
- 要按钮事件、列表选择、图片预览、拖入文件：`ui.xaml`。
- 只要一个值：`ui.input` / `ui.select` / `ui.confirm` 更轻。

## Checklist

1. 字段写成 JSON 数组；`key` 唯一，`type` 用支持的九种之一。
2. `select` / `radio` 必须给 `options`；`required` 的字段留空会在窗口里提示。
3. 数字范围写 `min` / `max`；日期写 `type: "dateTime"`，只要日期加 `onlyDate`。
4. 结果读 `values` 对象；取消不是失败，`found: false`。
5. 需要逐字段变量时，用 `flow.set` 从 `values` 里取，不要发明输出键。
6. `ui.xaml` 的事件写 `lt:Att.Action="sub:名字"`，先 `ltools_ui_preview` 看渲染。

## 硬规则

- `ui.form` 只收一份值；按钮流程 / 窗口状态用 `ui.xaml`。
- `ui.xaml` 根必须是 `<Window>`，不许 `x:Class` / `x:Code` / `x:Static` / 任意 `clr-namespace`。
- 窗口在宿主（普通权限）渲染；提权进程只发请求、等结果。
- 等人窗口不计运行上限与慢步骤；停止热键会关窗并中止。

## 参数模板

```json
{ "tool": "ltools_staging_patch", "arguments": { "draftId": "<id>", "patch": [
  { "op": "add", "path": "/steps/-", "value": {
    "unit": "ui.form",
    "in": {
      "title": "新建任务",
      "fields": "[{\"key\":\"name\",\"label\":\"名称\",\"type\":\"text\",\"required\":true}]"
    },
    "out": { "values": "表单", "found": "填了" }
  } }
] } }
```

## Not for

- `ui.form` 不是动作参数框：动作输入用变量 `direction: input`，由参数框在面板磁贴 / 热键 / 悬浮按钮运行前询问，填过的值会记住；不要用 `ui.form` 代替。
- 不是网页界面：浏览器页面用 `server.http` 或 `script.csharp`，不是 `ui.xaml`。
- 不是截图取点 / 选文件：那些有 `screen.pickPoint` / `file.select`。
