# Golden task 执行结果（真实 MCP 客户端）

由 `tests/AiGolden` 生成：`dotnet run -- --label "P5 最终"`。多轮结果按 label 保留。

## 验收数字

| 项 | 目标 | K0 基线 | P2 | 结果 |
|----|------|---------:|---------:|:----:|
| tools/list token | ≤2200 | 1845 | 1845 | ✅ |
| 快乐路径调用 | 3（含 run 4） | 3 | 3 | ✅ |
| 干净 check 字符 | ≤700 | 424 | 451 | ✅ |
| 错误 check 字符 | ≤1500 | 652 | 679 | ✅ |
| 2 步 StepText 字符 | ≤800 | 238 | 238 | ✅ |
| 每任务总输入 | ≤基线 -25% | 410208 | 418398（--2.0%） | ❌ |
| 每任务回执字符 | 下降 | 26354 | 30177 | ❌ |
| 任务全绿 | 14/14 | 14/14 | 14/14 | ✅ |

## 运行：P5 最终

- 时间：2026-12-12 18:32:15
- 工具：10 个 · tools/list 7426 字符 ≈1845 token · allowRealRun：True
- 真跑 / 轨迹：✅ wait=true runId=run_0c5a767a state=ok traces=2/2 outputs=y:3 finished=True
- 真实动作库文本往返：✅ 真实动作库 5 份逐份往返一致

| # | 任务 | 工具调用 | 请求字符 | 回执字符 | 知识字符 | 输入估算 | check | run_output | blocking | 说明 |
|---|------|---------:|---------:|---------:|---------:|---------:|:-----:|:----------:|---------:|------|
| 1 | 等窗口出现并提示 | 3 | 704 | 1607 | 296 | 24996 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 2 | 剪贴板去空格写回 | 3 | 710 | 1599 | 287 | 24985 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 3 | 截前台窗口并识字 | 3 | 662 | 1616 | 305 | 24924 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 4 | 打开网页读标题 | 3 | 726 | 1556 | 246 | 24933 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 5 | 抓网页列表前 5 条 | 3 | 1102 | 1560 | 246 | 25689 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 6 | 解析 JSON 取字段 | 3 | 668 | 1653 | 336 | 25004 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 7 | 剪贴板百分比求和 | 3 | 865 | 1599 | 287 | 25295 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 8 | 选中文件运行命令 | 3 | 903 | 1606 | 294 | 25385 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 9 | 激活窗口并按控件名点击 | 3 | 617 | 1610 | 295 | 24818 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 10 | 用 ui.xaml 显示信息卡 | 3 | 903 | 1573 | 257 | 25315 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 11 | 列表去重排序显示 | 3 | 810 | 1648 | 336 | 25283 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 12 | 复制正式动作并最小改动 | 7 | 897 | 4298 | 194 | 64675 | 1 | 0 | ✅ | 0 | 复制 01m9j96kbm9pwd10ndbbaj8b9h 后只改 description，sourceDiff 可用 |
| 13 | 脚本动作写选区记录 | 3 | 963 | 1675 | 297 | 25600 | 0 | 0 | ✅ | 0 | create(shape=script, text, check) → contracts |
| 14 | 未知单元冷启动（二维码生成） | 5 | 811 | 2754 | 1438 | 43306 | 0 | 0 | ✅ | 0 | guide 未命中 → units 发现 image.qrcodeGen → create(check) 通过 |
| | 合计 | 48 | 11341 | 26354 | 5114 | 410208 | 1 | 0 | | | |

- 任务内 check 1 次、run_output 0 次（wait=true 拿终态的不再补跑 run_output；第 12 条的 check 只为 sourceDiff）。

| 指标 | 值 |
|------|----|
| guide 默认 | ✅ 回执 873 字符（预算 2000）（873 字符） |
| guide brief | ✅ 回执 287 字符（预算 2000）（287 字符） |
| guide 任务 | ✅ 回执 967 字符（预算 2000）（967 字符） |
| shape · 等窗口出现 | ✅ shape=steps（期望 steps）（298 字符） |
| shape · 把剪贴板文字转大写 | ✅ shape=script（期望 script）（294 字符） |
| units 索引 | ✅ 2839 字符；units=30（2839 字符） |
| 干净 check | ✅ 424 字符（ok=True）（424 字符） |
| 错误 check | ✅ 652 字符，blocking=1（652 字符） |
| StepText 2 步 | ✅ 238 字符（含注释与变量声明）（238 字符） |
| StepText 写回 | ✅ 一字不差（238 字符） |

| 真实动作 | revision 长度 | 文本字符 | 往返一致 |
|----------|-------------:|---------:|:--------:|
| 01m9j96kbm9pwd10ndbbaj8b9h | 64 | 238 | ✅ |
| 01m98azrc1jtfd8ycpfwqr5ybg | 64 | 4980 | ✅ |
| sample-image-print | 64 | 14091 | ✅ |
| 01m9jea1pyre4chnvkywkykp31 | 64 | 575 | ✅ |
| 01m97wbtv5dzrwrrpr76zwyhy4 | 64 | 1744 | ✅ |

### 按工具拆解

| 工具 | 调用 | 请求字符 | 回执字符 |
|------|-----:|---------:|---------:|
| ltools_staging_read | 13 | 520 | 50850 |
| ltools_staging_create | 22 | 8901 | 14186 |
| ltools_staging_save | 14 | 2123 | 6790 |
| ltools_guide | 19 | 769 | 6593 |
| ltools_staging_write | 10 | 41226 | 4481 |
| ltools_units | 3 | 68 | 4079 |
| ltools_staging_check | 3 | 134 | 2747 |
| ltools_staging_list | 1 | 2 | 2545 |
| ltools_staging_delete | 22 | 880 | 1430 |
| ltools_actions_list | 2 | 24 | 1202 |
| ltools_staging_run | 1 | 122 | 802 |
| ltools_staging_edit | 1 | 421 | 477 |

## 运行：K0 基线

- 时间：2026-12-12 19:06:22
- 工具：10 个 · tools/list 7426 字符 ≈1845 token · allowRealRun：True
- 真跑 / 轨迹：✅ wait=true runId=run_6fb5b6bf state=ok traces=2/2 outputs=y:3 finished=True
- 真实动作库文本往返：✅ 真实动作库 5 份逐份往返一致

| # | 任务 | 工具调用 | 请求字符 | 回执字符 | 知识字符 | 输入估算 | check | run_output | blocking | 说明 |
|---|------|---------:|---------:|---------:|---------:|---------:|:-----:|:----------:|---------:|------|
| 1 | 等窗口出现并提示 | 3 | 704 | 1607 | 296 | 24996 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 2 | 剪贴板去空格写回 | 3 | 710 | 1599 | 287 | 24985 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 3 | 截前台窗口并识字 | 3 | 662 | 1616 | 305 | 24924 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 4 | 打开网页读标题 | 3 | 726 | 1556 | 246 | 24933 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 5 | 抓网页列表前 5 条 | 3 | 1102 | 1560 | 246 | 25689 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 6 | 解析 JSON 取字段 | 3 | 668 | 1653 | 336 | 25004 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 7 | 剪贴板百分比求和 | 3 | 865 | 1599 | 287 | 25295 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 8 | 选中文件运行命令 | 3 | 903 | 1606 | 294 | 25385 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 9 | 激活窗口并按控件名点击 | 3 | 617 | 1610 | 295 | 24818 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 10 | 用 ui.xaml 显示信息卡 | 3 | 903 | 1573 | 257 | 25315 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 11 | 列表去重排序显示 | 3 | 810 | 1648 | 336 | 25283 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 12 | 复制正式动作并最小改动 | 7 | 897 | 4298 | 194 | 64675 | 1 | 0 | ✅ | 0 | 复制 01m9j96kbm9pwd10ndbbaj8b9h 后只改 description，sourceDiff 可用 |
| 13 | 脚本动作写选区记录 | 3 | 963 | 1675 | 297 | 25600 | 0 | 0 | ✅ | 0 | create(shape=script, text, check) → contracts |
| 14 | 未知单元冷启动（二维码生成） | 5 | 811 | 2754 | 1438 | 43306 | 0 | 0 | ✅ | 0 | guide 未命中 → units 发现 image.qrcodeGen → create(check) 通过 |
| | 合计 | 48 | 11341 | 26354 | 5114 | 410208 | 1 | 0 | | | |

- 任务内 check 1 次、run_output 0 次（wait=true 拿终态的不再补跑 run_output；第 12 条的 check 只为 sourceDiff）。

| 指标 | 值 |
|------|----|
| guide 默认 | ✅ 回执 873 字符（预算 2000）（873 字符） |
| guide brief | ✅ 回执 287 字符（预算 2000）（287 字符） |
| guide 任务 | ✅ 回执 967 字符（预算 2000）（967 字符） |
| shape · 等窗口出现 | ✅ shape=steps（期望 steps）（298 字符） |
| shape · 把剪贴板文字转大写 | ✅ shape=script（期望 script）（294 字符） |
| units 索引 | ✅ 2839 字符；units=30（2839 字符） |
| 干净 check | ✅ 424 字符（ok=True）（424 字符） |
| 错误 check | ✅ 652 字符，blocking=1（652 字符） |
| StepText 2 步 | ✅ 238 字符（含注释与变量声明）（238 字符） |
| StepText 写回 | ✅ 一字不差（238 字符） |

| 真实动作 | revision 长度 | 文本字符 | 往返一致 |
|----------|-------------:|---------:|:--------:|
| 01m9j96kbm9pwd10ndbbaj8b9h | 64 | 238 | ✅ |
| 01m98azrc1jtfd8ycpfwqr5ybg | 64 | 4980 | ✅ |
| sample-image-print | 64 | 14091 | ✅ |
| 01m9jea1pyre4chnvkywkykp31 | 64 | 575 | ✅ |
| 01m97wbtv5dzrwrrpr76zwyhy4 | 64 | 1744 | ✅ |

### 按工具拆解

| 工具 | 调用 | 请求字符 | 回执字符 |
|------|-----:|---------:|---------:|
| ltools_staging_read | 13 | 520 | 50850 |
| ltools_staging_create | 22 | 8901 | 14186 |
| ltools_staging_save | 14 | 2123 | 6790 |
| ltools_guide | 19 | 769 | 6593 |
| ltools_staging_write | 10 | 41226 | 4481 |
| ltools_units | 3 | 68 | 4079 |
| ltools_staging_check | 3 | 134 | 2747 |
| ltools_staging_list | 1 | 2 | 2545 |
| ltools_staging_delete | 22 | 880 | 1430 |
| ltools_actions_list | 2 | 24 | 1202 |
| ltools_staging_run | 1 | 122 | 802 |
| ltools_staging_edit | 1 | 421 | 477 |

## 运行：P1

- 时间：2026-12-12 19:54:27
- 工具：10 个 · tools/list 7426 字符 ≈1845 token · allowRealRun：True
- 真跑 / 轨迹：✅ wait=true runId=run_96510cf4 state=ok traces=2/2 outputs=y:3 finished=True
- 真实动作库文本往返：✅ 真实动作库 5 份逐份往返一致

| # | 任务 | 工具调用 | 请求字符 | 回执字符 | 知识字符 | 输入估算 | check | run_output | blocking | 说明 |
|---|------|---------:|---------:|---------:|---------:|---------:|:-----:|:----------:|---------:|------|
| 1 | 等窗口出现并提示 | 3 | 704 | 1638 | 327 | 25058 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 2 | 剪贴板去空格写回 | 3 | 710 | 1759 | 447 | 25305 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 3 | 截前台窗口并识字 | 3 | 662 | 1637 | 326 | 24966 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 4 | 打开网页读标题 | 3 | 726 | 1596 | 286 | 25013 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 5 | 抓网页列表前 5 条 | 3 | 1102 | 1600 | 286 | 25769 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 6 | 解析 JSON 取字段 | 3 | 668 | 1624 | 307 | 24946 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 7 | 剪贴板百分比求和 | 3 | 865 | 1759 | 447 | 25615 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 8 | 选中文件运行命令 | 3 | 903 | 1643 | 331 | 25459 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 9 | 激活窗口并按控件名点击 | 3 | 617 | 1641 | 326 | 24880 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 10 | 用 ui.xaml 显示信息卡 | 3 | 903 | 1596 | 280 | 25361 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 11 | 列表去重排序显示 | 3 | 810 | 1619 | 307 | 25225 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 12 | 复制正式动作并最小改动 | 7 | 897 | 4387 | 299 | 65289 | 1 | 0 | ✅ | 0 | 复制 01m9j96kbm9pwd10ndbbaj8b9h 后只改 description，sourceDiff 可用 |
| 13 | 脚本动作写选区记录 | 3 | 963 | 1835 | 457 | 25920 | 0 | 0 | ✅ | 0 | create(shape=script, text, check) → contracts |
| 14 | 未知单元冷启动（二维码生成） | 5 | 811 | 2867 | 1551 | 43660 | 0 | 0 | ✅ | 0 | guide 未命中 → units 发现 image.qrcodeGen → create(check) 通过 |
| | 合计 | 48 | 11341 | 27201 | 5977 | 412466 | 1 | 0 | | | |

- 任务内 check 1 次、run_output 0 次（wait=true 拿终态的不再补跑 run_output；第 12 条的 check 只为 sourceDiff）。

| 指标 | 值 |
|------|----|
| guide 默认 | ✅ 回执 193 字符（预算 2000）（193 字符） |
| guide brief | ✅ 回执 447 字符（预算 2000）（447 字符） |
| guide 任务 | ✅ 回执 447 字符（预算 2000）（447 字符） |
| shape · 等窗口出现 | ✅ shape=steps（期望 steps）（329 字符） |
| shape · 把剪贴板文字转大写 | ✅ shape=script（期望 script）（338 字符） |
| units 索引 | ✅ 2967 字符；units=30（2967 字符） |
| 干净 check | ✅ 424 字符（ok=True）（424 字符） |
| 错误 check | ✅ 652 字符，blocking=1（652 字符） |
| StepText 2 步 | ✅ 238 字符（含注释与变量声明）（238 字符） |
| StepText 写回 | ✅ 一字不差（238 字符） |

| 真实动作 | revision 长度 | 文本字符 | 往返一致 |
|----------|-------------:|---------:|:--------:|
| 01m9j96kbm9pwd10ndbbaj8b9h | 64 | 238 | ✅ |
| 01m98azrc1jtfd8ycpfwqr5ybg | 64 | 4980 | ✅ |
| sample-image-print | 64 | 14091 | ✅ |
| 01m9jea1pyre4chnvkywkykp31 | 64 | 575 | ✅ |
| 01m97wbtv5dzrwrrpr76zwyhy4 | 64 | 1744 | ✅ |

### 按工具拆解

| 工具 | 调用 | 请求字符 | 回执字符 |
|------|-----:|---------:|---------:|
| ltools_staging_read | 13 | 520 | 50850 |
| ltools_staging_create | 22 | 8901 | 14186 |
| ltools_staging_save | 14 | 2123 | 6790 |
| ltools_guide | 19 | 769 | 6378 |
| ltools_staging_write | 10 | 41226 | 4481 |
| ltools_units | 3 | 68 | 4320 |
| ltools_staging_check | 3 | 134 | 2731 |
| ltools_staging_list | 1 | 2 | 2545 |
| ltools_staging_delete | 22 | 880 | 1430 |
| ltools_actions_list | 2 | 24 | 1202 |
| ltools_staging_run | 1 | 122 | 802 |
| ltools_staging_edit | 1 | 421 | 477 |

## 运行：P2

- 时间：2026-12-12 20:34:38
- 工具：10 个 · tools/list 7426 字符 ≈1845 token · allowRealRun：True
- 真跑 / 轨迹：✅ wait=true runId=run_62042534 state=ok traces=2/2 outputs=y:3 finished=True
- 真实动作库文本往返：✅ 真实动作库 5 份逐份往返一致

| # | 任务 | 工具调用 | 请求字符 | 回执字符 | 知识字符 | 输入估算 | check | run_output | blocking | 说明 |
|---|------|---------:|---------:|---------:|---------:|---------:|:-----:|:----------:|---------:|------|
| 1 | 等窗口出现并提示 | 3 | 704 | 1859 | 368 | 25431 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 2 | 剪贴板去空格写回 | 3 | 710 | 1980 | 488 | 25678 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 3 | 截前台窗口并识字 | 3 | 662 | 1858 | 367 | 25339 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 4 | 打开网页读标题 | 3 | 726 | 1817 | 327 | 25386 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 5 | 抓网页列表前 5 条 | 3 | 1102 | 1821 | 327 | 26142 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 6 | 解析 JSON 取字段 | 3 | 668 | 1845 | 348 | 25319 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 7 | 剪贴板百分比求和 | 3 | 865 | 1980 | 488 | 25988 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 8 | 选中文件运行命令 | 3 | 903 | 1864 | 372 | 25832 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 9 | 激活窗口并按控件名点击 | 3 | 617 | 1862 | 367 | 25253 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 10 | 用 ui.xaml 显示信息卡 | 3 | 903 | 1817 | 321 | 25734 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 11 | 列表去重排序显示 | 3 | 810 | 1840 | 348 | 25598 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 12 | 复制正式动作并最小改动 | 7 | 897 | 4533 | 340 | 66462 | 1 | 0 | ✅ | 0 | 复制 01m9j96kbm9pwd10ndbbaj8b9h 后只改 description，sourceDiff 可用 |
| 13 | 脚本动作写选区记录 | 3 | 963 | 2056 | 498 | 26293 | 0 | 0 | ✅ | 0 | create(shape=script, text, check) → contracts |
| 14 | 未知单元冷启动（二维码生成） | 5 | 811 | 3045 | 1549 | 43943 | 0 | 0 | ✅ | 0 | guide 未命中 → units 发现 image.qrcodeGen → create(check) 通过 |
| | 合计 | 48 | 11341 | 30177 | 6508 | 418398 | 1 | 0 | | | |

- 任务内 check 1 次、run_output 0 次（wait=true 拿终态的不再补跑 run_output；第 12 条的 check 只为 sourceDiff）。

| 指标 | 值 |
|------|----|
| guide 默认 | ✅ 回执 205 字符（预算 2000）（205 字符） |
| guide brief | ✅ 回执 488 字符（预算 2000）（488 字符） |
| guide 任务 | ✅ 回执 488 字符（预算 2000）（488 字符） |
| shape · 等窗口出现 | ✅ shape=steps（期望 steps）（370 字符） |
| shape · 把剪贴板文字转大写 | ✅ shape=script（期望 script）（379 字符） |
| units 索引 | ✅ 2967 字符；units=30（2967 字符） |
| 干净 check | ✅ 451 字符（ok=True）（451 字符） |
| 错误 check | ✅ 679 字符，blocking=1（679 字符） |
| StepText 2 步 | ✅ 238 字符（含注释与变量声明）（238 字符） |
| StepText 写回 | ✅ 一字不差（238 字符） |

| 真实动作 | revision 长度 | 文本字符 | 往返一致 |
|----------|-------------:|---------:|:--------:|
| 01m9j96kbm9pwd10ndbbaj8b9h | 64 | 238 | ✅ |
| 01m98azrc1jtfd8ycpfwqr5ybg | 64 | 439 | ✅ |
| sample-image-print | 64 | 14091 | ✅ |
| 01m9jea1pyre4chnvkywkykp31 | 64 | 575 | ✅ |
| 01m97wbtv5dzrwrrpr76zwyhy4 | 64 | 1744 | ✅ |

### 按工具拆解

| 工具 | 调用 | 请求字符 | 回执字符 |
|------|-----:|---------:|---------:|
| ltools_staging_read | 13 | 520 | 40754 |
| ltools_staging_create | 22 | 8901 | 20345 |
| ltools_guide | 19 | 769 | 7085 |
| ltools_staging_write | 10 | 32516 | 5649 |
| ltools_staging_save | 14 | 2123 | 5236 |
| ltools_units | 3 | 68 | 4320 |
| ltools_staging_list | 1 | 2 | 2918 |
| ltools_staging_check | 3 | 134 | 2812 |
| ltools_staging_delete | 22 | 880 | 1430 |
| ltools_actions_list | 2 | 24 | 1198 |
| ltools_staging_run | 1 | 122 | 895 |
| ltools_staging_edit | 1 | 421 | 404 |
