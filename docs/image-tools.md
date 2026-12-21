# 图片工具

一句话：编辑、拼图、切图、长截图、PDF、二维码与文本转换都围绕同一份 `CaptureDocument` / 位图，窗口在宿主。

## 0. 入口（2026-12-02 起同源）

三扇窗都登记成内置功能，**名字与顺序只写一份**（`FeatureCatalog`）：

| 功能 | Id | 托盘「截图」子菜单 | 面板「内置功能 → 图片工具」 | 磁贴 / 热键 / 悬浮 |
| --- | --- | --- | --- | --- |
| 图片编辑 | `ltools.imageEdit` | ✓ | ✓ | ✓ |
| 切图 | `ltools.split` | ✓ | ✓ | ✓ |
| 拼图 | `ltools.collage` | ✓ | ✓ | ✓ |

- 托盘菜单由 `FeatureCatalog.CaptureMenuOrder` 生成，面板「内置功能」页由 `FeaturesPageSections` 生成；
  「截图」子菜单在托盘菜单里是一个可移动 / 可删除的整体项（见 [tray.md](tray.md)）；
  新增入口只改这两处，别在 `TrayMenu` 或页面里再写一遍名字。
- 打开窗口一律走 `CaptureWindows.Open`（宿主里直接开、提权进程过链路），见 `docs/architecture.md`。
- 术语只认 `CONTEXT.md`：**拼图**（不是「图像拼接」）、**切图**、**图片编辑**。

## 1. 图片编辑

`Views/CapturePro/ImageEditWindow.*` + `Features/CapturePro/ImageEdit/`。

- **没有顶部工具行**：`CaptureToolbar` 的 `ToolbarMode.Edit` 浮在画布上（锚图片右下，放不下翻到上方 / 左侧；
  用户拖过就保持，双击工具条空白复位），缩放条贴底居中。
- 「平移」是编辑窗专属的第 0 格，只在这个模式建；勾平移或换绘图工具都退出裁剪模式。
- 工具条最前面是拖动把手，把手后面依次是「平移（移动画布）」和「选择元素」两格（与截图覆盖层同一套
  把手 / 分组，见 `docs/capture.md` 第 4 节）；参数条与覆盖层共用 `CaptureToolbar`，尺寸也一致。
- 坐标是图像像素；命中容差按缩放折算（`Slop(dips) = dips / max(0.05, zoom)`），空心形状只命中描边。
- 镜头（缩放 / 平移）走 `CaptureCanvas.View`：**画布元素恒为视口大小**，绘制时推一个矩阵。
  别把元素撑成图片尺寸再套 `RenderTransform`——WPF 会把这种超大可视层裁掉一大块，
  长截图（1920×4000）在编辑窗里只剩中间一小段，看着像「只交了一屏」。裁剪 / 撤销 / 改窗口尺寸
  之后都要重设元素尺寸（`ResizeCanvasToViewport`）。
- 标注构造只走 `MarkFactory`（与覆盖层同一份）。
- 文字就地编辑；裁剪在 `.Crop.cs`；导出在 `.Export.cs`。
- 「复制」与截图覆盖层同一个入口（`CaptureSave.CopyImage`）：勾了「图片文件也放进剪贴板」时，
  图片和一份临时文件一起进剪贴板（`docs/capture.md` 6b）。
- 「识别」把整张底图（不带标注）交给统一结果窗；「自动打码」复用覆盖层的 `AutoFilter*`，
  识别范围是整张图，落普通 `Mark.Filter`。
- 参数条 `WrapPanel` 换行；摆位时 `Toolbar.FitWidth(width)`。

## 2. 拼图

`Views/CapturePro/ImageCollageWindow` + `CollageCanvas` / `CollagePdfTemplateCanvas`，代码在 `Features/CapturePro/Collage/`。

- 多张图按模板排布；背景色走 `ColorText` 的薄壳；可导出 PNG 或 PDF（模板画布负责分页）。
- 「复制」也吃「图片文件也放进剪贴板」：勾上时图片 + 临时文件一起进剪贴板（`docs/capture.md` 6b）。
- 「看原图」复用 `CaptureOriginalPreviewWindow`（与识别结果窗同一个窗口，改它要两边都成立）。

## 3. 切图与长截图

- 切图：`SplitPreviewCanvas` + `Features/CapturePro/Split/`，按行 / 列 / 网格切并导出。
- 长截图：`Features/CapturePro/IScrollStitch`（接口）+ 两个实现：`SnowScrollStitch`（**默认**，
  Snow Shot 的 `snow-stitch-images-c` 原生引擎，`snow_stitch_images_c.dll`）与 `ScrollStitch`
  （C# 净土实现，DLL 不在时回退）。工厂 `ScrollStitchFactory` 按 DLL 能否加载挑一个，
  `AppLog` 里会写「拼接引擎：…」一行，排查时先看这句。`ScrollCaptureHookState` / `ScrollLayout` /
  `ScrollCadence` 仍归抓帧侧；进长截图就开一条 **连续抓帧**的后台流水线
  （`CaptureOverlayWindow.Scroll.cs` 的 `ScrollStreamLoop`）：抓一帧 → 拼一帧，
  周期按实测「抓帧 + 拼接」成本自适应（33 ms 上限，约 20–30 帧/秒）。**抓帧跟滚轮事件完全解耦**——
  滚轮、触控板、拖滚动条、PageDown 都一样，快滚也是每一帧都进拼接器（snow-shot 的
  `ScreenshotScrollingPipeline` 就是这个模型）。
- 原生引擎（`Native/SnowStitch.cs` 是 C API 绑定）包办运动估计（ORB 描述子）、候选打分（SSIM）、
  参考帧合成、分块画布和四方向扩展（上 / 下 / 左 / 右）；实测 1758×798 一帧 **16–22 ms**，
  比 C# 实现快一个数量级，快滚不再漏段。它要求帧间**至少 48 行重叠**（上游默认），
  跳得太远的帧会返回 `Unmatched`（界面上算「认不出重叠」），不会硬拼出错位。
- 抓帧优先**抓屏幕上的选区**（长截图期间覆盖层是透明壳，选区里看到的就是页面本身），`PrintWindow`
  作回退——Chromium 的 `PrintWindow` 常常只给一张不更新的缓存帧，滚动后还是旧画面。
- 抓帧只收目标窗口画面、不收 LTools 自己的浮层：进入长截图时 `ScrollCaptureShield` 给当前进程里可见且
  与选区相交的顶层窗口（覆盖层 / 侧边预览面板 / 选区描边 / 工具条 / 提示窗等）设
  `WDA_EXCLUDEFROMCAPTURE`，退出或关窗时按原亲和值逆序还原；只影响抓屏，屏幕上用户照常看预览、
  点「完成 / 放弃」。任一窗口排除失败（老系统不支持）就整个退回 `PrintWindow` 抓目标窗口，不抓可能
  带自己浮层的屏幕帧；首帧前等 100 ms 让 DWM 应用透明壳与抓帧排除，不裁结果区域以免丢目标右侧内容。
- 长截图的输入是**跨进程**的：覆盖层在宿主、钩子在提权进程，`ScrollCaptureHookState.Start` 经
  `scroll.capture` 把观察范围推给钩子，钩子观察到的滚轮 / Esc / Enter / 空格再经 `scroll.input` 送回
  宿主。真实滚轮**放行给页面**（只观察、不吞），只用于日志 / 状态行，不触发抓帧。
- 往上滚是「在画布前面补一段」（Prepend），往下滚是「在末尾接一段」（Append）；两个方向由引擎自己
  判定（`ExtendedTop` / `ExtendedBottom`），LTools 只把 `added_rows` 翻成状态行的位移。
  C# 实现同样两个方向，但它按行轮廓匹配，快滚时更容易认不出。

## 4. PDF

`Features/CapturePro/ScreenshotPdf.cs`：纸张（A4 纵 / 横 / 图片尺寸）、边距、质量；导出走 `Pdf` 目录。
PDF 与图片导出共用 `CaptureSave` / `ExportSettings` / `ExportNames`。

## 5. 二维码

- 生成 / 识别：`image.qrcodeGen` / `image.qrcodeRead`，实现 `Features/Units/Screen/QrCodeAlgorithms.cs`（GDI+ 位图）。
- 覆盖层会自动扫选区里的二维码（`QrScan`）；重新截图后要重扫。
- 识别结果窗有二维码页签。

## 6. 表格与文本转换

- 表格识别见 [capture.md](capture.md) 第 9 节；表格文档 `TableDocument` 负责 Markdown / CSV / JSON / HTML / TSV 导出。
- 文本转换：`ConversionDocument`（Markdown / HTML / LaTeX / 纯文本）+ `DocumentExport`（docx / pdf / md / html / tex）。
- 翻译：`TranslationClient` / `TranslationSession` / `TranslationLanguages` / `TranslationLayout`，结果窗里选语言后按单元并发流式翻译（默认并发 4、SSE 增量 + 非流式回退、429 停派 / 局部失败单单元重试、切原文保留会话）；
  译文只读但可划选 / 双击整行 / Alt 或空处框选 / 复制选中，原文与译文选区独立；`Translation.OriginalImage`（译文画进原图）默认 `true`；
  原图译文与结果窗 / 导出共用 `OcrTranslationSpace` / `OcrTranslationFitter` 扩展拟合（按背景与邻居预留找更大的目标框，只派生不入持久化载荷）；结果窗识别底图用选区外接矩形（#3034，截图成品仍按选区形状特效）；
  只有全部翻译单元完成才允许复制 / 导出译文图片，未完成或部分失败拒绝并给出原因，文本复制缺失单元时提示（P6）。
  首个流式增量立即发布到画布（不等待 33ms 节流），后续增量按 33ms 合并；翻译缓存 LRU 上限 512（P7）。
  贴图也能右键「翻译」（`Ctrl+T`）：识别 → 翻译 → 原文 / 译文切换 → 划选复制，译文与可见状态随贴图持久化（`pins.json` v2，见 `docs/pins.md`）。
  端点 / 模型 / 密钥 / 超时 / 并发上限在设置 → 连接 → 翻译配置里配，动作单元 `text.translate` 共用这一份。

## 7. 硬约束

- 新增工具只加 `ToolCatalog` 条目与 `MarkFactory` 的构造分支，别在窗口里写第二套手势。
- 编辑窗的识别 / 打码必须复用覆盖层实现，别再写一份。
- 改 `ImageEditWindow` 时注意 `x:Name="Canvas"` 会遮住 `Canvas` 类型（写全 `System.Windows.Controls.Canvas.…`），
  `ToolStyle` 的字段名 `Style` 会隐藏 `FrameworkElement.Style`（编辑窗里叫 `CurrentStyle`）。
- 验证：`--selftest --filter capturePro` + `tests/CaptureOverlaySmoke` 的 `split` / `collage` / `collagepdf` /
  `result` / `export` / `scrolledit` 段。
