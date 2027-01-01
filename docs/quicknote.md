# 速记

一句话：**`速记/<分类>/<创建日> <标题>.md` 是唯一真源；预览只是派生，图片放在同名 `.files/` 目录。**

## 1. 数据

- 目录 `AppPaths.NotesDir`；扩展名只在 `NoteRepository.Extension`（`.md`）一处。
- 文件名 = `<yyyy-MM-dd> <标题>.md`；分类为空 = 默认分类；`Save` 自动建目录。
- 旧默认分类 `未分类/` 由 `MigrateLegacyDefaultCategory` 一次性改名成 `默认分类/`（附件夹一起搬，不丢笔记）。
- 旧 `.txt` 由 `MigrateTxtToMd` 在启动与打开窗口时一次性改名（被占用的下次重试并提示），**不做双读**。
- 列表摘要 `NoteRepository.Snippet`：跳过与文件名重复的标题行、去 Markdown 记号、最长 60 字、只读前 4 KB。

## 2. 窗口

`Views/QuickNote.xaml`：分类下拉、搜索、笔记列表、标题、正文、Markdown 工具行、预览切换，状态栏右侧是保存状态与「保存」。
- 正文的通用编辑辅助在 `Views/Controls/EditorEditRules.cs`（纯规则，进 selftest）与
  `EditorEditing.cs`（AvalonEdit 接线：ASCII 自动配对 / 成对退格、Enter 缩进与空括号展开、Tab 多行缩进、
  行操作、换行符推导、单次撤销组），Markdown 专用书写辅助 / 工具按钮表在 `MarkdownEditing.cs` 与
  `MarkdownToolbar.cs`；与文本编辑器共用一份，别再各写一套。工具行只放共用按钮，「保存」不进共用按钮表。
- 速记正文标题行右侧有本地「配对」复选框（`AutoPairCheck`，默认开，只作用于当前窗口、不写配置），
  控制自动配对与成对退格；缩进 / Enter 不依赖它。速记是 Markdown 专用编辑器，保留历史 **2 空格**缩进：
  在 `InitializeBodyEditing` 里显式设 `BodyBox.Options.IndentationSize = 2`，规则统一从该选项取宽度。
  新增行沿用文档现有行分隔符（LF→LF、CRLF→CRLF；空文档或尚无分隔符时默认 CRLF）。
- 状态栏右侧 = 保存状态短文案（`SaveStateText`）+「保存」按钮（`SaveButton`），预览时也在；窗口最小宽度 600，
  是让 Markdown 工具行一行放得下的下限。

- 打开着的这篇被别的程序改了（资源管理器 / 编辑器 / 脚本直接写文件）：`Views/QuickNote.Watch.cs` 里一个
  `FileSystemWatcher` 看着 `速记/` 整棵树，事件先过 300ms 静默期（一次写入 + 改名只算一次），再刷分类 /
  列表并处理当前笔记（`HandleDiskChange`）：
  - 本地没有未保存改动：静默换成磁盘版本，光标按行 / 列、视口顶部那一行都保住；不弹提示、不抢焦点。
  - 有未保存改动：**不覆盖**，弹一次「重新载入 / 保留我的」；选「保留我的」后状态区写「磁盘已更新」，
    保存时再走既有的 `StaleOnDisk` 确认。同一版磁盘正文只问一次，不反复弹。
  - 当前这篇被外部删除 / 改名 / 移走：干净时清空编辑区并在状态栏说明；有未保存改动时问「保留我的 /
    关闭这篇」，保留后保存按原文件名重新写出一份（不会把删除写成空文件）。
  - 自己保存写出的变化也走同一条处理：正文与编辑器基于的那一版一致就只刷列表，不回灌、不自激。

- 第一次打开分类下拉默认选「全部」（跨分类列表，每行显示分类标签）；在「全部」里保存不会把视图强行切走。
- 退出时把当前分类记到 `ui.json` 的 `QuickNoteCategory`，下次打开恢复；分类已删 / 改名时回落到「全部」。
- 列表支持多选（`SelectionMode=Extended`）：`Ctrl` 点选、`Shift` 连选；`Ctrl` / `Shift` 点击只调整选择，不改编辑器内容。
- 右键任意一行：「移动分类 ▸ 移到「分类」」把这一行（已选中时整组）搬到目标分类，明细走 `NoteActions.Move`
  （附件夹与正文里的相对链接一起搬）；「删除…」按当前选择删，确认框写明条数（单条与批量同一口径：硬删，连附件夹）。
- 列表立即跟随写结果：移动 / 删除后重扫分类与列表，正在编辑的那篇跟着新路径（不重启）。
- 「打开速记」不是开关：窗口没开就打开；开着但不是**系统前台窗口**（最小化 / 被别的窗口盖住 / 在别的显示器但没焦点）
  就提到前台；只有它已经是前台窗口时才关闭。判定只认 `GetForegroundWindow`（`WindowFront.IsForeground`）；
  有模态框开着时按「在前台」处理，只提到前台，不连带关掉弹窗。

- 默认**不置顶**；标题栏图钉翻转后经 `TopmostChanged` 写回 `ui.json` 的 `QuickNoteTopmost`。
- `ShowInTaskbar="True"`（无边框窗没有任务栏按钮时，最小化后会留在屏幕左下角）。
- 不画系统阴影（`Win32.TryDisableWindowShadow`），别另加 `DropShadowEffect`（会丢 DWM 圆角）。
- 双击列表某行把焦点拉回正文；`Ctrl+Del` 才删速记。

## 3. 编辑

- 正文是 AvalonEdit，Markdown 源码；高亮定义按主题现拼（`MarkdownHighlighting`，不落 `.xshd`）。
- 正文显示行号；空正文的占位文字按 `TextArea.TextView` 的原点对齐正文起点（行号栏右边），
  不能按编辑器左边缘摆——压在行号栏上就是「正文错位」（第一行占位和后面输入的字不在一条竖线上）。
- 编辑辅助（`QuickNote.Editing.cs`）：通用部分与文本编辑器共用 `EditorEditing` / `EditorEditRules` ——
  自动配对（ASCII `() [] {} "" ''`、选区包裹、跳过右半边、成对 Backspace，受「配对」开关控制）、
  Enter 自动缩进 / 空括号展开 / 闭括号行反缩进、Tab / Shift+Tab 单行与多行缩进（按 `Options.IndentationSize=2`）；
  Markdown 专用部分走 `MarkdownEditing` —— Enter 续列表 / 引用、空项退出、Ctrl+B/I/E/K、一行工具栏
  （按钮 `Focusable=False`，不抢选区）。一次手势（空括号展开 / 多行缩进 / 配对等）合并为单个撤销单元；
  IME 组字期间（`Key.ImeProcessed` / 非空 `TextComposition`）不接管配对或续行。
- `Ctrl+S` 与状态栏的「保存」是同一个入口（`SaveCurrent`）；改正文 / 标题标脏，按钮换成主色实心可点，
  按钮左侧文案写「未保存」；保存成功清脏，按钮换成次要样式且不可点，文案写「已保存」。
  状态只由 `NoteSaveState` 算一次（样式键 / 可点性 / 文案都从它派生），别在别处再判一遍。
  按钮与文案位都是定宽，文案换长度不推着按钮左右跳。
- 只靠快捷键、界面上没有单独入口的动作：预览里 `Ctrl+F` 查找、焦点不在正文时 `Ctrl+V` 粘图 / 粘文本、
  `Enter` 续列表与引用、`Tab` / `Shift+Tab` 缩进、`Esc` 关查找条或退出预览。
  `Ctrl+Del` 另有右键「删除…」入口，不算只靠快捷键。

## 4. 图片附件

`QuickNote.Attachments.cs` + `NoteRepository`：

- 存到与笔记同目录的 `<笔记名>.files/`，正文插**相对路径**；路径含空格 / 括号时用 `<…>` 包起来。
- 粘贴认三种剪贴板形态：DIB / Bitmap、只有 `PNG` 注册格式（浏览器「复制图片」）、图片文件的 `FileDrop`。
  只看 `Clipboard.ContainsImage()` 会漏。
- 右键「粘贴」走 `PasteMenu_Click`（有图存附件、没图才贴文本）；**别用 `ApplicationCommands.Paste`**。
- 预览里也要接住粘图：落盘后重渲染并保住滚动位置。
- 改名 / 换分类时 `.files/` 跟正文一起搬；删笔记连目录一起删；新笔记未保存时先放 `.draft-<时间戳>.files`，
  维护时清掉超过 7 天的。
- 冗余清理只有 `NoteRepository.CollectAttachmentGarbage`：没有同名 `.md` 的夹子 / 正文没引用的图**只搬不删**
  （进 `trash/`，保留 30 天，设置 →「回收站」里能看到并彻底删除）；非图片与 `.draft-*` 不碰。
- **触发时机**：每天最多一次（`state/quicknote-maintain.txt` 记上次时间）。宿主启动、常驻期间每小时检查一次到期；
  速记窗口开着时顺延（编辑中的正文还没落盘，判断「有没有引用」会误搬刚粘贴的图），窗口关闭后再补。扫描途中窗口被打开也会停下；
  正在写速记（`ltools.note` 的 `write` 操作）时同样跳过这一轮。`trash/` 由数据根维护每天清（见 `docs/storage.md`）。

## 5. 预览

- `Ctrl+P` 切只读预览：`MarkdownRender` 把 Markdig AST 映射成 FlowDocument，每块 `Tag = 源码行号`。
  文本编辑器的 Markdown 格式同样支持 `Ctrl+P` 开关预览（非 Markdown 不处理；焦点在源码 / 查找框时都生效）。
- 预览里的双击是普通**文本选词**（RichTextBox 自带），不切回源码；源码 / 预览只由 `Ctrl+P` 或「预览 / 编辑」按钮切换。
  文本编辑器的 Markdown 预览同一口径：双击只选词，取消底栏「预览」勾选或再按 `Ctrl+P` 回源码编辑。
  别在 `PreviewBox` 上再挂双击处理器——那会和选词抢同一手势。
- 选区透明度不要设 1（否则选区色把字盖住，看起来「选不中」）；预览里点另一条笔记仍停在预览。
- 编辑 ↔ 预览切换按**源码行号**对齐滚动位置（`TopSourceLine` / `TopPreviewLine`），别按比例；
  切回源码只滚视线、不搬插入点。
- 预览里 `Ctrl+F` 查找条：`Collect` 一次走完每个 `Run`；命中用自绘 Canvas 高亮（WPF 无焦点选中不画出来）；
  Enter / Shift+Enter 下一个，Esc 先关查找条再退预览。

## 6. 动作单元

- 速记相关的动作单元归「LTools 功能」分类，统一为模块单元 `ltools.note`，按 `operation` 区分读写操作（默认 `read`）。
- `ltools.note` 的 `write` 操作：方式 = 新建 / 追加。追加先找目标（`target` → 同分类最近一条 → 新建），
  `stamp` 时插入时间标题，换行跟随旧正文。
- 追加到表格：旧正文以表格收尾、新内容又从表格行开始时只换行、不空行（空行会终止 Markdown 表格，
  下一次追加还会再补一份表头）；带 `stamp` 时不续行（时间标题本身就得独占一段）。
- 脚本 / 动作单元写完，宿主会通知已打开的速记窗口（见 §7）；面板磁贴连点几次，表还是一张。
- `Images` 参数把图片复制进 `.files/` 并改写正文（出现原路径就原地换，没有就补末尾）；
  源图缺失抛 `ActionErrors.Precondition`。「截图 → 写速记」必须带 `Images`。
- `ltools.note` 的 `read` 操作：取最近修改的一条；没匹配只是 `found = false` / `count = 0`。
- `ltools.note` 的 `list` 操作按分类 / 关键字列出（新的在前，带摘要与路径）；`get` 操作按标题或路径
  精确读一篇，找不到只是 `found = false`——这两个在执行器里直读同一批文件。
- `ltools.note` 的 `open` 操作打开速记窗口并定位到某篇；`move` 改标题 / 换分类（附件夹与正文
  相对链接一起搬）；`replace` 整篇换正文；`delete` 硬删（连同附件夹）。
  目标一律「标题或路径」：绝对路径 / 带分隔符 / `.md` 按文件找，其余按标题（忽略大小写）找最近修改的一条。
  `get` / `move` / `replace` / `delete` 的 `target` 必填，`open` / `write` 可选。
- 薄封装只有 `Features/NoteActions.cs` 一份（动作单元与「速记」取值器共用）。

## 7. 归属

- 窗口与 `速记/` 的写者在宿主：`QuickNote.Toggle()` 在执行器只发 `note.toggle`；
  `ltools.note` 的 `write` 走 `note.write`，`open` 走 `note.open`，`move` / `replace` / `delete` 走 `note.edit`
  （宿主 `NoteHost`）。转出去后宿主报错就直接抛、不回退。宿主收到 `note.toggle` 后投到 UI 线程，
  按「是否系统前台窗口」决定唤起还是关闭（见 §2），钩子回调不碰 WPF。
- `ltools.note` 的 `read` / `list` / `get` 两边各读同一批文件；改 / 删 / 打开走宿主是因为写者与窗口都在那边。
- 宿主写完速记（`ltools.note` 的 `write` / `replace` / `move` / `delete` 操作）会通知已打开的速记窗口：
  `NoteHost` → `QuickNote.NotesChanged` → `QuickNoteWindow.ApplyExternalChange`。
  这份通知与窗口自己的文件监听汇到同一个 `HandleDiskChange`：没有未保存改动就换成磁盘版本（列表一并刷新）；
  有未保存改动时**不覆盖编辑器**，问一次「重新载入 / 保留我的」，保留后按钮旁文案写「磁盘已更新」，
  `Ctrl+S` 前再确认一次（取消 = 盘上内容原样留着）。两条入口按内容比对去重，自己保存不会回灌。
- 建目录 / 迁移跟宿主启动跑，附件维护每天一次（窗口关闭后才跑），执行器启动不再初始化速记。

## 8. 验证

`--selftest --filter note`（含分类归属、批量选择集合、前台判定、预览双击不再跳转、保存按钮三种状态的样式 / 可点性 / 文案）
+ `tests/QuickNoteSmoke`（210+ 条，含外部直接改 / 删 / 改名 / 连发写入的实时监听、光标与滚动保留、保存不回灌、
  右键移动分类、多选批量移动 / 删除、保存按钮在最小宽度下的位置与点一次真写盘）
+ `tests/NotePreviewSmoke`（滚动位置）。
中文输入法组字仍需真机。
