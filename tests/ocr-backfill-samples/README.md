# OCR 回填固定样本（P2）

`samples.json` 是 P1 定下的固定样本定义（P2 原样复用）：坐标、字号、方向与 golden 期望由生成器按同一组参数画出，
不往仓库放图片二进制或版权素材。样本覆盖回填基线所需的背景（白 / 深 / 彩）、几何（水平 / 倾斜 / 竖排）、
版面（单栏段落 / 双栏 / 表格 / 列表）。

真机基线与指标在 `tests/CaptureOverlaySmoke` 的 `ocrbaseline` 段执行（真 WPF 渲染 + 真识别 `v6small`）：

```powershell
cd tests\CaptureOverlaySmoke
dotnet build -v q
dotnet run --no-build -- ocrbaseline
```

- 输出目录：`%TEMP%\opencode\ocr-backfill-p2\`（只放证据，不入库）
- 原始样本图：`samples\<id>.png`；填底预览：`filled\<id>.png`；左右对比：`compare\<id>.png`；
  段落回填预览：`paragraph\<id>.png`
- 汇总指标：`baseline.json` 与 `baseline.md`（含每样本识别 quad / 文本 / 行数）

P2 指标口径（`baseline.json.definitions` 与测试注释同文）：

- `coverage`：源图非背景（与样本底色逐通道差 > 24）的墨迹像素中，像素中心落在任一识别行 quad 内的比例（0–1，越高越好）。
- `meanIoU`：每个 golden 行四边形与所有识别行 quad 的 IoU 取最大，再对 golden 行求平均（0–1；另记 IoU ≥ 0.5 的匹配行数）。
- `backgroundResidual`：用 `OcrImageRenderer` 只铺底色（文本传空串、DPR 固定 1）生成 `filled` 图；原墨迹像素中与样本底色逐通道差仍 > 24 的比例（越低越好，目标 0）。
- `backgroundStain`：原背景像素（与样本底色逐通道差 ≤ 24）在 `filled` 图中被改成与样本底色差 > 24 的比例（检查色块溢出 / 底图污染，目标 0）。
- `backgroundColorError`：识别行估出来的 `BackgroundColor` 与样本底色的最大逐通道差（0 = 段落 / 行底色色块一致）。
- `paragraphResidual`：把识别层按 `OcrTextTransform` smart 合成段落后只铺底色；原墨迹像素中与样本底色逐通道差仍 > 24 的比例（目标 0）。
- `paragraphColorError`：合并段落的 `BackgroundColor` 与样本底色的最大逐通道差（无段落时为 0）。
- `renderMs`：`OcrImageRenderer` 只铺底色（文本空串、DPR 固定 1）生成 `filled` 图的耗时（毫秒）。
- `mergeError`：`OcrTextTransform.SmartTexts` 生成的段数 − 样本 `expectedParagraphs`（0 = 没有误合并 / 漏合并；仍只记录）。
- `overflowLongLines`：把每行替换为原字符数 ×2 的 `W` 串，按当前 `OcrTextPaint` 字号规则（行框高 82% 或 `FontSize`）度量；自然宽超出行框宽或换行后高超出行框高的行数（仍只记录，不在此阶段修排版）。

P2 实测（`v6small`，10 样本、19 golden 行）：coverage 1.0000、meanIoU 0.7839（IoU ≥ 0.5 匹配 16/19）、
`backgroundResidual` 0.0000、`backgroundStain` 0.0000、行底色差最大 0、`paragraphResidual` 0.0000、
段落色差最大 0、段落合并误差绝对值合计 3、`overflowLongLines` 19、渲底耗时合计 55.2 ms（识别 1989 ms）。
