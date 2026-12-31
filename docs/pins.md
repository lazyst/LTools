# 贴图、全屏画布、悬浮工具条

一句话：这三样都是**置顶、不抢焦点**的工具窗，窗口在宿主；键盘靠全局钩子转过来。

## 1. 贴图

- 数据：`pins/pins.json`（**格式版本 2**，`PinStore.FormatVersion = 2`；记录带 `Recognition` 识别 / 翻译载荷）+ `assets/<id>.png` + `thumbnails/`；`PinStore.Maintain` 跟宿主启动跑。旧格式版本（高于当前版本或字段对不上）按空表 / 丢弃处理，不写迁移器、不认旧别名。
- 窗口：`Views/CapturePro/CapturePinWindow.*`——查看 / 缩放 / 拖动 / 改尺寸 / 透明度 / 点击穿透 / 收顶部 /
  分组 / 文本与 OCR / 实时贴图 / 导出 / 菜单 / 快捷键。
- **缩放 / 平移**（纯计算只在 `Features/CapturePro/PinMath.cs` 的 `ZoomTo` / `FitView` / `FitZoom` / `PlaceWindow` / `ClampPan`）：
  - **窗口不超出工作区**：普通贴图窗口尺寸 = 内容尺寸 × 缩放，但夹在窗口所在显示器的工作区内（`FitView`）；
    放大到工作区上限后窗口不再变大，改为在窗口内平移内容（`_pan`，`ClampPan` 夹在 `[view-content, 0]`），
    四边都能拖到；缩小到装得下时窗口回到内容尺寸、内容居中。新贴图出场与拖放替换也按同一上限落位
    （工作区按贴图所在显示器算，见 `PinClipboard.WorkAreaDipFor`）；`auto_resize_window` 关掉仍是 100% 贴出，
    超出部分靠平移看。
  - **锚点不漂**：滚轮缩放按 `PinSettings.ZoomModes`（默认 `mouse_position` 光标位置；四角 / 中心可选），
    菜单 / 快捷键 / 中键重置按窗口中心；`ZoomTo` 一次算出窗口左上角 / 尺寸与平移，保证缩放前后锚点下的
    图像点在屏幕上不动。窗口被工作区边缘夹住时用平移补偿；内容装得下时顶到屏幕边缘会贴边。
  - **范围与档位**：10%–400%，滚轮按 `PinSettings.ZoomStepPercent` 的整数档走（`NextZoom`），不透明度才是
    Ctrl / Shift+滚轮。右键「缩放」显示当前百分比 + 「适应窗口」+ 100% / 50% / 200% / 400%（当前项打勾）；
    窗口标题与悬停提示也带当前百分比。
  - **实际尺寸同步**：窗口请求的尺寸同时受工作区和系统最大跟踪尺寸（`AllowedView`）约束；
    `SizeChanged` / DPI 切换 / 系统夹取把真实 view 压小时，按实际 `ActualWidth/Height` 重夹 `_pan`
    （`ClampPan`），内容小于窗口时始终居中；缩略图按当前 83 DIP 方块重算居中，标注覆盖层保留临时铺满整图的尺寸路径。
  - **历史恢复**：`CapturePinManager.RestoreCore` 不直接赋值 `Width/Height`，而是用图像原尺寸算 100% 基准、
    按记录里的窗口尺寸反推缩放（`PinMath.RestoreFrame`），重算窗口尺寸 / 落点 / 平移后再显示，
    旧记录里超过当前工作区的尺寸与落点会一起夹回工作区。
  - **拖动手势**：局部显示或普通贴图内容超出窗口时，默认拖动 = 平移内容；装得下时默认拖动仍是移动窗口。
    `Ctrl`+拖动普通贴图 = 拖出文件，局部显示里 = 移动窗口（既有手势）。平移夹取与缩放不改变内容：
    复制 / 另存 / 拖出 / OCR 始终用原图像素（`ComposeContent`），不是显示缩放后的尺寸。
  - **拖动以物理像素为基准**：`CapturePinManager.BeginMove` 记下参与贴图（单张 / 多选 / 整组）的物理矩形
    `WindowPlacement.PhysicalRect`；`DragTo` 用 `GetCursorPos` 物理增量，`MoveBy` 用
    `PinMath.VirtualDesktopPhysical` + `ConstrainGroupMove` 夹整组、`KeepVisible` 按光标所在屏缩放换成物理留白
    （`PinMath.KeepVisiblePixels`，100% 屏 = 40px），每帧 `WindowPlacement.MovePhysical` 挪窗口；
    WPF 自动把 `Left/Top` 更新成落点所在屏 DIP，`EndMove`/`Sync` 仍按 DIP 落 `pins.json`、历史与剪贴板。
    不再用窗口 `TransformFromDevice` 把光标折成 DIP；跨异 DPI 多屏拖动不跳变 / 漂移，拖回起点物理位置精确复位。
    多选 `Ctrl` 移动门槛（4 DIP）与抖动采样按缩放从物理位移折回 DIP（`PinMath.DipFromPixels`，100% 与原值一致）；
    拖动中 `DpiChanged` 不重排，松手后补 `ReflowForDisplay`。
  - **点击穿透控制栏移动按钮**：`PinClickThroughBar` 的 `MoveStarted / MoveMoved` 传物理光标像素；
    `OnClickThroughMoveStart` 记贴图物理矩形、`OnClickThroughMove` 调 `WindowPlacement.MovePhysical`，
    抬起仍 `Sync`，锁定提示与控制栏几何（`SyncClickThroughGeometry` 的 DIP + 实时 `WorkAreaOf`）照旧。
    恢复 / 替换 / 快捷键 / `View.PlaceWindow` 等其它调用点仍用 `PinMath.VirtualDesktop`（主屏缩放 DIP 口径），
    与新物理拖动不冲突；不另建第二套显示器模型。
  - 标注覆盖层只能按物理像素 1:1 铺整张图：进标注前临时退出取景框 / 缩略图并回到 100%、窗口临时铺到内容全尺寸，
    取消或标完回到受工作区约束的普通视图。
- **局部显示**仍是固定取景框（尺寸不跟缩放走），和普通贴图共用同一套 `ZoomTo` 锚点 / 平移夹取；
  「适应窗口」把 `FitZoom` 算出的比例交给 `SetZoom`（装得下不放大）。
- **缩略图模式**（双击 / 右键菜单 / 快捷键，`SetThumbnail`）：
  - 窗口变成固定 83×83 DIP 的方块（`PinMath.ThumbnailSide`），整张图按原比例完整放进方块并水平 / 垂直居中
    （`PinMath.ThumbnailShotRect`，显式设 `Shot` 的尺寸与 Canvas 偏移、`Stretch=Fill`，不靠 `Image` 的
    `Uniform` 自己塌缩贴到左上角）；四边留白均匀，不出现单边黑条。
  - 底色遵守 `Checkerboard`：透明图 / 图自带圆角阴影边框时铺棋盘格，其余（含缩略图里的不透明图）铺统一底色；
    不再因为进入缩略图就把棋盘格强制收起。
  - 缩略图里拖动 = **移动窗口**（与普通贴图一样吃 `BeginMove/MoveBy` 的工作区夹取、多选 / 成组 / 抖动），
    不再被内容超出误判成「平移内容」而拖不动；双击、右键菜单、快捷键都能在缩略图与正常视图间切换。
    与局部显示、点击穿透、显示文字、收顶部互斥。
  - **落位锚点**：双击进入缩略图时以**双击那一刻的屏幕 DIP 位置**作为 83×83 缩略图中心
    （`SetThumbnailAt` ← `PinMath.ThumbnailTarget`，再 `PlaceWindow` 夹进所在显示器工作区）；
    右键菜单 / 快捷键 / 批量等拿不到明确点击点的入口（`SetThumbnail(bool)`）用当前视觉窗口中心。
    退出（双击缩略图或 `SetThumbnail(false)`）忽略传入锚点，以当前缩略图中心原地展开普通视图
    （`PinMath.NormalTarget`，按工作区夹取），尺寸与中心都不跳。
  - 正常 ↔ 缩略图是约 200ms 的平滑过渡（`PinMath.ThumbnailTransitionMs` + `InOutCubic` 缓动，
    `InterpolateThumbnailFrame` 同时插值窗口框与窗口内图像框）。**过渡期间顶层窗口不逐帧改尺寸 / 位置**：
    宿主窗口固定盖住起止窗口并集（`PinMath.ThumbnailHost`），`Surface` 固定成基准普通视图布局，
    由 `CompositionTarget.Rendering` 跟随渲染帧驱动 `Surface` 与 `Shot` 的两层 `MatrixTransform`
    （`ThumbnailSurfaceMatrix` / `ThumbnailShotMatrix`，图像不被窗口非等比变形压扁），圆角随缓动插值；
    阴影窗（开启时）走 `PinShadowWindow.FollowStage`：固定宿主几何、只变换模糊矩形，不逐帧重建 Effect。
    收尾时用 `Win32.SetWindowPos` 一次性提交最终顶层几何（避免 WPF 逐属性改尺寸露出「窄条 / 挪位」残帧），
    期间由不抢焦点、鼠标穿透的 `PinTransitionCoverWindow` 在最终矩形上短暂盖住最终帧快照，
    等主窗把静态布局刷稳后收起；随后 `Surface` / `Shot` / `Frame.CornerRadius` / 棋盘格 / 底色 / 阴影 / 悬停 chrome
    全部恢复为原静态口径。过渡中重复切换从当前插值帧改道、开始拖动 / 改缩放等先落到最终态再继续，
    关窗取消过渡并连带关闭遮罩窗；纯几何 / 缓动 / 矩阵与宿主并集在 `PinMath`，`--selftest` 有断言。
- 关闭的贴图**记录还在** `pins/pins.json`（受 `PinnedHistoryStore` 的保留策略管，默认 30 天 / 200 条），
  所以既能「恢复上一张」，也能在「贴图管理」里列出来批量贴回。
- **贴图管理页**（2026-12-02 改版，与「采集历史」同一套骨架）：页头（标题 + 条数，右侧文字样式 / 刷新 / 清空）、
  日期快捷档（全部时间 / 今天 / 7 天 / 30 天 / 自定义）+ 来源筛选、左栏**分组**、卡片网格、分页。
  左栏的分组来自 `pins.json` 里出现过的 `Group`，**关掉的贴图也算**，所以「66」不会因为最后一张关掉就消失；
  行尾数字只吃日期 + 来源（换分组时数字不变），点一行就是「只看这一组」。
- **分组只是「显隐开关 + 组内叠放顺序」**（`PinGroups` / `PinStackOrder`，窗口左上角挂组名徽标）：
  「分组 → 只看某组」把别的组藏起来（不是关掉），组内后来贴的排最前，拖动顺序会记住。
  它**不是**一整套可以一键贴上 / 收起的东西——最后一张属于该组的贴图关掉后，组名会从菜单里消失
  （`CapturePinManager.Forget` 清空组；记录里仍留着 `Group`）。
- 想把一整组的图贴回来：`贴图管理` 里那几条记录一直在（受「贴图历史」保留策略管），
  勾选后「批量贴到屏幕」（要求同一分组，按记录里的位置与尺寸贴回），或单张「贴回」；
  只想恢复最近一张可用快捷键「恢复上一张关闭的贴图」（默认 `Ctrl+F3`，也登记为内置功能
  `ltools.pinRestoreLast`）。贴回来之后组名会重新出现在「分组」菜单里。
- 内容身份 `PinContentIdentity`；重复贴同一张可以合并 / 复用。
- 拖出为文件走 `PinDragExport` + `%TEMP%\ltools-drag`；复制缓存 `cache/pin-copy`，清理保留 30 分钟内的。
- 无焦点窗口的快捷键：先在同一张贴图上点一下（`PinShortcutRoute.Engage`）且指针还在上面才响应，
  否则会吞掉用户在别的程序里打的 W/A/S/D/L。匹配在执行器（影子 target），命中后经
  `capture.window pinShortcut` 转回宿主执行。
- **右键菜单的「点外关闭」靠执行器的鼠标钩子发现、宿主判定**：贴图是 `WS_EX_NOACTIVATE`，菜单 popup
  拿不到「窗口之外」的鼠标捕获，WPF 那套点外部关闭永远不触发（用户报过「只能点图片关」）。
  现在菜单开 / 关推给执行器（`pin.menu` → `HookMirror.Pin`），钩子在菜单开着时把每一下按下的**坐标**
  送回来（`pin.menuClick`），宿主 `CapturePinManager.CloseMenuOnClick` 判「这一下是不是给了菜单」再关。
  贴图窗口与收顶部隐藏手柄的物理矩形另走 `pin.overlay`（`PinMenuMirror.ApplyOverlay` → `HookMirror.Pin.WindowRects`），
  供鼠标中键弹出让路；与菜单开 / 关分开更新、互不覆盖。
  判定用真实窗口（`MenuGeometry.HoldsPoint`：矩形命中 + `WindowFromPoint` 点下面是菜单自己）——
  只按矩形算，菜单被别的窗口压住时会永远认为「点在菜单里」，菜单再也关不掉（用户报过：点 OpenChamber
  关不掉）。**别再改回 UI 线程轮询 `GetAsyncKeyState`**：快一点的单击会被漏掉，也看不出点给了哪扇窗。
- **显示文字**（`CapturePinWindow.Ocr.cs` + `Features/CapturePro/PinOcr.cs`，照 Snow Shot 的
  `show_text_recognition_results`）：右键 →「显示文字」才识别，**贴图不自动识别**（不预取、不建设置项）；
  识别结果留着，退出再进不重跑。
  - 文字层 = **原图作底 + 每行填充 + 重画的文字**（上游 `OcrPresentationMode::BackgroundAndText`），
    不是白纸页；悬停整行淡高亮、拖选/全选与复制同系统文本选择。
  - **双击一行 = 选整行并直接复制**（上游 `mouseDoubleClickEvent` 就是「选整行 + 复制」），贴图不抢焦点，
    这是最快的取字路径。
  - **关闭「显示文字」= 纯原图**：文字层收起、选区清空、复制 / 标注工具条收起，任何位置都不再
    拦截鼠标；拖动 / 滚轮缩放 / 右键菜单照旧。识别结果留着，再点「显示文字」秒开（不自动识别，不预取）。
  - 右键项勾选 = **文字层当前真的铺着**（`PinOcr.Menu(phase, active).Checked`），与识别缓存是否 `Ready` 分开：
    缓存留着可秒开，但已关闭时菜单不勾、文案仍写「显示文字」，再次点击重新铺出。
  - **已画注记在关闭态仍可见**：只铺一层不接鼠标、不参与选中的标注覆盖层（`CaptureOcrCanvas.SetAnnotationsOnly`），
    不产生选区 / 工具条，也不影响拖动 / 缩放；再开「显示文字」照常可划选、复制、标注。
  - 识别结果**只在「显示文字」文字层里可划选**（不再有第二个「始终可划选」设置口径）。
  - 文字层、划选命中与填底都读同一份 `TextQuad`（源图坐标四角点，按 Snow Shot `order_clockwise` 规范化，方向 / 分值 / 置信度随行保存，AABB 只从四点派生）；`OcrTextLine.SourceLineIndices` 保留合并前的源 OCR 行索引，`SourceLineQuads` / `SourceLineTextColors` 保留合并段逐源行几何与字色，`SourceLineInkBounds` 保留与 `SourceLineQuads` 对齐的逐源行墨迹框，`SourceLineTexts` 保留逐源行原文（译文换字后仍供 P3 量源字号上限），`SourceInkBounds` 保存从源图量到的局部 quad 墨迹框（均为派生字段，不写入载荷；贴图恢复时用 `_content` 重新测量 / 逐行重算）。贴图文字层的现有交互不变。划选命中 / 选区 / 复制与结果窗共用 `OcrCanvasCoordinates`（文档↔画布↔物理）与 `OcrSelectionHitTest`（源文字层 + 译文层同一份排版计划），`_zoom / _scale` 非 1 时仍与光标一致，拖出画布 / 失焦由 `HitTestClamped` 夹取并收尾。识别 / 估色 / 回填任务带取消令牌：退出「显示文字」、换图、关窗或失败时取消在途任务（P7）。贴图文字层与结果窗共用 `CaptureOcrCanvas` 的当前层排版计划槽 `OcrPlanSlots`：退出「显示文字」只隐藏并取消在途计划 / 回填，不丢已算好的 67+ 行槽位与回填底图；再进同一张贴图不重新 `Attach`（`IsAttachedTo` 命中复用），0 新计划；换图 / 关窗走 `ReleaseCaches` 归零。
  - 底图回填（P2）：`OcrBackfillPlanner`（优先按 `SourceInkBounds` 映射回源图再外扩短边 ×15% 夹 2–6px 再 +1px，无墨迹框回退 quad；有 `SourceLineQuads` 的合并行 / 段落按各源行擦除，优先 `SourceLineInkBounds`，无墨迹框回退对应源行 quad，不再整段铺满，保留行间进度条 / 引导线 / 表格线）、`OcrPalette`（逐源行估字色 / 按 quad 估背景色：OKLab 细分箱与均值漂移、字幕底板识别、花底方向分族 / 覆盖 / 边缘证据、已知字色时 `sourceInk` 排除粗笔画；估字色采样框沿短轴两端各收 0.5px 避开检测框外沿振铃边，最终字色按 3.0 对比度，模糊底按实际渲染底图逐行亮度范围回退）与 `OcrBackfillRenderer` 和结果窗 / 导出同一条链；画布在后台准备整张底图并按源图 / 几何 / DPR / 样式缓存（`OcrBackfillCacheKey`），就绪后一次铺出，不再逐行裁块模糊。
  - 排版（P3）：贴图文字层与结果窗 / 导出共用纯逻辑引擎 `OcrTypographyEngine` 的 `OcrLayoutPlan`（近水平小倾角行先拉平；单行原文按源图墨迹框 + WPF glyph 墨迹双约束定字号并垂直居中到源行墨迹、字距按 1/64px 向下取整撑满源行宽；字重固定普通、中英 fallback 与上游 `configureScreenshotOcrTextLayout` 一致，不按墨迹粗细切 bold；按源行槽位均衡折行、字号不超源行上限（合并段按逐源行原文 + 墨迹框加权中位；短尾源行会把字号压到理想行高 65% 以下时改按整段宽度重排）、放不下 16 次二分缩字到 6px、再放不下在图片边界与相邻段间隙内向下扩展、仍放不下标 `Overflowed` 且保留完整可复制文本、不裁剪）；竖排 / 旋转 / 四边投影按 3×3 单应矩阵绘制字形轮廓几何，颜色取 P2 逐源行 / 段落代表色并保持同段同色。画布只做 WPF 绘制与命中，排版计划存当前层 `OcrPlanSlots`，字形 / 投影 / 度量 / 画刷走 LRU 缓存，缩放与 DPR 不改变断行与字号。译文在原图上按 #3110 `OcrTranslationSpace` / `OcrTranslationFitter` 拟合扩展框（`OcrTextLine.TranslationRect` 为源图 + 行几何 + 译文派生的单位矩形，不写入贴图载荷），重开贴图时按恢复的源图与 OCR / 译文重新拟合，与结果窗 / 导出同口径。
  - 版面分析（P4 / B5 / B6）：`OcrLayoutAnalyzer` 统一识别层的列切分（至少两列各出现 ≥2 行才成立列结构，单行徽标不产生伪双列）/ 全宽跨栏标题 / 键值同行分组 / 表格单元格 / 独立标签 / 列表项 / 阅读顺序 / 段落语义合并（换行同一句 / 段合并，标题 / 按钮 / 短标签 / 键值左右列 / 多栏不误合并；样式切换（颜色亮度差 ≥30 或短标签行墨迹高度比 ≥1.22）/ 条目间空隙 + 短行 / 短标签后接宽正文分开时间线时间、元信息与正文，每条时间 / 正文 / 链接独立成单元）；smart merge 与翻译分组（`TranslationLayout.Prepare`）共用同一份结果，段落带 `SourceIndices`、`SourceLineQuads`、`SourceLineTextColors`、`SourceLineInkBounds` 与 `SourceLineTexts` 供回填 / 排版 / 命中复用，表格单元格保持独立块、不跨列合并；竖排 / 旋转 / 倾斜 quad 原样保留不参与横排合并。
  - 识别引擎 / 填充样式 / 文字遮罩这些全局项在 `text_recognition` 设置里（`Config/TextRecognition.cs`）。
- **贴图翻译**（P6，`CapturePinWindow.Translate.cs` + `Features/CapturePro/PinTranslation.cs` + `TranslationSelection.cs`，右键「翻译」子菜单 / 快捷键 `Ctrl+T` / `text_translation`）：
  - 入口主按钮随状态机 `PinTranslationState` 切换：`翻译`（没识别先识别再自动接着翻）→ `取消翻译`（进行中，已完成的保留）→ `重试未完成 (N)`（部分失败 / 取消，只重发未完成单元）→ `重新翻译`（完成 / 部分失败；同配置同文本命中 `TranslationCache`，0 网络请求）；另有「显示译文」勾选项（原文 / 译文切换，切回原文保留会话、译文与进行中状态，切回译文 0 请求）、状态行与目标语言。
  - 译文用 P3 排版 + P2 回填画在原图上（`OcrCanvas.SetTranslation(..., onOriginalImage: true, states)`，与结果窗 / 导出共用 `OcrImageRenderer` / 同一套几何）；译文只读但可划选 / 双击整行直接复制 / Alt 或空处框选 / 工具条复制 / 右键「复制所选译文」「复制全部译文」，原文选区与译文选区独立保留；双击行复制该行译文；菜单复制图片 / 另存为 / 拖出在译文未完成或部分失败时拒绝并 Toast 原因（`PinTranslationImageBlockReason()`，`ComposeContent` 未完成不输出译文图），部分失败单元描红可点击重试。
  - 与「显示文字」/ 缩略图 / 局部显示 / 点击穿透 / 收顶部互斥按既有模式：进入翻译先退出穿透 / 收顶部 / 缩略图；退出文字层 / 换图 / 缩略图 / 局部显示 / 穿透 / 收顶部会取消在途翻译（已完成的会话与译文保留，换图时 `ResetOcrCache` 清掉并清载荷）；空识别结果不建会话；关闭窗口取消在途并落盘。
  - 持久化（`PinStore` 记录 `Recognition` 字段 = `PinRecognitionPayload` JSON，`FormatVersion = 2`）：保存 OCR 行（文本 / quad / 方向 / 置信度 / 颜色 / 段落映射）、翻译单元（源文本 / 译文 / 状态 / 目标语言 / 版面处理）、可见视图（`source` / `translation`）与文字层可见状态；**单条载荷上限 256 KB**（`PinStore.MaxRecognitionPayloadBytes`，超限 `ToPayload()` 返回空、`UpdateRecognition` 按空串处理），`EntryBytes` 计入 `Annotations` + `Recognition` 字节。关闭重开 / 历史贴回由 `CapturePinManager.FinishRestore` → `pin.RestoreRecognition(record.Recognition)` 恢复 OCR 缓存 / 标注绑定 / 翻译会话（`TranslationSession` 恢复构造：`Pending` / `Streaming` 归一为 `Cancelled`，不重跑识别、不发网络请求），按 `View` / `Visible` 恢复显示状态（隐藏态仍保留会话，点「显示译文」重新进文字层）。
  - 指纹校验与隐私：载荷带**源图像素指纹**、**翻译配置指纹**（端点 / 模型 / 源 / 目标 / 断行 / 第二目标 / 门槛 / 并发）、OCR 指纹与译文指纹；源图 / OCR 指纹不匹配、载荷损坏或版本不符整份丢弃；配置 / 译文指纹不匹配只丢译文、保留 OCR（`WithoutTranslation()` 回落原文视图）；换图 `UpdateContent` 清空 `Recognition`。载荷只落在本机 `pins/pins.json`（`pins/` 对应备份项「贴图历史」，默认不勾，整体导出导入且不依赖其它项；索引损坏或 Id / 路径非法拒绝，索引引用的图片缺失只在导出 / 导入时记警告并跳过缺失资产，加载器安全返回空图不崩溃，见 `docs/storage.md`；配置指纹只是哈希，不含 API Key / 密钥），不写日志、不上传；文本内容属于用户截图内容，与贴图记录一起受保留策略 / 孤儿回收清理（`EntryBytes` 计入载荷字节）。透明图 / 缩略图 / 多选 / 分组不受影响。
  - 自测：`CaptureProSuite.TranslationInteraction.cs` 覆盖选区 / 导出规则 / `OriginalImage` / 载荷往返 + 指纹 + 大小限制 / 状态机；`ScreenSuite` 覆盖物理像素拖动（虚拟桌面并集、`KeepVisible` 物理换算、`DipFromPixels`、混合 DPI 整组夹取、跨屏位移不累积）；冒烟 `CaptureOverlaySmoke` 的 `pintranslate` 段（本地假流式端点：识别 → 翻译 → 切换 → 划选复制 → 关闭重开恢复原文 / 译文 / 隐藏态 → 配置 / 源图不匹配与损坏 / 超限回退 → 部分失败重试 → 空结果 / 进行中取消 / 关闭安全）；`PinSmoke` 覆盖贴图文字层 `_zoom / _scale` 非 1 时真鼠标单击 / 拖动命中 + 物理成组 / 多选拖动 / `DragTo` 绝对位移 / 夹边留白 / 穿透控制栏物理移动；`CaptureOverlaySmoke` 的 `b5merge` 段覆盖结果窗 GitHub 卡片样例语义合并 / 流式整句原位重绘 / 划选复制 / 导出 / 切原文，`b6timeline` 段覆盖时间线卡片 10 单元分组 / 每条原位重绘 / 时间线圆点竖线保留 / 导出 / 复制 / 切原文。

## 2. 全屏画布

- `Views/CapturePro/GlobalCanvasWindow.*`：全屏透明画布 + 工具条，画笔 / 激光 / 取色 / 文字等。
- 打开时全局快捷键整体挂起、只放行 `ltools.globalCanvas`：状态由 `Core/InputGuard` 持有，
  宿主开关画布时 `SetSuspended`（`input.suspend` 过链路），执行器 `KeyboardHook` 只看 `InputGuard.Suspended && OnlyRef`。
  **别在钩子里读「画布开没开」的本地标记**；宿主断开要 `InputGuard.Reset()`。
- 点击穿透用 `WS_EX_TRANSPARENT | WS_EX_LAYERED`（分层窗口上这一位才是鼠标全透）+ `WS_EX_NOACTIVATE`；
  指针停在工具条矩形上时先摘掉穿透位。判定只有 `GlobalCanvasLayout.MouseTransparent`，16ms 轮询。
  **别用 `WM_NCHITTEST`**（`HTTRANSPARENT` 只在同线程内生效，跨进程不透）。
- 穿透期间 `Window.IsActive` 可能停在 true，判「不抢前台」用 `GetForegroundWindow() != 窗口句柄`。
- 工具 / 撤销快捷键先经 `GlobalCanvasLayout.EffectiveKey` 还原 `Key.ImeProcessed` 里的 `ImeProcessedKey`：中文输入法激活时字母键照样生效；文字输入态仍提前返回，不抢输入法组字。

## 3. 悬浮工具条

- 代码：`Features/CapturePro/FloatingToolbar/`（布局 + 服务 + 存储）。
- 设置项：启用、模式、不透明度（10–100）、落点、全屏隐藏、截图时隐藏、布局。
- 窗口 `WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW` + `ShowActivated=False`；点按钮走 `ActionExecutor.RunRef`，
  与面板 / 快捷键同一条路。模式窗口打开期间要能点：接 `Views/StayClickable.cs`。
- 一叠只露第一个按钮、悬停弹二级条。
- 隐藏规则只在 `FloatingToolbarService`：截图 / 录屏由 `CaptureSession` 调 `SetCaptureActive(true/false)`；
  全屏靠 1 秒轮询前台窗口的 DWM 可见范围，**不要挂 WinEvent 钩子**。
- 布局存内置功能引用，编辑只改「叠的增删与顺序」；新增入口只改 `Catalog` 与默认布局，别在窗口里写死按钮。

## 4. 共同约束

- 三扇窗都不抢焦点、都不参与 WindowSizing 的 `Dialog` / `Main` 夹取。
- 置顶小窗若可能被模态窗口禁用，统一用 `StayClickable`，别靠「等模态窗口关掉」。
- 截图前按 `ToastService` / `RecordingIndicatorWindow` 的作用域收起提示，别让它们进成品。
