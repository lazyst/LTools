> 检索别名：脚本 API · lt · Vars · SetText · SetNumber · SetFlag · Items · Print · CheckStop · State · TempDir · Cache

# 字段：脚本 API（`lt`）

> `script.csharp` / `script.action` 的 globals 只有 `lt`。变量、日志、失败、停止、缓存、路径都在它上面；
> 其余按域寻址到动作单元。方法名按这张表写，别靠反射试。

## `lt.Vars`（与变量表同一个对象）

| 方法 | 作用 |
| --- | --- |
| `lt.Vars.Get("名")` | 读成 `Value`（不存在 = 空值，不报错） |
| `lt.Vars.Text("名")` / `Number` / `Flag` / `Items` | 读成 `string` / `double` / `bool` / `IReadOnlyList<Value>` |
| `lt.Vars.Has("名")` | 变量表里有没有这个名字（脚本动作缺参数时用签名默认值） |
| `lt.Vars.Set("名", value)` | 写（`Value`） |
| `lt.Vars.SetText("名", "文本")` | 写文本 |
| `lt.Vars.SetNumber("名", 1.5)` | 写数字 |
| `lt.Vars.SetFlag("名", true)` | 写布尔 |
| `lt.Vars.SetList("名", "a", "b")` | 写字符串列表 |
| `lt.Vars.Print("文本")` | 记一条打印输出（进 `stdout` / 轨迹） |
| `lt.Vars.CheckStop()` | 长循环里主动响应停止热键（等价 `lt.Stop.Check()`） |

写回变量就是赋值：只有**真的写了**的输出才算「子动作给了输出」，没写会按运行告警一次。

## 其余根成员

| 成员 | 作用 |
| --- | --- |
| `lt.Log.Info("文本")` / `Warn` / `Error` | 写运行日志（`Warn` / `Error` 会进 `run_output` 的告警 / 失败） |
| `lt.Fail("notFound", "没找到")` | 按失败性质抛错，性质用 `ActionErrors.Keys` 里的键 |
| `lt.Stop.Token` | 停止令牌（`IsCancellationRequested` / `WaitHandle`） |
| `lt.Stop.Check()` | 协作式停止点（停止热键 / 超时会抛已停止） |
| `lt.Cache` | 本次运行内的键值缓存（`Set` / `Get` / `Remove` / `Clear`），不落盘 |
| `lt.Files.ActionDir` | 动作 / 草稿的 `files/`（资源根）；没有时为空串 |
| `lt.Files.ActionDataDir(name?)` | 动作自己的 `files/data`（缺失即建）；动作还没有 `files/` 时按需建出，跟着导出 / 备份走 |
| `lt.Files.TempDir` | 本次运行的临时目录（结束由宿主清理） |
| `lt.Files.DataRoot` | LTools 数据根 |
| `lt.State.Get / Set / Remove` | 跨动作状态（同 `state.*`） |
| `lt.Actions.CallSub("子动作id", new { 参数 = 值 })` | 调**动作内**子动作（动作内优先，公共库按 Id / 标题兜底） |
| `lt.Actions.RunStep("input.sendKeys", new { key = "ctrl+s" })` | 复用单个动作单元（`flow.*` / `sub.run` / `script.*` / 带 body 的不行） |
| `lt.Actions.Call("动作名")` | 启动并等待另一个动作，返回 `LtRunResult` |

## 线程与权限

- `lt.Actions.CallSub` / `lt.Actions.RunStep` 只能在脚本主线程调用：别 `await Task.Run(() => lt.Actions.CallSub(...))`。
- 普通权限模式（`permission: normal`）下没有这两样：要调子动作就在脚本里写成普通代码。
- 返回值：最后一行表达式或 `return` 就是输出 `value`；`Task<T>` 会自动等。
