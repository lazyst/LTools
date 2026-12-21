# OCR 回填固定样本（P1）

`samples.json` 是 P1 的固定样本定义：坐标、字号、方向与 golden 期望由生成器按同一组参数画出，
不往仓库放图片二进制或版权素材。样本覆盖 P1 基线所需的背景（白 / 深 / 彩）、几何（水平 / 倾斜 / 竖排）、
版面（单栏段落 / 双栏 / 表格 / 列表）。

真机基线与指标在 `tests/CaptureOverlaySmoke` 的 `ocrbaseline` 段执行（真 WPF 渲染 + 真识别 `v6small`）：

```powershell
cd tests\CaptureOverlaySmoke
dotnet build -v q
dotnet run --no-build -- ocrbaseline
```

- 输出目录：`%TEMP%\opencode\ocr-backfill-p1\`（只放证据，不入库）
- 原始样本图：`samples\<id>.png`；填底预览：`filled\<id>.png`
- 汇总指标：`baseline.json` 与 `baseline.md`（含每样本识别 quad / 文本 / 行数）

P1 指标口径（后续阶段复用；`baseline.json.definitions` 与测试注释同文）：

- `coverage`：源图非背景（与样本底色逐通道差 > 24）的墨迹像素中，像素中心落在任一识别行 quad 内的比例（0–1，越高越好）。
- `meanIoU`：每个 golden 行四边形与所有识别行 quad 的 IoU 取最大，再对 golden 行求平均（0–1；另记 IoU ≥ 0.5 的匹配行数）。
- `backgroundResidual`：用 `OcrImageRenderer` 只铺底色（文本传空串）生成 `filled` 图；原墨迹像素中与样本底色逐通道差仍 > 24 的比例（越低越好）。
- `mergeError`：`OcrTextTransform.SmartTexts` 生成的段数 − 样本 `expectedParagraphs`（0 = 没有误合并 / 漏合并；P1 只记录）。
- `overflowLongLines`：把每行替换为原字符数 ×2 的 `W` 串，按当前 `OcrTextPaint` 字号规则（行框高 82% 或 `FontSize`）度量；自然宽超出行框宽或换行后高超出行框高的行数（P1 只记录，不在此阶段修排版）。
