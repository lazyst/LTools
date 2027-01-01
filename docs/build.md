# 构建、发布、依赖

一句话：**0 错 0 警；构建前先停掉正在跑的 LTools；发布必须显式写 `LTools.csproj`。**

## 1. 命令

```bash
# 开发构建（剥掉 requireAdministrator 清单，免 UAC 快速启动）
dotnet build -p:NoWin32Manifest=true

# Release（带提权清单，全局钩子需要管理员）
dotnet build -c Release

# 发布独立部署（内嵌运行时）；必须显式写 LTools.csproj
# 发布布局：publish 是数据根，实际程序文件全部落在 publish/app/（带 LTools.app.json）
dotnet publish LTools.csproj -c Release -r win-x64 --self-contained true -o publish/app

# 发布根部入口启动器 LTools.exe（单文件自包含 + 裁剪 + 无调试符号），输出 publish/LTools.exe
dotnet publish Launcher\LTools.Launcher.csproj -c Release -r win-x64 --self-contained true \
  -p:DebugType=none -p:DebugSymbols=false -o publish

# 正式发版：主程序在此基础上加 ReadyToRun（三个宿主一起），包体变大、冷启动不再全部 JIT
dotnet publish LTools.csproj -c Release -r win-x64 --self-contained true \
  -p:DebugType=none -p:DebugSymbols=false -p:PublishReadyToRun=true -p:PublishReadyToRunComposite=false -o publish/app
# 启动器命令不变（单文件启动器走裁剪，不跟 R2R）
dotnet publish Launcher\LTools.Launcher.csproj -c Release -r win-x64 --self-contained true \
  -p:DebugType=none -p:DebugSymbols=false -o publish
```

- ReadyToRun：`PublishUiHost` / `PublishScriptHost` / `PublishBrowserHost` 把这两个属性透传给三个宿主，
  所以 `LTools.exe` / `UiHost.exe` / `LTools.ScriptHost.exe` / `LTools.BrowserHost.exe` 都是 R2R 镜像。
  复合 R2R（`PublishReadyToRunComposite`）保持关闭。删卫星程序集 / OpenCV ffmpeg / OCR v5 模型的
  `AfterTargets="Publish"` 清理排在 R2R 编译之后，与它们不冲突。
  开发构建不带 R2R（改完即跑）；只影响发布包大小与冷启动。

- 构建前：`Stop-Process -Name LTools`。输出被占用会刷 `MSB3026` 重试、最终 `MSB3027`。
- 输出：`bin/Debug/net10.0-windows10.0.19041.0/LTools.exe`；TFM 带 Windows SDK 投影（OCR 用 `Windows.Media.Ocr`）。
- 仓库同时有 `.sln` 与 `.csproj`；省略项目名会去构建 sln，配 `-o` 触发 `NETSDK1194`。
- 发布布局：`publish` 是数据根，实际程序文件全部在 `publish/app/`（含 `LTools.app.json` 标记）；
  数据根根部只允许 `app/` 目录与单文件启动器 `LTools.exe`，不得散落其它 exe / dll / json / pdb。
- 入口启动器 `Launcher/LTools.Launcher.csproj`（WinExe，`AssemblyName=LTools`）：单文件自包含 + 裁剪 + 无调试符号 + 与主程序同一份 `app.manifest`（`requireAdministrator`，避免双重 UAC）；拉起同目录 `app\LTools.exe`，原样转发参数、等待子进程并透传退出码；`app\LTools.exe` 缺失时弹明确错误框（stderr 被重定向时写 stderr）。它已加入 `LTools.sln`，`build.yml` 的 restore/build 会一起构建（主 `LTools.csproj` 排除 `Launcher/**` 源码）。
- `UiHost.exe` 与 `LTools.exe` 必须同目录：开发由 `UiHost.csproj` 的 `CopyToAppFolder`（`bin/...`），
  发布由 `LTools.csproj` 的 `PublishUiHost` 带上（都在 `app/`）。
- `LTools.ScriptHost.exe` 同理：开发由 `ScriptHost` 的 `CopyToAppFolder`，发布由 `PublishScriptHost`
  带上；它和主程序共用同一份 Roslyn / 运行时依赖。
- `LTools.BrowserHost.exe` 同理：开发由 `BrowserHost` 的 `CopyToAppFolder`，发布由 `PublishBrowserHost`
  带上；它只链接 `Features/Browser/BrowserFrames.cs`、`BrowserProtocol.cs` 与 `Core/AppPaths.cs`，不引用 WPF。
- `browser-extension/` 是纯静态文件，构建 / 发布都复制到程序目录 `app/` 里的同名目录；安装器从这里复制到
  数据根 `browser/extension/`，用户再用「加载已解压的扩展程序」选它。
- `LTools.app.json` 只通过 `CopyToPublishDirectory` 进 `publish/app/`（不进开发 / 测试输出），
  运行时 `AppPaths.DataRoot` 据此把 `app/` 的上级目录认定为数据根。

## 2. CI

- `build.yml`：push / PR 到 `master` → 缓存 NuGet 与 snow 拼接引擎（按依赖哈希失效；默认分支构建顺带预热缓存，tag 只能恢复默认分支或同 tag 缓存）→ `dotnet restore` → `dotnet build -c Release --no-restore` →
  `LTools.exe --selftest`（退出码非 0 即失败，失败先打印报告）。只验证不产出。
- `release.yml`：推 `v*` tag → 恢复 NuGet / snow 引擎缓存（未命中时才跑 `tools/fetch-snow-engine.ps1`）→ `tools/fetch-ffmpeg.ps1` → `dotnet publish … -o publish/app`（主工程已排除 `tools\**`，离线转换工具 `tools/unit-conversion/` 不参与主程序构建与发布包）
  （`PublishReadyToRun=true`、复合 R2R 关）→ `dotnet publish Launcher\LTools.Launcher.csproj … -o publish` 生成根部单文件启动器 `publish/LTools.exe` →
  `tools/release-package.ps1 -Phase Selftest -PublishDir publish`：先校验 `publish` 根部只有 `app/` + `LTools.exe`、`app/` 带 `LTools.app.json` 且无运行期文件 →
  **直接跑 `publish/app/LTools.exe --selftest`**（`Start-Process -Wait` 等 WinExe 退出并校验退出码），
  自测数据根由 LTools 自己隔离到 `%TEMP%\ltools-selftest\data-*`（跑完即删）；自测前后比对 `publish` 快照并要求零新增 / 零改动 / 零运行期数据 →
  `tools/release-package.ps1 -Phase Pack -PublishDir publish`：按白名单组装 `obj/release-package/staging/LTools/LTools.exe` + `staging/LTools/app`（不碰仓库根的运行期 `staging/`），打 `LTools-<tag>-win-x64.zip` 与 `.7z`（`-mx=6 -ms=on`）上传到该 tag 的 Release；发布说明自动取 commits。staging 与两个压缩包生成后都逐条校验：只允许 `LTools/LTools.exe` 与 `LTools/app/...` 程序文件，其它根级散落条目或 `configs/` `logs/` `actions/` `ai/` `api/` `staging/` `ui-host/` `cache/` `browser/` `pins/` `captures/` `state/` `trash/` `subactions/` `guides/` `share/` `resources/` `backups/` `ocr-models/` `icons/` `速记/`、`LTools.json*` 或 `.tmp` / `.log` / `.bad-*` / `.bak-*` 立即失败。
  发布包自测绝不写 exe 所在目录 / 数据根（v2.6.83 事故：旧流程在 `publish/` 原地跑自测，CI 生成的默认 `configs/`、`logs/`、`actions/`、`cache/`、`ai/` 被打进包，用户解压覆盖后配置被默认配置覆盖）。
- 发版靠打 tag，不手工传包。

## 3. 发布包构成

self-contained 解压约 474 MiB（`publish/app/` 实测约 497 MB，另加根部单文件启动器 `publish/LTools.exe`）；压缩包解压后是数据根 `LTools/`，根部是单文件启动器 `LTools/LTools.exe`，实际程序文件全部在 `LTools/app/`；v2.6.70 的 Release 资产：zip 248,600,005 字节（约 237.1 MiB）、7z 174,878,380 字节（约 166.8 MiB）。大头：

- `ffmpeg.exe`（gyan.dev essentials，录屏必需）；`OpenCvSharpExtern.dll`（模板匹配）；
  `Microsoft.Windows.SDK.NET.dll`（OCR 的 WinRT 投影）；ONNX Runtime + SkiaSharp + PP-OCRv6 模型；
  Svg.Skia / Svg.Custom / Svg.Model / ShimSkiaSharp（自定义图标 SVG 栅格化）；
  Roslyn（`script.csharp` / `script.dotnet` 的宿主）；.NET 运行时 + WPF。

注意：

- **别为了包小改 frame-dependent**：Windows 只自带 .NET Framework 4.8，用户还要另装 Desktop Runtime。
- `RemoveUnusedSatellitesOnPublish` 只删除 `zh-Hans` 外的框架卫星资源，**必须排在 `PublishUiHost` / `PublishScriptHost` 之后**。
- **框架程序集一个都不能删**：`System.Windows.Forms(.Primitives).dll` 是 AvalonEdit 鼠标 / 输入路径的依赖（v2.6.35 事故：长文本框拖选、输入、点击静默失效）；`System.Drawing.Design` 等是 Roslyn TPA 引用的成员（缺了 script/* 生成程序集失败）。发布目标里有断言守着，改完跑一遍 `publish/app/LTools.exe --selftest`（或用 `tools/release-package.ps1 -Phase Selftest -PublishDir publish` 校验 publish 零改动）。
- **`Accessibility.dll` 绝不能删**：它不是 WinForms，是 WPF `Popup` 的运行时依赖，缺了任何右键菜单 / 下拉 / ToolTip
  一开就崩。发布目标里有断言守着。
- `opencv_videoio_ffmpeg` 只服务 `VideoCapture/VideoWriter`，本项目不用，构建 / 发布后删除；
  要加视频功能时得同时去掉那个 target。
- RapidOcrNet 自带的 v5 模型会被拷进输出目录，构建 / 发布后有 target 清理。

## 4. 依赖

| 包 | 用途 |
| --- | --- |
| `H.NotifyIcon.Wpf` 2.4.1 | 托盘图标 |
| `OpenCvSharp4` 4.13 | 模板匹配 |
| `FlaUI.UIA3` 5.0 | UI Automation（控件操作 / 吸附） |
| `RapidOcrNet` 4.2 | PP-OCRv6 推理（ONNX + SkiaSharp） |
| `Svg.Skia` 3.0.4 | 自定义图标的 SVG 栅格化（传递依赖 `Svg.Custom` MS-PL、`Svg.Model` / `ShimSkiaSharp` MIT、`SkiaSharp.HarfBuzz` 3.116.1、`HarfBuzzSharp` 8.3.0.1；与 RapidOcrNet 的 `SkiaSharp` 3.119.1 兼容；许可与出处见 `licenses/SvgSkia-NOTICE.txt`） |
| `NAudio` 2.2.1 | 录屏环回 / 麦克风 |
| `ModelContextProtocol.AspNetCore` 2.3.0 | MCP 服务 |
| `Cronos` 0.13.0 | Cron 解析 |
| `Microsoft.CodeAnalysis.CSharp.Scripting` 5.9.0 | `script.csharp` / `LTools.ScriptHost.exe`（按需引用，支持 `#r` 与显式 DLL） |
| `ZXing.Net` 0.16.11 | 二维码 |
| `HtmlAgilityPack` 1.13.1 | `web.html` |
| `AvalonEdit` 6.3.1.120 | 速记 Markdown 源码编辑器；动作编辑器的长文本框 / 文本编辑器高亮 |
| `Markdig` 1.6.0 | 速记预览（只取 AST，FlowDocument 自己映射） |

随包运行时：`runtime/autohotkey/AutoHotkey64.exe`（`tools/fetch-autohotkey.ps1`）、
`runtime/ffmpeg/ffmpeg.exe`（**不进仓库**，`tools/fetch-ffmpeg.ps1`）；
长截图拼接引擎的编译产物 `runtime/snow/snow_stitch_images_c.dll`（**不进仓库**，`tools/fetch-snow-engine.ps1`，
GPL-3.0-or-later，出处见 `licenses/SnowShot-NOTICE.txt`）。构建 / 发布经 `LTools.csproj` 的 `<Link>` 把它放在输出根目录 `snow_stitch_images_c.dll`（开发态在 `bin/...` 程序目录，发布态在 `app/`）。
许可证与出处见 `licenses/`。

拼接引擎是唯一需要原生编译的依赖：源码就放在 `vendor/snow-engine/`（上游
`v1.7.1_snow-shot` 的 5 个 crate，逐字节原样，只有两处构建元数据不同），
`tools/fetch-snow-engine.ps1` 直接编这一份——**上游删库 / 停更都不影响构建**，
只有拉 crates.io 依赖需要网。要求 `rustup` 与 `gcc` 在 PATH 上（用 gnu target 是因为
不需要 Visual Studio 的 linker）；升级上游用 `-Tag 新版本 -Upstream`。
DLL 不在也能构建 / 运行，长截图自动退回 C# 实现，只是快滚时更容易认不出重叠。
发布包要带上它，`release.yml` 里先跑这个脚本。

## 5. 清单与 DPI

- 所有会创建 WPF 窗口的进程统一 `PerMonitorV2`：
  - `LTools.exe`：`app.manifest` = `requireAdministrator` + Win10/11 兼容 + `PerMonitorV2`。
  - `UiHost.exe`：`UiHost/app.manifest` = `asInvoker`（保 Explorer 拖放）+ Win10/11 兼容 + `PerMonitorV2`；**不得**改成提权。
  - `LTools.ScriptHost.exe`：`ScriptHost/app.manifest` = `asInvoker` + `PerMonitorV2`（脚本可能承载 WPF Application / 窗口）。
  - `LTools.BrowserHost.exe` 无 WPF / 无窗口，不声明 DPI。
- Debug 构建用 `-p:NoWin32Manifest=true` 剥掉清单时：
  - `LTools.exe` 由 `Core/DpiInitializer` 的 `[ModuleInitializer]` 在 Main 前 `SetProcessDpiAwarenessContext(-4)` 补设；
  - `UiHost.exe` 由入口程序集自己的 `UiHost/DpiBootstrap.cs` `[ModuleInitializer]` 在 Main / WPF 前补设（只靠被引用的 `LTools.dll` 会晚于 WPF，实测会退化成 System DPI Aware）；
  - `ScriptHost` 在 `Program.Main` 第一行补设。
- `UiHost` / `LTools` 启动日志记录 `DpiInitializer.ProcessAwareness()`（期望 `2`）；真机 / 冒烟用只读 `GetProcessDpiAwareness` 复核。
- UIA 走 FlaUI 托管包；.NET Core 的 MSBuild 不支持 COM 引用，不要再加 `UIAutomationClient`。

## 6. 源码与仓库

- UTF-8 无 BOM。`.gitattributes` 只有 `Assets/Ocr/** -text`：模型按字节长度判断「就位没有」，
  被 LF/CRLF 转换会「模型在包里、程序说没就位」或识别成乱码。
- 运行时数据（`configs/` `actions/` `state/` `速记/` `logs/` `cache/` `trash/` `ai/` `staging/` 等）已 gitignore。
