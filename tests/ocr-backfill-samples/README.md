# OCR 回填 / 排版 / 版面分析固定样本（P2 / P3 / P4）

`samples.json` 是 P1 定下的固定样本定义（P2 / P3 / P4 复用同一组 10 样本）：坐标、字号、方向与 golden 期望由生成器按同一组参数画出，
不往仓库放图片二进制或版权素材。样本覆盖回填、排版与版面分析基线所需的背景（白 / 深 / 彩）、几何（水平 / 倾斜 / 竖排）、
版面（单栏段落 / 双栏 / 表格 / 列表）。

> P4 修正 golden：`layout_table`（2×2 表格）的 `expectedParagraphs` 由 P1 的 2（按行数）改为 **4**（每个单元格独立块，
> 与上游 `table cells` 口径及 P4「表格行列不合并、单元格单独成块」规则一致）；样本本身与其余 golden 不变。

真机基线与指标在 `tests/CaptureOverlaySmoke` 的 `ocrbaseline` 段执行（真 WPF 渲染 + 真识别 `v6small`）：

```powershell
cd tests\CaptureOverlaySmoke
dotnet build -v q
dotnet run --no-build -- ocrbaseline
```

- 输出目录：`%TEMP%\opencode\ocr-backfill-p4\`（只放证据，不入库）
- 原始样本图：`samples\<id>.png`；填底预览：`filled\<id>.png`；左右对比：`compare\<id>.png`；
  段落回填预览：`paragraph\<id>.png`；长译文渲染：`long\<id>.png`；长译文左右对比：`longcompare\<id>.png`
- 汇总指标：`baseline.json` 与 `baseline.md`（含每样本识别 quad / 文本 / 行数）

P4 指标口径（`baseline.json.definitions` 与测试注释同文，P2 / P3 字段保留）：

- `coverage`：源图非背景（与样本底色逐通道差 > 24）的墨迹像素中，像素中心落在任一识别行 quad 内的比例（0–1，越高越好）。
- `meanIoU`：每个 golden 行四边形与所有识别行 quad 的 IoU 取最大，再对 golden 行求平均（0–1；另记 IoU ≥ 0.5 的匹配行数）。
- `backgroundResidual`：用 `OcrImageRenderer` 只铺底色（文本传空串、DPR 固定 1）生成 `filled` 图；原墨迹像素中与样本底色逐通道差仍 > 24 的比例（越低越好，目标 0）。
- `backgroundStain`：原背景像素（与样本底色逐通道差 ≤ 24）在 `filled` 图中被改成与样本底色差 > 24 的比例（检查色块溢出 / 底图污染，目标 0）。
- `backgroundColorError`：识别行估出来的 `BackgroundColor` 与样本底色的最大逐通道差（0 = 段落 / 行底色色块一致）。
- `paragraphResidual`：把识别层按 `OcrTextTransform` smart 合成段落后只铺底色；原墨迹像素中与样本底色逐通道差仍 > 24 的比例（目标 0）。
- `paragraphColorError`：合并段落的 `BackgroundColor` 与样本底色的最大逐通道差（无段落时为 0）。
- `renderMs`：`OcrImageRenderer` 只铺底色（文本空串、DPR 固定 1）生成 `filled` 图的耗时（毫秒）。
- `mergeError`：`OcrTextTransform.SmartTexts`（统一版面分析 `OcrLayoutAnalyzer`）生成的段数 − 样本 `expectedParagraphs`（0 = 没有误合并 / 漏合并；P4 起为门禁指标）。
- `overflowLongLines`：每行换成原字符数 ×2 的 `W` 串，用 P3 排版引擎 `OcrTextPaint.Plan`（`translated: true`，传入图片宽高与其他行框作相邻避让）重新排版；计划标 `Overflowed = true` 的行数。最小 6px 仍放不下时允许在图片边界与相邻段 / 间隙内向下扩展，扩展后仍放不下才标溢出（不裁剪、保留完整文本）；0 = 长译文溢出兜底覆盖全部样本。
- `layoutMs`：对每行 2× 原字符数 `W` 长译文调用 `OcrTextPaint.Plan`（含 WPF 真度量与字形 / 度量缓存）的总耗时（毫秒）。
- `longRenderMs`：用 `OcrImageRenderer.Render` 把 2× 原字符数 `W` 长译文（`translated: true`，底图 + 回填 + 字形投影绘制）渲进原图的耗时（毫秒）。

P4 实测（`v6small`，10 样本、19 golden 行）：coverage 1.0000、meanIoU 0.8274（IoU ≥ 0.5 匹配 19/19）、
`backgroundResidual` 0.0000、`backgroundStain` 0.0000、行底色差最大 0、`paragraphResidual` 0.0000、
段落色差最大 0、**段落合并误差绝对值合计 0**（`layout_columns` 2/2、`layout_table` 4/4、`layout_list` 3/3）、
`overflowLongLines` 0、长译文排版耗时合计 26.45 ms、长译文渲染耗时合计 383.82 ms、渲底耗时合计 134.75 ms（识别合计 2116 ms；耗时随机器负载 / 构建 / 首次字形预热波动，以 `baseline.json` 当次为准）。
B1 对齐 Snow Shot v1.9.2（#2885 / #3039 / #3110 / #3034 之后的识别分数 / v6 归一化 / Native 检测输入 / 近水平拉平 / 源墨迹排版 / 版面阅读顺序）后重跑：10 样本质量指标无退化（行 19/19、覆盖率 1.0000、平均 IoU 0.8274、残墨 / 底染 0.0000、行底色差 0、段落合并误差 0、长译文溢出 0），
识别分数改为识别字符概率均值，长译文渲染耗时包含每次导出新增的译文扩展空间分析 / 拟合（同一源图 + 行几何只分析一次），耗时以当次 `baseline.json` 为准。

版面分析（P4）由 `LTools.exe --selftest --filter capturePro` 的 `OcrLayoutCases` 逐条断言（双栏 / 三栏正文、表格单元格与
前导装饰、独立标签、列表项 / 内嵌编号列表、阅读顺序、旋转 / 竖排 / 倾斜 quad、空 / 单行、混排、源行映射与颜色、
与 P2 回填 / P3 排版联动）；排版引擎（P3）由 `OcrTypographyCases` 用确定性假度量逐条断言
（源字号上限 / 中英混排宽差 / 源行槽位均衡折行 / 对齐与首行缩进 / 行距 / 16 次二分缩字到 6px / 竖排 /
四边投影 / 向下扩展边界 / 溢出保留全文 / 缓存），另用 WPF 真度量记录基准耗时。
v1.9.2 对齐由 `OcrV192Cases` 断言：OKLab 细分箱（近黑与黑分开）、字幕底板 / 花底 / 字色排除、3.0 对比度与模糊底亮度范围、
`OcrTranslationSpace` / `OcrTranslationFitter`（透明 / 表格线阻断、邻居等分与 pending 不借位、完成后借用、取消 / 失配、导出与命中），
以及 #3034 矩形识别底图（不按圆角 / 阴影裁剪，截图成品仍按选区形状）。
B2 观感收尾：回填优先用 `SourceInkBounds` 紧框外扩（保留表格线 / 进度条），字色采样框沿短轴两端各收 0.5px（灰标签恢复 `#68686F`）；
另用深色底 / 小字灰字 / 表格 / 长行 / 倾斜图标混排 5 张真实样本对照 Snow worker，行数与文本基本一致，10 样本基线仍无退化。
B3 合并行 / 段落保留与 `SourceLineQuads` 对齐的 `SourceLineInkBounds`，回填按各源行墨迹擦除、无墨迹框回退对应源行 quad，不再整段铺满；
结果窗预览文字层改为原图作底，缩放 × DPR = 1 时底图最近邻直拷，左预览进度条 / 引导线与原图 ROI 逐像素一致。
B5 翻译单元按 Snow Shot v1.9.3 口径做语义合并：换行同一句 / 段合成一个单元，标题 / 徽标 / 按钮 / 列表项 / 表格单元格 / 键值左右列 / 多栏不误合并；
合并段保留 `SourceLineQuads` / `SourceLineTextColors` / `SourceLineInkBounds` / `SourceLineTexts`，译文按逐源行墨迹定字号上限并在原多行区域重绘（短尾行不把字号拖小，按整段宽度折行，收尾标点不落行首）；
固定 10 样本 `ocrbaseline` 重跑指标无退化（行 19/19、覆盖率 1.0000、平均 IoU 0.8274、残墨 / 底染 0、段落合并误差 0、长译文溢出 0；`layout_paragraph` 2→1、`layout_columns` 4→2、`layout_table` 4、`layout_list` 3 不变）；
自测由 `OcrSemanticMergeCases` 断言语义规则 / 源行映射 / 字号上限 / 折行 / 回填 / 导出，真窗口由 `CaptureOverlaySmoke` 的 `b5merge` 段（并随 `result` 段）覆盖流式翻译 → 合并整句原位重绘 → 划选 / 复制 / 导出 / 切原文。
B6 时间线 / 列表条目分组：按样式切换（颜色亮度差 / 短标签墨迹高度）、条目间空隙 + 短行、短标签后接宽正文分开时间 / 元信息 / 正文 / 链接，
每条时间与正文各自成单元、正文折行仍合并；时间线卡片 13 行 → 10 单元，真窗口译文按各自源行原位重绘（时间小字灰色、正文整句、圆点竖线保留）；
固定 10 样本 `ocrbaseline` 指标不变（行 19/19、覆盖率 1.0000、平均 IoU 0.8274、段落合并误差 0、长译文溢出 0）；
自测由 `OcrTimelineMergeCases` 断言时间线 / 列表 / 深色标签 / 多栏 / 排版 / 回填 / 导出，真窗口由 `CaptureOverlaySmoke` 的 `b6timeline` 段（并随 `result` 段）覆盖 10 单元流式翻译 → 每条原位重绘 → 导出圆点保留 → 切原文 / 复制。
