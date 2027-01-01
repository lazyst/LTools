# C# 脚本

C# 脚本有三个动作单元：`script.csharp`（脚本层，默认在 LTools 进程内或普通权限宿主里跑）、
`script.dotnet`（.NET 10 文件应用，`dotnet run --file`）和 `script.action`（整个动作就是源码，
见 [script-actions.md](script-actions.md)）。前两者都不做后台服务；要让脚本跟着动作一直跑，
把动作声明成**常驻运行**（见 §3.1）。

## 0. 选哪个脚本单元

默认 `script.csharp`：Roslyn 与普通权限宿主都随 LTools 分发，用户机器上不用装任何东西。
按依赖从少到多挑：

| 单元 | 依赖 | 适合 |
| --- | --- | --- |
| `script.csharp` | **无** | 默认：解析 / 转换 / 调单元 / 调子动作 / 常驻 |
| `script.action` | **无** | 整个动作是一段 C#：`Main` 参数 = 动作参数、返回值 = 结果、`[ActionMenu]` = 动作右键菜单（[script-actions.md](script-actions.md)） |
| `script.assembly` | **无**（Roslyn 随包） | 编译 DLL 给后续脚本 `Assembly.LoadFrom` |
| `script.ahk` | **无**（`runtime\autohotkey` 随包，不依赖本机安装） | 输入模拟、热键 / 窗口的语义化写法 |
| `script.powershell` | 系统自带（默认自动优先 pwsh 7，其次 5.1；`version` 可固定 7 / 5.1） | 系统管理、现成的 PS 脚本 |
| `script.dotnet` | 本机 **.NET SDK** | 多文件工程、NuGet、`dotnet run --file` |
| `script.python` | 本机 **CPython** | 必须用第三方库（openpyxl / pandas / pdfplumber…） |

> `script.action` 不是一种步骤，而是「整个动作就是一段 C#」这一形态的载体：只有动作里就它一步时，`Main` 参数、
> `[ActionMenu]` 与源码编辑窗口才成立；多步动作里要写代码请用 `script.csharp`。

只有前面的做不了、或者复杂度真的过高，才往下走；`script.python` / `script.dotnet` 没装会按
`precondition` 失败（`ltools_health.environment.runtimes` 能先查）。

## 1. 运行方式

`script.csharp` 由 `permission` 与 `thread` 两个参数决定怎么跑：

| permission | thread | 进程 | 公寓 | 硬超时 | `lt.Actions.CallSub` / `lt.Actions.RunStep` |
| --- | --- | --- | --- | --- | --- |
| `inherit`（默认） | `background` | `LTools.exe` | 执行器线程（通常 MTA） | 否 | 能 |
| `inherit` | `mta` / `sta` / `ui` | 拒绝 | - | - | - |
| `normal` | `background` | `LTools.ScriptHost.exe` | 宿主主线程（MTA） | 能 | 不能 |
| `normal` | `mta` | `LTools.ScriptHost.exe` | 专用 MTA 线程 | 能 | 不能 |
| `normal` | `sta` | `LTools.ScriptHost.exe` | 专用 STA 线程 + 消息泵 | 能 | 不能 |
| `normal` | `ui` | `LTools.ScriptHost.exe`（复用池） | 专用 STA + WPF | 能 | 不能 |

- **为什么 UI 只能在普通权限里**：`LTools.exe` 是 `requireAdministrator`，脚本窗口留在那里会变成提权窗口；
  资源管理器拖放、UiHost 自动化都会被 UIPI 挡住。UI 线程模式在独立 STA 线程上装
  `DispatcherSynchronizationContext`，脚本里的 `await` 回到同一线程。
- **没显式填权限 / 线程时按源码推断**：出现 `System.Windows` / `PresentationFramework` /
  `System.Windows.Forms` / `new Window(` / `new Form(` → `normal + ui`；出现 `GetActiveObject` →
  `normal + sta`；其余 → `inherit + background`。校验与运行同一套规则：没填就不拦；显式填了 `inherit`
  又写界面代码，校验器直接报错；
  `background / inherit` 下 `await` 之后调 `lt.Actions.CallSub` / `lt.Actions.RunStep` 会给 warning。
- **`mta` / `sta` 第一版只开放普通权限**：宿主每次运行一个新进程，公寓边界干净；继承模式仍然只有
  `background`（执行器线程），不会静默把 `mta` / `sta` 当成 `background`。
- **`sta` 不按线程补 WPF**：只给消息泵；代码里出现 `System.Windows` 时仍会按内容补 WPF 引用。
  `ui` 一定补 WPF，两者都能创建窗口，区别是 `ui` 专用于 UI 场景。
- **普通权限不是沙箱**：它只是降权。脚本仍能读写当前用户的数据，也能联网；不能操作提权窗口。
- **普通权限 `normal+ui` 复用宿主**：成功运行后实例留在宿主池里（最多 2 个，忙时按需再起、超出排队）；
  同一宿主内编译缓存命中约 1–2 毫秒，再次打开窗口通常 0.3 秒量级。空闲 45 秒无任务自行退出，全部内存归零。
  每次运行结束会关掉遗留窗口、清零脚本静态字段并 `GC×2 + EmptyWorkingSet`（PWS 回落，私有提交仍等淘汰 / 退出归还）；
  脚本报错 / 编译失败 / 超时 / 取消 / 连接断开丢弃宿主并杀整棵进程树。其余 `normal` 模式（`background` / `mta` / `sta`）
  与 `script.dotnet` 仍是每次新起宿主进程；大量重复脚本优先用 `inherit`。
- **inherit 的硬超时**：纯 CPU 紧密循环只能靠 `lt.Vars.CheckStop()` / `lt.Stop.Check()` 协作退出；
  普通权限模式由父进程杀整棵进程树，能真正超时。

### 1.1 代码从哪来

`script.csharp` 的代码有两个入口：

- `code`：内联代码（Raw，不解析 `${变量}`）。
- `codeFile`：相对动作 `files/`（资源根）的 `.csx` / `.cs` 文件；文件缺失按 `precondition` 报。
  路径写 `run.csx` 与 `files/run.csx` 都认（与图片素材一个约定），也查 `resources/` 与数据根。

两者**至少填一个**；都给时**以文件为准**，运行日志会提示一句。`codeFile` 的路径可以写变量
（`${脚本文件}`），但运行前文件必须真的存在。文件内容决定 `permission` / `thread` 的源码推断，
与内联代码同一套规则。

其它脚本单元同一套规则：`script.python` / `script.powershell` / `script.ahk` / `script.assembly` 也是
`code`（内联）与 `codeFile`（相对资源根的 `.py` / `.ps1` / `.ahk` / `.cs`）二选一、文件优先、缺文件按
`precondition` 报。运行方式没变：前三个仍把源码经标准输入交给解释器（不落临时脚本），程序集仍用 Roslyn
编译成 DLL；文件只决定「源码从哪来」。

### 1.2 PowerShell 版本（`script.powershell`）

- 参数 `version`（标签「PowerShell 版本」，常规参数）：默认 `auto`（旧动作没写这个参数也按自动）；
  也可是 `pwsh7` 或 `pwsh5`。取值与界面文案在 `ScriptHost.PowerShellVersionOptions` / `PowerShellVersionLabels`，
  运行时解析在 `ScriptHost.ResolvePowerShell`。
- `auto`：优先 PowerShell 7（`pwsh.exe`），没有就回退系统自带的 Windows PowerShell 5.1（`powershell.exe`）。
  固定版本用于脚本依赖 5.1 的 .NET Framework / WindowsPowerShell 专有模块（如 `Get-WmiObject`、`ServerManager`），
  或必须用 7 才有的语法 / 模块（`??`、三元、`ForEach-Object -Parallel` 等），也便于复现问题。
- 路径探测与「终端路径」共用 `TerminalLauncher.Resolve`：`pwsh7` 查 PATH + `Program Files\PowerShell\7`
  （含 x86），`pwsh5` 查 `System32\WindowsPowerShell\v1.0` 再查 PATH，并尊重设置里的终端路径覆盖。
- 选了两个版本里的某一个但本机缺失：步骤校验、执行与「检查语法」都按 `precondition` 返回同一条中文提示，
  告诉用户安装对应版本或把「PowerShell 版本」改回「自动」；**不静默换另一个版本**。旧动作缺省 `version`
  行为不变（自动 7 → 5.1）。语法检查的 `Parser::ParseInput` 跟着所选解释器走；PowerShell 仍不提供格式化。

## 2. `lt`：脚本唯一的宿主入口

脚本的 Roslyn globals 只有 `lt`；`vars` / `ctx` 已退役，check 阶段会带行列报 error 并给精确替换。
变量、日志、失败、停止、缓存、路径都在 `lt` 上，其余按域寻址到动作单元。

`lt.Vars` 与脚本变量表是**同一个对象**（不是包装），所以读写与步骤之间的变量完全一致。

| 成员 | 作用 |
| --- | --- |
| `lt.Vars.Get(name)` | 读成 `Value`（未定义 = 空文本） |
| `lt.Vars.Text / Number / Flag / Items` | 按类型读 |
| `lt.Vars.Has(name)` | 变量表里有没有这个名字（空串也算有）；脚本动作的参数在值为空串时仍用签名默认值 |
| `lt.Vars.Set(name, value)` | 写回变量，类型保真 |
| `lt.Vars.SetText / SetNumber / SetFlag / SetList` | 常用写入 |
| `lt.Vars.Print(text)` | 写输出的 `stdout`（每行一条） |
| `lt.Vars.CheckStop()` | 响应停止热键 / 超时 |
| `lt.Log.Info / Warn / Error` | 写 `AppLog` 的 `Script` 分类与本次运行日志 |
| `lt.Fail(kind, message)` | 按失败性质抛错（`notFound` / `timeout` / `precondition` / `unknown`），动作层 / `retryOn` 看到同一性质 |
| `lt.Stop.Token` / `lt.Stop.Check()` | 停止令牌 / 协作式停止点 |
| `lt.Cache` | 本次运行的键值缓存（不落盘，运行结束清空）：`Set` / `Get` / `Remove` / `Clear` |
| `lt.State.Get / Set / Remove` | `state/values.json` 的跨动作状态；键名全局共享 |
| `lt.Data.Calc(operation, a, b?, digits?)` | 按运算算一个数，返回结果文本；`operation` 与 `digits` 交给单元（`digits` 只对 `round` 生效） |
| `lt.Data.Json(text, path?)` | 解析 JSON 并按 `a.b[0]` 取值，返回保类型的值；取不到为空值 |
| `lt.Data.JsonEncode(value, indented?)` | 值 → JSON 文本（列表 / 对象保留结构） |
| `lt.Data.Time(format?)` | 当前时间文本；`format` 留空为 `yyyy-MM-dd HH:mm:ss` |
| `lt.Text.Encode(operation, text?, file?, charset?)` | Base64 / URL / HTML 编解码；解码写入 `file` 时返回空串 |
| `lt.Files.ActionDir` | 当前作用域的资源根：动作 / 草稿的 `files/`，公共子动作是自己的 `files/`；没有资源根时为空串 |
| `lt.Files.ActionDataDir(name?)` | 动作自己的数据目录 `files/data`（缺失即建）；动作还没有 `files/` 时按需建出，跟着导出 / 备份 / 复制走 |
| `lt.Files.DataRoot` / `lt.Files.TempDir` | 数据根 / 本次运行临时目录（结束清理） |
| `lt.Files.Hash(path, algorithm?, workdir?)` | 文件哈希（md5 / sha1 / sha256 / crc32），返回小写十六进制；读不到为空串 |
| `lt.Notes.List(category?, keyword?, limit?)` | 按分类 / 关键字列出速记（新的在前，带摘要与路径）；`limit` 留空为 50，`0` 不限 |
| `lt.Notes.Get(target, category?)` | 按标题或路径读一篇，返回 `LtNoteContent`；找不到 `Found=false`，不报错 |
| `lt.Notes.Read(category?, filter?)` | 读最近修改的一篇正文；没匹配为空串 |
| `lt.Notes.Write(body, mode?, title?, target?, category?, stamp?, images?)` | 写一条速记，返回文件路径；`mode="append"` 追加到 `target` |
| `lt.Notes.Move(target, title?, category?)` | 改标题 / 分类（附件与正文链接一起搬），返回新路径 |
| `lt.Notes.Replace(target, body)` | 整篇替换正文，返回文件路径；追加用 `Write` 的 `append` |
| `lt.Notes.Delete(target)` | 硬删一篇（连同附件目录），返回是否已删除 |
| `lt.Notes.Open(target?, category?)` | 打开速记窗口并定位；需要界面宿主 |
| `lt.Actions.CallSub(name, new { ... })` | 按 Id / 唯一标题调子动作：动作内优先，公共库兜底；同名多个直接报错 |
| `lt.Actions.RunStep(key, new { ... })` | 调一个单步动作单元，返回输出字典；走与编辑器步骤相同的参数 / 输出 / 追踪 / 预算管线。禁止 `flow.*` / `sub.run` / `script.*` / `ui.xaml` 与带 body 的单元，只能在脚本主线程、只在 `inherit` 模式用 |
| `lt.Actions.Call(action, args?, timeoutMs)` | 启动并等待另一个动作（标题或 Id），返回 `LtRunResult`（`Done` / `State` / `Error` / `Outputs`） |

`lt.Actions.RunStep` 的第二个参数就是目标单元的参数：键与参数名从 `units(key)` 的 `inputs` 查，不要猜。值为 `null` 的项视为没给，单元走自己的默认值；空串仍是一次显式赋值。字面量的键与参数名在 check 阶段就校验，拼错带脚本行号报 error；变量拼出来的键或参数跳过。

### 2.0 返回值

- 最后一行表达式或 `return` 的值成为输出 `value`；`list` / `object` / `number` / `bool` **类型保真**，
  不会压成文本。`text` 是它的文本形式，`found` = 返回值非空。
- `Task` / `Task<T>` / `ValueTask<T>` 会自动等并取结果；`await` 之后的线程可能变化，见 §1。
- `lt.Vars.Print` 写 `stdout`（每行一条），不改变 `value`；没有返回值时 `value` 为空、`found=false`。
- 脚本失败时 `stdout` / `value` 仍按已经跑到的位置写出，方便定位。

普通权限模式下 `lt.Actions.CallSub` / `lt.Actions.RunStep` 直接报错：子动作与单元必须由提权进程执行，
不能把提权能力借给低权限脚本。

### 2.1 `lt` 的域

`lt.<域>.<成员>(...)` 是动作单元的按域门面：每个成员落到一个已注册单元键，走动作步骤的同一条管线
（参数解析 / 输出 / 轨迹 / 预算），不新增执行路径，也不改动作格式。十六个域：Vars / Log / Stop / Cache /
Selection / Clipboard / Files / Ui / Window / Apps / Screen / Text / Notes / State / Data / Actions，外加根方法 `lt.Fail`。
知识包 `knowledge(name="api")` 是索引，`knowledge(name="api/<域>")` 回小节清单，`knowledge(name="api/<域>", section="<成员>")` 回参数、返回与示例；写错域 / 成员 / 参数在检查阶段就带行列报 error。
普通权限模式下只有纯函数成员（`lt.Text.MarkdownCell` / `lt.Files.ActionDir` / `lt.Files.ActionDataDir` /
`lt.Vars.*` / `lt.State.*`）可用，单元成员与 `lt.Actions.RunStep` 一样报前置条件错误；`lt.Data.*` /
`lt.Text.Encode` / `lt.Files.Hash` / `lt.Notes.*` 都是单元成员，不是普通权限下的额外能力。

## 3.1 常驻脚本

动作声明 `program.resident = true` 后，正式运行不设时长 / 步数 / 循环轮次上限（`Unlimited`）。脚本自己写循环
就能跟着动作一直跑，例如剪贴板看门：

```csharp
while (!lt.Stop.Token.IsCancellationRequested)
{
    lt.Stop.Check();
    if (lt.Stop.Token.WaitHandle.WaitOne(200)) break;
    // 读剪贴板 / 判断变化 …
    lt.Actions.RunStep("keyboard", new { operation = "tap", key = "ctrl+s" });
    // 或 lt.Actions.CallSub("本地子动作", new { 文本 = text })
}
```

- 必须把 `script.csharp` 的「超时毫秒」设为 `-1`（默认 60 秒）；校验器会提醒。
- 停止热键会停常驻（和普通动作一样）；也可以在托盘 →「运行中的动作」里单独停止。
- 普通权限宿主在脚本步骤结束时整棵进程树被回收，**不要**指望起线程/子进程活过步骤；进程内 `inherit`
  起线程虽然技术上能活过步骤，但 `lt` 已失效、不受停止键与运行注册管理，不要用。
- `lt.Vars.Print` 只保留前 2000 行（常驻脚本跑几天不会无限吃内存）。

## 3.2 本机页面（简单 web 应用）

要一个「浏览器里看页面、点按钮回到动作」的小应用，用常驻脚本 + `HttpListener` 就够，
不用另装服务：**常驻动作**（`program.resident = true`）+ 这一步的**超时 `-1`** + `http://localhost:<端口>/`。

```csharp
# 本机页面：http://localhost:18770/
var http = new System.Net.HttpListener();
http.Prefixes.Add("http://localhost:18770/");
http.Start();

// 请求在别的线程上到；lt.Actions.CallSub 只认脚本线程，所以先排队回主循环再调子动作。
var queue = new System.Collections.Concurrent.BlockingCollection<(System.Net.HttpListenerContext, string)>();
for (int i = 0; i < 4; i++)
{
    _ = System.Threading.Tasks.Task.Run(() =>
    {
        while (http.IsListening)
        {
            System.Net.HttpListenerContext c;
            try { c = http.GetContext(); } catch { return; }
            string body = new System.IO.StreamReader(c.Request.InputStream).ReadToEnd();
            queue.Add((c, body));
        }
    });
}

try
{
    while (!lt.Stop.Token.IsCancellationRequested)
    {
        lt.Stop.Check();
        if (!queue.TryTake(out var item, 200)) continue;
        var (c, body) = item;

        string html = "<h1>你好</h1>";
        if (c.Request.HttpMethod == "POST")   // 页面按钮：POST /go
        {
            // 真正干活的是动作里的子动作；返回值就是它的输出变量
            var result = lt.Actions.CallSub("干活", new { 文本 = body });
            html = "<p>" + result["输出"].AsText() + "</p>";
        }

        byte[] bytes = System.Text.Encoding.UTF8.GetBytes("<meta charset=\"utf-8\">" + html);
        c.Response.ContentType = "text/html; charset=utf-8";
        c.Response.OutputStream.Write(bytes, 0, bytes.Length);
        c.Response.Close();
    }
}
finally
{
    http.Stop();   // 停止热键 / 动作结束都会走到这里
}
```

- 只绑 `localhost`：不用管防火墙与 URL ACL，本机浏览器直接开。
- 要给手机 / 别的电脑看，得绑 `http://+:18770/`，并**先** `netsh http add urlacl url=http://+:18770/ user=Everyone`。
  LTools 是提权进程，开了端口就等于把「点按钮」暴露出去——**自己加口令校验**（例如读 `X-Token` 头、
  和脚本里一个长随机串比对），别裸着开。
- 页面事件、会话、静态资源都要自己做：HTML 拼接、Cookie、`Content-Type`、404。
  只要本机窗口、不要浏览器，直接用 `ui.xaml` 更省（不用端口，也没有这些安全面）。

## 4. 引用

- 默认引用：CoreLib、Linq、Regex、Json、LTools、`Microsoft.CSharp`（`dynamic` 用），
  以及 `System.Security.Principal.Windows`；默认 using 还带 `System.Diagnostics`。
- 代码里出现 `System.Net.Http` / `HttpClient` 时补 `System.Net.Http`；出现 `HttpListener` 时补 `System.Net.HttpListener`；
  出现 `System.Xml` 时补 Xml；出现 `System.Windows` 或 `thread=ui` 时补 WPF。
- **进程 / 计时器不用手写引用**：`using System.Diagnostics;`、`new Process()`、`ProcessStartInfo`、
  `Process.GetProcesses()` 都会按代码内容自动补 `System.Diagnostics.Process`。
- `#r` 有两种写法：**DLL 路径**（相对动作 `files/`）或**框架程序集简单名**
  （`#r "System.Diagnostics.Process"`，到运行时目录按名字找）。两种都接受；找不到按 `precondition` 报，
  文案同时提示「给 DLL 路径」与「写框架程序集名」。
- 步骤参数「引用」每行一个 DLL 路径或框架程序集简单名；也可以用变量模板。
- **不支持进程内 NuGet**：`#r "nuget:..."` 会明确报错。需要 NuGet 用 `script.dotnet`。

语法检查（编辑器里的「检查语法」）与运行使用同一套引用与资源根，不会出现「检查报错、运行正常」。
两个例外：引用行里的 `${变量}` 在运行期才求值，检查时会跳过这些行；
带 `#:package` / `#:project` / `#:sdk` 的文件应用由 dotnet 解析引用，检查按钮直接跳过 Roslyn。

## 4.1 编译缓存

- 进程内缓存按 LRU 保留最近 **2 条**，另有 **128 KB 源码字节预算**（单段超过预算不缓存）；
  键 = 代码 + 资源根 + 引用 DLL 的路径 / mtime / 长度 + LTools 版本。超出条数或字节预算时淘汰最久未用的一条。
  资源根也在键里：不同动作的 `files/` 可能有同名 DLL，不能共用一份编译结果。
  一份 `Script` 带着自己的 `Compilation`（符号表 + 引用元数据），一段大脚本约百 MB；普通权限宿主复用后
  必须靠上限兜住（实测 1 / 2 / 3 段 35 KB 大脚本稳定在约 180 / 290 / 295 MB 私有提交，2 条后淘汰不再上涨）。
- 编译诊断随脚本一起缓存；改代码 / 换资源根 / DLL 更新后键就变，下一次重新编译。
- 语法检查另有结果缓存（64 条，键同上）：草稿检查会把同一段源码查两遍，第二遍直接命中。
- 带 `#load` 的脚本不缓存：被加载文件的内容不在键里，缓存会拿到旧代码。
- 实测：冷编译约 0.3–1.4 秒（首次 JIT 偏高），缓存命中后约 1–2 毫秒（`--selftest --filter 编译耗时` 会打印）。
- **不在启动时预热**：预热一次空脚本会让常驻内存多 250 MB 左右；首次真用脚本多等一次冷编译。
- 每次真编译后回收一次（编译产物大多直接进 gen2，空闲时不会自己回收）；一次检查收尾、动作运行结束
  以及启动爆发结束后再 `EmptyWorkingSet`，任务管理器里立刻能看到回落。普通权限复用宿主每轮结束也走
  `Core/MemoryTrim.AfterWork`（GC×2 + `EmptyWorkingSet`）：任务管理器口径 PWS 降到几 MB，但进程仍持有的私有提交
  要等缓存淘汰或空闲退出才真正归还。
- 每次成功运行后会清零脚本源码里声明的静态字段（含字段式静态事件与闭包缓存）；静态只读引用字段无法安全清零时
  丢弃该宿主。静态状态不跨轮继承；脚本改动的外部静态事件 / 后台线程不在隔离范围内，超时 / 取消 / 报错直接杀进程兜底。
- **不落磁盘**：磁盘缓存只在进程重启后的第一次省一次编译，却要自己 emit / 加载 / 处理集合与版本失效，
  收益与风险不成比例。进程内缓存已经覆盖循环、界面事件这类重复运行。

## 4.2 COM 附着

`script.csharp` 认识 Quicker 风格的写法：

```csharp
using System.Runtime.InteropServices;
dynamic excel = Marshal.GetActiveObject("Excel.Application");
```

- 编译前把 `Marshal.GetActiveObject(...)` 重写到 `LTools.Features.Script.ComInterop.GetActiveObject`：
  先 `CLSIDFromProgID` 拿 CLSID，再调 `oleaut32!GetActiveObject`。只附着**已经在运行**的实例，
  不新开进程，也不跨运行缓存 COM 对象。
- 目标没注册 / 没在运行：失败性质是 `notFound`；ProgID 为空、位数或权限不对：`precondition`。
- 只对 `script.csharp` 生效。`script.dotnet` 是 `dotnet run --file` 独立编译，没有这层重写，
  直接写 `Marshal.GetActiveObject` 会编译失败（用 `#:package` 或自己 P/Invoke）。
- 重写按 Roslyn 语法树做，字符串 / 注释里的同名文本不动；`using static Marshal`、别名和反射写法
  不在兼容范围内。
- COM 对象住在自己的公寓里：`thread=ui` / `sta` 是 STA，`mta` 是专用 MTA，`inherit` / `normal` 的
  `background` 跟随执行器线程（宿主主线程，MTA）。Office 多数接口在 MTA 能用，但对公寓有硬要求的
  组件要在普通权限下选 `thread=sta`（或 `ui`），否则会在调用时报 `RPC_E_WRONG_THREAD`。
- 拿到的是 RCW；用完 `Marshal.ReleaseComObject(excel)` 把引用计数减一。脚本结束**不会**关掉用户
  已经开着的 Excel——要关就自己 `Quit()`，别指望进程退出代劳。
- 32 位 Office 与 64 位 LTools 看不到同一份 COM 注册，通常直接报「找不到已注册的组件 / 没有正在运行的实例」；
  不自动换位数。提权状态也要一致：跨完整性级别附着经常失败，按 `precondition` 报，不自动提权 / 降权。

## 5. 超时、取消、输出

- `timeoutMs`：0 / -1 = 不限制；其余夹到 1–600000 毫秒。**所有 `script.*` 单元同一口径**
  （`Timeouts.Script`）：`script.dotnet` 不会再把 -1 改成 0，`script.python` / `script.powershell` / `script.ahk`
  也不再有自己的 1 小时上限。
- 停止热键：`inherit` 通过 `CancellationToken` 协作停止；`normal` 先 `cancel`，2 秒不退就杀进程树；
  `normal+ui` 复用宿主无论是否配合退出都丢弃该实例（杀整棵进程树，不复用可能被中断污染的宿主），
  不影响其它空闲实例。
- 输出：`value`（类型保真）、`stdout`、`text`、`found`、`ok`、`mode`（`inherit` / `normal` / `ui`）、
  `apartment`（实际公寓 `STA` / `MTA`）。
- 失败语义与其他步骤一致：编译 / 运行错误是 `ActionException`，超时是 `ActionErrors.Timeout`，
  用户停止是 `ActionAbortedException`（不是失败）。失败性质会跨普通权限宿主保留：
  脚本里抛的 `ActionErrors.NotFound` / `Precondition`、COM 附着失败、超时，动作层看到的不是 `unknown`。

## 6. 普通权限宿主

`LTools.ScriptHost.exe`：

- `asInvoker`，和 `LTools.exe` / `UiHost.exe` 同在程序目录（发布态数据根下的 `app/`）；开发构建由 `ScriptHost` 的 `CopyToAppFolder` 拷贝，
  发布由 `LTools.csproj` 的 `PublishScriptHost` 带上。
- 由 `Native/ShellToken` 以 Explorer 令牌启动；找不到普通权限 Explorer 时报前置条件错误，
  **不会静默回退到提权**。
- 命名管道由宿主创建（普通权限），父进程连接；`PipeOptions.CurrentUserOnly` + 随机 token 握手。
- 握手带协议名 / 版本；对不上直接报 `precondition`（提示重装 LTools 或重新构建 `LTools.ScriptHost.exe`），
  **不会**把新参数静默按旧语义跑。协议 v4：同一连接按 `requestId` 连续配对 run / exec / cancel / result。
- `normal+ui` 由 `Features/Script/ScriptHostPool.cs` 池化复用：每个实例同一时间只跑一个脚本，
  最多 2 个实例，忙时再起新实例、超出排队（等待受步骤超时 / 停止令牌约束）。
  成功运行后放回池；脚本抛异常 / 编译失败 / 超时 / 取消 / 连接断开或状态无法清零都丢弃实例并杀整棵进程树。
  每次成功运行后宿主关闭遗留窗口（每次运行都是新的 STA 线程，结束时 Dispatcher 关闭并等待线程退出）、
  清零脚本静态字段、删临时目录，再 `GC×2 + EmptyWorkingSet`；空闲 **45 秒**无新请求宿主自行退出。
  `normal` 的 `background` / `mta` / `sta` 与 `script.dotnet` 仍是一次会话一个进程、跑完即退出。
- 宿主挂在 Job Object 上（`JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE`）：LTools 退出时不会留下孤儿进程。
  Job Object 建不起来时（LTools 本身已在别的 Job 里），宿主还有一条父进程看门狗兜底。
- 宿主临时目录：`%TEMP%/LTools/script/<runId>`；脚本结束 / 进程退出时删除。
- 宿主与主程序共享 `Features/Script/Contract/` 的源码（`Value`、`CSharpHost`、`CSharpContext`、
  `ScriptCompiler`、`ScriptExecutor`），两边脚本写法一致。

## 7. `script.dotnet`

- 代码写成临时 `app.cs`，用 `dotnet run --file <path> -- <args>` 运行；支持 `#:package` / `#:property` / WPF。
- 需要 .NET 10 SDK：找不到 SDK 或只有旧版 SDK 时报前置条件错误。
- `permission` 与 `script.csharp` 相同；`normal` 通过宿主的 `exec` 以普通权限启动 `dotnet`。
- `arguments` 可以是列表变量：每项一个参数（空串保留，空格 / 引号 / 反斜杠 / Unicode 原样）；
  文本仍按命令行解析（支持引号）。两条路径都不拼 cmd 字符串，`inherit` 与 `normal` 行为一致。
- 输出 `stdout` / `stderr` / `exit` / `ok` / `value` / `error` / `sourcePath`；非 0 退出让这一步失败。
- `sourcePath` 只在源码仍存在时输出：直接运行的 `.cs` 文件；内联代码失败时保留临时源码并给出路径，
  成功后临时源码被清理，不再输出失效路径。`dotnet` 不存在 / SDK 不满足时也会先写 `error` 再抛。
- 它是前台子进程；取消 / 超时杀进程树。不做后台服务生命周期。

## 7.1 C# 程序集（`script.assembly`）

把一段 C# 类库编译成 DLL，**只生成、不执行**。生成物落到动作 `files/`，由后续步骤用
`Assembly.LoadFrom(path)` 加载；权限由加载 / 执行它的那一步决定，所以这个单元没有 `permission`。

| 参数 | 说明 |
| --- | --- |
| `code` | 类库代码（不能有顶层语句）；支持 `#r "DLL 路径"` |
| `references` | 每行一个 DLL，等价于 `#r`；相对动作 `files/` |
| `assemblyName` | 可选；默认 `LTools.Generated.<动作Id>.<步骤路径 hash>` |
| `outputPath` | 可选目录；默认 `files/generated/assemblies`（动作还没有 `files/` 时会按需建出来；只有完全没有动作归属的临时运行才落 `cache/assemblies`） |
| `timeoutMs` | 编译超时；默认 30 秒，0 / -1 = 不限制 |

- **输出**：`path`（DLL 绝对路径）、`name`（文件名去扩展名）、`types`（public 类型每行一个，
  超过 200 个截断）、`cached`、`ok`、`error`。
- **类库契约**：`OutputKind.DynamicallyLinkedLibrary`；不允许顶层语句；默认引用完整框架 + `LTools.dll`；
  不生成 PDB，编译诊断仍带用户行号；不支持 `#:package` / `#:property` / `#:sdk` / `#load`
  （需要 NuGet 用 `script.dotnet`，多文件请合入同一份源码）。
- **缓存**：同目录 `<name>.dll.json` 记录代码 / 引用 / 编译器版本；命中时 `cached = true`，
  不重复 emit。代码变化时原子覆盖同名 DLL，不按 hash 堆历史文件；要保留多个版本就换 `assemblyName`。
- **目录限制**：`outputPath` 只允许动作 `files/` 下。默认 `files/generated/assemblies`，动作还没有
  `files/` 时会按需建出来，编译产物不会跑到别处；只有完全没有动作归属的临时程序（自测 / 宿主直接编译）
  才落 `cache/assemblies/`。`resources/` 是用户自己的目录、LTools 不往里写，填了报 `precondition`；
  外部绝对路径、`..` 越界、`.dll` 文件路径同样报 `precondition`。文件名只由 `assemblyName` 决定。
- **资产**：`.dll` 进草稿白名单，单文件 ≤ 32 MB，仍受 `files/` 总量 64 MB 约束；导入 / 采纳时标为
  可执行资产提示。备份、`.ltact` 导出导入、复制动作都会整目录带走。
- **加载**：第一版只给路径，不把活的 `Assembly` 放进 `Value`。一个进程里 `Assembly.LoadFrom`
  同一路径只加载一次，不承诺卸载；依赖 DLL 要和生成物同目录（或动作 `files/`）。
- 编辑器「检查语法」与运行共用 `AssemblyCompiler`，检查不会「通过但生成失败」。

```csharp
// script.assembly：把 path 输出到变量 dllPath
// 后续 script.csharp（inherit）里：
var assembly = System.Reflection.Assembly.LoadFrom(lt.Vars.Text("dllPath"));
var api = assembly.GetType("Demo.Api")!;
var result = api.GetMethod("Add")!.Invoke(null, new object[] { 2, 3 });
lt.Vars.SetNumber("sum", System.Convert.ToDouble(result));
```

## 8. 已知限制

- `inherit` 模式仍以管理员执行任意代码；导入共享动作时要看清 `permission`。
- `inherit` 只有 `background`；`mta` / `sta` / `ui` 只开放普通权限，写错会被拒绝而不是静默降级。
- `normal` 模式不能 `lt.Actions.CallSub`，也不能操作提权窗口。
- 普通权限宿主读不到动作 `files/` 以外的提权资源；这是 Windows 的完整性级别，不是 LTools 的额外限制。
- `lt.Actions.CallSub` / `lt.Actions.RunStep` 要求脚本主线程：`background` / `mta` 下 `await` 续体可能已经
  落到线程池，跨 `await` 再调它们会报 `precondition`；要这么写就用 `sta` / `ui`。`lt.Vars` 也没有跨线程锁，
  脚本自己起的线程只能做纯计算。
- 不做 CS-Script / GAC 仿真：.NET 10 没有 GAC；生成或已有的程序集按路径 `Assembly.LoadFrom`，
  不注册全局程序集。动态脚本也不做「运行时选语言」，按动作单元分开写。
- 脚本里不能调 `ui.xaml`（`lt.Actions.RunStep` 按 `precondition` 拒绝）：宿主窗口在 `inherit` 下用
  `lt.Ui.Form`，要自绘窗口用 `normal + ui` 自己建。
- WPF 窗口在脚本返回后随 STA 线程结束；要长期窗口就停在 `ShowDialog()`，或改用步骤里的 `ui.xaml`。

## 9. 验证

- 纯逻辑：`LTools.exe --selftest --filter csharp`（COM 重写、错误性质、公寓 / 协议校验都在这组）；
  `--filter helpers` 覆盖 `script.powershell` 的版本解析 / 自动回退 / 缺失版本前置错误；
  `--filter assembly` 覆盖 `script.assembly` 的编译契约、缓存、命名与资产。
- 端到端：`cd tests/ScriptSmoke; dotnet build -v q; dotnet run --no-build`
  （普通权限令牌、WPF 窗口、MTA / STA、程序集编译与加载、dotnet 列表参数 / 源码路径；需要管理员，非管理员只跑 inherit）。
