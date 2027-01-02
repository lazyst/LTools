# 测试（tests/）

本目录放**仓库内**的端到端冒烟工程。产品自己的纯逻辑断言不在这里，在 `Core/SelfTest/`（`LTools.exe --selftest`）。

组织参照 snow-shot：每个模块旁边挂着 `#[cfg(test)] mod tests`（纯逻辑、随源码走），
跨模块的整链路用例放各 crate 的 `tests/`（真文件 / 真窗口 / 真进程）。对应到本项目：

| snow-shot | LTools | 跑法 |
|---|---|---|
| 模块内 `#[cfg(test)] mod tests` | `Core/SelfTest/Suites/*.cs`（按功能分文件：`CaptureProSuite.Drawing.cs`、`CaptureProSuite.Behavior.cs`…） | `LTools.exe --selftest`，单组 `--filter capturePro` |
| crate 的 `tests/` 集成用例 | `tests/<工程>/`（本目录，反射驱动 `LTools.dll`） | `dotnet run -- <段名>` |
| 人工真机验收 | 本文「人工验收」 | 手动 |

## 1. 自测（CI 门禁）

```powershell
dotnet build -c Release            # 或 Debug：dotnet build -p:NoWin32Manifest=true
LTools.exe --selftest              # 退出码非 0 = 失败，报告在 %TEMP%\ltools-selftest\report.txt
LTools.exe --selftest --filter capturePro --verbose
```

- 纯逻辑：几何、像素、归一化、解析、字节序列、序列化往返。
- **不碰真窗口、真鼠标、真光标、剪贴板、文件系统以外的东西**（临时文件可以有）。
- 新增功能时先在这里补断言：能变成纯函数的部分都搬成纯函数。
- OCR 背景估色 / 3.0 对比度 / 译文扩展拟合 / 矩形识别底图对齐 Snow Shot v1.9.2 的断言在 `CaptureProSuite.OcrV192.cs`（`LTools.exe --selftest --filter capturePro`）。
- 画布排版计划槽（`OcrPlanSlots`：容量 = 当前层行数 / 无淘汰 / `LayoutKey` 精准失效 / 层隔离 / 取消代际）与表格几何（`TableGridMetrics` 幂等、视口回缩、上下限）断言在 `CaptureProSuite.OcrPlanSlots.cs`；`CaptureProSuite.Performance.cs` 的性能口径同步为当前层计划槽（不再有 LRU 64）。

## 2. 冒烟（本目录，不进 CI）

`tests/` 下的工程**不进 CI**（Windows runner 没有交互桌面、没有真实光标，也会拖慢每次 push）。
它们是「构建 0 警 + selftest 全绿」之后的第三道门，日常改完截图 / 贴图 / 录屏要自己跑。

```powershell
cd tests\CaptureOverlaySmoke
dotnet build -v q
dotnet run --no-build                 # 全量（约 10 分钟）
dotnet run --no-build -- behavior     # 只跑一段（改哪块跑哪段）
```

输出写到 `%TEMP%\opencode\capture-overlay-smoke\out\`（截图 / PDF / 配置夹具都在这，不入库）。

### `CaptureOverlaySmoke` 的段

| 段名 | 覆盖 |
|---|---|
| `behavior` | 截图行为：指针 / Esc 退出确认 / 拖边框（快速选择修改 / 贴到指针）/ HiDPI 降采样 / PDF 纸张（真文件）/ 设置页七控件往返 |
| `drawing` | 绘制行为：默认值 / 工具清单窗口 / 自动选中 / 快速选择 / Delete 删字符 / 组首按钮 |
| `colorpresets` | 颜色预设：三族 15 色 / 设置页 / 跟随工具切换 / 取色弹窗（色板·色相条·透明度条·HEX/RGB/HSB） |
| `regiondrag` | 多块选区：拖命中的那一块 / 按住 Space 整体挪 / 中途换口径 / 外接框按并集 |
| `resizemulti` | 默认「移动」：光标随边角变化 / 拖右边框与右下角改大小（尺寸徽标跟着变）/ 拖过头不翻面 / 拖动中 Esc 只取消这一次；「选择元素」：空白拖框选两枚标注（统一外框）/ 整组平移（一步撤销）/ 点空白清空 / 单击只选一条 |
| `smart` | 智能选区：悬停预选 / 滚轮换层 / Tab 切整窗 / 单击确认 / 手框 / 右键退出（命中路径用 `SnapProbe.Pin` 注入，不依赖真实 UIA） |
| `historydisplay` | 采集历史轮播：底图落盘 / 每块屏裁图 / 卡片与大图翻张 / 重新编辑还原选区·外观·标注·撤销栈 |
| `split` / `collage` / `collagepdf` | 切图 / 拼图 / 拼图 PDF |
| `scrolledit` | 长截图小面板的「编辑」（笔）：交出的图 = 整张长图 / 编辑窗底图 = 长图 / 1920×4000 整张都画进视口（画布元素 = 视口、缩放走 `CaptureCanvas.View`） |
| `toolbarui` | 工具条外观：拖动把手在最前 / 覆盖层「移动 + 选择元素」两格与竖线 / 移动模式进出 / 移动参数条 15 项与两条竖线（形状 4 + 单位 2、28 格）/ 加区武装与取消 / 紧凑落文档 / 单位切 px↔dp / 参数图标格 26（形状 / 描边 / 笔触 / 填充是图标）、色板 18 / 三条面板右对齐且末尾不留悬空竖线 / 蒙层上的十字是自绘准星 / 编辑窗两格 / 识别并翻译图标墨迹大小·居中·同排面积防回归 |
| `actionlayout` | 完成动作布局：默认顺序（录屏 → 贴图 / 实时 → 识别 → 识别并翻译 → 长截图 → …）/ 三叠与悬停弹层 / 编辑器改顺序与收起 / 落盘往返 / 编辑窗按可用集过滤 / 恢复默认 / 上一版默认（识别叠在最左）读盘自动迁到当前顺序 |
| `qr` | 二维码：移动参数条上的开关 / 后台识别两枚码 / 标记落点与气泡 / Esc 只关气泡 / 换工具收起 / 复制文本结束这次截图 |
| `history` / `hidetotop` / `pinocr` / `clipboardmeta` | 采集历史 / 贴图收顶部 / 贴图识别（含 B4 贴图文字层 zoom 0.8 真鼠标单击 / 拖动命中；67 行文字层槽位常驻、退出隐藏取消、切回复用 0 新计划、`ReleaseCaches` 归零）/ 剪贴板元数据；查看大图无宿主 `ShowInTaskbar=true`·不置顶，有宿主归宿主·不单独占任务栏·不强制置顶 |
| `pinmanager` | 贴图管理页：左栏分组（来自 pins.json，含已关闭）/ 日期快捷档 / 来源筛选 / 批量贴回与混组置灰 / 删除 / 分页 |
| `pinmenu` | 贴图右键菜单的「点外关闭」：菜单开着时状态推给执行器 / 点菜单里不关 / 点贴图本体上关 / 菜单被别的窗口压住时也能关 |
| `record` / `webcam` / `autohide` / `render` / `globalscreen`(`globalcanvas`) | 录屏：区域框 / 选项 / 画中画 / 自动收起 / 后期渲染（`RecordRenderWindow` 无宿主时任务栏有按钮、不强制置顶）/ 全屏画布；`record` 里的「裁剪 · 倍速」验轨道（抓手 / 游标把手 / 分割 / 选段 / 删除 / 撤销 / 倍速胶囊 / 导出弹层） |
| `recordsettings` | 录屏设置：设置页回显 / 改动落 `settings.json` / 归一 / 全局默认值进计划 |
| `wgc` | WGC 抓屏：建会话耗时 / 合成器推帧速度（60Hz 色块）/ 每帧成本与对照 GDI / 通道顺序与坐标 / 越界回退 / 真 WGC 录制 + ffmpeg 解码 / 1080p60 成品时长验收（开不起来时打印原因并跳过） |
| `keys` / `shortcuts` / `export` / `sound` / `captureEntry` / `releaseAction` | 键名 / 全局快捷键 / 导出 / 快门音 / 采集入口 / 释放动作 |
| `tray` | 托盘菜单：顶层条目与顺序 / 截图项收进二级菜单 / 真鼠标悬停展开与移开收起 / 接管落位 `OpenAtCursor` 物理矩形不越出工作区且贴近物理光标 |
| `nav` | 设置左栏「截图 Pro」分组：结构 / 八个子页可见性 / **「文字识别」是一级页且与截图 Pro 互斥** / **「热键」父项 + 三个子页（预设组 / 键鼠回放 / 截图热键），全局截图热键入口已搬出截图 Pro 常规页** / **「动作」下「暂存区」页、动作管理右上角按钮跳转与搜索索引** / **导航专用色资源与 ≥4.5 对比度 / 箭头 Path 10×5 与 -90°/0° / 聚焦框 / 选中字色 / Expander 同款箭头** / 记住上次子页 / 展开与当前页落盘 / **重开设置后按记录展开、点一下收起、再点一下展开** / 控件归属子页 |
| `recapture` | 重新截图（原位重抓）：选区 / 标注 / 撤销栈保留 / 只换底图 / 覆盖层不进画面 |
| `result` | 识别结果窗：页签与各页内容 / 最小化·最大化（铺满工作区）/ 原文栏（1:1 左右 · 上下 · 缩放 + 弹出）/ 排版 / 翻译 / 文档导出 / B4 真鼠标划选（zoom 0.8·1.25 单击与拖动、合并行左右列、Shift 扩展、双击整行、拖出画布释放安全、译文选区） |
| `resultidle` | 结果窗空闲稳定性（固定 730×999 图 + 67/128 行 + 10×4 表格 + 自动原文预览）：当前层计划槽常驻（67/67）、单任务 / 无自激、文字页空闲 1s 无新计划 / 无重绘；128 行首帧后切表格一 UI 周期取消计划与回填、落稳后空闲 1s 无新计划 / 回调 / 重绘且进程 CPU 增量 < 50ms；表格列宽 88..360、宽视口无横滚、缩窄回落 / 放大回涨、连续改宽只合并同步 1 次、稳定 500ms 无重复 Measure/Render/FormattedText；预览自动开栏 ≤2 次 Apply/SetPaneSide、手动缩放保持、3 次 `ReplanPreview` 只排队 / 执行 1 次；关窗槽位 / 回填归零（临时配置在 `%TEMP%\opencode\result-idle-config\`，跑完删除） |
| `ocrbaseline` | OCR 回填固定样本基线：真 WPF 渲染 10 个样本 → 真识别（`v6small`）→ 量 coverage / meanIoU / backgroundResidual / mergeError / overflowLongLines；证据写 `%TEMP%\opencode\ocr-backfill-p4\`，口径见 `tests/ocr-backfill-samples/README.md` |
| `perf` | P7 性能探针：4K（3840×2160）24 行长行首次回填后台完成与 UI 心跳最大阻塞（≤50ms）、真 WPF 缩放 / 平移帧工作 p95（≤16.7ms）与合成帧间隔、本地假流式端点翻译首请求开销（≤100ms）/ 首 delta 到画布（≤50ms）、切 50 / 100 张图缓存计数封顶；证据写 `%TEMP%\opencode\ocr-backfill-p7\perf.json` 与 `perf.md` |
| `matrix` | P7 DPI / zoom 回归矩阵：进程内 DPI 100/125/150/200 × zoom 0.5/1/1.25/2 真窗口核对断行 100% 一致、字号比例误差 ≤0.1%、缩放重新栅格非位图拉伸、暗色主题、长文 / 4K 导出；证据写 `%TEMP%\opencode\ocr-backfill-p7\matrix.json`、`matrix.md` 与 `matrix/*.png` |
| `picker` | 取色 / 坐标卡：选择工具下跟着光标 / 11×11 放大预览 / X·Y 坐标 / 色带与字色 / 显示时机 / Shift+P 相对坐标 |
| 不带参数 | 上面全部 + 覆盖层主链路（选区 / 标注 / 样式 / 多选 / 取色·坐标卡 / 贴图 / 识别 / 转换 / 翻译 / PDF…） |

### `MenuConeSmoke`（右键菜单「预测锥」）

```powershell
dotnet build -p:NoWin32Manifest=true      # 先构建产品：这个工程直接引用 bin\Debug 里的 LTools.dll
cd tests\MenuConeSmoke
dotnet build -v q
dotnet run --no-build                     # 31 条，约 9 秒
```

真 `ContextMenu` + `SetCursorPos` 斜着穿过相邻菜单项走向子菜单，断言「看得见的行为」：
悬停父项停留 260ms 才展开 / 斜穿 360ms 不换项、不冒出第二个子菜单 / 指针进子菜单后停留 600ms 仍打开 /
明确移到邻项才换 / 锥内停 660ms 也不让位、点击邻项则优先展开 / 被划过的邻项底板不是 `HoverBg`（`#00FFFFFF`）/
横向离开菜单后子菜单收起。
**回程**（2026-11-26 修）：从子菜单慢速回一级菜单，整份菜单与父项子菜单都还在；
从子菜单斜着往邻项走、在锥内停 380ms（超过 `HoverCloseMs` 260ms），子菜单不许被收、邻项不许冒出来，
明确走到邻项才换——修之前这条是红的（`A.sub=False B.sub=True`）。
它会真的动鼠标，结束时把光标放回原处。

### `QuickNoteSmoke`（速记 Markdown 编辑器）

```powershell
dotnet build -p:NoWin32Manifest=true      # 先构建产品（直接引用 bin\Debug 里的 LTools.dll）
cd tests\QuickNoteSmoke
dotnet build -v q
dotnet run --no-build                     # 244 条，约 20 秒
```

用临时数据根构造真 `QuickNoteWindow`（反射驱动 internal 的 `NoteRepository`），断言「看得见的行为」：
正文已是 AvalonEdit、正文 `BodyBox` 与 `SyntaxEditor` 都关闭 `CutCopyWholeLine`（取词模拟 `Ctrl+C` 时
无选区不会复制整行）/ `WordWrap` 仍开 / 右键菜单六项都挂上命令 / Markdown 高亮按主题加载（围栏块**跨行**
且不漏到下一段、粗体带 `FontWeight`）/ 选区用主题 `EditorSelectionColor` / 占位文字随正文显隐 / 改正文标脏 /
**窗口默认不置顶、标题栏有图钉、点一下翻转并通知外面（`TopmostChanged`，`configs/ui.json` 由它落盘）** /
焦点在列表时 `Ctrl+Del` 才删速记 / `Ctrl+P` 的预览把源码藏起来且文档带源码行号、切回来文档被清空 /
**预览里的双击由 RichTextBox 自己选词（应用没有双击处理器；不点真鼠标，免得依赖窗口抢前台）** /
**预览里选中文字还看得见（`SelectionOpacity < 1`，并逐像素数选区里的深色像素——选区色画在文字上面，
设 1 会把字整块盖住）** /
`JumpToLine` 定位到行首 / `Ctrl+S` 落盘正文一字不差；书写辅助直接调私有方法验文档：列表续写（含有序 +1、
待办变未勾、空项退出）、引用续写、`Wrap` 包住选区、`Tab` / `Shift+Tab`、行首记号开关、插入链接 / 表格、
工具栏 11 个按钮都不抢焦点；**通用编辑辅助**走真 AvalonEdit 输入 / 按键：配对开关默认开（标题行，不抢焦点）、
`Options.IndentationSize=2`、自动配对 / 选区包裹 / 英文撇号不配对 / 右括号跳过、关闭开关后插入与成对 Backspace 恢复普通行为、
Enter 空括号拆三行与自动缩进、Markdown 续列表沿用 LF / CRLF、多行 Tab 保持选区、一次撤销还原、中文输入不重复、
IME 组字按键放行；**预览里 Ctrl+F**：查找条露出、跨 `Run` 也命中（「1/2」）、命中处真被选中、
自己画的高亮框数量 / 深浅对得上（当前 0.6、其余 0.3，并取样那框底下的像素证明真的画在画面上）、
`StepFind` 走到第二处后实心框跟过去、关闭后查找条与高亮一起收起；预览里切另一条速记仍停在预览；列表行摘要（`NoteRepository.Snippet`
的断言在 `--selftest` 的 `note` 组，冒烟只验真的画出来了；附件冗余清理（孤儿 `.files` 夹 / 正文没引用的图 → `trash/`）、
「写速记带图」（复制进 `.files` 并改写正文，缺图报错）、「追加模式」（时间标题 / 指定目标 / 没有标题的旧笔记不改名）、
「读速记带摘要」（`.snippet`）也都在 `note` 组）；图片附件走真剪贴板，三种形态都验：DIB（`Clipboard.SetImage`）、
**只有 `PNG` 注册格式**（浏览器「复制图片」）、图片文件的 `FileDrop`（资源管理器里复制）→ 落盘到 `笔记名.files/` →
预览里变 `Image` → 预览里再粘一张会立刻重渲染 → 右键「粘贴」没图时照常贴文本 → 改名后目录与路径一起搬 → 删笔记连目录删掉。
外部直接写文件（真 `FileSystemWatcher` + 300ms 静默期）：本地干净时静默重载并保住光标 / 视口、自己保存不回灌、
连发三次只重载一次、本地有改动时「重新载入 / 保留我的」、外部删除 / 改名时列表与编辑区跟上。
最后渲染 `editor.png`、`editor-2x.png`、
`preview-2x.png`、`preview-find-2x.png`、`preview-image-2x.png`、`list-2x.png`、`empty.png`、
`live-before-2x.png`、`live-after-2x.png`、`live-conflict-2x.png` 到
`%TEMP%\opencode\quicknote-smoke\out\`，并逐像素确认代码色 / 链接色真的画在画面上。
**中文输入法的组字手感自动化替不了，仍要真机点一遍。**

### `LtNotesSmoke`（`lt.Notes` 门面真跑）

```powershell
dotnet build -p:NoWin32Manifest=true      # 先构建产品
cd tests\LtNotesSmoke
dotnet build -v q
dotnet run --no-build                     # 29 条
```

走真实 `ActionEngine` + `script.csharp`（与动作步骤同一条管线），一轮「写入 → 按标题读 → 读最近一篇 → 列出 →
移动分类 → 删除」，每步的返回值与磁盘上的 `速记/<分类>/<日期> <标题>.md` 对照；再用 `lt.Actions.RunStep`
取单元真实输出，逐字段核对 `LtNoteSummary` / `LtNoteContent` 的记录字段。数据根是冒烟自己的 `bin`，
结束删掉 `速记/`，不碰用户数据根。

### `PanelCopySmoke`（复制引用 / 复制为副本 / 粘贴 / 复制引用到 / 复制副本到）

```powershell
dotnet build -p:NoWin32Manifest=true      # 先构建产品（同样直接引用 bin\Debug 里的 LTools.dll）
cd tests\PanelCopySmoke
dotnet build -v q
dotnet run --no-build                     # 38 条，约 2 秒
```

用临时数据根（`%TEMP%\ltools-panel-copy-*` 下的 `configs/` + `actions/`，跑完删掉）驱动真实的
`ConfigStore` / `PanelLibrary` / `PanelActionOps` / `ActionClipboard`，断言：原子复制引用 → 粘贴另一个分组
「是同一个动作、不新建」/ 空剪贴板不粘也不挂粘贴项 / 原子复制为副本 → 粘贴到指定位置「新 Id + 名字加『副本』+
自己的 `files/`」/ 直接复制引用到与复制副本到（含跨上下文场景、同组不重复加）/
「复制」级联菜单（复制引用 / 复制为副本 / 复制引用到 / 复制副本到 / 复制名称 / 复制 Id）与目标分组树 /
粘贴是顶级项 / 内置功能只有复制引用与复制引用到 / 源动作被删后剪贴板清空且直接复制失败不新建。

### `HotkeyScopeSmoke`（快捷键：组生效范围 + 生效范围编辑器）

```powershell
dotnet build -p:NoWin32Manifest=true      # 先构建产品（同样直接引用 bin\Debug 里的 LTools.dll）
cd tests\HotkeyScopeSmoke
dotnet build -v q
dotnet run --no-build                     # 67 条，约 2 秒
```

把一份带「组生效范围」的快捷键配置灌进 `HotkeyRegistry`，再真建出设置页的 `HotkeysView`：断言组行仍只有
4 个操作图标（组生效范围挪到右边紧挨「添加快捷键…」的按钮）、设了范围的组在名称下多显示一行摘要
（实例化 `DataTemplate` 后看它 `Visibility`）、「跟随全局默认」的组那行收起；再构造 `HotkeyGroupDialog` /
`HotkeyEditDialog`，断言两边都是四档、第一档分别是「跟随全局默认」与「跟随组」、名单能回填、切到
「所有窗口 / 跟随全局默认」时名单面板收起且不吐名单——两个对话框共用同一个 `AppScopeEditor`。
录入框那几条直接喂键盘事件：按 CapsLock 再按 H 必须录成 `capslock+h`，不按 CapsLock 照常录成 `h`。
最后把设置页渲染成 `%TEMP%\opencode\hotkey-scope-smoke\view.png`（2 倍图，人眼看右侧工具行会不会挤）。

优先级（绑定 > 组 > 全局默认）与组归一是纯函数，在 `--selftest --filter hotkeys`；**CapsLock 按键本身
必须手按**（钩子会忽略 `SendInput` 的注入事件），见下面「人工验收」。

### `ShareSmoke`（局域网共享：真 Kestrel + 真 HttpClient + 真窗口 + 真鼠标拖放）

```powershell
cd tests\ShareSmoke
dotnet run                                # 约 600 条（含窗口 / Kestrel / 浏览器冒烟），约 40 秒
dotnet run -- --explorer                  # 再加一段：真开资源管理器，把文件拖进窗口（提权时收不到，断言的是这一点）
dotnet run -- --uihost                    # 再加一段：拉起 UiHost.exe，真拖一个文件进去，再验关窗不退宿主
```

`--uihost` 是**跨进程**那段：按产品那条路拉起 `UiHost.exe`（`Native/ShellToken` 复制 Explorer
的令牌，普通权限；不是提权运行时退回 `explorer.exe`），断言「窗口出来 / `TokenElevation == 0` /
没把资源管理器叫到前台（窗口条数不变）/ 真资源管理器拖进去后 `share/items.json` 多一条 /
**关掉共享窗之后宿主还活着、还能再打开**（关窗不能把面板 / 截图 / 设置一起带走）」。
它会往真实共享区加一条，跑完把 `items.json` 原样还原。

临时数据根（`%TEMP%`），反射启动 `ShareServer`（随机端口），断言：页面与 `/api/state`、
清单外路径 404、原件下载字节一致并声明 `Accept-Ranges`、分片上传中断后带 `offset` 续传、
`sha256` 不匹配 422、重复 finish 404、不接受（block）403 + 需要确认的代答拒绝 / 允许、令牌关闭 / 打开两种形态（根路径提示页、
无令牌 401、带令牌 200）；手机发来的文字只落 `inbox/`、**不进**发送清单；服务端不限流（205 次 append 穿插
`/api/state`、连续 320 次 `/api/state`、连续 35 次 `upload/init` 全部 200，不出现 429）；页面源码断言覆盖
浏览器超限 `alertdialog` 弹窗（选文件 / 发送预检 / 413 `too_large`、前 5 项 + 其余数量、知道了 / Esc / 遮罩、焦点恢复、无限上限）。用
`FrameworkReference Microsoft.AspNetCore.App`，因为 Kestrel 的共享框架不在默认输出里。
另含两个本机 Edge/Chrome headless + CDP 浏览器冒烟：`mobile-web-smoke.mjs`（390×844 / 320×640 触摸昵称弹层，含 touchend 后补发命中遮罩的幽灵 click、touchcancel、遮罩按下抬起同源关闭、无 touch 仅 click 与键盘操作）与
`web-retry-smoke.mjs`（刷新后 IndexedDB FileSystemFileHandle 句柄自动续传、权限拒绝 / 无句柄回退文件选择器、
不匹配保留原项、同名同大小校验续传、句柄保存与清理）；Node 或浏览器缺失时跳过。
传输相关断言覆盖：发送方取消 / 断连 / 超时保留 `Interrupted` 行与最后进度、重新 init 恢复 Active、主机「清理已传分片」
失败重试、网页清除未完成同步移除主机行，以及重启孤儿 `.partial` 磁盘残留分片扫描展示 / 点击清除 / 失败重试 / 空目录清理。

后半段在**一条 STA 线程**上开真 `ShareWindow`（top-level 语句是 MTA，产品窗口要 STA +
`Application` + `Themes/Modern.xaml`），断言输入框（只占左栏）/ 两个图标按钮（字形是 MDL2）/
回车发送 / 右键菜单 / 拖放 / 剪贴板按钮 / 单实例 / 右栏平铺的设置项、光标统一 Arrow（页签头 / 内容 / 按钮均为箭头、
TextBox IBeam）、单文件上限自由输入（4mb / 1KB / 2TB、轮询不覆盖未应用编辑、非法值保留错误与输入）、
地址「打开」按钮（可注入 launcher、含令牌 `/s/<token>`、仅 http/https、点地址行不打开）、二维码放大弹层（焦点 / 换址 / 打开 / 复制 / Esc 遮罩关闭）、
行「打开文件位置」按钮（注入 `RevealLauncher`：发送 / 接收四类行传 `/select,"<路径>"`、缺失 Toast、失效行、批量勾选不改状态）、
1040×700 紧凑右栏（3 地址 + 1 任务）`ScrollableHeight == 0`，以及：
- **真鼠标拖放**：先拿一个普通 `Window` 当对照组（证明自动化可用），再拖共享窗口。
  断言用 `AddHandler(..., handledEventsToo: true)`——产品自己的处理器会 `e.Handled = true`，
  普通 `+=` 永远数到 0（踩过）。`DragEventArgs` 只有 internal 构造函数，反射建。
- **拖放通道**：`AllowDrop`（共享窗口只活在 asInvoker 宿主里，OLE 直通）+ 文件 / 文字 / 图片三种
  载重，同一文件再拖一次不重复。以前那条「手工造 `HDROP` 发 `WM_DROPFILES`」的断言随
  `Views/FileDropBridge` 一起删掉了（那条路实测永远收不到）。
- 窗口渲染到 `%TEMP%\opencode\share-ux-p4\`（`window-main-compact.png`、`window-urls-expanded.png` 等）。

`--explorer` 段：开资源管理器（临时目录）、用产品的 `ControlTargets.Snapshot` 找文件行、
真鼠标拖进共享窗口。**两条结论都靠它验过**：非提权（用 `explorer.exe <exe> --log --explorer`
从资源管理器启动这个冒烟）能拖进来；冒烟自己提权跑时 Explorer 的拖放被 UIPI 拦住，
这是 UIPI 的系统限制（也正因为如此，产品窗口都住在普通权限宿主里），见 `docs/share.md`。
`--log` 把输出写进 `%TEMP%\opencode\share-smoke\report.txt`（从资源管理器启动时没有控制台可看）。

### `RunConcurrencySmoke`（运行内核：并发 / 上限 / 队列 / 逐项停 / 全停 / 并行分支 / 值守 / 运行历史）

```powershell
cd tests\RunConcurrencySmoke
dotnet run                                # 103 条，约 20 秒
```

真起 `RunCoordinator` + 每条运行一条专用线程，跑假动作（`flow.delay`），**不注入键鼠、不弹窗口**：
独占档拒绝第二个、并发档两个不同动作重叠、同一动作两份（`#2` 标签）、队列先进先出 + 同名不重复入队、
按 `runId` 停一个（另一个照跑）、全停并清空队列、试运行忙碌直接拒、默认为「并发运行」+ 上限 32、
托盘提示随后台运行数变化、运行历史按 `runId` 分开记（同名副本可区分）。
脚本 ↔ 组合互调段：脚本 `lt.Actions.Call` 调组合并取回输出；组合 `run.start / run.wait` 调脚本并取回
输出变量；`lt.Actions.CallSub` 按唯一标题调动作内子动作；两者互相调用时按调用链拒绝（不无限递归）。
`sub.run` 也支持唯一标题寻址。
并行分支段：两支各睡 1s 真的同时跑、`out` 合并回父变量、一支失败停掉其余、超时写 `state=timeout`、
非并发档整组拒绝、分支里的控制信号被拦。
值守段：常驻结束后按退避自动重启、重启来源是 `supervisor`、托盘提示「值守中」、用户停止后不再拉起。
钩子 / 前台 / 指示器的点击行为只能真机验（见 `docs/runtime.md`）。

### `ApiSmoke`（本地接口：真 Kestrel + 真 HttpClient）

```powershell
dotnet build -p:NoWin32Manifest=true      # 先有 bin\Debug 里的 LTools.dll
cd tests\ApiSmoke
dotnet build -v q
dotnet run --no-build                     # 27 条，约 2 秒
```

在进程内 `ApiHost.Start` 起真 Kestrel（环回 + 空闲端口），只用 HTTP 客户端打：探活不要令牌、没 / 错令牌 401、
Host 不是环回 403、POST 非 JSON 415、坏 JSON / 缺 action 400、动作 / 运行不存在 404、SSE 先发 `: connected`、
连续 140 次请求不触发限流；再以 `AllowExec=false` 重启验「只读档 POST 一律 403、GET 照常」。
不写仓库数据：`api/` 落在冒烟自己的 `bin` 下。

### `UiGallery`（UiKit 视觉画廊：真实组件离屏出图）

```powershell
cd tests\UiGallery
dotnet run                                # 12 条断言 + PNG，约 1 秒
```

用真实的 `LTools.UiKit` + `Modern.xaml` 渲染整张画廊，输出 `%TEMP%\opencode\ui-gallery\ui-kit.png`。
改组件模板 / 主题 token 后肉眼看一眼；同时回归 `Segmented` 每段等宽并铺满整条、
不带 `Style` 的 `Button` 必须走主题（透明底，不是 WPF 默认灰）、
用户窗口隐式 `TabControl` / `TabItem` / `RadioButton` / `ProgressBar` 套上主题模板（页签无 Tag 也能用）、
`Switch` 轨道 / 滑块模板、`Callout` 色条 / 图标与 `WarningBrush` 语气色、`Icon` 字体带 MDL2 回退。

### `UserUiSmoke`（用户 XAML 真窗口 / 事件 / 样式 / 模板 / 样张）

```powershell
cd tests\UserUiSmoke
dotnet run                                # 绑定事件 + Debounce + 样式 + Switch/Callout/附加属性 + 10 套模板 + 样张
```

离屏真窗口验证 `ui.xaml` 绑定 / 事件 / 补丁 / Debounce、用户窗口隐式 `TabControl` /
`RadioButton` / `ProgressBar` 的主题模板与写回、`ui:Switch` 真勾选写回与禁用态、`ui:Callout`
Tone / 标题与 Content 内按钮事件、`lt:Att.Placeholder` 占位显示与输入收起、`lt:Att.DragMove`
挂接与不误触按钮、10 套官方模板逐份加载、按钮事件可点、
渲染 PNG 到 `%TEMP%\opencode\ui-templates\<id>.png`，以及「DataTemplate / Popup 内事件不挂接」
的现状记录；样张「图片打印助手」的裁剪、拖入、Ctrl+V 与关闭 DSL 仍全部回归。

### `ScriptSmoke`（C# 脚本：普通权限宿主 / MTA·STA·WPF / 程序集 / dotnet 文件应用）

```powershell
cd tests\ScriptSmoke
dotnet run                                # 8 条（管理员）/ 4 条（非管理员），约 20–40 秒
dotnet run --no-build window              # 脚本动作窗口：打开 / 检查 / 运行出结果 / 保存
```

`window` 段在 STA 线程里真开 `ScriptActionWindow`，再走高亮链路
`PanelActionOps.AddNewScript`（面板右键「新建脚本动作」的同一个入口）→ 写源码 → 检查 0 诊断 →
运行 `lt.Actions.RunStep` 拿到返回值 → 保存 → 断言动作进动作库、磁贴进分组。配置根用
`%TEMP%` 下的临时目录，不碰用户数据。

先构建产品（`dotnet build -p:NoWin32Manifest=true`），冒烟会把 `LTools.ScriptHost.exe` 拷到自己的输出目录。
需要管理员：普通权限用例要真的用 Explorer 令牌启动宿主；非管理员只跑 `script.dotnet` 的 inherit 分支。

### `IndicatorSmoke`（运行指示器：没有运行时收起 / 恢复不留空条 / 运行与回放的鼠标穿透 / 顶部运行提示总开关）

```powershell
cd tests\IndicatorSmoke
dotnet run                                # 65 条，约 5 秒
```

真开 `RecordingIndicatorWindow`：没有运行时 `HideAutomationForCapture()` 返回 false、`RestoreAutomation`
是空操作（截图 Pro 的识别以前在这里恢复了一次，屏幕顶部就留一条**空指示条**）；有运行时（往注册表放
一个假运行）显示在屏幕顶部、截图作用域收起 / 恢复成对、运行移除后自己收起、计时器不会把空窗口画回来。
自动化态断言窗口真的带 `WS_EX_TRANSPARENT | WS_EX_LAYERED`（点击穿透），指针移到 ✕ 上临时摘掉穿透让按钮可点，
标记宏回放期间即使指针压在按钮上也强制穿透，移出后恢复默认穿透。
**悬停 ✕ 回归**：真光标停在停止按钮上 1.5 秒（跨多次 500ms 自动刷新与重复 `ShowAutomation`），断言按钮实例不重建、
窗口与按钮位置不移动、保持可见且不再带 `WS_EX_TRANSPARENT`，再用真鼠标左键点击断言对应运行收到停止。
「显示顶部运行提示」开关在临时数据根写盘，经 `ConfigStore.ReloadRuntime("settings.json")` 热更新验证：
关闭后自动化 / 录制 / 倒计时都隐藏并停掉定时器，打开后按当前状态恢复；关闭态新调用不显示也不开空窗。

### `TextWindowSmoke`（文本编辑器：默认不置顶 / 图钉 / 最小化不留小标题栏 / 第一次显示就在最前 / 真鼠标点底栏 / 编辑辅助）

```powershell
cd tests\TextWindowSmoke
dotnet run                                # 227 条，约 35 秒
```

真开一扇 `TextViewWindow`（窗口行为本身不注入键鼠）：默认不置顶、任务栏里有按钮；点标题栏图钉能翻转
置顶并发出事件（图钉图标跟着变）；真最小化后用 `GetWindowRect` 判断屏幕上**没有**留下
「小 + 靠左」的矩形（旧实现无任务栏按钮时是 `0,986 199×34` 那种小标题栏），还原后窗口还在。
配置路径指到临时目录（`%TEMP%\opencode\textwindow-smoke\config`），窗口偏好写盘不碰用户数据根。
正字段（`Program.Markdown.cs`）验默认字号 16、Ctrl+滚轮（`ZoomBy`）放大到 18 并写进临时 `ui.json`、
预览共用同一字号且窗口其它 UI 不缩放、已打开的兄弟窗口同步、重开 / `TextViewWindow.ForEditor` 沿用 18、
Ctrl+0 回 16 并写回默认值。
拿不到 DIP/物理像素的换算时别看 `SystemParameters.WorkArea`（它是 DIP，125% 缩放会差一截），
按物理窗口矩形直接判。

真鼠标段（`Program.Input.cs` / `Program.FooterPopup.cs`）：点正文后点「确定」、正文按住拖到底栏
再松手、窗口未激活时第一次点击、**在正文里打字后**再点底栏、格式下拉真开真选、右键菜单开合、
「重置」确认框关掉之后——每一段都断言 `Mouse.Captured` 已释放、鼠标移到按钮上 `IsMouseOver` 为真、
按钮真的收到点击。文本编辑器发布版踩过「打字后光标卡 I 型、底栏第一下点不到」：AvalonEdit
`HideCursorWhileTyping` 调 `System.Windows.Forms`（自包含发布没带），异常打断 `MouseUp`，捕获不释放；
这几条守着 `SyntaxEditor` 里那个选项别再被打开。
下拉框段验「悬停可见的最后一项不自动下滚」：真鼠标悬停只露半截的那一项，`ScrollViewer.VerticalOffset`
必须不变（`ComboBoxAssist` 拦 `ComboBoxItem.RequestBringIntoView`）——去掉那个拦截，这条会实测
从 0 跳到 1（红过的）。

最后一段验**第一次显示就在最前**（用户报过：启动 LTools 后第一次运行动作，弹出的文本编辑器
被前面的程序盖住，第二次 / 先打开过设置就正常——前台锁把第一次 `Show` 压回了后面）：
挡板必须是**子进程**的窗口（`host` 参数，拉起后自己抢到前台），同进程自己已经是前台进程、
复现不出来。再从 `TextWindowService` 开窗口，断言四件：显示模式用 `WindowFromPoint` 命中
窗口中心点（没被挡板盖住）且**没有抢焦点**；读取模式抢到前台（用户能立刻打字）；
`ui.input` 的输入框与 `ui.confirm` 的确认框同样第一次就在最前；这些窗口**都不强制置顶**
（`Topmost = false`）且**任务栏有按钮**（`ShowInTaskbar = true`），能从任务栏切走 / 切回。
最后一条验**没有宿主的确认框居中在屏幕上**（面板右键删除时面板已关、owner = null，
`CenterOwner` 原本会把它摆到左上角）——它同时守着 `WindowSizing.CenterWhenNoOwner`
与 `Loaded` 里的兜底 `CenterIfOwnerMissing`；再拿一个**故意漏写 `CenterWhenNoOwner`**
的普通窗口（`WindowStartupLocation = CenterOwner`、没有 Owner、`ShowInTaskbar = false`）
直接 `Show()`，断言它也被兜底居中并补上任务栏按钮——保证以后新窗口忘了写也不会踩同一个坑。
另外验动作编辑器参数用的**模态**编辑路径：`TextViewWindow.ForEditor` 确定回填文本、取消返回 null。

编辑辅助段（`Program.Assist.cs`）用真 AvalonEdit `TextArea.PerformTextInput` / 窗口按键处理函数验：
所有可编辑格式显示并生效配对（括号 / 引号 / 选区包裹 / 跳过右半边 / 撇号与反斜杠不配对）、
`AutoPairCheck` 关闭时插入 / 跳过 / 成对 Backspace 恢复普通行为、Enter 空括号拆三行 / 自动缩进 / 闭括号反缩进 /
Markdown 续列表（LF 与 CRLF 不混行）、Tab 按 `Options.IndentationSize` 缩进与多行整块缩进、复制行 / 移行 / 表格沿用 CRLF、
空括号 / 多行缩进 / 配对 / 成对退格 / 复制行 / 移行一次撤销还原、中文输入与 IME 组字按键不重复、
只读窗口隐藏开关且不触发配对。

预览双击段（`Program.Preview.cs`）真开读写与只读两扇 Markdown `TextViewWindow`，用真鼠标双击预览文字：
断言仍停在预览（`PreviewCheck` 勾选、源码隐藏）、`MarkdownView.Selection.Text` 非空、文档文本未变且 `Changed=false`、
`ResetBtn` 不可用；焦点移到按钮后选区仍在且 `IsReadOnly` / `IsInactiveSelectionHighlightEnabled` 保持为真；
再抛 `MouseDoubleClick` 路由事件也不切回源码；取消勾选 `PreviewCheck` 后源码可输入，重新勾选回只读预览；
并断言 `MarkdownView_MouseDoubleClick` / `TryJumpFromPreviewPoint` 已从窗口类型移除。截图：
`markdown-preview-doubleclick.png`（选中）与 `markdown-preview-doubleclick-inactive.png`（失焦仍高亮）。

Ctrl+P 预览段（`Program.Preview.cs` `PreviewCtrlPSection`）用真键盘注入 `Ctrl+P`：读写 Markdown 在源码焦点 /
预览焦点 / 底栏「预览」复选框焦点 / 查找框焦点下都能开 / 关预览，源码焦点连按可开再关且回源码可编辑；
只读 Markdown 默认预览，`Ctrl+P` 切到只读源码再切回预览；代码格式与纯文本格式不处理 `Ctrl+P`、不改勾选；
同段先按真 `Ctrl+F` 确认查找条仍打开并聚焦（既有快捷键无回归），并断言 `Key.ImeProcessed` 不触发预览切换、
`PreviewCheck.ToolTip` 注明 `Ctrl+P`。

### `DpiSmoke`（DPI / 显示变化：清单、进程感知、隐藏面板重算、Toast 物理钉位与托盘菜单接管）

```powershell
cd tests\DpiSmoke
dotnet run                                # 49 条，约 8 秒
```

断言 Release 的 `UiHost.exe` / `LTools.ScriptHost.exe` 清单为 `asInvoker` + `PerMonitorV2`、测试进程 DPI 感知为
PerMonitor；在临时数据根真开 `SuperPanelWindow`，按实时主屏（含 96/120/144/192 任意缩放）断言首次显示物理尺寸 =
偏好 DIP × 目标屏缩放、整块在工作区内；隐藏后模拟 `VisualTreeHelper.SetRootDpi` 1.5 / 1.25 / 1.0 / 2.0 再显示，
断言物理尺寸不漂移、不随 DPI 历史放大，且再次显示后 WPF 根 DPI 与逻辑尺寸同步回当前显示器口径；
**面板 DPI 回归**：发系统 `WM_DPICHANGED` 把建议矩形夹小（模拟放大到 200% 时系统 max-track 压高度），断言按偏好 DIP
恢复尺寸而不是停留在夹小值；再发异 DPI 消息（模拟 200% / 当前缩放不同）断言收敛回实时显示器缩放与物理尺寸；
模拟用户拖边框（`WM_SIZING` → 改物理尺寸 → `WM_EXITSIZEMOVE`）断言偏好尺寸按实时缩放折回 DIP 落盘、之后 DPI 夹取按新偏好恢复。
再触发 `ToastService` 提示，断言卡片物理右边距 / 下边距 ≈ `12 × 主屏缩放`；
**Toast DPI 失配回归**：`VisualTreeHelper.SetRootDpi` 把窗口模拟成 1.5 / 2.0（主屏 1.25），反射 `RequestReflow` 后
`GetWindowRect` 仍完整在主屏工作区内、右下边距 ≈ `12 × 实时主屏缩放`（旧实现写 DIP `Left/Top` 会出屏）；
再把窗口 `SetWindowPos` 移到屏外后 `RequestReflow` 断言被拉回；**多条 Toast 堆叠**断言两条互不重叠、都在工作区内、
间距 ≈ `8 × 缩放`；**托盘菜单接管回归**：真 `TaskbarIcon` 挂 `PreviewTrayContextMenuOpen` 调 `TrayMenu.OpenAtCursor`，
故意调用库的 `ShowContextMenu(new System.Drawing.Point(-99999, -99999))`，断言菜单仍被接管打开、popup HWND 物理矩形
在光标所在显示器工作区内且贴近物理光标、能正常关闭（真实托盘图标的右键悬停交互由 `CaptureOverlaySmoke tray` 覆盖）。
纯逻辑（96/120/144/192 换算、负坐标副屏、面板居中、Toast 六方向堆叠与物理边距/间距、物理 Toast 堆叠六方向、
`PlaceContextMenuPhysical` 右下翻转/负坐标副屏/菜单大于工作区/任务栏换边、窗口夹取、DPI 历史不累积、
面板偏好 DIP 经 100→150→200→125→100 现算物理尺寸且超高只临时压进工作区/缩回恢复）在
`LTools.exe --selftest --filter screen`。

### `DialogChromeSmoke`（弹窗统一呈现 + 录入框底部删除按钮）

```powershell
cd tests\DialogChromeSmoke
dotnet run                                # 2 段，约 15 秒
```

`chrome` 段先拉子进程挡板抢住前台（模拟用户正在用别的程序），再从公开入口真开 `HotkeyEditDialog`（传隐藏的
「让开」面板当 Owner）、`TriggerRuleEditDialog`（无 Owner）、`ConfirmDialog`（隐藏 Owner）、`InputDialog`（无 Owner）：
断言都可见、成为系统前台、中心点 `WindowFromPoint` 命中自己、无宿主时 `Owner = null` / `ShowInTaskbar = true` /
不置顶 / 屏幕居中；再拿一扇可见且置顶的宿主窗口打开录入框，断言归宿主、跟随置顶、不单独占任务栏按钮、相对宿主居中。
同一段还从公开入口 `OpenEmpty` 在挡板占前台时打开普通非模态窗（`ImageEditSession` 图片编辑 / `SplitSession` 切图 /
`CollageSession` 拼图）：断言都可见、成为系统前台、中心点命中自己、`ShowInTaskbar = true`、不置顶、屏幕居中，
以及图片编辑窗最小化后再次 `OpenEmpty` 会还原并回到前台。
`delete` 段在临时配置里造 act1 的 2 条绑定 + 2 条规则和 act2 的 1 条：分别从录入框与 `HotkeysView` / `TriggersView`
编辑入口驱动「删除热键绑定 / 删除自动触发规则」按钮，断言按钮存在、`BtnGhostDanger` 红字危险样式、有配置才显示、
无配置隐藏、确认框写明全部 N 条且是危险按钮、取消不动磁盘 / 运行期 / 对话框、确认后删光 act1 的全部绑定 / 规则
（act2 保留）、`Closed` 时按钮立即收起、磁盘与运行期表同步、视图 Reload 后不再列出 act1 行。

### `LinkSmoke`（进程间链路：真命名管道上的握手 / 请求 / 事件 / 超时）

```powershell
cd tests\LinkSmoke
dotnet run                                # 114 条，约 7 秒
```

真起一条 `LToolsLink-test-*` 管道，`LinkServer` + `LinkClient` 走完整流程：令牌不对被拒绝、
握手、请求 / 答复（中文 / 引号 / 反斜杠原样）、双向事件、**服务端向客户端发请求（反向角色，
生产里正是宿主做服务端）**、服务端抛异常变成失败答复、请求超时（150ms 的请求 156ms 返回，之后连接照常）、
**1 MB 负载**（帧切分与缓冲增长）、服务端停止后客户端看到关闭并收到断开事件、服务端重启后能重连。

后半段（`== 面板命令 ==`）在**临时数据根**上跑 `ConfigStore.Initialize`，再按生产方向
（`LinkServer` 发请求、`LinkClient` 用 `PanelHost.HandleAsync` 应答）驱动面板写属主：
`panel.snapshot` 带回动作与分组、`action.add`
新 Id + 落盘、`action.duplicate` 新 Id + 名字带「副本」、`action.delete` 连动作目录与面板引用一起清、
面板结构改成「宿主直接落盘 + 执行器靠 `config.changed` 重读」、未知命令回失败答复。最后一段（`== 磁贴转交 ==`）验 `PanelHostBridge`：把 `ActionExecutor.RunRef`
接管成 `run.action` 请求、「设置 / 暂存区 / 面板场景」直接开宿主里的窗口、
把 `PanelActionOps.AddNew` 与悬浮 / 试放键鼠回放 / 录制键鼠回放 / 在暂存区编辑接管成 `panel.op` 请求、
把暂存区五个写操作（打开草稿 / 试运行 / 采纳 / 删除 / 清空）与「AI 接入设置」也接管成
`panel.op`，面板结构改动则验「不再经链路、就地落盘」，
断言引用 / 坐标 / 来源 / 目标 / 操作名 / 分组 / 动作 Id / 草稿 Id 与采纳方式都原样送到对端
（宿主里绝不本地执行），并验悬浮状态能从快照灌进
`PanelHostBridge`（面板菜单的「悬浮 / 取消悬浮」靠它）；**反方向**再验六条：执行器向宿主发
`ui.choice` / `ui.textWindow` / `ui.selectFile` / `ui.pickPoint` / `data.write` / `note.write`
并收到对应的回复（交互类动作单元弹在宿主里、配置与速记由宿主落盘）。

链路层是 `internal`，这里用 `InternalsVisibleTo("LinkSmoke")` 直接驱动（异步委托用反射太难看）；
其它冒烟仍按惯例走反射。

### `AiSmoke` / `AiGolden`（AI 写作闭环：直接调工具 / 真实 MCP 客户端）

```powershell
cd tests\AiSmoke
dotnet run                                # 185 条；写作闭环 + 配置读写 + 采纳 / 删除冒烟（临时锚点 / 暂存区，建 / 查 / 删草稿）

cd tests\AiGolden
dotnet run -- --label "P4 收口 实测"       # 15 条 golden task；先启动 LTools（服务已启用）
```

- `AiSmoke` 直接调 MCP 工具实现：guide → units → create → patch → check → save → history / diff /
  export / preview → restore → run / run_stop，含 revision 冲突与错误包形状；配置读写（临时锚点走 `config_get / config_patch`，
  校验 / 冲突 / 保留热键，结束恢复现场）；采纳 / 删除（`staging_adopt` 的 new 新建 + 落位 / 复用 / 编辑后另存 / replace 与素材替换 /
  来源已改 / 未保存 / 校验失败 / 子动作 new·replace + callers / pending 守卫 / 非法分组零副作用；`staging_delete` 任意草稿、
  CAS 冲突与被引用拒删，临时锚点与暂存区目录结束恢复）；另守 `tools/list` == 全部工具名（43 个）
  （含 screenshot / windows_list / process_list / staging_list / staging_delete / ui_preview / probe / health）；
  结束时删除草稿。冒烟会在自己的数据根里临时打开真跑开关，结束恢复原文件。
- `AiGolden` 用官方 `ModelContextProtocol` 客户端连本机 HTTP MCP，逐条执行 15 条 golden task
  （含第 14 条「未知单元冷启动」：guide 未命中，靠 `units` 的索引与规格卡发现 `image#qrcodeGen`），
  记录工具调用数 / 首次 check / 失败归因。`--label` 给本轮命名、同名覆盖，`--dump-schema` 只打印
  全部工具的 JSON Schema（排查 `tools/list` 体积）。
  结果同时写 `tests/AiGolden/golden-results.md`（验收数字 + 每轮明细 + 前后对比）与
  `golden-results.json`（多轮按 label 保留，markdown 从它重算）。
  每轮还会建一个 `flow.set + data#add` 的无副作用草稿真跑一次（`staging_run(wait:true)`，需
  「允许 AI 真跑」；断言 `state=ok`、`traceTotal≥2`、`outputs.y=3`），`AllowRealRun=false` 时跳过，
  真跑护栏仍由 `AiSmoke` 覆盖。

### `WindowScreenSmoke`（窗口与屏幕事实：被遮挡截图 / 窗口列表 / 窗口样式 / 位置 / 矩形 / 显示器 / 拼音 / 提示音 / 找色 / 取色）

```powershell
dotnet build -p:NoWin32Manifest=true      # 先构建产品（直接引用 bin\Debug 里的 LTools.dll）
cd tests\WindowScreenSmoke
dotnet run                                # 93 条，约 15 秒
```

开一个真记事本窗口（临时 txt），再用一扇洋红 WPF 盖板把它盖住，走真 `ActionEngine`：`window#find` 的
`x / y / width / height` 与 DWM 可见边界一致（±1px）；`window#list` 按标题 + 进程名能列到它
（`handles` / `titles` / `exes` 与 `count` 一一对应，`list.items` 同数），一条都没匹配到是
`found=false`、`count=0` 且不失败；`window#style` 按句柄置顶 / 取消置顶后用 `GetWindowLong(WS_EX_TOPMOST)`
读回、按句柄设透明度 50 + 鼠标穿透后 `GetLayeredWindowAttributes` 读到 alpha 128、
`WindowFromPoint(窗口中心)` 落到正下方的蓝色窗口（截图里白色客户区被蓝色透出来，取样像素既不是纯白也不是纯蓝），
恢复 100 / 关穿透后鼠标又回到记事本；给不存在的标题是 `notFound`。
`window#resize` 改位置只填 x / y：窗口挪过去而 `1161×740` 不变；`window#center` 后窗口中心 = 工作区中心（±2px，
工作区已排除任务栏）。四张验收截图在 `%TEMP%\opencode\window-units\`（`1-window-list` / `2-transparent-clickthrough` /
`3-operate-move-only` / `4-operate-center`）。
`screen#captureWindow` 截出来的图尺寸 = 可见边界、不是洋红盖板、
不是纯色 / 全透明（图留在 `%TEMP%\opencode\window-screen-smoke\`）；`screen#info` 至少 1 块屏且主屏恰好 1 块、
DPI > 0；`text#initials` 三组样例；`data#dict` → `data#jsonEncode`；`system#playSound` 缺文件 → `notFound`、
存在的 wav / 系统声音名成功（听不听得到无法断言）。
再开一扇 32×32 洋红色块，`screen#findColor` 在它的可见边界里找 `#FF00FF`：`step=1` 命中点数等于像素数、
`step=4` 等于采样点数、第一个命中点落在色块内；找不到的颜色 → `notFound`。结束用 `WM_CLOSE` 关掉记事本。
取色再起一个子进程显示 240×160 的 `#3366CC` 色块（另一个进程才不会被取色遮罩的「收起自己窗口」收走），
程序化单击色块中心：断言 `screen#pickColor` 的 `color` 等于该点像素、坐标在 ±2px 内；右键取消与
`screen#pickPoint` 的右键取消同性质（都不失败、`found=false`、`color` 为空串）。遮罩截图在
`%TEMP%\opencode\window-screen-smoke\pickcolor-overlay.png`。

### `PinSmoke`（贴图单元：窗口出现 / 尺寸 / 孤儿图 / 贴图文字层命中 / 物理像素拖动）

```powershell
dotnet build -p:NoWin32Manifest=true      # 先构建产品
cd tests\PinSmoke
dotnet run                                # 35 条，约 9 秒
```

进程内同时扮演宿主（`LinkServer` + `PinHost`）与执行器（`LinkWorker` + 动作引擎），真跑
`ltools.pins#pin`：指定落点 + 1.5 倍缩放后窗口出现在 (120,80)、尺寸 = 图片像素 × 1.5，`GetWindowRect`
与输出逐项一致；居中贴图尺寸 = 原图像素；图片不存在 → `notFound`、不是图片 / 只给 X 不给 Y → `precondition`。
再验孤儿图两条：步骤引用着 `files/pin.png` 时回收不动它，去掉这一步后同一张图被移进 `trash/`。
B4 追加贴图文字层真鼠标命中：`_zoom / _scale` 非 1（125% 屏为 0.8）时单击三行与跨行拖动选区均与
`CaptureOcrCanvas.HitTest` 同一份排版几何一致。真窗口物理像素拖动（`SetWindowPos`）：成组移动两张物理位移一致且
WPF `Left/Top` 同步为 DIP、多选同位移、`DragTo` 绝对位移且拖回物理起点精确复位、夹边按当前屏 `KeepVisible` DIP
折物理留白、穿透控制栏事件传物理像素移动贴图；跨屏位移不累积与混合 DPI 整组夹取在
`LTools.exe --selftest --filter screen` 的纯逻辑断言里（真实双屏异 DPI 仍需双屏环境手测）。
截图在 `%TEMP%\opencode\pin-smoke\pin-positioned.png`。

### `LaunchForegroundSmoke`（`app#launch` 启动后新窗口置前 + 前台守卫）

```powershell
dotnet build -p:NoWin32Manifest=true      # 先构建产品（直接引用 bin\Debug 里的 LTools.dll）
cd tests\LaunchForegroundSmoke
dotnet build -v q
dotnet run --no-build                     # 29 条，约 17 秒（含 6 秒超时等待）
```

真窗口多进程：挡板进程走产品同款普通权限令牌（可用时）成为系统前台（模拟用户在别的程序里、面板不抢前台），
再用真 `ActionEngine` 执行 `app#launch` 启动另一个本程序进程。目标窗口 `Show()` 后不主动抢前台，断言
动作成功、返回 PID、不被后台等待阻塞（<2 秒）、`args`（窗口标题）与 `workdir`（目标当前目录）原样生效，
且 `GetForegroundWindow()` 变成目标窗口。再让挡板当前台，用 `--submit` 模式启动一个写完标记就退出、
不开窗的同 exe 进程（模拟单实例转交），断言已有目标窗口在兜底宽限后被提到前台。
`--target ... 3500` 验证 3.5 秒冷启动仍能在 6 秒上限内置前（旧 3 秒阈值会丢）；等待中途（约 300ms）把前台
切到挡板后，`--target ... 1200` 的窗口出来不得抢回前台（前台守卫）；最后让挡板当前台 + 已有同 exe 窗口在
背后，启动一个 `--idle`（无窗口、一直存活）进程并等过完整等待上限，断言进程仍活着且挡板仍是前台
（存活进程不能误拉已有窗口）。临时文件与进程结束清理。

### `PanelHostSmoke`（普通权限宿主的只读初始化）

```powershell
cd tests\PanelHostSmoke
dotnet run                                # 13 条，约 2 秒
```

`ConfigStore.InitializeReadOnly` 是宿主进程（界面进程）用的：它要把动作 / 面板 / 快捷键读进内存
（面板要显示），但**一个字都不写**（写入归提权主程序）。段落的做法是先用主程序的 `Initialize`
建一份临时数据根（这次会写盘），快照整个目录 → 调 `InitializeReadOnly` → 再快照，断言两次快照
**逐字节相同**（文件名 / 大小 / SHA-256 / 修改时间），并且动作 / 面板 / 种子快捷键都读得到。
再验只读进程里 `ConfigStore.Save` / `PanelLibrary.Save` 被拒绝（返回 false、目录不变），
最后拿一个**空数据根**调 `InitializeReadOnly`，断言它不会把默认面板凭空写出来。

### `PanelDragSmoke`（面板拖放：占位不再一明一灭 + 钉住 = 工具盘 + 多级菜单回程 + 简单动作 + 悬浮菜单文字）

```powershell
cd tests\PanelDragSmoke
dotnet run                                # 414 条，约 15 秒
```

真开一扇 `SuperPanelWindow`（临时数据根里 6 个动作塞进一个分组），用真鼠标把文件从源窗口拖到
磁贴网格上，**停在网格上左右抖 40 次**，期间每 5ms 采样一次「虚线占位还挂在可视树里」：
断言挂着比例 ≥ 95%（2026-11-25 那个 bug 是 50%，一次挂一次不挂，看起来就是一直闪）。
再验松手能落成动作、拖走（不在面板上松手）不建动作且占位收掉。
②d 再真做一遍「分组悬浮 → 取消分组悬浮 → 磁贴右键菜单」：打开菜单看到「取消悬浮」，关闭悬浮项后再打开菜单回到「悬浮此动作」，并断言悬浮库真实状态同步。

为什么会闪：占位是 `IsHitTestVisible=false` 的，插到光标那一格时 `InputHitTest` 会穿过它落到
块容器上；旧实现靠命中测试找网格 → 判不出来 → 每个 `DragOver` 把占位清掉再加回来。
现在落点解析全按容器矩形算（`ContainsPoint`），`DragLeave` 的清除还延后 120ms，等同一拍里的
`DragOver` 把它撤销。

后半段是**钉住 = 工具盘**（2026-11-26）：把窗口交给 `Features.SuperPanel` 后钉住，断言
`RequestEscape` / `CloseAfterUse` / `CloseForFeature` 都不收面板；`TakeFeatureOwner` 返回面板当 Owner；
`AdoptWindow` 把二级窗口挂到面板并置顶、`ReleaseAdoptedWindows` 摘 Owner 并取消置顶；
`StepAside`（打开编辑器）只隐藏、`Dispose` 后自己回来；`HideForRecording` / `RestoreAfterRecording` 临时隐藏并恢复；
取消钉住后 `StepAside` 与 `TakeFeatureOwner` 又回到「先关掉」（Owner 返回 null）。

最后两段是真**面板的真右键菜单**：右键分组标题弹出分组菜单。
⑥ 进 `常用功能 › 分类 › 功能` 三层，断言「三级里停 700ms」「三级回二级」「二级回一级」整份菜单与
各级子菜单都不许收——守的是 `MenuCone.Arm` 不接受祖先降级的守卫，去掉它这三条会红
（`top.sub=False`、`mid.sub=False`）。
⑦ 复刻用户报的精确路径：指针停在二级的「剪贴板」上（三级开着），往**根菜单的「新建组合动作」**斜着走
（左下，穿过二级菜单左边缘与两个 popup 之间的空隙）——整份菜单不许关。守的是 `MenuCone.HandOff`
里的 `owner.Focus()`：去掉它，子菜单关闭时焦点掉到面板搜索框（`Keyboard.FocusedElement` 变成
`TextBox`），WPF 因 `IsKeyboardFocusWithin` 变 false 直接把菜单关掉。

⑧ 菜单结构（2026-11-26）：右键菜单里有「新建简单动作 ▸」与「新建组合动作…」，
**不再有**「从文件 / 文件夹创建动作…」；子菜单就是那七种预设。
⑧b「LTools 功能」不再一页平铺（2026-12-01）：断言它下面是七个分类（面板与窗口 / 截图 / 贴图 /
图片工具 / 画布与历史 / 录制与指南 / 系统，顺序固定）、七类合起来还是全部 34 项、「截图」一类 10 项且第一条是延时截图。
⑨ 七种简单动作的表单都能建出来：反射构造 `SimpleActionDialog`（不弹模态），断言
`FormHost` 至少两行、新建时不显示「转换为组合动作…」、标题是「新建简单动作 · X」。
键鼠回放这一支再验：数据行读得出录好的那段、`TryBuild` 把数据（含换行）与速度 / 循环 / 倒计时 / 回放内容原样带回。
⑩ 完整创建：把 ⑨ 的表单结果交给 `PanelActionOps.AddSimple`，断言动作进了分组、
动作体是一步「打开文件」、`actions/<id>/action.json` 真的落盘。
⑭ 分组末尾**不再有「添加」格**：网格里只有动作磁贴；添加入口仍走分组 / 空白处右键菜单（⑧ 已覆盖）、面板管理页和拖入文件。

### `PanelManageDragSmoke`（面板管理：分组排序 + 拖拽滚轮 / 边缘自动滚动 + 悬停切场景跨场景落位）

```powershell
cd tests\PanelManageDragSmoke
dotnet run                                # 124 条，约 8 秒
```

真开一扇 `PanelManageView`（临时数据根：两个全局场景，场景一 4 个分组含 24 个动作的长分组，场景二 1 个目标分组），
用真鼠标 / 滚轮 / 真键盘事件走完整链路：① 拖「分组甲」左侧手柄下移到「分组乙」后——断言主色指示线 / 源卡半透明 /
落位后内存 + 界面 + `panel.json` 顺序一致且指示线清理；② 同组磁贴把首颗拖到第三颗后；③ 拖磁贴时滚轮滚动右侧
`DetailScroll`（偏移增加、幽灵仍在），再把指针放到下边缘等待自动滚动（偏移继续增加），Esc 取消不写模型、幽灵与计时器
都停；④ 拖磁贴悬停左侧「场景二」：0.3s 时未切且右侧不误滚，约 0.65s 切到场景二且幽灵仍跟着，移到目标分组松手——
源分组已移除、目标分组开头插入且无重复；⑤ 从 `panel.json` 重读、重开面板管理顺序仍一致，超级面板 `GlobalGroups`
按新分组顺序显示。⑥ 设置分组右键菜单含「从动作组添加 ▸」并实际并入 g4 末尾，动作组本身保持不变。
截图在 `%TEMP%\opencode\ocr-parity\panel-manage-drag\`（00–05 PNG + `smoke-result.txt`）。

`PanelDragSmoke`（下段）的超级面板拖放回归继续覆盖 `TileDragSort` 的原路径。
另含 ⑥c/⑥d 动作组入口：分组右键「从动作组添加 ▸」并入目标分组末尾去重 + Toast；场景标签菜单「添加动作组到场景 ▸」
末尾新建同名分组 + Toast；空白处菜单也有「从动作组添加」。

### `ActionGroupSmoke`（动作组管理页 + 场景联动 + `.ltag` 导出 / 导入真窗口）

```powershell
cd tests\ActionGroupSmoke
dotnet run                                # 84 条，约 25 秒（真窗口 + 真鼠标拖动）
```

临时数据根在 `%TEMP%\ltools-actiongroups-smoke-*`，跑完删除；之前先构建产品
（`dotnet build LTools.csproj -p:NoWin32Manifest=true`）。真开 `ActionGroupView`：空状态；新建空名校验与落盘；
重名校验后错误提示残留、取消按钮可关闭且零写入；重名后输入框仍聚焦、改唯一名称成功创建并关闭；输入框清除 ×
清空文本后提交提示空名、右上角 × 关闭零写入；Esc 关闭零写入。再验改名、说明失焦保存、多选添加（按勾选顺序）与
已在本组不可重复勾 / 移除只移引用、引用位置显示「动作组 · 名称」、Ctrl 多选移除、成员与动作组拖动排序（Esc 取消）、
复制命名、搜索说明、解散取消 / 确认保留动作、删除动作组影响清单与级联删除进回收站、添加到场景预览（新建 / 同名并入 /
全重复禁用 / 空组提示）、合并到场景分组子菜单；`.ltag` 导出 / 导入入口可见与右键菜单、空组导出精确提示且零写入、
后台导出生成可预检文件、拖放识别（`.ltag` 归导入、普通文件 / `.ltact` 不抢）、预览对话框消息与取消零写入、
确认后真实导入落盘并生成同名「副本」组、成员新 Id 登记与 `action.json` 落盘、坏包中文提示且零写入；
480 窄窗可用、设置导航与左栏项文案。
如需在 Debug 输出被占用或要用 Release DLL 验证时，可传 `-p:LToolsDll=<LTools.dll 绝对或相对路径>`（BackupSmoke / PanelDragSmoke /
PanelManageDragSmoke / MenuConeSmoke 同样支持）。

### `ParamFormSmoke`（参数表单：值两态、来源弹层、长文本框、右栏四页签与帮助图标、步骤默认跟随/覆盖、试运行面板、应用选择器、录制让开、子动作页新建）

```powershell
cd tests\ParamFormSmoke
dotnet run                                # 约 3 秒
```

真开一扇 `StepEditorDialog`（`file` 的 open 操作，带临时数据根与真资源字典），断言值只剩两态：
变量读回 `{"var":"who"}` 且输入框显示 `${who}`、字面量原样；点「▾ 来源」弹层能打开，里面
**只有**「文件… / 清空」，不再有「取值动作单元… / 改参数… / 切回文本」三条（那是已删的第二种值态）。
再建一份 `flow.if` 表单，确认构造与读值都不抛。
键鼠回放这一步（`input.macro`）走自定义的数据行：显示「● 录制」「▾ 来源」，摘要是时长 + 事件数，
**不把整段数据摊进输入框**；`Read()` 原样吐回那段文本（表单确认不丢数据），空数据也有明确提示。
长文本框一节：代码参数与普通多行参数都换成 `SyntaxEditor`，代码按语言高亮、框内「格式化」只改空白；
左栏子动作页的「+ 新建」能加动作内 / 公共子动作，切回动作后新建动作内子动作仍可撤销。
试运行面板一节：默认收起 → 「展开」出现面板与拖动把手，往上拖 80 变 300、拖过头夹在 460、双击把手回 220；
造一份失败结果填进变量区，空变量显示「（空）」而不是空白单元格，失败摘要在标题下写明原因与「空 = 失败前未写入」。
应用选择器一节：用假应用列表验证 `wx` / `jsq` / `vscode`（子序列）都能命中、最近用过的排第一并带「最近」标记、
数量显示 `4 / 4`、空结果给提示；点选不失效（列表项不能被设成不可获焦点）、重新过滤不会把选中的行打回第一行、
真实 `notepad.exe` 能解出图标并缓存。
录制让开一节：真 `ShowDialog` 打开编辑器 → 让开变最小化 → 录完还原成正常窗口 → 取消仍能设
`DialogResult` 并关掉窗口（模态窗口不能 `Hide()`，一隐藏 `ShowDialog` 就结束，之后确定 / 取消全部失灵）。
步骤树外观一节：造一份带注释 / 如果 / 嵌套如果 / 循环 / 并行 / 长文本的动作，断言流程分组、
导轨层数与颜色、连接符收尾、占位行不画连接符，并把结果截到 `step-rows.png` / `step-rows-selected.png`。
步骤组一节：造一份带组名 / 3 个子步 / 组后一步 / 空组的动作，断言中性块头与组名、「分组为空」占位与「结束分组」标记；
折叠全部后摘要显示「已折叠 3 步」、展开恢复；整组拖动、拖入 / 拖出组、复制粘贴、撤销重做都保留 `Body`；
运行选中组执行整组，选中组内某一步只跑该步（轨迹标签保留「分组 › 第 N 个」）；证据在 `%TEMP%\opencode\ocr-parity\flow-group\`。
先落位一节：点工具箱先插进步骤栏、再开抽屉；关掉抽屉步骤还在，缺必填 / 空条件的行首立刻有 `✕`（不用先点校验）；
空条件 / 空必填也能保存（抽屉不关，`✕` 继续留着），必填标签的 `*` 是红字。
插入菜单模块一节：`分类 → 模块（可点击+有子菜单）→ 操作` 三层；新 11 类下分类与模块不同名，模块标题保持原名（屏幕与图片 › 图片 / 屏幕，网络与浏览器 › 网络 / 浏览器 / 本机 HTTP 服务），同名兜底由 `--selftest` 保留断言；模块 Click / 真实鼠标
`PreviewMouseLeftButtonDown/Up` / 键盘 Enter / Space 插默认操作并开抽屉（延后到菜单 Closed、一次性不双触发）；
悬停与点箭头只展开不插入、子菜单点操作叶子不冒泡默认；关窗丢弃过期请求；browser 子菜单 35 操作沿用 520 滚动；
分类/模块/操作叶子图标与 tooltip 完整。
工具箱模块一节：默认按分类只列模块行（例外为叶子，屏幕与图片分类只列屏幕 / 图片两行模块，图片模块不摊开 12 行操作）；模块行图标/操作数/
tooltip；点击插默认操作+抽屉、Ctrl 不开抽屉、拖拽默认操作且 `_suppressUnitClick` 防双插；独立展开箭头列出操作行并
持久化 `ToolboxExpandedUnits`（重开恢复，收起移除）；搜索「裁剪」直达 `图片 · 裁剪` 并插 `image#crop`、清空回模块列表
且保留分类折叠；模块右键默认三项 +「选择操作…」+ 收藏默认操作；收藏/最近仍是操作级行可点/拖/取消收藏；全部展开/收起
与分类导航正常。
抽屉保存一节：主按钮是「保存」，保存后右栏不关、步骤行同步刷新；标题右侧 `● 未保存 → ✓ 已保存`，
按钮先回执「✓ 已保存」再回到「保存」（截图 `drawer-unsaved.png` / `drawer-saved.png`）。
拖进块体一节：抽屉停在「重复」上时把别的步骤拖进块体，保存后子步骤还在（两种先后顺序都守）；
块步骤被拖动后保存仍按引用找回原位，不再误报「步骤已经变了」。
帮助图标一节：悬停后等待超过 1 秒仍保持显示，`ToolTip` / 弹层 `StaysOpen=true` 且不抢鼠标捕获；
移开立即关闭、不残留也不再补开，切页把图标隐藏时提示一起收起；步骤表单里的同类图标同样成立。
块内插入一节：循环 / 遍历 / 如果各分支 / 步骤组 / 并行块保存（原地更新步骤对象、保留分支列表）后，
右键子步骤「插入动作单元」与工具箱添加都落在块内正确位置并显示在主步骤栏，右栏表单绑定新步骤；
撤销 / 重做与保存重开一致。
块内插入自动保存竞态一节：开启切走自动保存，双击块步骤（重复 / 条件循环 / 如果 / 步骤组）改参数后
立刻右键子步骤插入（不等失焦 / 不等提交）、菜单打开期间失焦自动保存先执行、等待自动保存完成后再插入，
以及改参数后直接工具箱插入；断言块参数保留、新步骤进入模型 / 块内列表 / 主步骤栏 / 右栏表单，
落盘 JSON 同时包含两者；关闭自动保存时覆盖取消切换（保留表单、手动保存）与放弃并切换两条路径。
收栏一节：左右把手点一下收到 16px、箭头反向、内容不再接鼠标；抽屉开着时收起 / 展开回到抽屉宽度；
收起右栏后打开抽屉会自动展开（截图 `pane-left-collapsed.png` / `pane-right-collapsed.png`）。
平滑滚动一节：真 `ScrollViewer` 发 Preview 滚轮，断言不是瞬间落 48 而是按帧推进到 56；连发 6 格只累加目标、
单帧不整格瞬移、最终 336；内层滚到底后同一格滚轮平滑交给外层（不是一格跳）；
`SmoothScroll.SetEnabled(false)` 后恢复原生滚动。
步骤栏平滑滚动一节：真开动作编辑器（160 步），断言中间步骤栏是像素滚动（列表 `ScrollUnit=Pixel`、
能停在半像素位置），在已实化的行上发一格滚轮不会整格瞬移、最终平滑落到 56；
（改造前按面板读 `ScrollUnit` 永远得到 `Item`，所有列表都被判成逻辑滚动，平滑滚动实际上没生效。）
下拉框平滑滚动一节：真开一个 60 项的 `ComboBox`，断言弹出列表按像素滚（`CanContentScroll=False`），
在已实化的条目上发一格滚轮不整格瞬移、按帧推进（>5 帧）、最终落到一格 56。
输入框点击定位一节：真开一扇含普通宽框 / 153px 窄搜索框 / 占位空框 / 清除 × 框 / 多行框 /
`VariableTextBox` / 可编辑 `ComboBox` 的窗口，用真实鼠标点左内边距、1/4、正中、靠右与右内边距，
断言 `CaretIndex` 跟着点击位置走、短文本居中点击到末尾、占位空框可聚焦、清除 × 仍清空、
可编辑 `ComboBox` 编辑框定位正常且右箭头仍能打开下拉；设置搜索框 / 回收站搜索框不再多留 26px 右内边距。
万步性能一节：1 万步动作连点添加 10 步（每次只建这一步的行），打印打开 / 添加 / 保存 / 滚动 / 跳转 / 整表重建耗时，
并断言平均添加 < 120ms（旧实现整表重建约 400ms 一次）。
窗口性能一节：读开发数据根（只读），真开设置窗（冷开 + 预热后打开 + 12 个设置页首次 / 再入 + 热键页搜索过滤）、
面板（首次显示 / 整表重建 / 搜索）、共享 / 指南 / 面板管理 / 指南库 / 热键 / 宏 / 触发器 / 公共子动作 / 暂存区 /
托盘菜单 / 截图历史 / 贴图管理 / 运行中的动作 / 截图快捷键 / 信息辅助 / 4000 行文本窗，每扇窗都分开量
「打开」与「补内容（下一帧铺行）」；断言打开 < 400ms、补内容 < 600ms、设置页首次 < 400ms / 再入 < 200ms、
预热后打开设置 < 200ms、面板重建 < 300ms。
滚动性能一节：400 步列表必须「回收容器 + 按屏预取 + 像素滚动」，打印每帧「滚 4px + 布局」耗时
（真机约 1ms），并用 300 行普通页面确认非虚拟化页面同样轻。
跳转子动作一节：`sub.run` 行有 `↗` 与右键「打开子动作」，跳过去后「← 返回调用处」回到并选中原步骤
（截图 `subaction-jump-caller.png` / `subaction-jump.png`）。

### `WorkspaceSmoke`（草稿目录就是工作区）

```powershell
cd tests\WorkspaceSmoke
dotnet run                                # 9 条，约 2 秒（要 PATH 上有 python，没有就跳过真实执行）
```

建一个真草稿：`files/run.py` / `files/data.csv` 写得进去（脚本与文本数据不再被拒），`tool.exe` 与 5 MB 的
txt 被拒。再用真 `CommandRunner.Run` 跑 `python -X utf8 run.py`、`workdir = files`：
脚本在工作目录里写出的 `out.txt` 落在草稿 `files/` 里（证明相对工作目录先认动作自己的目录），
中文输出按 UTF-8 解、不乱码；`workdir = no-such-dir` 明确报「工作目录不存在」而不是在默认目录里跑。

### `StashAdoptSmoke`（暂存区采纳 / 采纳到场景）

```powershell
cd tests\StashAdoptSmoke
dotnet run                                # 78 条，约 2 秒（不弹窗、不动键鼠）
```

配置与动作清单锚到 `%TEMP%`，草稿走本冒烟自己的 `bin`（`AppPaths.DataRoot`），跑完即删。
用一个真草稿走真 `StashOps.Promote`：`采纳到场景` 会新建动作并插进分组末尾；**第二次采纳到另一个分组复用同一颗动作**
（动作数不变、两个分组各一条引用）；不带分组的 `采纳` 只进动作库、不碰面板；卡片右键菜单三项平级
（采纳 / 采纳到场景 / 覆盖「X」…），已采纳过时第一项叫「另存为新动作…」。另验设置「动作 · 暂存区」页：
动作 / 子动作草稿都出现在七列列表（首列批量勾选，默认收起）里、行菜单覆盖全部动作（含子动作菜单与覆盖来源）、
批量管理进入 / 全选 / 取消全选 / 取消确认不生效 / 确认删除 2 项后列表与计数刷新。
配置 / 采纳扩展：`ltools_config_patch` 建全局场景 / 分组并 move 磁贴；`ltools_staging_adopt(new, groupId)` 采纳并落位，
核对 `panel.json` / `ActionRegistry` / `PromotedActionId` 与 `StashOps.Promote` 同形；同内容再采纳复用不重复加磁贴；
真 WPF `SuperPanelWindow` 分组视图渲染出新采纳磁贴。

### `BatchDeleteSmoke`（三页批量删除：真窗口 + 确认框 + 临时数据根）

```powershell
dotnet build -p:NoWin32Manifest=true
cd tests\BatchDeleteSmoke
dotnet run                                # 59 条，约 5 秒（真开窗口，截图写到 %TEMP%\opencode\batch-delete\）
```

真开设置窗、公共子动作库、暂存区页和超级面板：动作管理 / 子动作库 / 暂存区各做一次 ≥2 项批量删除，
覆盖多选、全选当前列表 ↔ 取消全选、确认框取消不生效、确认删除、Delete 键触发、部分失败（被引用子动作草稿被守卫拦住并报告原因），
并核对列表、页面计数、提示卡片、面板暂存卡片与左栏计数同步。数据根与草稿 / 子动作目录都在
`%TEMP%\opencode\batch-delete\data-<id>`，跑完删除；截图与 `evidence.log` 留在该目录。

### `BackupSmoke`（完整备份 v2：真窗口 + 真进程）

```powershell
dotnet build -p:NoWin32Manifest=true
cd tests\BackupSmoke
dotnet build -v q
dotnet run --no-build                              # 合成备份，136 条，约 10 秒
dotnet run --no-build -- --backup <路径.ltbak>     # 用指定备份在临时数据根验证（只读源文件；v2 完整包）
# 用 Release DLL 验证（按产品 Release 构建后）：
dotnet build -v q -p:LToolsDll=..\..\bin\Release\net10.0-windows10.0.19041.0\LTools.dll
dotnet run --no-build
```

临时数据根里先构造 4 场景多分组面板、5 个动作（动作 0 引用自定义图标 `custom:0123456789abcdef`、含 `files/` 与 `history/`）、
resources / 速记 / guides / staging / state / subactions / captures / pins / icons 的完整 v2 夹具，以及非默认 AI 接入 /
本地接口偏好（含令牌 / 最近错误 / 知识包 / 审计）、`settings.json` 的共享偏好（端口 / 接收方式 / 令牌 / 昵称 / 上传上限）；
目标数据根先放默认单场景配置、关闭的 AI / 接口偏好、本机令牌与本地知识包 / 审计。
**全选 9 项包**：父进程真开 `ConfigHelperWindow` 与真 `SuperPanelWindow`（导入前让旧导航页写入停在 300ms 防抖里），
走生产路径 `Inspect` + `ApplyBackupImportAsync` + `RefreshAfterBackupImportAsync`：断言 v2 manifest items 覆盖 9 项、备份脱敏
（包内 `ai/mcp.json` / `api/api.json` 只有偏好字段、无令牌 / 最近错误，知识包 / 审计不进包）、备份内每个文件逐字节还原、
旧数据统一归组到 `backups/import/<组>/`（摘要含 AI 接入配置 / 本地接口配置）、`worker.token` 保持本机当前值、AI / 接口偏好恢复且
本机令牌与本地知识包 / 审计保留、`ShareServer.Options` 重读后跟随备份共享设置（`ai/mcp.json` / `api/api.json` 因合并本机令牌改为逐字段断言）、
设置窗控件与面板场景标签 / 分组 / 磁贴立即重建、关窗不把旧 `ui.json` 写回；
再切到设置「备份与恢复」页验导入备份列表摘要、「打开备份位置」/ 行内打开（注入启动器，不真弹资源管理器）、
外部新增后刷新、删除危险确认取消 / 确认后列表与目录刷新、缺失目录打开提示。
**默认 6 项包**（core/settings/state/notes/ai/api）：断言不含 guides / captures / pins 条目，导入旧目标后旧 guides / captures / pins 保持原样、
其它项恢复且本机令牌 / `worker.token` 保留。**单项 settings 包**：确认范围显示「全局设置」，真设置窗导入后控件刷新、
本机 `ui/hotkeys/panel/triggers/actiongroups` 字节与旧 panel / 动作 / 指南保持原样。**坏包**：v2 缺 `configs/actiongroups.json`
按「配置与动作」项不完整拒绝并列出文件名；v1（仅 `includes` 无 `items`）明确拒绝并提示用新版重新导出。
**设置窗备份页 UI**：真开 `ConfigHelperWindow` 进「备份与恢复」，断言 9 个复选框默认态（core/settings/state/notes/ai/api 勾选，guides/captures/pins 不勾）、
每项大小 / 文件数文案与预计合计、点「全选」9 项全勾、「全不选」导出按钮禁用并提示、点「恢复默认」回默认 6 项、改勾选后切页再回恢复默认；
截图写到 `%TEMP%\opencode\backup-smoke\out\settings-backup.png`。
子进程先 `ConfigStore.Initialize` 持有旧配置（旧 AI / 接口端口），收到 `ReloadRuntime("reload")` 后重读并保存面板，
断言场景 / 动作数与内存不被旧默认顶回去，AI / 接口配置按备份重读，且 MCP / 本地接口 Kestrel 服务真实重启并监听
`48766` / `48767`（测试工程因此引用 `Microsoft.AspNetCore.App` 共享框架）。`--backup` 模式只读外部 `.ltbak`（不改源文件、不碰真实数据根）；截图写到 `%TEMP%\opencode\backup-smoke\out\`。

### `TableSmoke`（表格识别 `screen#table`）

```powershell
cd tests\TableSmoke
dotnet run                                # 23 条，首次要构建产品 + 加载 PP-OCRv6，约 20 秒
```

**它用 `ProjectReference` 而不是 HintPath**：表格识别要 OpenCvSharp 的 native、ONNX Runtime 与
`Assets\Ocr\ppocrv6` 的内置模型，这些只有引用产品项目才会被带进输出；换成直接引用 `LTools.dll`
会以 `DllNotFoundException: OpenCvSharpExtern` 收场。

用 GDI+ 现画三张图（带框线 3×3 / 无线框 3×2 / 表头跨两列合并），真跑 `TableReader.Read`，
断言**结构**而不是文字（OCR 结果随机型 / 语言包略有差异）：`auto` 在有框线图走线检测、无线框图退回聚类 /
`lines` 在无线框图 `found=false` / 合并表 2 行 3 列且合并是 `0,0,1,2`、被盖住的格子不是锚点（`rows` 里留空）/
TSV 3 行每行 2 个制表符、CSV 按 CRLF 分 3 行、Markdown 4 行（表头 + 分隔行 + 2 行数据）、JSON 3×3。
测试图不入库（跑在 `%TEMP%` 下，结束删掉）。

### `FindTargetsSmoke`（找图 / 找字的多个目标）

```powershell
cd tests\FindTargetsSmoke
dotnet run                                # 8 条，约 6 秒（首次加载 PP-OCRv6 稍久）
```

开一扇真窗口，里面三个一模一样的图标 + 两个「确定」，把第一个图标**截成模板图**（与实际像素完全一致），
断言：`ImageProbe.RunAll` 分出三个目标、按「上→下、左→右」排好（每个都落在对应图标的中心附近）/
只框住第一个时 `input.clickImage`「点第 2 个」报「只找到 1 个」而不是退回去点第一个 /
`TextLocator.LocateAll` 把两处「确定」各算一处。
纯逻辑（重叠去重、词边界、排序）在 `--selftest --filter findTargets`；这里只验「屏幕上真有多个时真的能分开」。
它用 `ProjectReference`（要 OpenCvSharp 的 native 与 PP-OCRv6 的模型），跑完关窗、删临时目录。

### `UiaPickSmoke`（`window#uia` 的控件选择器）

```powershell
cd tests\UiaPickSmoke
dotnet run                                # 32 条，约 6 秒
```

起一个**子进程** WPF 窗口（两个带 AutomationId 的按钮），对它的真实 UIA 控件树跑
`ControlTargets.Snapshot` / `AtPoint` / `RollUp` / `CountSame`：跨进程取树、按 AutomationId 找到
「确定」按钮、光标落在按钮上命中后能抬回 Button、同名计数只有它自己、窗口外的点不命中。

同一份窗口也跑两条「懒下钻」链路（`SnapProbe` → `SnapTree` → FlaUI）：

- 截图吸附：`Resolve(expand: true)` 能一路钻到「按钮 · 确定」那一层并走完、路径深 → 浅、
  标签读得到、第二趟 `expand: false` 直接命中缓存；
- 点选器悬停（`ControlSnapSource`）：支路上每一层都带身份（名称 / AutomationId / 类型）、
  `PickOnPath` 跳掉末尾的窗口并挑中按钮那一层、同名计数走 provider 条件查找（1 / 1 / 0）。

再验运行时那条（`window#uia` 的 `Find`）：把「最大深度 / 最多元素」都压到 1 也照样找得到「确定」
（走 provider 条件查找，BFS 兜底时才受这两个上限约束）、名称首尾空白不影响命中、名称对不上就找不到。

点选遮罩的鼠标交互（高亮、信息条、Esc / 右键、控件树对话框）仍要人工在真机上点一遍。

**必须分两个进程**：UIA 的 provider 在目标进程的 UI 线程上响应，同一个进程里父线程阻塞等结果
会死锁（消息循环发不出响应）。所以 `dotnet run` 不带参数是父进程，带 `host` 是子进程窗口。
子进程结束后父进程 `Kill(entireProcessTree: true)`，不会留下窗口。

### `SelectionSmoke`（读取选中文本：真窗口 + 真注入 + 真剪贴板）

```powershell
cd tests\SelectionSmoke
dotnet run                       # 全部用例：edit / rich / own / own-avalon / chromium / terminal / panel / keyboard / history
dotnet run edit                  # 只跑一个
```

先 `dotnet build -p:NoWin32Manifest=true`。读取选中文本统一走「备份剪贴板 → 清空 → 注入 `Ctrl+C` → 轮询 → 还原」：
外部应用和本产品自己的窗口都走这条路径，没有前台窗口时不注入。每个用例把剪贴板写成标记 → 让目标窗口里有一段
选中文字（或无选区）→ 把窗口置前台 → 从**后台线程**调 `SelectionCapture.Capture` → 断言取回的就是那段选区文本
（无选区为空），并再读一次剪贴板确认还是那个标记（用户的剪贴板没被破坏）。

- `edit` / `rich`：子进程里开 WPF `TextBox` / `RichTextBox`，选中中间一段。
- `own` / `own-avalon`：故意在测试进程内开真实 WPF 窗口并置前台（同进程即本产品自有窗口），用真实
  `SelectionCapture.Capture` + 真实 `SendInput` 验证统一复制：有选区取回选区、无选区返回空，两次调用后剪贴板
  都恢复成原标记。`own` 用 `TextBox`；`own-avalon` 用 AvalonEdit（关闭 `CutCopyWholeLine`），并验证无选区时
  不会把整行复制出来。
- `chromium`：Edge / Chrome 以 `--app` 打开临时目录里的静态页，页面脚本自己选中中间那段；
  等页面报出「拿到焦点」再注入。
- `panel` / `keyboard`：另起 `composer` 子进程窗口，用真面板的鼠标 / 键盘入口唤起并点磁贴，
  断言面板不抢前台、收起或钉住时都能取到目标选区。
- `terminal`：`wt -w new` 开新窗口、`cmd /k echo` 打出标记行，`Ctrl+Shift+A` 全选后取词。
  正在运行的 Windows Terminal 是管理员进程时，普通权限的冒烟无法向它注入（UIPI），用例报「未测」。
  另：在管理员权限的桌面会话里，高权限 Windows Terminal 窗口可能不响应合成的 `Ctrl+Shift+A`
  （普通键入与 `Alt+F4` 正常，表现为取回空串），属当前环境的既有现象，建议在普通权限会话再复核。
- `history`：往剪贴板写两条不同文本让系统记进 Win+V 历史，再按序号还原较早那条，断言
  `NativeClipboard.TryGetText` 读到的就是它。剪贴板历史没开 / 剪贴板被占用时报「未测」；
  它会往用户历史里留下两条标记条目，跑完把剪贴板恢复成跑之前的内容。

### `RecordFfmpegSmoke`（录屏用 ffmpeg）

```powershell
cd tests\RecordFfmpegSmoke
dotnet run                                # 14 条，约 10 秒
```

换掉随包的 `runtime\ffmpeg\ffmpeg.exe`（升级版本 / 换构建）之后跑它：用产品里真拼命令的
`RecordPlan` / `RecordEncoders` / `RecordTrim` 各跑一遍——rawvideo 管道 → libx264 → mp4、收尾重封装、
两路 WAV → `aresample` / `aformat` / `amix` → AAC、GIF 两遍调色板、APNG / WebP 动图、进度条 `drawbox`、
裁剪 + 倍速（`setpts` / `atempo`）、截断的 mp4 还能不能读出时长（残片恢复的前提）。

比的不是画面，而是「命令跑不跑得通、产物在不在」：漏了某个编码器 / 封装 / 滤镜会报
`Unknown encoder` / `No such filter`，这里立刻红。硬件编码器只报告不断言（CI 机器没独显）；
`-buildconf` 里带 `--disable-everything` 时还会断言文件 < 60 MB。`LTOOLS_FFMPEG=<路径>` 可指定另一份。

### `MacroPlaybackSmoke`（键鼠回放「回放内容」：真注入 + 真键盘钩子）

```powershell
dotnet build -p:NoWin32Manifest=true      # 先构建产品（同样直接引用 bin\Debug 里的 LTools.dll）
cd tests\MacroPlaybackSmoke
dotnet run --no-build                     # 约 5 秒
```

一段录制里同时有 `F24` 的按下 / 抬起与一次鼠标移动，用「全部 / 仅键盘 / 仅鼠标」各放一遍，
看**注入侧真的发生了什么**：本进程装一个 `WH_KEYBOARD_LL` 数注入的按键（钩子看得到 `LLKHF_INJECTED`），
鼠标侧用 `GetCursorPos`——只放键盘时光标一动不动、只放鼠标时一个键都没注入、全部时两边都放；
只有按键的录制选「仅鼠标」、只有鼠标的录制选「仅键盘」都必须**明确报错**（「没有鼠标 / 键盘事件」），
报过错之后还能继续正常回放（`_playing` 已复位）。
再验**无限循环**（步骤参数 `loops = -1`）：700ms 里放了两轮以上、之后仍在放，按停止后回放线程退出。
再验**设置只作初值**：`configs/macros.json` 里的默认值进运行期缓存、`MacroPlayback.FromSettings()`
拿到同样的初值，改设置不影响已有步骤里那份（值类型快照）；最后建出设置页（不显示窗口）：
三档都在、回显全局默认、选中即写盘并让运行期设置立刻生效，文件里没有宏清单。
只注入 `F24`（几乎没人绑定）与「移动到某点」，**不点击、不滚轮**，结束时把光标放回原处。

### `MouseGestureSmoke`（鼠标手势：真 `WH_MOUSE_LL` + 真注入的来源分类）

```powershell
dotnet build -p:NoWin32Manifest=true      # 先构建产品（直接引用 bin\Debug 里的 LTools.dll）
cd tests\MouseGestureSmoke
dotnet build -v q
dotnet run --no-build                     # 37 条断言，约 9 秒
```

在测试进程里起 `HookDispatcher`、装真鼠标钩子，用一块置顶白底测试窗接收右键消息；只在自己的窗口上
注入右键，结束时把光标放回原处。断言：**远程无标签注入**（`extra = 0`）长按的 down/up 都被吞掉、不还原原生右键；
短按被吞后延迟还原一次自身标记的右键且不再递归；**自身标记**（`Win32.InjectionTag`）与**第三方自动化非零 tag**
长按原样到达测试窗、不触发手势；**触控 / 笔签名**（`0xFF5157xx`）注入长按按用户输入吞掉。
面板弹出方式：长按阈值前按住右键移动过阈值立即弹一次并吞 up；长按到点后再移动不重复弹；
仅移动模式超过长按阈值后移动不触发弹出、抬起还原一次原生右键（按住超阈值不移动也还原）；
短按还原后迟到计时不再弹；两种右键方式都关 / 禁止弹出名单 / 面板已打开整组放行；中键与浮层让路照旧。
来源分类与弹出状态机的纯逻辑覆盖在 `--selftest --filter mouse` / `--filter panelPopup`。

### `MouseDragSmoke`（鼠标拖动：`dragTo` 拖到指定坐标 + `drag` 按位移）

```powershell
dotnet build -p:NoWin32Manifest=true      # 先构建产品（同样直接引用 bin\Debug 里的 LTools.dll）
cd tests\MouseDragSmoke
dotnet run --no-build                     # 23 条，约 3 秒
```

**真 `SendInput`**：光标会被搬动、左键会真按下，所以只在自己的一块置顶白底窗口里拖，结束时把光标放回原处。
`dragTo`（`x/y` 起点 + `toX/toY` 终点）要真的拖过去：光标停在目标点、窗口收到「按下在起点 /
中间一路的移动 / 抬起在终点」三条证据，跑完左键已松开；`drag`（起点 + `dx/dy`）拖完光标正好落在
起点 + 位移上——相对位移走绝对定位（`MOUSEEVENTF_MOVE` 会被系统的指针加速曲线缩掉，实测
`dx = 116` 只走 33 像素）。两种填错都要当场失败并说清原因：`dragTo` 没填目标坐标、目标就是起点。
最后直接驱动「屏幕拖动…」的遮罩（不弹真遮罩）：按下定起点、终点跟着光标、松手才确认，
只单击不取值；同时渲染一张 `%TEMP%\opencode\mouse-drag-smoke\picker-drag.png` 供人眼看。

### `BrowserSmoke`（浏览器连接：真 Edge + 本地测试站 + 真动作引擎）

```powershell
dotnet build -p:NoWin32Manifest=true      # 先构建产品（直接引用 bin\Debug 里的 LTools.dll）
cd tests\BrowserSmoke
dotnet build -v q
dotnet run --no-build                     # 188 条，约 1 分钟
```

临时数据根 + 临时 profile 启动浏览器，命令行加载 `browser-extension`，本地 `TcpListener` 提供
`basic.html` / `other.html` / 下载与 API 端点（不访问外网），再用真 `ActionEngine` 跑 P0 + M2 + M4 单元：
状态 / 连接 / 打开 / 新窗口 / 点击 / 填写 / 按键 / 悬停 / 下拉 / 勾选 / 滚动 / 等待 / 取文本 / 取值 /
取属性 / 计数 / 取 HTML / 标签页 / 刷新 / 后退 / 截图 / 上传 / 下载 / Cookie / 列表 / 表单 /
等响应 / 拾取 / 只读工具（地址 / 标题 / 属性 / 尺寸 / 页面大纲 / 字段提取）/ 直连导航与标签页 / 关标签 / 断开，并验找不到元素时失败性质是 `timeout`。
`BROWSER_SMOKE_IDLE_SECONDS=75` 会先空闲 75 秒再跑，用来观察 MV3 是否丢掉 native port。
会临时写 HKCU 的 Native Messaging 项，结束还原；`keep` 参数保留临时目录与浏览器。
冒烟使用临时副本根（不写真实 `%LOCALAPPDATA%`），并验证升级换副本、旧副本清理，以及宿主保持连接时
安装目录里的同名文件仍可覆盖、运行中的 `LTools.BrowserHost.exe` 不在安装目录内。
Chrome 137+ 不再接受命令行加载扩展（开发者模式不受影响），所以默认用 Edge；要试 Chrome 传 `chrome` 参数。

### `GuideSmoke`（操作指南：真抓屏 + 真录制 + 真渲染结果窗与设置页）

```powershell
dotnet build -p:NoWin32Manifest=true      # 先构建产品（同样直接引用 bin\Debug 里的 LTools.dll）
cd tests\GuideSmoke
dotnet run --no-build                     # 70 条，约 12 秒
```

不装钩子，直接调 `GuideRecorder.ObserveMouse/ObserveKey`（和真钩子同一条路），所以归类逻辑
一段都不跳过。五段：① 抓图：`GuideShot.Capture` 抓一块真屏幕 → 画红圈 → 存 png，逐像素断言
「点击位置 60px 内有一圈红、半径一半处是空的（是圈不是实心）」，`mark: false` 那张一个红点都没有；
② 录制「点击 → 打两个字 → 再点击 → 把鼠标移开 → 滚两格」，读出 `guide.json` 断言四步、类型、坐标、
窗口标题、**移开鼠标没把最后一下改判成拖动**、滚动并成一步且方向是向下 2 格、每步都有截图，
`guide.md` / `guide.html` 也生成了；③ 同点连按两次 → 合成一步 `doubleClick`、只留第一张图；
④ 真拖一段：类型是 `drag`、记下终点，截图里**起点一圈红、中间连到终点的线上有红、旁边是空的**
（`drag.png` 留给人眼看）；⑤ 空录制 → 不留半份指南。
再开一次真正的 `GuideWindow`：步骤卡片、标题框、摘要、三个按钮都在，**步骤列表只有一层滚动容器、
可滚动高度 > 0、能滚到底**，滚动 / 输入那两行写着方向与字符数，底栏写着关掉后去哪儿再打开；
再开设置里的 `GuideLibraryView`：
「● 录制操作指南」按钮在、列出了录过的指南、写了份数、有封面缩略图、最新的一份排在最前；
最后真开一次 `ConfigHelperWindow` 并 `ApplyNavPage("guides")`，断言左栏有一级项、页切出来了、
宿主里装的确实是 `GuideLibraryView` 且列出了指南（导航接线断了这里就红）。
再做一个浮条 `ShowPill` / `ContainsPoint` / `HidePill`。
渲染 `window.png` / `library.png` / `pill.png` 供人眼看。数据根是冒烟自己的 bin 目录，跑完整体删掉。

### `TrashSmoke`（设置 →「回收站」：真列表 + 搜索 / 分类 + 执行器侧恢复 / 删除 / 清空）

```powershell
dotnet build -p:NoWin32Manifest=true      # 先构建产品（同样直接引用 bin\Debug 里的 LTools.dll）
cd tests\TrashSmoke
dotnet run --no-build                     # 54 条，约 2 秒
```

两段。`page`：临时数据根里造两个批次（动作、操作指南、空壳、孤儿图、速记图片聚合），真开
`ConfigHelperWindow` 并 `ApplyNavPage("trash")`，断言左栏有「回收站」一级项、`Host_Trash` 里是
`TrashView`、列表行数与顺序（新批次在前、同批次按动作 → 指南 → 孤儿图 → 空壳 → 速记图片）、
种类徽标、只有动作 / 指南有「恢复」、孤儿图 / 空壳 / 速记图片没有；**主程序没连上时**离线提示可见、
行内按钮与「清空」禁用；行里写了删除时间 / 剩余天数 / 文件数；**分类胶囊七颗带计数、点「动作」真的
只剩动作并显示「显示 2 / 6」，搜索框输入「第二个」只剩一行，两个条件叠加没有交集时给提示，清空搜索
/ 点回「全部」能恢复**；设置搜索索引里有「回收站 / 清空回收站」。
`host`：直接调 `TrashHost.Handle`（和链路处理器同一份实现）走 `trash.restore` / `trash.delete` /
`trash.empty`：恢复动作后 `actions/<id>/` 回来、**执行器内存清单也重读到它**（下一次 `action.saveAll`
不会又搬回 trash）、重复恢复 / 恢复空壳 / `..` 路径都被拒绝；恢复指南、删聚合行；清空只删批次、保留
`trash/` 根目录。数据根在 `%TEMP%\opencode\trash-smoke\`，跑完清掉，并渲染一张 `page.png`。

### `NotePreviewSmoke`（速记：编辑 ↔ 预览切换保持滚动位置）

```powershell
dotnet build -p:NoWin32Manifest=true      # 先构建产品（同样直接引用 bin\Debug 里的 LTools.dll）
cd tests\NotePreviewSmoke
dotnet run --no-build                     # 13 条，约 10 秒
```

真开一扇 `QuickNoteWindow`（真 AvalonEdit 正文 + 真 RichTextBox 预览，数据根是它自己的临时目录），
塞一篇 60 段 / 180 行的 Markdown，编辑区滚到 90 行附近，然后走 `Ctrl+P` 那条路来回切：
① 进预览后 `VerticalOffset > 0`、预览顶部那一块的源码行号与编辑区顶部行号相差不超过 4 行；
② 预览里再往下滚 700px，切回源码后编辑区也跟着下去并与预览顶部对齐，**插入点不许被搬走**；
③ 再切回预览仍对得上；④ 回到开头来回切仍在开头（不许平白滚 4px）；
⑤ 空笔记切过去只显示「还没有内容」占位。
渲染 `%TEMP%\opencode\note-preview-shots\preview.png` 供人眼看。

### `tools/unit-conversion`（离线动作转换工具，不进主程序构建 / 发布）

```powershell
dotnet build tools\unit-conversion\LTools.UnitConversion.csproj -p:NoWin32Manifest=true
dotnet build tools\unit-conversion\tests\LTools.UnitConversion.Tests.csproj -p:NoWin32Manifest=true
tools\unit-conversion\tests\bin\Debug\net10.0-windows10.0.19041.0\LTools.UnitConversion.Tests.exe `
  tools\unit-conversion\bin\Debug\net10.0-windows10.0.19041.0\LTools.UnitConversion.exe `
  tools\unit-conversion\fixtures
```

独立 fixture 端到端测试（1277 条断言）：`fixtures/convertible` 覆盖 132 个旧单元、动作 / 公共子动作 /
动作内子动作 / 草稿 / `.ltact` / `.ltag` / `--include-samples`；验证 dry-run 零写盘、映射表自检、参数冲突
（`glob/subfolders`、`sortBy`、`isFolder` 等）、批 A 操作改名（数字换算的 `round→roundNumber`、
列表操作的 `add→append`）、批 B 冲突改名（鼠标 `down/up→mouseDown/mouseUp`、键盘 `action` 驱动与
`down/up→tap/keyDown/keyUp`、剪贴板文字 / 图片 / 文件 / 历史的读写操作改名）、
批 C browser 35 个旧单元到 `browser` 模块操作的一一映射（共享参数 / 输出透传）、
批 D 窗口 / 控件 / 程序 / 系统 15 个旧单元归并到 `window` / `app` / `system` 模块操作（平铺操作、参数改名与输出透传）、
批 E screen 12 个与 image 7 个旧单元归并到 `screen` / `image` 模块（旧图片处理按 operation 平铺、归一化裁剪改名 `image#cropRatio`）、
132 个旧 key 清零、转换后 `ProgramText` / `StepText` 往返与
`ActionValidator` 通过、二次运行幂等、备份 manifest 哈希与 `--rollback` 逐字节还原。`fixtures/unconvertible`
验证变量驱动 `operation` / `action`（含批 A / 批 B 动态操作）/ 未知旧 key / 未知参数（含批 C `browser`）进报告且退出码 2；
`fixtures/custom-mapping.json` + `custom-root` 验证 `defaults` / `coerce` / `manual` / `unconvertible`；
多对一输出合并与 `oldOperationParam` 不在旧快照被映射表自检拒绝并退出码 1。工具用法与映射字段见
[docs/unit-conversion.md](../docs/unit-conversion.md)。

### 写法约定

- `Check(条件, "中文断言文案")`：失败只记一条，不中断（最后汇总失败数）。
- 用 `Field` / `Member` / `Invoke` 反射摸 internal 类型，**不复制产品代码**。
- **调带可选参数的方法一律走 `CallStatic(type, "名字", 实参…)`**：反射不会替可选参数补默认值，
  `Capture(area, withCursor = false)` 用 1 个参数 `Invoke` 会抛 `TargetParameterCountException`
  （产品给方法加了可选参数、冒烟还按旧数量调用时，会跑到一半才炸）。
- 需要配置的段把 `ConfigStore.ConfigPath` 指到 `out\<段名>-config\`，跑完恢复原路径并 `Invalidate()` 缓存，
  不给后面的段留脏配置（见 `Program.Drawing.cs` / `Program.Behavior.cs` 的头尾）。
- 断言「看得见的行为」：几何数字、像素颜色、落盘文件字节、控件状态、光标 / 窗口真实响应。
- 冒烟里的模拟鼠标操作统一用自身注入标记 `(IntPtr)0x1234ABCD` / `(UIntPtr)0x1234ABCD`（产品 `Win32.InjectionTag`）：
  鼠标钩子不按 `LLMHF_INJECTED` 一刀切忽略，带该标记才会被当作自身注入放行；
  只有专门验证远程来源的段（如 `MouseGestureSmoke` 的远程场景）才用 `IntPtr.Zero`。
- 每段自带 `-- <段名>` 入口：调试时只跑一段，别为了改一行等十分钟。

## 3. 人工验收

自动化覆盖不到的部分（真机 DPI、真鼠标手感、系统对话框、托盘、开机自启）改完仍要点一遍：

- 125% / 100% 两种缩放下截图与拖边框；
- 速记：微软拼音在正文里打中文（组字、候选框位置、撤销 / 重做）；
- 截图带指针（开关前后各截一张看指针在不在）；
- Esc 退出确认（开关前后）；
- 另存为 PDF（A4 竖 / 横 / 图片尺寸各存一份，用 Edge 打开看版面）；
- 长截图自动滚动间隔（改 300ms 看是否更慢）；
- 快捷键录入：点组合键框，**按住 CapsLock 再按 H** → 框里应是 `CapsLock+H`，保存后能触发；
  松开 CapsLock 后大写灯应保持灭（设置 → 快捷键与宏热键框都点一遍）；
- 组生效范围：给一个组设「仅 chrome.exe」，组内绑定保持「跟随组」→ 只在 Chrome 里触发；
  再把那条绑定改成「全部窗口」→ 记事本里也触发（验证绑定优先于组）。
