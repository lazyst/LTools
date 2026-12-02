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
  新增入口只改这两处，别在 `TrayMenu` 或页面里再写一遍名字。
- 打开窗口一律走 `CaptureWindows.Open`（宿主里直接开、提权进程过链路），见 `docs/architecture.md`。
- 术语只认 `CONTEXT.md`：**拼图**（不是「图像拼接」）、**切图**、**图片编辑**。

## 1. 图片编辑

`Views/CapturePro/ImageEditWindow.*` + `Features/CapturePro/ImageEdit/`。

- **没有顶部工具行**：`CaptureToolbar` 的 `ToolbarMode.Edit` 浮在画布上（锚图片右下，放不下翻到上方 / 左侧；
  用户拖过就保持，双击工具条空白复位），缩放条贴底居中。
- 「平移」是编辑窗专属的第 0 格，只在这个模式建；勾平移或换绘图工具都退出裁剪模式。
- 坐标是图像像素；命中容差按缩放折算（`Slop(dips) = dips / max(0.05, zoom)`），空心形状只命中描边。
- 标注构造只走 `MarkFactory`（与覆盖层同一份）。
- 文字就地编辑；裁剪在 `.Crop.cs`；导出在 `.Export.cs`。
- 「识别」把整张底图（不带标注）交给统一结果窗；「自动打码」复用覆盖层的 `AutoFilter*`，
  识别范围是整张图，落普通 `Mark.Filter`。
- 参数条 `WrapPanel` 换行；摆位时 `Toolbar.FitWidth(width)`。

## 2. 拼图

`Views/CapturePro/ImageCollageWindow` + `CollageCanvas` / `CollagePdfTemplateCanvas`，代码在 `Features/CapturePro/Collage/`。

- 多张图按模板排布；背景色走 `ColorText` 的薄壳；可导出 PNG 或 PDF（模板画布负责分页）。
- 「看原图」复用 `CaptureOriginalPreviewWindow`（与识别结果窗同一个窗口，改它要两边都成立）。

## 3. 切图与长截图

- 切图：`SplitPreviewCanvas` + `Features/CapturePro/Split/`，按行 / 列 / 网格切并导出。
- 长截图：`Features/CapturePro/Scroll*`（`ScrollCaptureHookState` / `ScrollLayout` / `ScrollStitch` /
  `ScrollCadence`）——滚动时抓帧、按重叠拼接；间隔可调。帧从目标窗口取（`ScreenShot.CaptureRegion`
  的 `PrintWindow`）；整帧只有一种颜色（UWP / 硬件加速窗口的典型产物）时回退抓屏幕，覆盖层这时是
  透明壳，选区里看到的就是页面本身。
- 长截图的输入是**跨进程**的：覆盖层在宿主、钩子在提权进程，`ScrollCaptureHookState.Start` 经
  `scroll.capture` 把观察范围推过去，钩子观察到的滚轮 / Esc / Enter / 空格再经 `scroll.input` 送回
  宿主。两个方向的滚轮都会触发抓帧；往回滚只保持已有内容，不会重复拼接。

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
- 翻译：`TranslationClient` / `TranslationLanguages` / `TranslationLayout`，结果窗里选语言后翻译。

## 7. 硬约束

- 新增工具只加 `ToolCatalog` 条目与 `MarkFactory` 的构造分支，别在窗口里写第二套手势。
- 编辑窗的识别 / 打码必须复用覆盖层实现，别再写一份。
- 改 `ImageEditWindow` 时注意 `x:Name="Canvas"` 会遮住 `Canvas` 类型（写全 `System.Windows.Controls.Canvas.…`），
  `ToolStyle` 的字段名 `Style` 会隐藏 `FrameworkElement.Style`（编辑窗里叫 `CurrentStyle`）。
- 验证：`--selftest --filter capturePro` + `tests/CaptureOverlaySmoke` 的 `split` / `collage` / `collagepdf` /
  `result` / `export` 段。
