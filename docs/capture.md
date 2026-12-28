# 截图 Pro

一句话：**覆盖层框选 → 标注 / 识别 → 完成动作；历史、贴图与所有窗口都在宿主进程。**

## 1. 入口与分流

只有两个入口：

- `CaptureSession.TryCapture(...)`：交互覆盖层；`selectionOnly: true` 时退化成「只取一块区域」（参数框选用）。
- `CaptureSession.CaptureDirect(area, source, scenario)`：直接抓一块，不弹覆盖层。

它们按进程身份分流：宿主本地跑；执行器走 `CaptureBridge`（`capture.run` / `capture.direct`），
没连上或出错就地降级。**成品图不跨进程传**：调用方要图就传 `wantImage`，宿主存 `cache/screenshots/` 只带路径回来。

- **截图前默认不收起 LTools 自己的窗口**（面板 / 悬浮 / 贴图要能被截进去）。只有编辑器发起的截图
  （`RunSource.Editor/SubAction`）和参数框选才收（`hideOwnWindows`）。
- 提示卡片 / 运行指示器用 `ToastService.SuppressForCapture()` / `RecordingIndicatorWindow.SuppressForCapture()` 收起。
- 出口是三态 `CaptureExit`（捕获 / 取消 / 交给录屏）。「交给录屏」返回 null 但不是取消，调用方要看 `exit`。

## 2. 覆盖层

`Views/CapturePro/CaptureOverlayWindow.*` + `Features/CapturePro/CaptureDocument` + `SelectionShape`。

- 40% 黑遮罩；选区形状四档：矩形 / 折线 / 曲线 / 自由绘制（枚举顺序照上游，快捷键轮换 = 下一档）。
  曲线 / 自由绘制走向心 Catmull-Rom；自由绘制松手前 RDP 化简。外接框用 `SelectionShape.SmoothBounds` 采样算，
  **别用 `Geometry.Bounds`**（会大一圈，导出多透明边）。圆角只对矩形生效。
- 多块选区：加 / 减；拖动只动命中的那一块（按它自己的框钳位置），按住 Space 才整体挪；
  外接框每次按并集重算。
- **改框（八个把手）**：四边 + 四角都能抓（`SelectionSet.HandleAt`，整条边按 8 DIP 容差判定，
  角优先于边）；框内 = 拖动移动，框外超过容差 = 重新框选。圆角外那四个空角与减区挖掉的洞只让
  「移动」失效，**边 / 角把手不受影响**（圆角选区的角把手本来就落在圆角外面）。
  最小尺寸是 `MinSize`，拖过头原样退回（不翻面、不出现 0 / 负宽高），吸附与网格仍走
  `RebuildSnapLines` 那一套。拖动中 Esc 只取消这一次调整（回到按下前），没在拖时 Esc 才是退出截图。
- 智能选区：靠截图吸附（`SnapProbe` / `SnapTree`）——**懒下钻**，只沿光标那条支路逐层展开并缓存；
  跨进程取树走 raw COM 缓存请求（`UiaSnapSource`，一层一次调用）。别退回「进窗口就 BFS 整棵树」。
  UIA 没回来 / 读不到要写「识别控件中…」/ 具体原因，不能静默。
- 背景不透明度 / 背景模糊 / 版面压缩都在**移动参数条**上（设置页那张卡已经撤掉）：
  不透明度 + 模糊在预览里就能看见（选区形状外那一圈铺的是（糊过的）底图，与导出共用同一份 `SelectionStyle`）；
  版面压缩只影响导出尺寸，覆盖层会报一句「导出 812×640（原 1024×640）」。
- 光标是单独一份快照（`CursorCapture` + `CaptureDocument.DrawCursor`），预览与导出共用这一处合成；
  移动参数条上的「显示光标」+ `` ` `` 只切「这一张画不画」，不再去隐藏系统光标。
- **指针形状**：鼠标本身的十字用自绘的准星（`CaptureCrossCursor`：1px 白线 + 一圈黑描边、热点在正中、
  按显示缩放各烘一张，照上游的 `crosshair_cursor_image`）。系统的 `Cursors.Cross` 是纯黑细十字，
  压在选区外那层 50% 的压暗蒙层上根本看不见。移动 / 形状 / 画笔这些工具、以及全屏画布与「屏幕选字」
  都用这一张；选择和文字工具仍是系统的箭头 / I 形。
- 「重新截图」是原位重抓：只换底图，保留选区 / 标注 / 撤销栈 / 样式；作废旧像素上的二维码 / 打码 / 智能选区结果。

## 3. 标注

`Features/CapturePro/Annotations.cs` 有 19 种标注：画笔、形状、箭头、直线、折线、文字、序号、马赛克、滤镜、
聚光、测距、测角、括号、气泡、放大镜、荧光笔 / 荧光块、水印、橡皮（点选 / 矩形 / 画笔）、自动打码（滤镜）。
构造统一走 `MarkFactory`，样式在 `MarkStyles` / 各 `*Style`。

- 撤销 / 重做是快照栈（内存 50，历史落盘 20）。
- 多选标注（「选择元素」）：空白拖动 = 框选（相交即命中，`MarkMarquee.Hits`），Shift 拖 = 加选，
  点空白 = 清空；单击命中一条 = 只选它。选中集合只画**一个统一外框**（`MarkGeometry.GroupFrame`），
  八个缩放手柄仍只给单条（整体缩放没做）。拖任一选中项 = 整组平移，松手走
  `CaptureDocument.MoveMarks`，整批只占一个撤销位。
- 自动打码复用 `AutoFilter*`，识别范围 = 当前选区（编辑窗是整张图）。
- 文字就地编辑；序号自动递增；水印 / 放大镜参数在工具栏参数行。

## 4. 工具条

- 默认布局照上游 `defaultPositions()`：10 格（选择 ｜ 形状 ｜ 括号 / 测角 / 测距 / 直线 / 箭头 ｜ 画笔 ｜
  放大镜 / 聚光 / 荧光 ｜ 文字 ｜ 气泡 / 序号 ｜ 滤镜 ｜ 橡皮 ｜ 水印）。
- 最前面是**拖动把手**（六点图标，18 宽 + 4 间距，照上游 `kDragHandleWidth`）；整条工具条仍然能拖，
  双击空白处复位。把手不是按钮，不参与工具切换。
- 把手后面是「**移动**」和「**选择元素**」两格（照 Snow Shot 的 Move / Select elements）：
  移动只拖 / 改选区、不点选标注（双击仍照常完成截图）；选择元素才点选 / 框选标注。
  两者之后才是「选择」那条竖线（`select-separator`）。切任何工具都会退出移动模式。
  **选区整框的拖动归「移动」**（框内拖动 = 挪整框，压暗的阴影上也能拖）；「选择元素」的框内空白拖动
  是框选标注，不再兼着挪选区。
- 一格 = 一个按钮 + 悬停二级条；按钮露 position 的最后一项，点它就是当前工具，**不循环切换**。
- 完成动作是「叠」不是「组」：每叠只露最后一项，悬停弹整叠；只有「取消」前有一条竖线。
  默认顺序：录屏 │ 贴图 / 实时贴图 │ 识别（文字 / 表格 / 文档 / 二维码 / LaTeX / Markdown / HTML）
  │ 识别并翻译 │ 长截图 │ 打印 / 快速保存 / 另存为 │ 更多 ｜ 取消 │ 复制。
  识别那一叠的其它动作只是同一个结果窗的页签（`overlay.ResultTab`）。
- 完成动作布局存 `configs/ui.json` 的 `CaptureActionGroups` / `CaptureActionHidden`；历史默认原文
  （更早的「识别 + 二维码」与上一版「识别叠在最左」）只用于把没改过布局的老配置迁到当前默认，
  用户动过就保留。
- 布局存 `configs/settings.json` 的工具条段；老配置只迁移「上一版 17 格默认原文」，用户动过就保留。
- 参数条是 `WrapPanel`，被窗口宽度夹住时换行；控件照上游样式行（`STYLE_BUTTON_SIZE` = 28 那一档，
  这里图标格与文字胶囊都取 26）：胶囊 26 高 / 12 号字、色板 18（选中套 2px 蓝环）、步进按钮 22、
  文字框 28（13 号字），组与组之间是 1×20 的竖线（两侧 5），只有两边都有参数时才显示
  （`RefreshParamSeparators`）。
- **枚举参数用图标，不用文字**（照上游样式行）：形状（矩形 / 椭圆 / 菱形 / 气泡）、描边（实线 / 虚线 / 点线）、
  笔触（干净 / 手绘 / 涂鸦）、填充方式（无 / 实心 / 斜线 / 交叉）、线型（直线 / 曲线）、画笔（普通 / 压感）、
  对齐、序号徽标、箭头类型与杆型、放大镜连接、橡皮模式都是 26 的图标格（图标 18，选中浅主色底 + 主色图标），
  名字进 ToolTip；圆角那格用「圆角图标 + 数字 + − +」（宽度 / 字号仍带文字标签）。
  单位、数字写法、滤镜类型这类「文字比图标好认」的仍是文字胶囊。
- 三块面板（工具 / 样式参数 / 移动参数）都按内容收宽并**右对齐**（照上游每行 `Qt::AlignRight`）：
  参数条比工具条宽时向左伸，右边缘始终和工具条齐平；工具条那排不会被撑出一条空白。
  末尾不留悬空的分组竖线（`RefreshParamSeparators` 只认可见的参数格）。
- 工具格与「完成动作」的激活态 = **主色实心 + 白图标**（照上游 `setScreenshotToolPaletteButtonActive` 的
  `Solid`）；第二行样式胶囊仍是浅主色底 + 主色字（tonal），两者别混。

## 4b. 移动参数条

`CaptureToolbar.Move.cs`（外观）+ `CaptureOverlayWindow.Move.cs`（接线）。只在「移动」工具下露出，
打开覆盖层就停在移动、这条常驻（设置里开了「记住上次工具」且上次是绘图工具时直接进那个工具，
上游 `activateRememberedDrawingTool` 也是这样）；选任何绘图工具就收起、换成该工具的样式参数条。

顺序与分组照上游 `createMoveActionFamily`：

1. **加选区 / 减选区**：点一下武装，下一次拖 / 画就是加区 / 减区（Shift / Alt 拖动同义）；用一次就解除，
   Esc / 换工具也解除。没有选区时只能是加区。
2. **四种区域形状**（矩形 / 折线 / 曲线 / 自由）：28×28 图标单选，落 `CaptureSelection.RegionType`；
   顶部那条文字形状条已经撤掉（不再有两套入口）。
3. **紧凑布局 / 布局间距 / 背景不透明度**：紧凑是开关，后两个是「图标 + 数字」按钮
   （点数字归零、滚轮 ±1、悬停弹出滑杆；不透明度那格的滑杆里还有第二行「背景模糊」）。
4. 分组竖线之后：**显示光标 / 重新截图 / 显示二维码**。
5. 再一条竖线：**物理像素 / 逻辑像素**（信息条单位）+ **隐藏选区信息条**。

状态只有一个来源：覆盖层把值打包成 `MoveBarState` 推给工具条（`UpdateMoveBar`），工具条只显示、
只抛事件；读写落在 `SelectionStore` / `OverlayUiSettings` / 文档。

## 5. 信息条与取色卡

- 选区信息条：坐标、宽高、圆角 / 效果宽、比例锁与预设；只读信息 + 改数字，不放完成动作。
  光标 / 重新截图 / 二维码 / 单位 / 隐藏这条的开关都在**移动参数条**上（照上游）。
- 取色 / 坐标卡跟着光标（选择与取色工具下），11×11 源像素按 12 倍最近邻放大 + 坐标 + 色带；
  显隐时机由 `screenshot_ui/color_picker_display_mode` 决定；光标在工具条 / 信息条 / 输入框上时收起。
- 色值写法只有 `ColorText`（hex / 无井号 / rgb / hsl / hsb；8 位一律 `#RRGGBBAA`）。取色弹窗
  （`CaptureColorDialog`）有 S×V 板、色相条、透明度条、格式下拉与输入框。

## 6. 结果窗

`Views/CapturePro/CaptureResultWindow.*`：页签 = 文本 / 表格 / 文档 / 二维码 / Markdown / HTML / LaTeX。

- 成品图 = 选区原图铺满 + 按行盖底色 + 文字按原位画回（`OcrImageRenderer.Render(..., includeSource: true)`）。
- 「原文预览」默认在右侧内嵌一栏（可拖），可弹出成小窗；能 1:1 就 1:1（宽度够左右并列，否则上下）。
- 无边框窗自己量边 / 角改尺寸；最大化铺满工作区（不用 `WindowState`）；`ShowInTaskbar` 必须为 true。
- 表格页是唯一一套可编辑表格（`CaptureTableGrid`）：单击进编辑、Tab 折行、合并 / 拆分 / 撤销 / 右键菜单。
  - 测量幂等：列宽 / 行高由纯逻辑 `TableGridMetrics` 从基础列宽重算（视口变窄能缩回、单列 88..360 夹取），不在旧列宽上只增不减；视口宽度由 `TableScroll.ScrollChanged` 的 `ViewportWidthChange` 合并同步，不再 `UpdateLayout()` 强排。
  - 渲染缓存：主题画刷 / 画笔冻结缓存（`Loaded` / 首次 `OnRender` / `OnDpiChanged` 刷新），单元格 `FormattedText` 按文本 / 粗体 / 字号 / DPR / 最大宽高缓存（上限 4096），并按 `ScrollViewer` 视口裁剪只画可见行列。
- 原文预览 / 窗口重排：`ReplanPreview` 幂等合并为单次 `Dispatcher.BeginInvoke(Loaded)`；`ApplyPreviewPlan` 按最终窗口内容区一次算对 pane，`SetPaneSide` 同侧同尺寸不重复写布局；`OriginalPreviewView.SetImage` 同图同缩放不重置手动缩放 / 平移，`RefitIfFitted` 只在「适应窗口」态重算；属性无变化不写。窗口最小化取消画布在途工作、还原恢复，关窗释放排版槽 / 回填 / 预览队列。
- 翻译 / 排版 / 标点是结果窗内的工具条；在线翻译的服务（OpenAI 兼容端点 / 微软免费）/ 端点 / 模型 / 密钥 / 超时 / 并发上限 / 语言 / 断行与显示项全在
  「设置 → 连接 → 翻译配置」那一张卡片里（`ConfigHelper.Translation.cs`），结果窗只留一个齿轮按钮跳过去
  （`ConfigHelper.OpenTranslation`）。没配时点「翻译」给一句可读的提示（并提示可切换到微软免费），不弹空窗、不报栈。
- 翻译服务（`TranslationProviders` + `Features/CapturePro/TranslationClient.cs` 分发 `ITranslationProvider`）：
  - `Provider` 默认 `openai`（既有配置缺键按 `openai` 归一化，不写迁移器）：OpenAI 兼容 `/chat/completions`，端点与模型都填才算配好。
  - `microsoft-free`：Edge 浏览器翻译端点 `POST https://edge.microsoft.com/translate/translatetext?to=…&isEnterpriseClient=false`
    （源语言非 auto 时加 `from`），JSON 字符串数组，无 Authorization / Cookie，不伪造 UA（只带诚实的 `LTools/<版本>`：
    真机实测端点拒绝没有 User-Agent 的请求，但接受 LTools 标识），复用共享 `HttpClient`；
    `zh-CN→zh-Hans`、`zh-TW/zh-HK→zh-Hant`；单请求 ≤1800 字符 / ≤50 条，长行按段落 / 句末 / 空白切分并保留分隔拼回；
    非 2xx 按状态映射（429 提示限流并交调度器退避，401/403/解析失败提示切换服务）；无流式，整条返回。
    不复制扩展内嵌 key、不读 Edge Cookie / token；不做跨厂商静默回退，失败只报错并提示切换。
- 翻译管线（P5，`Features/CapturePro/TranslationSession.cs` + `TranslationClient.cs` + `TranslationStream.cs`）：
  - 按 P4 版面分析产出的**翻译单元**（段落 / 行）调度，默认并发 **4**（`Translation.Concurrency`，OpenAI 1–16 / 微软免费 1–8，
    设置页「并发上限」）；相同文本单元合并成一个请求（去重），跨会话结果按「服务 / 端点 / 模型 / 源语言 / 目标语言 + 源文本」
    缓存（`TranslationCache`，LRU 512），配置或源文本变化即不命中；贴图配置指纹同样含服务。
  - 每个单元优先 `stream=true` 走 OpenAI 兼容 SSE 增量解析（`data:` 行、`[DONE]`、`delta.content` 字符串 / 分段数组、
    忽略 `reasoning_content` 与空 delta、跨 chunk UTF-8 字节安全、错误 chunk / 非法 JSON 记失败）；
    解析失败或端点不支持流式时对**同一单元**回退一次非流式请求（不会整页重发）；端点直接回非流式 JSON 也照常解析。
  - 失败按 `TranslationFailure` 分类：超时 / 网络 / 408 / 5xx / 429 指数退避重试（500ms 起、上限 8s、单单元最多 3 次尝试），
    429 尊重 `Retry-After` 并**停派**新单元、保留已完成，冷却后自动恢复；限流时有效并发自动减半（最低 1），
    连续成功后再逐步恢复到配置值；401/402/403 鉴权失败不重试且停止派发；其余失败只把该单元标 `Failed`，不影响其它单元。
  - 流式增量后续按 **33ms**（`TranslationPublishIntervalMs`，照上游 `screenshotTranslationUpdateTimer`）合并发布到画布；
    **首个 delta 不等待节流、立即发布**（P7 实测首 delta 到画布 ≤50ms）；
    同一译文层只换文本 / 状态，保留译文层 `OcrPlanSlots` 与底图缓存（`CaptureOcrCanvas.SetTranslation` 只在换层结构 / 换底图时取消旧任务并换代际），
    只重算内容 / 目标框变化的行；失败单元描红并可点击单独重试，工具条「重试失败 (N)」重试全部失败单元（只重发失败单元）。
  - 切回原文**保留会话、译文与进行中状态**（流式继续在后台收），再切回译文立即复用已有结果 / 继续流式，0 网络请求；
    目标语言、端点 / 模型 / 断行配置或源文本 / 排版变换变化才取消在途并让会话失效（旧代际回调丢弃）；关窗取消全部在途。
  - 长任务取消（P7）：`CaptureRecognize.Run`（解码后 / OCR / 估色前）、`OcrPalette` 遍历、`OcrTextLayer.Build`、
    `OcrBackfillRenderer` 栅格化都带 `CancellationToken`；结果窗关窗、贴图退出文字层 / 换图 / 关窗取消在途识别与回填。
  - `TranslationSessionSnapshot`（完成 / 失败 / 待派发 / 流式中 / 状态）与 `TranslationIncomplete` / `TranslationFailedCount`
    供 P6 导出与 P7 验收判断部分失败 / 未完成状态。
  - 配置字段 `Translation.Provider`（默认 `openai`；`microsoft-free` 微软免费）与 `Translation.Concurrency`（OpenAI 默认 4 / 1–16，微软免费默认 4 / 1–8）已进 `Config/Translation.cs`、`ConfigFieldRules`、`LTools.example.json`、
    设置页「翻译服务 / 并发上限」控件与 `TranslationStore.Save`（无迁移器，旧配置缺键按默认值归一化）；`docs/ai.md` 无新增可写字段说明。

## 6b. 复制与「图片文件也放剪贴板」

设置项 `ExportSettings.CopyImageFile`（磁盘键 `copyImageFileToClipboard`，默认关），设置页在
「截图输出 → 保存行为 → 复制截图时把图片文件也放进剪贴板」。

- 效果：复制时剪贴板里同时有图片（PNG / CF_DIB）和文件（CF_HDROP）。资源管理器 / 聊天软件粘贴出文件，
  图库软件仍读到像素。
- 勾了「执行完自动保存」：写一份到「图片」目录，与自动保存共用**同一份**文件（照 Snow Shot）。
- 只勾复制文件：写一份到 `cache/clipboard/`（24 小时 / 最多 200 份，写入前顺手清理），不污染图片文件夹。
- 覆盖入口：截图覆盖层复制、长截图复制、贴图复制、直接截屏、内置「截屏」的整屏 / 前台窗口 / 固定区域、
  图片编辑器复制、拼图复制、采集历史与查看大图的「复制图片」。写文件失败不影响图片本身进剪贴板。
- PNG / DIB / 文件 / 截图外观与落位元数据必须在**同一次**剪贴板会话里写完
  （`NativeClipboard.SetImageAndFilesWith`），别拆成两次 `SetClipboardData`。

## 7. 采集历史

`Features/CapturePro/CaptureCatalog` → `captures/`：

- 窗口是「左栏分类 + 右侧卡片列表」：左栏一级是**类型**（全部 / 截图 / 识别 / 录屏，互斥、能相加），
  二级只挂在截图下面（复制到剪贴板 / 另存为文件 / 截取当前显示器 / 截取前台窗口 / 贴到屏幕 / 其它）——
  「贴图」是截图的一种完成方式，不能跟类型并列（否则数字加不起来）。行尾数字 = 当前**日期 + 关键词**下的条数，
  计数与筛选共用 `CaptureHistoryQuery.Matches`，所以点进去一定拿到那么多条（`--selftest` 逐行验这条相等）。
  一条都没有的档不占位，当前选中的那行永远留着。
- 日期是快捷档 `全部时间 / 今天 / 最近 7 天 / 最近 30 天 / 自定义…`（`CaptureDatePresets.RangeOf`）；
  只有「自定义」才展开两个日期框（含两端）。早先那个「来源多选」下拉已经删掉——八个勾选框里五个是同一类截图的去向。
- 每条记录存：成品图、整屏底图 `displays/<id>.png` + 屏幕矩形 + 每块屏幕矩形、选区（加 / 减 + 矩形 / 点列 + 平滑）、
  标注与撤销 / 重做栈（`MarkCodec`）、样式、光标快照。
- 卡片与大图是同一组轮播：第一张成品图 + 每块屏一张原始屏幕（从整屏图裁）；箭头 / ←→ 翻张。
  录屏条目的「成品图」就是封面帧（`thumbnails/<id>.png`）：正常录制取抓帧的第一帧，恢复 / 裁剪 / 合并 /
  转格式的成品用 `RecordPoster.Grab` 从文件里取第 1 秒——**每条录屏都要有封面**，没有就写「没有封面帧」。
  封面要**先落盘再发通知**（`CreateRecord` 写图 → 插条目 → `Changed`）：列表一收到通知就去读缩略图，
  晚一步写出来卡片就是空的。反过来，封面确实晚到（先 `CreateRecord`、后 `SaveAssets`）时，窗口不缓存
  「没有图」的那份预览，下一次刷新自己补上，不用手动刷新或重开窗口。
- 「重新编辑」走 `TryReopen`，注入底图 + 选区 + 外观 + 标注 + 撤销栈 + 该屏 DPI 比例。
- 覆盖层里 `,` / `.` 翻历史：`,` 更早、`.` 更新，0 = 刚才这次，两头停住不循环；换进来的是整屏冻结画面，
  并恢复选区 / 外观 / 标注 / 撤销栈。
- 保留策略（条数 / 天数 / 磁盘上限）在 `HistoryPrune`，默认值留在各自 store；删除 / 清空 / 孤儿扫描带上
  `displays/` 与 `cursor/`。
- 备份：`captures/` 对应完整备份 v2 的「采集历史」项（默认不勾；`catalog.json` + 目录内资产整体导出导入，不依赖其它项）。索引损坏或相对路径越界拒绝；索引引用的成品图 / 显示图 / 指针 / 录屏缺失只记 Warnings，导出跳过缺失资产、预览 / 结果提示，`CaptureCatalog.Load` 与 `LoadImage` 安全返回空表 / null，不崩溃（见 `docs/storage.md`）。

## 8. 快捷键

`Features/CapturePro/CaptureShortcutTable.cs` 四张表是唯一来源（覆盖层 / 绘图 / 贴图 / 录屏），
默认值照上游；用户改动只写 `settings.json` 的 `CaptureShortcuts`（缺项 = 默认，空列表 = 明确不绑）。
**别在覆盖层 / 录屏条 / 贴图窗里写死键**：要效果就加表项 + 一个动作，设置窗自动多一行。

## 9. 识别与转换

- OCR 双引擎：PP-OCRv6（超小 / 小随包，中下载到 `ocr-models/`）与 Windows OCR；档位、引擎键与界面叫法只有 `Features/Flow/OcrEngines.cs` 一份。
  全局模型档 `settings.json` 的 `TextRecognition.ModelType`；新建步骤按它预选（`OcrEnginePreference`）。
- 表格识别是独立单元 `screen.table`，取图与 OCR 共用 `ScreenBitmap` / `TableReader`；线检测在 `TableLines`（纯几何可自测）。
- 二维码生成 / 识别走 `ZXing.Net` + `QrCodeAlgorithms`；LaTeX / Markdown / HTML 转换在 `ConversionDocument`。
- 识别几何模型：`Features/Flow/OcrGeometry.cs` 的 `TextQuad` 是识别行 / 词在源图坐标下的唯一几何真值（`order_clockwise` 口径：按 x 分左右两对、各对按 y 定上下，规范化成顺时针 `[TL,TR,BR,BL]`，`Bounds` / `PixelBounds` 只从四点派生）；方向用 `OcrTextDirection`（Unknown / Horizontal / Vertical），置信度带 `Score` 与 `ConfidenceKnown`。`OcrLineBox` / `OcrWordBox` 不再单独存矩形真值；`OcrTextLine` 用 `Quad` + `Direction` + `Score` + `ConfidenceKnown` + `SourceLineIndices`（合并前的源行索引）+ `SourceInkBounds`（源图像素量到的局部 quad 墨迹框，空 = 未测量；贴图恢复时按源图重算，不写入载荷）+ `SourceLineInkBounds`（与 `SourceLineQuads` 对齐的逐源行墨迹框，空项 = 该源行未测量；合并行 / 段落回填按它逐行擦除）+ `SourceLineTexts`（与 `SourceLineQuads` 对齐的逐源行原文，译文换字后仍保留；P3 用它按源行量字号上限）。`OcrLineGeometry.PrepareDetectedLineGeometry` 移植 Snow Shot `prepareDetectedLineGeometry` / `alignSmallTilts`（近水平小倾角行在多数邻域已对齐时拉平，贴边 / 倾角 >5° / 窄碎片保持原样），只替换 quad，不改 `Direction`。
- Paddle 边界与预处理口径：`PaddleOcr.BuildLines` 丢弃空文本、非有限分数与 `score < 0.5` 的行；行分数取 `block.CharScores` 有效字符概率均值（与 Snow Shot `recognition_score` 同口径，不再混用检测框 `BoxScore`），无字符分或任一非有限即过滤；四点先按内容尺寸映回源图并逐点夹到 `[0,width] × [0,height]`。检测输入右侧 / 下侧补到 32 的倍数（四角均值色），超过长边 8192 / 面积 4096² 时先等比缩小，样例 722×182 → 736×192；`GetEngine` 用 `RapidOcrModelSet` 给 tiny / small / medium 统一传 PP-OCRv6 检测 mean/std = 127.5，`BuildOptions` 设 `Padding=0 / ImgResize=0 / LimitSideLen=0 / MinSideLen=0 / MaxSideLen=8192 / WidthHeightRatio=-1 / MinHeight=-1`，RapidOcrNet 不再二次缩放 / letterbox / 加白边（宽扁 >8:1、<30 高、>1600 大图保持 Native 尺寸只补 32 倍数）。`OcrPreprocess` 按精度 320 / 速度 48 下限与宽度 32 对齐规划识别宽度；RapidOcrNet 4.2.0 仍未暴露识别宽度下限 / 右侧补零 / 合批，识别宽度规划目前只作口径基线（后续接入自有 ONNX rec 时再用）。已删除不再生效的检测配置键 `DetectorResizePolicy` / `DetectionProcessing`（模型、校验、设置页、示例 JSON 同步移除）；旧 `settings.json` 里残留的未知键按现有反序列化规则忽略，不迁移、不写回。文本清洗（去换行 / 半全角标点转换）与 Snow Shot 宿主一致，不在 CJK / 数字之间额外插空格；上游 `screenshotocrlayout.cpp` 的 `join` 也只在两侧都非空白、非 CJK、非标点时补空格，worker 原样文本不在宿主侧改写。Windows OCR 只产出轴对齐 quad，方向 `Unknown`、`Score = 0`、`ConfidenceKnown = false`。
- 单次解码：`CaptureRecognize.Run` 经 `RunCore` 只把源图解码一次（`ToBitmap` 直接按 BGRA32 拷贝像素，不再走 PNG 编解码），OCR、文字层估色与二维码共用同一张 `Bitmap`。
- 识别底图（#3034 取舍）：覆盖层识别输入、识别结果窗底图 / 原图预览 / 译文导出用**选区外接矩形**（`CaptureDocument.RenderRectangular` → `CaptureResult.RecognitionImage`，不按圆角裁剪、不加边框 / 阴影）；截图成品导出、复制 / 保存 / 贴图仍按选区形状与特效裁剪（用户取舍，与上游「截图成品也改矩形」不同）。
- 固定样本基线（P4）：`tests/ocr-backfill-samples/` 放 `samples.json` 与指标口径（程序化 WPF 渲染，不入库图片二进制）；`CaptureOverlaySmoke` 的 `ocrbaseline` 段写真机证据到 `%TEMP%\opencode\ocr-backfill-p4\`。B1 对齐后重跑（`v6small`，10 样本、19 golden 行）：行检出 19/19、coverage 1.0000、meanIoU 0.8274（IoU ≥ 0.5 匹配 19/19）、backgroundResidual 0.0000、backgroundStain 0.0000、行底色差最大 0、段落残墨 0.0000、段落色差最大 0、段落合并误差绝对值合计 0（`layout_columns` 2/2、`layout_table` 4/4、`layout_list` 3/3）、长译文溢出 0/19、长译文排版耗时合计 26.45 ms、长译文渲染耗时合计 383.82 ms、渲底耗时合计 134.75 ms（识别合计 2116 ms；耗时随机器负载 / 首次字形预热 / #3110 导出扩展空间分析波动，以 `baseline.json` 当次为准）。长译文对照图在 `long/` 与 `longcompare/`。P4 同时把 `layout_table`（2×2 表格）的 golden `expectedParagraphs` 由 2（行数）修正为 4（每格独立块，与表格单元格规则一致）；翻译、译文交互与性能收尾见 P5 / P6 / P7。
- 版面分析与分组（P4）：`Features/CapturePro/OcrLayoutAnalyzer.cs` 是纯逻辑规则引擎（移植上游 `screenshotocrlayout.cpp`，不依赖 WPF），输出 `OcrParagraph`（文本、`BlockQuad` / 源行 quad、`SourceIndices`、逐源行颜色、`Alignment`、`Direction`、`Kind`、`IsParagraph`）。流程：可合并行判定（横排 / Unknown 轴对齐；竖排、旋转、倾斜、空 quad 原样保留不参与合并）→ 行聚类（同行两截合并、表格前导装饰并入同格）→ 列切分（按 x 投影切列带，跨栏 / 全宽行独立成块；至少两列各出现 ≥2 行才成立列结构，标题 + 右侧单行徽标不会被当成伪双列而把正文宽行误判成跨栏标题）→ 键值 / 多列短行检测（行距紧、存在短标签列时按同行左→右合并，按行带 top→bottom 输出；普通双栏 / 表格仍保留既有列优先阅读顺序）→ 列聚类（横向不重叠竖带；三栏正文不误判表格）→ 表格 / 网格识别（≥3 行、列起点重复、单元格保持独立块不跨列合并；`TableItem` 对数字 / 状态文本放宽词数 / 长度 / 宽高比，且不把小数点当句末）→ 区域聚类（按最近引用行打分，列区域按同一水平带从左到右排阅读顺序）→ 段落合并（行距 / 行高差 1.45 倍 / 行宽突变且换列保护 / 水平重叠与左边距 / 首行缩进 / 句末标点与大写开头 / 同行有并列徽标的短标题与后续正文分离 / 短行后比正文行距明显更松时分离（标题 / 按钮）/ 样式切换（颜色亮度差 ≥30，或短标签行与相邻行墨迹高度比 ≥1.22）/ 条目间空隙（行距 > max(0.45 × 行高, 常规行距 + 0.25 × 行高) 且新行是短行或上一行收句 / 新行大写开头）/ 短标签后接宽正文（标签宽 ≤ 行高 × 7 且 ≤ 正文宽 × 0.55）各自独立 / 列表续行缩进 / 独立短标签与网格短词隔离；英文补空格、CJK 不补空格、断词连字符去掉）。列表记号与 `ConversionDocument.StartsListItem` 共用一份口径（项目符号 `-*+•·●▪–—` + 空白，或 `1.` / `1)` / `1、` 编号），行首记号不并入上一段；内嵌连续编号列表按行拆项。`OcrTextTransform` 的 smart 排版与 `TranslationLayout.Prepare` 的智能合并都只调用这一份分析（旧 0.75 行高 / 1.6 倍高差启发式与重复分组已删除），段落保留 `SourceLineQuads` / `SourceLineTextColors` / `SourceLineInkBounds` / `SourceLineTexts` / `SourceIndices` 给 P2 回填、P3 排版、译文替换与导出复用。翻译智能合并按同一份分析把「换行且同一句 / 段」的行合成一个单元（标题 / 徽标 / 按钮 / 列表项 / 表格单元格 / 键值左右列 / 多栏 / 时间线每条时间与正文不误合并），屏幕显示、复制与导出共用同一套单元，不保留逐行切碎路径。Snow Shot v1.9.3 新请求用 `line2para` 段落模型分组后走 `mergeOcrParagraphs`（几何版 `mergeOcrLayoutImpl` 只作旧存档恢复），LTools 不接模型，用上面的几何 / 样式规则对齐时间线 / 列表 / 多条目观感（条目间空隙与样式切换分开时间 / 元信息小字与正文，同一正文折行仍合并）。
- 背景回填（P2）：`OcrBackfillPlanner` 优先把 `SourceInkBounds` 映射回源图后按短边 ×15% 夹 2–6px 再 +1px 外扩（无墨迹框回退 quad；逻辑像素，DPR 无关），避免检测框比实际字形大 2–3px 时把表格线 / 进度条等紧邻背景整块擦掉；有 `SourceLineQuads` 的合并行 / 段落按各源行擦除：优先用对齐的 `SourceLineInkBounds` 映射回源图再外扩，无墨迹框的源行回退对应源行 quad，不再整段铺满，保留行间进度条 / 虚线引导线 / 表格线（`OcrLayoutAnalyzer` / `OcrTextTransform` / `TranslationLayout` 传递该列表；贴图恢复时 `OcrTextLayer.WithMeasuredSourceInk` 按 `SourceLineQuads` + 源图逐行重算，不写载荷）。`OcrPalette` 按 OKLab 细分箱 + 4 种子两步均值漂移 + 观测代表色估背景（纯黑与近黑不混色；`captionPanel` 认紧贴 OCR 框的字幕底板；花底 / 照片按外圈亮度范围、字色方向分族、核心覆盖率与沿字轴边缘证据判字），逐源行估字色（段落代表色取有效且面积最大的源行，不取首行）；`TextColorSampleQuad` 在估字色前沿短轴两端各收 0.5px，避开 RapidOcrNet 检测框外沿与下采样振铃暗边（同图灰色副标题恢复 `#68686F`；WorkBuddy / Token 的红褐偏色上游同图同样存在，按上游口径接受并记录）。纯色回填知道字色后用 `sourceInk` 排除贴近字色的内部样本（如粗白字盖住大半框，剩余样本 ≥1/8 才替换）。文字最终颜色按 **3.0 对比度**判：纯色底用 sRGB 相对亮度保留读得清的原字色、否则在黑白中选对最不利背景对比更高的一端；模糊底按实际渲染底图 4×4 网格采逐行亮度范围（`OcrLuminanceRange` / `SampleBlurRanges`）同口径回退。`OcrBackfillRenderer` 是屏幕 `CaptureOcrCanvas` 与导出 `OcrImageRenderer` 共用的底图渲染（`background_fill` 与合并段落永远纯色，`blur` 普通行走 `OcrBlur` 降采样高斯，`DeviceSigma = 8 × max(1, DPR)`，再叠 50% 容器底色；纯色最后按行序覆盖）。屏幕在后台准备整张底图并按源图 / 几何 / 颜色 / 尺寸 / 模式 / 样式 / DPR / 容器色缓存（`OcrBackfillCacheKey`）；导出传当前 DPR，与屏幕同一口径，不再逐行裁块模糊或固定 1 像素比。
- 排版引擎（P3）：`Features/CapturePro/OcrTypography.cs` 是纯逻辑引擎（不依赖 WPF，度量注入 `IOcrTextMeasurer`，自测用确定性假度量），输出源图像素坐标下的 `OcrLayoutPlan` / `OcrLayoutLine`（每行文本、quad 投影矩阵、字号、字距、行距、对齐、颜色、源行槽位、溢出 / 扩展标记）；屏幕画布、导出图与译文 `TranslationLayout.ReplaceTexts` 共用同一份计划。按源行槽位与均衡宽度折行（首行缩进 / 行距节奏 / 左中右对齐从源行几何推断，逐行取 `SourceLineTextColors` 代表色）；`OcrTextLayer.Build` 在估色前先做 `OcrLineGeometry.PrepareDetectedLineGeometry` 近水平拉平；单行原文用源图墨迹框 `SourceInkBounds` 与 WPF glyph 墨迹宽 / 高双约束取 min 定字号（`OcrTextMetrics` 带 `InkLeft` / `InkTop` / `InkBottom`），垂直居中到源行墨迹中线、左对齐源墨迹左，字距按上游 `expandSourceLine` 以 1/64px 向下取整撑满源行宽（源行不设任意 em 上限，译文保留 0.12em 限幅）；多行 / 译文仍用源行槽位度量（合并段按逐源行原文 + `SourceLineInkBounds` 以源行宽度加权中位定字号上限；短尾源行会把字号压到理想行高 65% 以下时放弃槽位，改按整段宽度重排并回到代表色；CJK 混合换行按字间断开且收尾标点不落行首），放不下时最多 16 次二分缩字到 6px 下限；最小字号仍放不下允许段落向下扩展，受图片边界与相邻段 / 磁贴内容间隙（`ExpansionGap = 1`）约束，仍放不下标 `Overflowed = true` 并保留完整可复制文本，**不做静默裁剪**（旧固定 82% 行框高 / `FontSize` 路径、`PushClip` 裁剪与 `OcrTextLine.FontSize` / `OcrTextLayer.FitFontSize` / `OcrTextTransform.MedianBaseFont` 已删除）。竖排逐字成格（拉丁 / 半角旋转 90°，竖排标点换兼容表意形式）与四边投影走 3×3 单应矩阵（`OcrProjection.TryQuadToQuad` / `TryAspectFit` 等价 `aspectFitQuadTransform`）。WPF 适配 `Views/CapturePro/OcrTextPaint.cs` 用带中英文字体族 fallback 的 `FormattedText` 度量、`BuildGeometry` 字形轮廓 + 投影几何绘制（不调用 `DrawText`），字形 / 投影 / 度量 / 画刷各按 LRU 缓存（`OcrLruCache`：字形 256、投影 384、度量 512、画刷 256）；仿射投影把变换直接烘进冻结 `StreamGeometry`，减少缩放 / 平移逐帧变换开销。字重固定普通（上游 `configureScreenshotOcrTextLayout` 也只按 `QApplication::font()` 选字体族 / 普通字重，不按墨迹粗细切 bold；字号由 `max(32, ceil(crossAxis*2))` 起步后按 source row / 墨迹拟合，WPF 侧等价于源墨迹框 + glyph 墨迹双约束），不额外引入 DPI / 缩放字号系数。布局计划只依赖源图像素内容 / 几何，缩放与 DPR 只改变绘制变换，不改变断行与字号；首次打开多行 / 4K 时排版计划与字形预热在后台线程准备，回到 UI 后经 `Dispatcher` 落槽并最多触发一次重绘。画布排版计划用当前层计划槽 `OcrPlanSlots`（原文层 / 译文层各一份，容量恒等于当前层行数，按行索引常驻、不参与 LRU 淘汰，按 `LayoutKey` 精准失效）；切页 / 隐藏 / 最小化只取消在途计划与回填，已完成槽位保留，后台完成回调校验任务身份 / 代际 / 槽位引用与冲突 key，不可见只落槽不重绘；`OcrLruCache` 只继续服务字形 / 投影 / 度量 / 画刷缓存。回填底图单槽（`OcrBackfillCache`，容量 1）。
  - 译文扩展拟合（#3110）：`OcrTranslationSpace` 在源图逐行四条边探测可扩展且不压其它行擦除区的均匀背景（8px 瓦片亮度范围、微弱表格线判定、透明 / 非有限几何拒绝、128px 邻域网格），`OcrTranslationFitter` 按字号最大（并列取离原框更近 / 面积更小）选择候选框；先按等分份额预留，未完成 / 流式单元及直接邻居不借位，完成后更挤的标签按压缩比优先借用邻居未用空间。拟合结果是 `OcrTextLine.TranslationRect`（原 quad 单位坐标，空 = 沿用原框；`OcrTypographyEngine.Plan` 按目标框平移 / 尺寸重排，字号上限仍按原框交叉轴），只由源图 + 行几何 + 译文派生、不写入贴图载荷；结果窗 / 贴图画布、命中 / 选区 / 划选与 `OcrImageRenderer` 导出共用同一拟合，贴图重开按源图重算。
- 翻译管线（P5）：`Features/CapturePro/TranslationSession.cs` 是纯逻辑单元调度 / 状态机（并发默认 4、去重、取消代际、指数退避、429 停派与 `Retry-After` 恢复、鉴权停派、局部失败与单单元重试、LRU 译文缓存）；`TranslationStream.cs` 是 SSE 增量解析器（跨 chunk UTF-8、`[DONE]`、`delta.content`、推理块忽略、错误 chunk）；`TranslationClient.TranslateUnitStreamingAsync` 先流式、解析失败 / 端点不支持流式时对同一单元回退一次非流式。结果窗按 33ms 节流把增量快照发布到 `CaptureOcrCanvas`（同一译文层保留 P3 排版计划 / 底图缓存），切原文保留会话与进行中状态、切回 0 请求；失败单元描红可点击重试，工具条「重试失败 (N)」只重发失败单元；目标语言 / 配置 / 源文本 / 排版变换变化使会话失效。自测见 `OcrTypographyCases` 旁的 `TranslationPipelineCases`（假 HTTP handler + 假单元客户端，不碰外部服务）。
- 译文交互与导出（P6，`Features/CapturePro/TranslationSelection.cs` + `TranslationExportRules.cs`）：
  - 译文层**只读但可交互**：`CaptureOcrCanvas` 支持划选（线性 / Shift 扩展）、双击整行、Alt+拖动或空处拖动框选、`Ctrl+A` 全选、`Ctrl+C` 复制选中；IBeam 光标 + 选区高亮，缩放 / 平移 / DPR 下按 P3 排版计划命中（横排 / 竖排 / 四边投影 / 段落折行）不漂移；流式增量重排后 `TranslationSelection.Clamp` 夹回合法范围，文字变短 / 变少不越界。原文选区（`OcrTextEditModel`）与译文选区（`TranslationSelection`）各自保留、互不覆盖；切原文再切回同一译文层仍保留译文选区，换层 / 新会话才清。不提供直接编辑译文。
  - 原文 / 译文各自保留视图 / 快照 / 选区；`Translation.OriginalImage`（译文画进原图）**默认改为 `true`**（`Config/Translation.cs`、`LTools.example.json`、`ConfigFieldRules`；显式保存的 `false` 不被覆盖，不写迁移器）。
  - 导出 / 复制图片规则（`TranslationExportRules`）：**只有全部翻译单元完成**才允许「复制译文图」/ 保存 / 导出图片；进行中、部分失败、取消时拒绝并给出原因（缺几个单元 / 可重试），部分失败保留重试入口（工具条按钮 / 画布点击标红单元）。文本复制可复制选区，否则复制当前已完成 / 可见译文；缺失单元时明确提示（「还有 N 个单元未完成或失败」）。
  - 划选命中与坐标换算（B4）：`Features/CapturePro/OcrCanvasCoordinates.cs` 集中文档（源图像素）↔ 画布 DIP ↔ 屏幕物理像素换算（`Zoom` / DPR / 画布原点）；`Features/CapturePro/OcrSelectionHitTest.cs` 统一源文字层与译文层的命中 / 夹取 / 选区文本抽取，均以同一份最终 `OcrLayoutPlan` 为准（计划落空回退源行 quad + 最近字符）。`CaptureOcrCanvas` 的鼠标按下 / 移动、Shift 扩展、双击整行、译文层事件、失败单元命中、`SelectionBounds` / `TranslationSelectionBounds` 与 `BringIntoView` 全部走同一换算；拖出画布 / 失焦由 `HitTestClamped` 夹到最近行 / 字符并在 `OnLostMouseCapture` 收尾，避免卡住。修复前源文字层鼠标事件把画布局部 DIP 直接当源图像素传给 `HitTest`，`Zoom ≠ 1` 时命中与光标错位（译文层此前已手动除以 `Zoom`）；旧 `TranslationHitTest` 已删除。自测 `CaptureProSuite.OcrSelection.cs`（合并行 / 多列同一行 / 缩放 DPR 偏移 / 字符中心 / 行首尾 / 框选 / 双击整行 / 跨行拖动 / Shift 扩展 / 复制与选区一致）；真窗口 `CaptureOverlaySmoke` 的 `result` 段（真鼠标多 zoom、合并行左右列、译文选区、拖出画布释放安全）与 `pinocr` 段（贴图 `_zoom / _scale` 非 1 时单击 / 拖动命中）、`PinSmoke` 的贴图文字层 B4 断言。
  - 自测：`CaptureProSuite.TranslationInteraction.cs`（选区抽取含多行 / 竖排 / 投影 / 段落 / 框选 / 夹取、完整性规则与提示、`OriginalImage` 默认 / 归一化、`PinRecognitionPayload` 往返 / 指纹 / 大小限制、`PinTranslationState` 状态机）；`CaptureProSuite.OcrV192.cs`（OKLab 近黑 / 字幕底板 / 花底 / 字色排除、3.0 对比度与模糊亮度范围、译文扩展空间 / 拟合 / 邻居 pending / 导出与命中、矩形识别底图）；真窗口冒烟 `CaptureOverlaySmoke` 的 `result` 段（译文可选可复制、未完成禁图片导出、部分失败重试、新默认）、`b5merge` 段（GitHub 卡片样例 6 行 → 4 个翻译单元：假流式增量 → 正文合并整句原位重绘 2 行 → 划选 / 复制选区与全选 / 导出图 / 切原文保留会话；证据写到 `%TEMP%\opencode\ocr-parity\b5\`）与 `b6timeline` 段（时间线卡片 13 行 → 10 个翻译单元：标题 / 4×(时间小字 + 正文) / 链接，假流式 → 各单元原位重绘 → 圆点与竖线保留 / 导出 / 切原文 / 复制全部；证据写到 `%TEMP%\opencode\ocr-parity\b6\`）。
- 性能、DPI 与全量回归（P7）：
  - 取消令牌覆盖 `CaptureRecognize.Run`（解码 / OCR / 估色前）、`OcrPalette` 遍历、`OcrTextLayer.Build`、`OcrBackfillRenderer` 像素栅格化；结果窗 `_recognizeCts` 关窗取消，贴图 `_ocrCts` 在退出文字层 / 换图 / 关窗 / 失败时取消。
  - 缓存口径：画布当前层排版计划槽（原文 / 译文各一份，容量 = 当前层行数，不参与淘汰；`OcrPlanSlots.Count/PopulatedCount` 不随历史图片增长）、回填底图单槽 1、翻译缓存 LRU 512、字形 256 / 投影 384 / 度量 512 / 画刷 256；换图 / 关窗走 `CaptureOcrCanvas.ReleaseCaches`，50 张图切换后槽位 / 缓存计数归零不累积。真窗口 `CaptureOverlaySmoke` 的 `resultidle` 段覆盖 67 / 128 行计划槽常驻、切表格取消、表格幂等测量与渲染缓存、预览合并重排与手动缩放保持；`pinocr` 段覆盖贴图 67 行文字层退出 / 切回复用与 `ReleaseCaches` 归零。
  - `CaptureOverlaySmoke` 的 `perf` / `matrix` 段写真机证据到 `%TEMP%\opencode\ocr-backfill-p7\`（临时证据，不入库）：4K 24 行长行首次回填后台完成、UI 心跳最大阻塞 ≤50ms；真 WPF 缩放 / 平移帧工作 p95 ≤16.7ms；本地假流式端点首请求客户端开销 ≤100ms、首 delta 到画布 ≤50ms；DPI 100/125/150/200 × zoom 0.5/1/1.25/2 断行 100% 一致、字号比例误差 ≤0.1%、缩放重新栅格非位图拉伸、暗色主题与长文 / 4K 导出正常。

## 10. 与上游（Snow Shot）的口径

- 1:1 只算「同一操作得到同一结果」；平台差异（Windows 与 macOS 权限、系统 API）不算偏差。
- 上游有、LTools 没有对应能力的键不注册（贴图旋转翻转 / 动图播放 / 打印 / 调整大小 / 销毁 / 批量拼图、云上传），
  不给按了没反应的键。
- 截图只有 GDI 一种实现；录屏是 WGC 优先、GDI 回退（见 `docs/recording.md` §2），
  `api_mode` 这一项两边都不落成下拉。
- 详细的逐项对照随代码维护在 `docs/capture.md` 本节与 `tests/CaptureOverlaySmoke` 的断言里，不再单独维护外部对照表。

## 11. 验证

- `LTools.exe --selftest --filter capturePro`（几何 / 像素 / 序列化 / 快捷键表 / 工具布局 / 标注往返）。
- `tests/CaptureOverlaySmoke` 的段（`behavior` / `drawing` / `regiondrag` / `smart` / `recapture` / `result` /
  `historydisplay` / `picker` / `tray` / `nav` / `pinocr` / `pinrecognition` / `pintranslate` …），全量约 10 分钟。
- 真机：125% / 100% 缩放、带指针截图、Esc 退出确认、另存 PDF、长截图间隔。
