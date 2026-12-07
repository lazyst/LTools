# 动作编辑器

一句话：**左工具箱、中步骤树、右「变量 / 参数」两页；所有结构改动先进撤销栈。**

## 1. 窗口结构

- XAML：`Views/ActionEditor/ActionEditorWindow.xaml`，`MinWidth 1046` / `MinHeight 560`。
- 逻辑按职责拆 `partial`：`Toolbox` / `Steps` / `DragSort` / `Drawer` / `Variables` / `History` / `Dirty` /
  `Autosave` / `Diagnose` / `Search` / `Run` / `StepText` / `Templates` / `CategoryNav` / `Macro` / `Menu` /
  `SubNav` / `Targets`。
- 右栏两页：变量表（360）与参数抽屉（打开 440，收起回 360；拖宽记 `ui.json` 的 `EditorDrawerWidth`，钳 300–720）。
  记下的是偏好，真正设宽度一律经 `ApplyDrawerWidth()` / `MaxFittingRightWidth()` 夹到窗口内。
- 编辑器**不置顶**（写动作常要切到别的程序取坐标），但 `ShowInTaskbar` 且在宿主之上。
- 左栏顶部导航「动作单元 / 子动作 / 公共子动作」：
  - 动作单元 = 工具箱（当前动作）；
  - 子动作 = 列出 `program.subActions`（只属于当前动作，随动作保存 / 分享，不进公共库），
    点一条在中间栏打开它的步骤与变量，编辑方式与动作完全相同；
    本页上方自带「+ 新建 / 删除 / 改 id…」，不再开独立子动作弹窗；
  - 公共子动作 = 列出 `subactions/`，点一条同样在中间栏编辑；「+ 新建 / 删除」也在这里，
    新建 / 删除 / 改名都等按「确定」才一起写回 `subactions/`，取消整窗丢弃；
    整库第一次读盘在后台线程，列表先显示「正在读取公共子动作…」；
  - 切页不替用户打开第一项；切编辑目标前会先问右侧抽屉里未保存的步骤；
  - 切换目标「先反馈、后重建」：名称 / 标题 / 页签当场换，步骤与变量两栏排到下一帧再建，
    期间中间栏标「正在打开…」、两栏禁用、光标变等待；连点只应用最后一次（generation 令牌）。
  - 动作内子动作跟着动作的「确定」一起保存；公共子动作在「确定」时写回库，取消则整窗丢弃；
  - 子动作 / 公共子动作列表的选中态画在行卡片上（浅主色底 + 左侧主色条），持续标出正在编辑的那条；
  - 撤销栈按目标隔离（具体到每条子动作），切走再回来各自保留，别把 A 的撤销套到 B 上；
    动作内子动作的新建 / 删除 / 改 id 进动作的撤销快照。
  - 名称框每输入一个字就落到当前子动作模型，左栏那一行与中间 / 窗口标题实时跟手（`SubNavRow` 走 INPC），
    不等切目标或保存后重建；
  - 子动作调用名（= id）显示成可选中的只读文本，旁边「复制」直接拷 id（`sub.run` 的 `subAction` 填它）。
  - 悬停：三个导航标签出现 2px 灰下划线（选中是主色下划线，指针保持箭头）；工具箱行 / 子动作行是内缩圆角浅块；
    中间步骤卡片悬停整卡变 `SurfaceAlt`，选中是浅主色底（`PrimarySoft`）+ 主色边 + 左侧主色条。
- 「改 id…」改的是动作内 slug，`LocalSubActionRename` 同时改 `sub.run` 的 `subAction`、`ui.xaml` 的
  `tickAction` 与 XAML 里所有 `sub:旧id`；只改字面量，变量引用的 id 留到运行期。

## 2. 工具箱（左栏）

- 分类顺序见 [action-units.md](action-units.md)。分类标题整条可点，右侧「全部展开 / 全部收起」。
- 折叠状态存 `ui.json` 的 `ToolboxCollapsedGroups`，进程内共享，换动作 / 重开编辑器都沿用；搜索时忽略折叠。
- 搜索：原样子串 **或** 拼音首字母（`jt` → 截图）。`Core/Pinyin.cs` 只收项目里出现过的汉字，多音字按词取值。
  新加单元名字里出现表外字时，冒烟 `[拼音]` 会报出来。
- 三段顺序：收藏 → 最近使用 → 分类。搜索时只留分类。
- 行悬停是内缩圆角浅块（`NavHoverBgBrush`），复用 `ToolboxRowButton`；指针保持箭头（点一下是插入步骤，不是链接）。
- 收藏 / 最近存 `ui.json`（`FavoriteUnits` / `RecentUnits`），进程内静态缓存，只写自己那几个字段。
  「最近」在真正插入步骤时记一次，去重顶前，最多 8 条、显示 6 条。
- 左缘 34px 分类导航条：**只把分类标题滚到顶部**，不筛选、不切页、不落盘；放不下时自己滚；
  「全部分类」回顶部；量坐标在 `GeneralStack` 同级的滚动内容里量。
- 拖入 / `Ctrl+点击` 单元：落点只有 `TryResolveDrop`；「按默认参数直接插入」只有 `BuildDefaultStep`，
  有可见必填项没默认值时改开表单。拖完那一下补发的 `Click` 用 `_suppressUnitClick` 吞掉。

## 3. 步骤树

- 行模型 `StepRow` / `MarkerRow`（否则 / 结束如果 / 结束循环 / elif / 并行分支 / 结束并行也是插入点，带 `Owner` + `Index`）。
- 「如果」行内「＋」加「否则如果」；「并行」行内「＋」加一支并行分支。分支标记行双击（或右键「改名称 / 输出…」）
  改分支名与 `out`（`变量=父变量` 一行一条）；删分支连着它的子步骤一起删，先确认。
- 折叠是 `_collapsed`（按 `Step` 引用，本次编辑有效，不写 JSON）；折叠块只出一行，步号由 `StepLocator` 算好，折叠不影响号。
- 行内状态是 chip：`StepRowChips.Describe` 唯一来源（跳过 → 失败继续 → `⟳3` → 延迟 → 备注），纯数据不带 Brush。
- 悬停 / 选中态都画在行卡片上（`SurfaceAlt` / `PressedBg`，`DataTrigger` 绑定祖先 `ListBoxItem`），
  不要改全局 `ListItemTemplate`——容器上的高亮会被不透明卡片挡住，还包含行间距。
- 结构改动前一律 `PushUndo`（步骤树快照，最多 50 步；变量表不进快照）。撤销 / 重做同时恢复步骤 + 变量原文。
- 多选：`SelectionMode=Extended`；按住已选中行拖动 = 整组移动；`DragRowsFor` 是唯一判定；
  落位统一 `MoveStepsTo`（保持相对顺序、拒绝拖进自己分支、顺序没变不记撤销）。
- 删除跳过「被另一个选中步骤包含」的后代；行内按钮按 `DataContext` 认行，不能只看选中项。
- 右键菜单在 `PreviewMouseRightButtonDown` 里装好（在 `ContextMenuOpening` 里现赋第一次不会弹）。
- 起拖时先落定状态再 `Mouse.Capture(null)`（释放会同步派发挂起的 MouseMove）。

## 4. 参数抽屉

- 打开类型：编辑已有步骤、在插入点新增、从工具箱拖入后打开。
- 保存统一 `TrySave()`；上一步 / 下一步 / 保存并继续添加由抽屉驱动（表单只回传意图）。
- 「还没进主栏的新步骤」（`Kind == add`）不算未保存改动，换目标 / 关窗直接丢掉。
- 换步骤编辑时若有未保存编辑，先问「放弃当前编辑？」。
- 保存落位前用 `IsLiveList` + `DrawerFrame.Original` 确认目标还在。
- 长文本框（`multiline` / `code` / 列表）走 `Views/Controls/SyntaxEditor`：AvalonEdit 按 `CodeLanguage`
  高亮；框内右侧竖排「清空 / 格式化 / 在文本窗口中编辑 / 检查语法」。
  - 格式化只给 C#、C# 文件应用、JSON、XAML / XML；只改空白 / 缩进，语法错误拒绝格式化。
  - Python / PowerShell / AHK / HTML 没有随程序可用的权威格式化器，不显示格式化按钮。
  - 「在文本窗口中编辑」打开模态 `TextViewWindow`，确定回填、取消丢弃；`ui.textWindow` 本身仍是非模态。
  - 普通多行参数（提示文字、日志正文、文件内容）仍然可放大编辑，但不着色、没有格式化。
- 来源（▾）可选项由 `InputSpec.Pickers` 决定，不按输入框形态猜。参数声明了 `SpecialValues` 时，弹层在「变量」
  之后单列一组「特殊值」（`0` = 默认 / `-1` = 一直等 / 留空 = 当前标签），选中即写入字面量；当前值正好是其中一项时
  状态行前置一个说明标签。浏览器步骤的「网页元素」多一项
  「◎ 拾取网页元素…」：弹一个等待窗口，在浏览器里点选后把定位器写回当前参数；匹配数 > 1 时状态行
  提示「可能不唯一」，不阻止保存。它经链路在**执行器**里跑（`browser.pick.start / cancel / event`），
  正在运行动作时拒绝，一次只允许一个。见 `docs/browser.md` 的「网页元素拾取器」。
- 步骤「备注」是多行文本：Enter 换行、Ctrl+Enter 保存这一步；随步骤存 `@note`，换行会转义进文本 DSL。

## 5. 变量表

- 每行两行卡片：名称（伸缩列）→ 类型 / 方向 / 默认值 → 来源小字。没有全局表头，文案放占位与 ToolTip。
- 方向：`local` / `input` / `output`；动作里没有输出落点（只有输入与本地），子动作才有输出。
- 列表 / 对象默认值用多行框，按 `ListText` 显示与解析，填错拦住保存。
- 改名同步覆盖三处：`Out` 映射（含并行分支的 `Out`）、`${旧名}`（含 `旧名.成员` / `旧名[0]`）、变量引用；`$$` 转义不动。
  同步每键跑，但步骤列表只在名称框失焦后重建一次。
- 删除仍被步骤写入的变量要先改步骤；`AutoType=false`（用户手动改过类型）不被声明覆盖。
- 「清理无引用（N）」只删名字非空、读写次数都为 0 的声明；空行是新建占位，不删；整批记一次撤销。
- 来源（`第 2 步 · 截图（输出 file）`）由 `VariableWrites` 推。
- 整表重建时先压住逐行刷新（`_variableRowsBuilding`），建完统一扫一遍：引用统计
  `ReferenceCounts()` 一次遍历算出所有变量的读写次数，不是每个变量各扫一遍步骤。
- 步骤写出、还没声明的变量由 `EnsureOutputVariables` 补齐，走扁平的 `AllStepsFlat()` +
  `Step → StepRow` 字典拿「第几步」，别每步重扫行列表。

## 5.1 常驻开关

- 右栏「说明」下方有「常驻运行（不限时长 / 步数）」，只对动作显示（子动作隐藏）。
- 勾选写 `program.resident`；保存 / 校验 / 试运行 / 自动存盘 / 切换目标几条路径统一走 `WriteResidentSettings` 回写、`ReadResidentSettings` 回读。
- 勾选常驻后出现「值守：结束后自动重启」：不自动重启 / 失败后重启 / 总是重启 + 退避毫秒（500–60000）。
  子动作永远写 `resident=false`、`restart=off`；取消常驻时模型里的 restart 一并归零。
- 勾上后校验器提醒：`script.csharp` 的超时不是 `0 / -1` 时，脚本到点会自己结束。
- 试运行仍是普通预算；常驻只影响正式运行（见 `docs/actions.md` 的「常驻运行」）。

## 6. 校验与试运行

- 「校验」把问题列在步骤列表下方：错误在前，点一条展开祖先并选中；行首 `✕` / `！`，折叠块合并子步骤问题。
  问题绑 `Step` 对象引用，不绑路径 / 下标。
- 试运行跑 `_program.Clone()` + 当前变量表（不必先保存），走 `ProgramRunner`（编辑器在宿主时转给执行器）。
- 轨迹在后台线程入队，120ms 攒批上屏，按路径聚合；点轨迹行定位步骤，失败自动选中。
  轨迹行显示 `#N · 层级链`，`N` 与左侧步骤列表同一个号（规则见 `docs/actions.md` 的「步骤编号」）。
- 变量快照是两行卡片（变量名 / 本次值；只有变化时多一行「上次」），默认宽度也能看到值；
  空文本 / 空列表 / 空对象显示 `（空）` / `（空列表）` / `（空对象）`，双击复制完整原文（空值只提示，不写剪贴板）。
- 失败时变量区标题下显示失败步骤与错误，并注明「空 = 失败前未写入」；失败轨迹行第二行直接列出解析后的参数与已输出值。
- 试运行面板高度默认 220，拖顶部把手（中间那道短横）可调（140–460，双击把手回默认），松开后把「占中栏高度的比例」记进 `ui.json` 的 `EditorRunPanelRatio`（换窗口大小比例不变）；「展开 / 收起」控制显示。
- 「运行选中的 N 步」拼临时动作：未选中的顶层步骤置 `Disabled` 补位；含分支时压紧，
  但临时路径会映射回原步号，轨迹里的 `#N` 仍对得上编辑器。
- 关闭编辑器必须 `ProgramRunner.Stop()`，否则试运行会在窗口消失后继续动键鼠。

## 7. 保存、脏检查、自动存盘

- 打开时 `CaptureBaseline()` 快照（名称 / 图标 / 说明 / 变量表 / 步骤 JSON）；关窗比对，脏就三选一
  （保存 / 不保存 / 取消）。
- 「保存」走与「确定」同一个 `Commit()`；校验不过就 `e.Cancel` 留在窗口里。
- 「确定 / 取消」都用 `CloseWithResult`：不是 `ShowDialog` 打开的窗口没有 `DialogResult` 可设，直接
  `Close()`。否则 `InvalidOperationException` 被宿主的全局异常处理吞掉，按钮看起来就是「点不动」、
  只有标题栏 ✕ 能关（录制宏时 `Hide()` 过模态窗口就会变成这种状态，见 `docs/macros.md`）。
- 自动存盘：每 10 秒写 `cache/editor/<id>.json`，只有在磁盘上已有 `action.json` / `<id>.json`
  的动作 / 子动作才存；恢复是灌回编辑器、仍算脏，恢复前 `PushUndo("恢复自动存盘")`。
  提交 / 取消 / 关闭各路径都要 `ForgetAutosave()`。
- 同一个动作 / 子动作只开一个编辑器（`Views/SingleEditor.cs`）：已开着就拉到前面并返回 `null`（按取消处理）。
  键：`action:<Id>` / `draft:<files 路径>` / `subaction:<Id>`；新建动作各自有 Id，仍然各开各的。
- **新建动作先分配 Id**（`ActionEditor.Show` 里 `ActionRegistry.NextId()`）：编辑期框选 / 选图 / 粘贴的图
  才能落进 `actions/<id>/files/`，保存时这个 Id 直接被沿用。代价是「不保存」关窗要删掉本次新建的
  `files/`（`DropSessionFilesRoot`），崩溃残留由 `ActionStore.SweepEmptyActionDirs` 在启动 / 每天维护时移进 `trash/`。
- 动作说明写在变量页名称下方，进 `Snapshot()`；悬停提示用 `BindingRef.Detail`，菜单 / 日志仍用 `Describe`。

## 8. 模板块

空动作时中间显示「从模板开始」（`ActionTemplates` 四条）：点一下追加到末尾 + 补变量声明。
模板就是普通步骤（进撤销栈、能拖动 / 删除 / 试运行），没有第二套模板引擎；必须「点完就能跑」。

## 9. 步骤文本

右键「复制为文本」/「粘贴步骤（文本）」与 `Ctrl+Shift+C / V`；格式见 [actions.md](actions.md) 第 7 节。
普通 `Ctrl+C / V` 仍是内部步骤剪贴板，两者别混。

## 10. 键鼠回放横幅

按 `MacroAction.IsMacro` 判断：显示数据摘要 / 回放参数 +「重新录制」「键鼠回放设置」。
只有**组合动作**里的那一步（含「转换为组合动作」过来的键鼠回放）才走这里；作为简单动作时编辑开
`SimpleActionDialog`，不进三栏编辑器。
重录用票号写回那一步的 `data`；关窗时若仍在重录先 `MacroRecording.Stop(force: true)`。

## 11. 硬约束

- 1000 行以上窗口按职责拆 `partial`，主文件只留字段 / 构造 / 窗口事件。
- 任何结构性改动先 `PushUndo`；所有校验只有 `TrySave()` 一条路径。
- 不要在编辑器里直接写动作（走 `ActionWrites`）；不要直接写配置（走 store）。
- `ValueField` / `StepFormView` 单文件 < 300 行，新方法放对应 partial。
