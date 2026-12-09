> 检索别名：脚本 API · vars · ctx · SetText · SetNumber · SetFlag · Items · Print · CheckStop · StateSet · TempDir · ValueOf · Cache

# 字段：脚本 API（`vars` / `ctx`）

> `script.csharp` 的 globals：`vars`（变量）与 `ctx`（宿主能力）。`ctx.Vars` 与 `vars` 是同一个对象。
> 方法名按这张表写，别靠反射试（旧版知识包没有这张表，agent 只能猜）。

## `vars`（`CSharpHost`）

| 方法 | 作用 |
| --- | --- |
| `vars.Get("名")` | 读成 `Value`（不存在 = 空值，不报错） |
| `vars.Text("名")` / `Number` / `Flag` / `Items` | 读成 `string` / `double` / `bool` / `IReadOnlyList<Value>` |
| `vars.Has("名")` | 变量表里有没有这个名字（脚本动作缺参数时用签名默认值） |
| `vars.Set("名", value)` | 写（`Value`） |
| `vars.SetText("名", "文本")` | 写文本 |
| `vars.SetNumber("名", 1.5)` | 写数字 |
| `vars.SetFlag("名", true)` | 写布尔 |
| `vars.SetList("名", "a", "b")` | 写字符串列表 |
| `vars.Print("文本")` | 记一条打印输出（进 `stdout` / 轨迹） |
| `vars.CheckStop()` | 长循环里主动响应停止热键（等价 `ctx.CheckStop()`） |

写回变量就是赋值：只有**真的写了**的输出才算「子动作给了输出」，没写会按运行告警一次。

## `ctx`（`CSharpContext`）

| 成员 | 作用 |
| --- | --- |
| `ctx.Call("子动作id", new { 参数 = 值 })` | 调**动作内**子动作，返回输出字典（全局子动作库不开放） |
| `ctx.RunUnit("input.sendKeys", new { key = "ctrl+s" })` | 复用单个动作单元（`flow.*` / `sub.run` / `script.*` / 带 body 的不行） |
| `ctx.CallAsync(...)` / `ctx.RunSpAsync(...)` | 同上两件的 `Task` 写法；仍在脚本主线程执行 |
| `ctx.ValueOf<T>("名")` | 按类型读变量：`string` / `double` / `int` / `long` / `bool` / `Value` / `IReadOnlyList<Value>` / `IReadOnlyDictionary<string, Value>` |
| `ctx.StateGet("键")` / `StateTryGet` / `StateSet` / `StateSetText` / `StateRemove` | 跨动作状态（同 `state.*`） |
| `ctx.Log` / `Warn` / `Error` | 写运行日志（`Warn` / `Error` 会进 `run_output` 的告警 / 失败） |
| `ctx.Fail("notFound", "没找到")` | 按失败性质抛错，性质用 `ActionErrors.Keys` 里的键 |
| `ctx.FilesDir` | 动作 / 草稿的 `files/`（资源根）；没有时为空 |
| `ctx.TempDir` | 本次运行的临时目录（结束由宿主清理） |
| `ctx.DataRoot` | LTools 数据根 |
| `ctx.Token` / `ctx.CheckStop()` | 停止令牌 / 主动响应停止 |
| `ctx.Cache` | 本次运行内的键值缓存（`Set` / `Get` / `Remove` / `Clear`），不落盘 |

## 线程与权限

- `ctx.Call` / `ctx.RunUnit` 只能在脚本主线程调用：别 `await Task.Run(() => ctx.Call(...))`。
- 普通权限模式（`permission: normal`）下没有这两样：要调子动作就在脚本里写成普通代码。
- 返回值：最后一行表达式或 `return` 就是输出 `value`；`Task<T>` 会自动等。
