> 检索别名：脚本 API · lt · Vars · SetText · SetFlag · Selection · Text · Ui · Window · State

# 脚本 API（`lt`）

`script.action` / `script.csharp` 的 globals 只有 `lt`。先 `knowledge(name="api")` 找域与成员，
再 `knowledge(name="api/<域>", section="<成员>")` 读参数、返回与示例。

- 变量：`lt.Vars.Text("名")` / `lt.Vars.SetText("名", 值)`；数字、布尔、列表与 `Print` 同域。
- 常用域：`lt.Selection` 取选中文本、`lt.Clipboard` 剪贴板、`lt.Text` 文本工具、`lt.Ui` 通知、
  `lt.Window` 窗口、`lt.Screen` 屏幕、`lt.Files` 路径、`lt.Apps` 进程、`lt.Actions` 子动作。
- 根成员：`lt.Fail` / `lt.Stop` / `lt.Cache` / `lt.Log` / `lt.State`。
- 每个成员落到动作单元；参数为 null 用单元默认值。写错域 / 成员 / 参数在 check 带行列报 error。
- `lt.Actions.CallSub` / `RunStep` 只能主线程调用；普通权限下不可用。

索引：`api` → `api/<域>`（小节清单）→ 单节。
