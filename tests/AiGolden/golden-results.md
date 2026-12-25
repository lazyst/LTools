# Golden task 执行结果（真实 MCP 客户端）

由 `tests/AiGolden` 生成：`dotnet run -- --label "<本轮>"`。多轮结果按 label 保留。

## 验收数字

| 项 | 目标 | P4 收口 | 条件恢复 实测 | 结果 |
|----|------|---------:|---------:|:----:|
| tools/list token | ≤13000 | 1845 | 12502 | ✅ |
| 快乐路径调用 | 3（含 run 4） | 3 | 3 | ✅ |
| 干净 check 字符 | ≤700 | 451 | 434 | ✅ |
| 错误 check 字符 | ≤1500 | 679 | 662 | ✅ |
| 配置 / 采纳探针字符 | ≤2200 | — | 2049 | ✅ |
| 2 步 StepText 字符 | ≤800 | 238 | 238 | ✅ |
| 每任务总输入（含工具面） | 信息 | 417942 | 2505516 | — |
| 每任务总输入（不含工具面） | 信息（旧阈值 -25%） | 61494 | 65100（+5.9%） | — |
| 每任务回执字符 | 下降 | 29992 | 31746 | ❌ |
| 任务全绿 | 全部 | 14/14 | 15/15 | ✅ |
| 第 13 条脚本路径 | 不读手册 | — | 0 次 knowledge | ✅ |
| 单任务知识读取最大 | ≤4,000 | 1532 | 1569 | ✅ |
| 知识读取合计 | ≤7,600（形态优化） | 6323 | 7562 | ✅ |

- 每任务总输入：含工具面 = 每次调用都带 `tools/list`（信息）；不含工具面 = 每次调用扣除工具面后按同口径对比（信息）。工具面自 P0 全暴露后单次 50842 字符，不剔除会被乘进每次调用，误读成「质量回退」；旧 -25% 是混合口径的 P0 前目标，剔除后两轮内容持平。

## 运行：P4 收口

- 时间：2026-12-12 21:46:34
- 工具：10 个 · tools/list 7426 字符 ≈1845 token · allowRealRun：True
- 真跑 / 轨迹：✅ wait=true runId=run_fc524629 state=ok traces=2/2 outputs=y:3 finished=True
- 真实动作库文本往返：✅ 真实动作库 5 份逐份往返一致

| # | 任务 | 工具调用 | 请求字符 | 回执字符 | 知识字符 | 输入估算 | check | run_output | blocking | 说明 |
|---|------|---------:|---------:|---------:|---------:|---------:|:-----:|:----------:|---------:|------|
| 1 | 等窗口出现并提示 | 3 | 704 | 1846 | 355 | 25405 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 2 | 剪贴板去空格写回 | 3 | 710 | 1968 | 476 | 25654 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 3 | 截前台窗口并识字 | 3 | 662 | 1846 | 355 | 25315 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 4 | 打开网页读标题 | 3 | 726 | 1805 | 315 | 25362 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 5 | 抓网页列表前 5 条 | 3 | 1102 | 1809 | 315 | 26118 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 6 | 解析 JSON 取字段 | 3 | 668 | 1833 | 336 | 25295 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 7 | 剪贴板百分比求和 | 3 | 865 | 1968 | 476 | 25964 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 8 | 选中文件运行命令 | 3 | 903 | 1852 | 360 | 25808 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 9 | 激活窗口并按控件名点击 | 3 | 617 | 1850 | 355 | 25229 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 10 | 用 ui.xaml 显示信息卡 | 3 | 903 | 1805 | 309 | 25710 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 11 | 列表去重排序显示 | 3 | 810 | 1828 | 336 | 25574 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 12 | 复制正式动作并最小改动 | 7 | 897 | 4520 | 327 | 66384 | 1 | 0 | ✅ | 0 | 复制 01m9j96kbm9pwd10ndbbaj8b9h 后只改 description，sourceDiff 可用 |
| 13 | 脚本动作写选区记录 | 3 | 963 | 2034 | 476 | 26249 | 0 | 0 | ✅ | 0 | create(shape=script, text, check) → contracts |
| 14 | 未知单元冷启动（二维码生成） | 5 | 811 | 3028 | 1532 | 43875 | 0 | 0 | ✅ | 0 | guide 未命中 → units 发现 image.qrcodeGen → create(check) 通过 |
| | 合计 | 48 | 11341 | 29992 | 6323 | 417942 | 1 | 0 | | | |

- 任务内 check 1 次、run_output 0 次（wait=true 拿终态的不再补跑 run_output；第 12 条的 check 只为 sourceDiff）。

| 指标 | 值 |
|------|----|
| guide 默认 | ✅ 回执 193 字符（预算 500）（193 字符） |
| guide 任务 | ✅ 回执 476 字符（预算 600）（476 字符） |
| knowledge 大纲 | ✅ 406 字符；sections=6（406 字符） |
| knowledge 单节 | ✅ 350 字符；section=find（350 字符） |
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
| ltools_staging_write | 10 | 32516 | 5649 |
| ltools_guide | 16 | 601 | 5639 |
| ltools_staging_save | 14 | 2123 | 5236 |
| ltools_units | 3 | 68 | 4320 |
| ltools_staging_list | 1 | 2 | 2918 |
| ltools_staging_check | 3 | 134 | 2812 |
| ltools_staging_delete | 22 | 880 | 1430 |
| ltools_actions_list | 2 | 24 | 1198 |
| ltools_staging_run | 1 | 122 | 895 |
| ltools_knowledge | 2 | 59 | 756 |
| ltools_staging_edit | 1 | 421 | 404 |

## 运行：速记文案

- 时间：2026-12-13 02:52:56
- 工具：10 个 · tools/list 7426 字符 ≈1845 token · allowRealRun：True
- 真跑 / 轨迹：✅ wait=true runId=run_48fbb436 state=ok traces=2/2 outputs=y:3 finished=True
- 真实动作库文本往返：✅ 真实动作库 5 份逐份往返一致

| # | 任务 | 工具调用 | 请求字符 | 回执字符 | 知识字符 | 输入估算 | check | run_output | blocking | 说明 |
|---|------|---------:|---------:|---------:|---------:|---------:|:-----:|:----------:|---------:|------|
| 1 | 等窗口出现并提示 | 3 | 704 | 1846 | 355 | 25405 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 2 | 剪贴板去空格写回 | 3 | 710 | 1968 | 476 | 25654 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 3 | 截前台窗口并识字 | 3 | 662 | 1846 | 355 | 25315 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 4 | 打开网页读标题 | 3 | 726 | 1805 | 315 | 25362 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 5 | 抓网页列表前 5 条 | 3 | 1102 | 1809 | 315 | 26118 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 6 | 解析 JSON 取字段 | 3 | 668 | 1833 | 336 | 25295 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 7 | 剪贴板百分比求和 | 3 | 865 | 1968 | 476 | 25964 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 8 | 选中文件运行命令 | 3 | 903 | 1852 | 360 | 25808 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 9 | 激活窗口并按控件名点击 | 3 | 617 | 1850 | 355 | 25229 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 10 | 用 ui.xaml 显示信息卡 | 3 | 903 | 1805 | 309 | 25710 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 11 | 列表去重排序显示 | 3 | 810 | 1828 | 336 | 25574 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 12 | 复制正式动作并最小改动 | 7 | 897 | 4520 | 327 | 66384 | 1 | 0 | ✅ | 0 | 复制 01m9j96kbm9pwd10ndbbaj8b9h 后只改 description，sourceDiff 可用 |
| 13 | 脚本动作写选区记录 | 3 | 963 | 2034 | 476 | 26249 | 0 | 0 | ✅ | 0 | create(shape=script, text, check) → contracts |
| 14 | 未知单元冷启动（二维码生成） | 5 | 811 | 3028 | 1532 | 43875 | 0 | 0 | ✅ | 0 | guide 未命中 → units 发现 image.qrcodeGen → create(check) 通过 |
| | 合计 | 48 | 11341 | 29992 | 6323 | 417942 | 1 | 0 | | | |

- 任务内 check 1 次、run_output 0 次（wait=true 拿终态的不再补跑 run_output；第 12 条的 check 只为 sourceDiff）。

| 指标 | 值 |
|------|----|
| guide 默认 | ✅ 回执 193 字符（预算 500）（193 字符） |
| guide 任务 | ✅ 回执 476 字符（预算 600）（476 字符） |
| knowledge 大纲 | ✅ 406 字符；sections=6（406 字符） |
| knowledge 单节 | ✅ 350 字符；section=find（350 字符） |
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
| ltools_staging_write | 10 | 32516 | 5649 |
| ltools_guide | 16 | 601 | 5639 |
| ltools_staging_save | 14 | 2123 | 5236 |
| ltools_units | 3 | 68 | 4320 |
| ltools_staging_list | 1 | 2 | 2918 |
| ltools_staging_check | 3 | 134 | 2812 |
| ltools_staging_delete | 22 | 880 | 1430 |
| ltools_actions_list | 2 | 24 | 1198 |
| ltools_staging_run | 1 | 122 | 895 |
| ltools_knowledge | 2 | 59 | 756 |
| ltools_staging_edit | 1 | 421 | 404 |

## 运行：RunStep 收紧

- 时间：2026-12-13 03:04:06
- 工具：10 个 · tools/list 7426 字符 ≈1845 token · allowRealRun：True
- 真跑 / 轨迹：✅ wait=true runId=run_b87f824d state=ok traces=2/2 outputs=y:3 finished=True
- 真实动作库文本往返：✅ 真实动作库 5 份逐份往返一致

| # | 任务 | 工具调用 | 请求字符 | 回执字符 | 知识字符 | 输入估算 | check | run_output | blocking | 说明 |
|---|------|---------:|---------:|---------:|---------:|---------:|:-----:|:----------:|---------:|------|
| 1 | 等窗口出现并提示 | 3 | 704 | 1846 | 355 | 25405 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 2 | 剪贴板去空格写回 | 3 | 710 | 1968 | 476 | 25654 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 3 | 截前台窗口并识字 | 3 | 662 | 1846 | 355 | 25315 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 4 | 打开网页读标题 | 3 | 726 | 1805 | 315 | 25362 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 5 | 抓网页列表前 5 条 | 3 | 1102 | 1809 | 315 | 26118 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 6 | 解析 JSON 取字段 | 3 | 668 | 1833 | 336 | 25295 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 7 | 剪贴板百分比求和 | 3 | 865 | 1968 | 476 | 25964 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 8 | 选中文件运行命令 | 3 | 903 | 1852 | 360 | 25808 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 9 | 激活窗口并按控件名点击 | 3 | 617 | 1850 | 355 | 25229 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 10 | 用 ui.xaml 显示信息卡 | 3 | 903 | 1805 | 309 | 25710 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 11 | 列表去重排序显示 | 3 | 810 | 1828 | 336 | 25574 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 12 | 复制正式动作并最小改动 | 7 | 897 | 4520 | 327 | 66384 | 1 | 0 | ✅ | 0 | 复制 01m9j96kbm9pwd10ndbbaj8b9h 后只改 description，sourceDiff 可用 |
| 13 | 脚本动作写选区记录 | 3 | 963 | 2034 | 476 | 26249 | 0 | 0 | ✅ | 0 | create(shape=script, text, check) → contracts |
| 14 | 未知单元冷启动（二维码生成） | 5 | 811 | 3028 | 1532 | 43875 | 0 | 0 | ✅ | 0 | guide 未命中 → units 发现 image.qrcodeGen → create(check) 通过 |
| | 合计 | 48 | 11341 | 29992 | 6323 | 417942 | 1 | 0 | | | |

- 任务内 check 1 次、run_output 0 次（wait=true 拿终态的不再补跑 run_output；第 12 条的 check 只为 sourceDiff）。

| 指标 | 值 |
|------|----|
| guide 默认 | ✅ 回执 193 字符（预算 500）（193 字符） |
| guide 任务 | ✅ 回执 476 字符（预算 600）（476 字符） |
| knowledge 大纲 | ✅ 406 字符；sections=6（406 字符） |
| knowledge 单节 | ✅ 350 字符；section=find（350 字符） |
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
| ltools_staging_write | 10 | 32516 | 5649 |
| ltools_guide | 16 | 601 | 5639 |
| ltools_staging_save | 14 | 2123 | 5236 |
| ltools_units | 3 | 68 | 4320 |
| ltools_staging_list | 1 | 2 | 2918 |
| ltools_staging_check | 3 | 134 | 2812 |
| ltools_staging_delete | 22 | 880 | 1430 |
| ltools_actions_list | 2 | 24 | 1198 |
| ltools_staging_run | 1 | 122 | 895 |
| ltools_knowledge | 2 | 59 | 756 |
| ltools_staging_edit | 1 | 421 | 404 |

## 运行：批1 窗口与屏幕

- 时间：2026-12-13 04:17:26
- 工具：10 个 · tools/list 7426 字符 ≈1845 token · allowRealRun：True
- 真跑 / 轨迹：✅ wait=true runId=run_3a05b2b2 state=ok traces=2/2 outputs=y:3 finished=True
- 真实动作库文本往返：✅ 真实动作库 5 份逐份往返一致

| # | 任务 | 工具调用 | 请求字符 | 回执字符 | 知识字符 | 输入估算 | check | run_output | blocking | 说明 |
|---|------|---------:|---------:|---------:|---------:|---------:|:-----:|:----------:|---------:|------|
| 1 | 等窗口出现并提示 | 3 | 704 | 1846 | 355 | 25405 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 2 | 剪贴板去空格写回 | 3 | 710 | 1968 | 476 | 25654 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 3 | 截前台窗口并识字 | 3 | 662 | 1846 | 355 | 25315 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 4 | 打开网页读标题 | 3 | 726 | 1805 | 315 | 25362 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 5 | 抓网页列表前 5 条 | 3 | 1102 | 1809 | 315 | 26118 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 6 | 解析 JSON 取字段 | 3 | 668 | 1833 | 336 | 25295 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 7 | 剪贴板百分比求和 | 3 | 865 | 1968 | 476 | 25964 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 8 | 选中文件运行命令 | 3 | 903 | 1852 | 360 | 25808 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 9 | 激活窗口并按控件名点击 | 3 | 617 | 1850 | 355 | 25229 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 10 | 用 ui.xaml 显示信息卡 | 3 | 903 | 1805 | 309 | 25710 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 11 | 列表去重排序显示 | 3 | 810 | 1828 | 336 | 25574 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 12 | 复制正式动作并最小改动 | 7 | 897 | 4520 | 327 | 66384 | 1 | 0 | ✅ | 0 | 复制 01m9j96kbm9pwd10ndbbaj8b9h 后只改 description，sourceDiff 可用 |
| 13 | 脚本动作写选区记录 | 3 | 963 | 2034 | 476 | 26249 | 0 | 0 | ✅ | 0 | create(shape=script, text, check) → contracts |
| 14 | 未知单元冷启动（二维码生成） | 5 | 811 | 3029 | 1533 | 43878 | 0 | 0 | ✅ | 0 | guide 未命中 → units 发现 image.qrcodeGen → create(check) 通过 |
| | 合计 | 48 | 11341 | 29993 | 6324 | 417945 | 1 | 0 | | | |

- 任务内 check 1 次、run_output 0 次（wait=true 拿终态的不再补跑 run_output；第 12 条的 check 只为 sourceDiff）。

| 指标 | 值 |
|------|----|
| guide 默认 | ✅ 回执 193 字符（预算 500）（193 字符） |
| guide 任务 | ✅ 回执 476 字符（预算 600）（476 字符） |
| knowledge 大纲 | ✅ 453 字符；sections=7（453 字符） |
| knowledge 单节 | ✅ 350 字符；section=find（350 字符） |
| units 索引 | ✅ 2968 字符；units=30（2968 字符） |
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
| ltools_staging_write | 10 | 32516 | 5649 |
| ltools_guide | 16 | 601 | 5639 |
| ltools_staging_save | 14 | 2123 | 5236 |
| ltools_units | 3 | 68 | 4322 |
| ltools_staging_list | 1 | 2 | 2918 |
| ltools_staging_check | 3 | 134 | 2812 |
| ltools_staging_delete | 22 | 880 | 1430 |
| ltools_actions_list | 2 | 24 | 1198 |
| ltools_staging_run | 1 | 122 | 895 |
| ltools_knowledge | 2 | 59 | 803 |
| ltools_staging_edit | 1 | 421 | 404 |

## 运行：批2 后半

- 时间：2026-12-13 12:19:41
- 工具：10 个 · tools/list 7426 字符 ≈1845 token · allowRealRun：True
- 真跑 / 轨迹：✅ wait=true runId=run_c896be78 state=ok traces=2/2 outputs=y:3 finished=True
- 真实动作库文本往返：✅ 真实动作库 5 份逐份往返一致

| # | 任务 | 工具调用 | 请求字符 | 回执字符 | 知识字符 | 输入估算 | check | run_output | blocking | 说明 |
|---|------|---------:|---------:|---------:|---------:|---------:|:-----:|:----------:|---------:|------|
| 1 | 等窗口出现并提示 | 3 | 704 | 1846 | 355 | 25405 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 2 | 剪贴板去空格写回 | 3 | 710 | 1968 | 476 | 25654 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 3 | 截前台窗口并识字 | 3 | 662 | 1846 | 355 | 25315 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 4 | 打开网页读标题 | 3 | 726 | 1805 | 315 | 25362 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 5 | 抓网页列表前 5 条 | 3 | 1102 | 1809 | 315 | 26118 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 6 | 解析 JSON 取字段 | 3 | 668 | 1833 | 336 | 25295 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 7 | 剪贴板百分比求和 | 3 | 865 | 1968 | 476 | 25964 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 8 | 选中文件运行命令 | 3 | 903 | 1852 | 360 | 25808 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 9 | 激活窗口并按控件名点击 | 3 | 617 | 1850 | 355 | 25229 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 10 | 用 ui.xaml 显示信息卡 | 3 | 903 | 1805 | 309 | 25710 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 11 | 列表去重排序显示 | 3 | 810 | 1828 | 336 | 25574 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 12 | 复制正式动作并最小改动 | 7 | 897 | 4520 | 327 | 66384 | 1 | 0 | ✅ | 0 | 复制 01m9j96kbm9pwd10ndbbaj8b9h 后只改 description，sourceDiff 可用 |
| 13 | 脚本动作写选区记录 | 3 | 963 | 2034 | 476 | 26249 | 0 | 0 | ✅ | 0 | create(shape=script, text, check) → contracts |
| 14 | 未知单元冷启动（二维码生成） | 5 | 811 | 3029 | 1533 | 43878 | 0 | 0 | ✅ | 0 | guide 未命中 → units 发现 image.qrcodeGen → create(check) 通过 |
| | 合计 | 48 | 11341 | 29993 | 6324 | 417945 | 1 | 0 | | | |

- 任务内 check 1 次、run_output 0 次（wait=true 拿终态的不再补跑 run_output；第 12 条的 check 只为 sourceDiff）。

| 指标 | 值 |
|------|----|
| guide 默认 | ✅ 回执 193 字符（预算 500）（193 字符） |
| guide 任务 | ✅ 回执 476 字符（预算 600）（476 字符） |
| knowledge 大纲 | ✅ 453 字符；sections=7（453 字符） |
| knowledge 单节 | ✅ 350 字符；section=find（350 字符） |
| units 索引 | ✅ 2968 字符；units=30（2968 字符） |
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
| ltools_staging_write | 10 | 32516 | 5649 |
| ltools_guide | 16 | 601 | 5639 |
| ltools_staging_save | 14 | 2123 | 5236 |
| ltools_units | 3 | 68 | 4322 |
| ltools_staging_list | 1 | 2 | 2918 |
| ltools_staging_check | 3 | 134 | 2812 |
| ltools_staging_delete | 22 | 880 | 1430 |
| ltools_actions_list | 2 | 24 | 1198 |
| ltools_staging_run | 1 | 122 | 895 |
| ltools_knowledge | 2 | 59 | 803 |
| ltools_staging_edit | 1 | 421 | 404 |

## 运行：当前

- 时间：2026-12-13 15:12:59
- 工具：10 个 · tools/list 7426 字符 ≈1845 token · allowRealRun：True
- 真跑 / 轨迹：✅ wait=true runId=run_fad9ea49 state=ok traces=2/2 outputs=y:3 finished=True
- 真实动作库文本往返：✅ 真实动作库 5 份逐份往返一致

| # | 任务 | 工具调用 | 请求字符 | 回执字符 | 知识字符 | 输入估算 | check | run_output | blocking | 说明 |
|---|------|---------:|---------:|---------:|---------:|---------:|:-----:|:----------:|---------:|------|
| 1 | 等窗口出现并提示 | 3 | 704 | 1846 | 355 | 25405 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 2 | 剪贴板去空格写回 | 3 | 710 | 1968 | 476 | 25654 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 3 | 截前台窗口并识字 | 3 | 662 | 1846 | 355 | 25315 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 4 | 打开网页读标题 | 3 | 726 | 1805 | 315 | 25362 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 5 | 抓网页列表前 5 条 | 3 | 1102 | 1809 | 315 | 26118 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 6 | 解析 JSON 取字段 | 3 | 668 | 1833 | 336 | 25295 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 7 | 剪贴板百分比求和 | 3 | 865 | 1968 | 476 | 25964 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 8 | 选中文件运行命令 | 3 | 903 | 1852 | 360 | 25808 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 9 | 激活窗口并按控件名点击 | 3 | 617 | 1850 | 355 | 25229 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 10 | 用 ui.xaml 显示信息卡 | 3 | 903 | 1805 | 309 | 25710 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 11 | 列表去重排序显示 | 3 | 810 | 1828 | 336 | 25574 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 12 | 复制正式动作并最小改动 | 7 | 897 | 4520 | 327 | 66384 | 1 | 0 | ✅ | 0 | 复制 01m9j96kbm9pwd10ndbbaj8b9h 后只改 description，sourceDiff 可用 |
| 13 | 脚本动作写选区记录 | 3 | 963 | 2034 | 476 | 26249 | 0 | 0 | ✅ | 0 | create(shape=script, text, check) → contracts |
| 14 | 未知单元冷启动（二维码生成） | 5 | 811 | 3029 | 1533 | 43878 | 0 | 0 | ✅ | 0 | guide 未命中 → units 发现 image.qrcodeGen → create(check) 通过 |
| | 合计 | 48 | 11341 | 29993 | 6324 | 417945 | 1 | 0 | | | |

- 任务内 check 1 次、run_output 0 次（wait=true 拿终态的不再补跑 run_output；第 12 条的 check 只为 sourceDiff）。

| 指标 | 值 |
|------|----|
| guide 默认 | ✅ 回执 193 字符（预算 500）（193 字符） |
| guide 任务 | ✅ 回执 476 字符（预算 600）（476 字符） |
| knowledge 大纲 | ✅ 453 字符；sections=7（453 字符） |
| knowledge 单节 | ✅ 350 字符；section=find（350 字符） |
| units 索引 | ✅ 2968 字符；units=30（2968 字符） |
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
| ltools_staging_create | 22 | 8901 | 20410 |
| ltools_staging_write | 10 | 32516 | 5714 |
| ltools_guide | 16 | 601 | 5639 |
| ltools_staging_save | 14 | 2123 | 5236 |
| ltools_units | 3 | 68 | 4322 |
| ltools_staging_list | 1 | 2 | 2918 |
| ltools_staging_check | 3 | 134 | 2812 |
| ltools_staging_delete | 22 | 880 | 1430 |
| ltools_actions_list | 2 | 24 | 1198 |
| ltools_staging_run | 1 | 122 | 895 |
| ltools_knowledge | 2 | 59 | 803 |
| ltools_staging_edit | 1 | 421 | 404 |

## 运行：批3 系统与端点

- 时间：2026-12-13 16:20:57
- 工具：10 个 · tools/list 7426 字符 ≈1845 token · allowRealRun：True
- 真跑 / 轨迹：✅ wait=true runId=run_8602b17a state=ok traces=2/2 outputs=y:3 finished=True
- 真实动作库文本往返：✅ 真实动作库 5 份逐份往返一致

| # | 任务 | 工具调用 | 请求字符 | 回执字符 | 知识字符 | 输入估算 | check | run_output | blocking | 说明 |
|---|------|---------:|---------:|---------:|---------:|---------:|:-----:|:----------:|---------:|------|
| 1 | 等窗口出现并提示 | 3 | 704 | 1846 | 355 | 25405 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 2 | 剪贴板去空格写回 | 3 | 710 | 1968 | 476 | 25654 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 3 | 截前台窗口并识字 | 3 | 662 | 1846 | 355 | 25315 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 4 | 打开网页读标题 | 3 | 726 | 1805 | 315 | 25362 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 5 | 抓网页列表前 5 条 | 3 | 1102 | 1809 | 315 | 26118 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 6 | 解析 JSON 取字段 | 3 | 668 | 1833 | 336 | 25295 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 7 | 剪贴板百分比求和 | 3 | 865 | 1968 | 476 | 25964 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 8 | 选中文件运行命令 | 3 | 903 | 1852 | 360 | 25808 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 9 | 激活窗口并按控件名点击 | 3 | 617 | 1850 | 355 | 25229 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 10 | 用 ui.xaml 显示信息卡 | 3 | 903 | 1805 | 309 | 25710 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 11 | 列表去重排序显示 | 3 | 810 | 1828 | 336 | 25574 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 12 | 复制正式动作并最小改动 | 7 | 897 | 4520 | 327 | 66384 | 1 | 0 | ✅ | 0 | 复制 01m9j96kbm9pwd10ndbbaj8b9h 后只改 description，sourceDiff 可用 |
| 13 | 脚本动作写选区记录 | 3 | 963 | 2034 | 476 | 26249 | 0 | 0 | ✅ | 0 | create(shape=script, text, check) → contracts |
| 14 | 未知单元冷启动（二维码生成） | 5 | 811 | 3030 | 1534 | 43881 | 0 | 0 | ✅ | 0 | guide 未命中 → units 发现 image.qrcodeGen → create(check) 通过 |
| | 合计 | 48 | 11341 | 29994 | 6325 | 417948 | 1 | 0 | | | |

- 任务内 check 1 次、run_output 0 次（wait=true 拿终态的不再补跑 run_output；第 12 条的 check 只为 sourceDiff）。

| 指标 | 值 |
|------|----|
| guide 默认 | ✅ 回执 193 字符（预算 500）（193 字符） |
| guide 任务 | ✅ 回执 476 字符（预算 600）（476 字符） |
| knowledge 大纲 | ✅ 453 字符；sections=7（453 字符） |
| knowledge 单节 | ✅ 350 字符；section=find（350 字符） |
| units 索引 | ✅ 2949 字符；units=30（2949 字符） |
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
| ltools_staging_create | 22 | 8901 | 20410 |
| ltools_staging_write | 10 | 32516 | 5714 |
| ltools_guide | 16 | 601 | 5639 |
| ltools_staging_save | 14 | 2123 | 5236 |
| ltools_units | 3 | 68 | 4304 |
| ltools_staging_list | 1 | 2 | 2918 |
| ltools_staging_check | 3 | 134 | 2812 |
| ltools_staging_delete | 22 | 880 | 1430 |
| ltools_actions_list | 2 | 24 | 1198 |
| ltools_staging_run | 1 | 122 | 895 |
| ltools_knowledge | 2 | 59 | 803 |
| ltools_staging_edit | 1 | 421 | 404 |

## 运行：脚本界面（normal+ui）

- 时间：2026-12-14 14:52:29
- 工具：10 个 · tools/list 7426 字符 ≈1845 token · allowRealRun：True
- 真跑 / 轨迹：✅ wait=true runId=run_d0fe87e7 state=ok traces=2/2 outputs=y:3 finished=True
- 真实动作库文本往返：✅ 真实动作库 5 份逐份往返一致

| # | 任务 | 工具调用 | 请求字符 | 回执字符 | 知识字符 | 输入估算 | check | run_output | blocking | 说明 |
|---|------|---------:|---------:|---------:|---------:|---------:|:-----:|:----------:|---------:|------|
| 1 | 等窗口出现并提示 | 3 | 704 | 1846 | 355 | 25405 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 2 | 剪贴板去空格写回 | 3 | 710 | 1865 | 373 | 25448 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 3 | 截前台窗口并识字 | 3 | 662 | 1846 | 355 | 25315 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 4 | 打开网页读标题 | 3 | 726 | 1805 | 315 | 25362 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 5 | 抓网页列表前 5 条 | 3 | 1102 | 1809 | 315 | 26118 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 6 | 解析 JSON 取字段 | 3 | 668 | 1833 | 336 | 25295 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 7 | 剪贴板百分比求和 | 3 | 865 | 1865 | 373 | 25758 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 8 | 选中文件运行命令 | 3 | 903 | 1865 | 373 | 25834 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 9 | 激活窗口并按控件名点击 | 3 | 617 | 1850 | 355 | 25229 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 10 | 用 ui.xaml 显示信息卡 | 3 | 903 | 1805 | 309 | 25710 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 11 | 列表去重排序显示 | 3 | 810 | 1828 | 336 | 25574 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 12 | 复制正式动作并最小改动 | 7 | 897 | 4520 | 327 | 66384 | 1 | 0 | ✅ | 0 | 复制 01m9j96kbm9pwd10ndbbaj8b9h 后只改 description，sourceDiff 可用 |
| 13 | 脚本动作写选区记录 | 3 | 963 | 2047 | 489 | 26275 | 0 | 0 | ✅ | 0 | create(shape=script, text, check) → contracts |
| 14 | 未知单元冷启动（二维码生成） | 5 | 811 | 3030 | 1534 | 43881 | 0 | 0 | ✅ | 0 | guide 未命中 → units 发现 image.qrcodeGen → create(check) 通过 |
| 15 | 带界面的小工具（自绘窗口） | 4 | 1751 | 2879 | 462 | 39176 | 0 | 0 | ✅ | 0 | guide=script／skills/script；create(shape=script, check)：首次通过；真跑 state=ok traces=1 finished=True timedOut=False |
| | 合计 | 52 | 13092 | 32693 | 6607 | 456764 | 1 | 0 | | | |

- 任务内 check 1 次、run_output 0 次（wait=true 拿终态的不再补跑 run_output；第 12 条的 check 只为 sourceDiff）。

| 指标 | 值 |
|------|----|
| guide 默认 | ✅ 回执 193 字符（预算 500）（193 字符） |
| guide 任务 | ✅ 回执 373 字符（预算 600）（373 字符） |
| knowledge 大纲 | ✅ 453 字符；sections=7（453 字符） |
| knowledge 单节 | ✅ 350 字符；section=find（350 字符） |
| units 索引 | ✅ 2949 字符；units=30（2949 字符） |
| 干净 check | ✅ 451 字符（ok=True）（451 字符） |
| 错误 check | ✅ 679 字符，blocking=1（679 字符） |
| StepText 2 步 | ✅ 238 字符（含注释与变量声明）（238 字符） |
| StepText 写回 | ✅ 一字不差（238 字符） |

| 真实动作 | revision 长度 | 文本字符 | 往返一致 |
|----------|-------------:|---------:|:--------:|
| 01m9j96kbm9pwd10ndbbaj8b9h | 64 | 238 | ✅ |
| 01m98azrc1jtfd8ycpfwqr5ybg | 64 | 380 | ✅ |
| sample-image-print | 64 | 14091 | ✅ |
| 01m9jea1pyre4chnvkywkykp31 | 64 | 575 | ✅ |
| 01m97wbtv5dzrwrrpr76zwyhy4 | 64 | 1744 | ✅ |

### 按工具拆解

| 工具 | 调用 | 请求字符 | 回执字符 |
|------|-----:|---------:|---------:|
| ltools_staging_read | 13 | 520 | 40616 |
| ltools_staging_create | 23 | 10251 | 21549 |
| ltools_guide | 17 | 709 | 5818 |
| ltools_staging_write | 10 | 32400 | 5714 |
| ltools_staging_save | 15 | 2287 | 5610 |
| ltools_units | 3 | 68 | 4304 |
| ltools_staging_list | 1 | 2 | 3235 |
| ltools_staging_check | 3 | 134 | 2812 |
| ltools_staging_run | 2 | 251 | 1798 |
| ltools_staging_delete | 23 | 920 | 1495 |
| ltools_actions_list | 2 | 24 | 1198 |
| ltools_knowledge | 2 | 59 | 803 |
| ltools_staging_edit | 1 | 421 | 404 |

## 运行：P0 工具面

- 时间：2026-12-14 20:22:05
- 工具：35 个 · tools/list 38669 字符 ≈9512 token · allowRealRun：True
- 真跑 / 轨迹：✅ wait=true runId=run_2de74a68 state=ok traces=2/2 outputs=y:3 finished=True
- 真实动作库文本往返：✅ 真实动作库 5 份逐份往返一致

| # | 任务 | 工具调用 | 请求字符 | 回执字符 | 知识字符 | 输入估算 | check | run_output | blocking | 说明 |
|---|------|---------:|---------:|---------:|---------:|---------:|:-----:|:----------:|---------:|------|
| 1 | 等窗口出现并提示 | 3 | 704 | 1843 | 355 | 119131 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 2 | 剪贴板去空格写回 | 3 | 710 | 1862 | 373 | 119174 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 3 | 截前台窗口并识字 | 3 | 662 | 1843 | 355 | 119041 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 4 | 打开网页读标题 | 3 | 726 | 1802 | 315 | 119088 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 5 | 抓网页列表前 5 条 | 3 | 1102 | 1806 | 315 | 119844 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 6 | 解析 JSON 取字段 | 3 | 668 | 1830 | 336 | 119021 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 7 | 剪贴板百分比求和 | 3 | 865 | 1862 | 373 | 119484 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 8 | 选中文件运行命令 | 3 | 903 | 1862 | 373 | 119560 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 9 | 激活窗口并按控件名点击 | 3 | 617 | 1847 | 355 | 118955 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 10 | 用 ui.xaml 显示信息卡 | 3 | 903 | 1802 | 309 | 119436 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 11 | 列表去重排序显示 | 3 | 810 | 1825 | 336 | 119300 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 12 | 复制正式动作并最小改动 | 7 | 897 | 4517 | 327 | 285124 | 1 | 0 | ✅ | 0 | 复制 01m9j96kbm9pwd10ndbbaj8b9h 后只改 description，sourceDiff 可用 |
| 13 | 脚本动作写选区记录 | 3 | 963 | 2044 | 489 | 120001 | 0 | 0 | ✅ | 0 | create(shape=script, text, check) → contracts |
| 14 | 未知单元冷启动（二维码生成） | 5 | 811 | 3028 | 1535 | 200096 | 0 | 0 | ✅ | 0 | guide 未命中 → units 发现 image.qrcodeGen → create(check) 通过 |
| 15 | 带界面的小工具（自绘窗口） | 4 | 1751 | 2841 | 462 | 164107 | 0 | 0 | ✅ | 0 | guide=script／skills/script；create(shape=script, check)：首次通过；真跑 state=ok traces=1 finished=True timedOut=False |
| | 合计 | 52 | 13092 | 32614 | 6608 | 2081362 | 1 | 0 | | | |

- 任务内 check 1 次、run_output 0 次（wait=true 拿终态的不再补跑 run_output；第 12 条的 check 只为 sourceDiff）。

| 指标 | 值 |
|------|----|
| guide 默认 | ✅ 回执 193 字符（预算 500）（193 字符） |
| guide 任务 | ✅ 回执 373 字符（预算 600）（373 字符） |
| knowledge 大纲 | ✅ 453 字符；sections=7（453 字符） |
| knowledge 单节 | ✅ 350 字符；section=find（350 字符） |
| units 索引 | ✅ 2950 字符；units=30（2950 字符） |
| 干净 check | ✅ 434 字符（ok=True）（434 字符） |
| 错误 check | ✅ 662 字符，blocking=1（662 字符） |
| StepText 2 步 | ✅ 238 字符（含注释与变量声明）（238 字符） |
| StepText 写回 | ✅ 一字不差（238 字符） |

| 真实动作 | revision 长度 | 文本字符 | 往返一致 |
|----------|-------------:|---------:|:--------:|
| 01m9j96kbm9pwd10ndbbaj8b9h | 64 | 238 | ✅ |
| 01m98azrc1jtfd8ycpfwqr5ybg | 64 | 380 | ✅ |
| sample-image-print | 64 | 14091 | ✅ |
| 01m9jea1pyre4chnvkywkykp31 | 64 | 575 | ✅ |
| 01m97wbtv5dzrwrrpr76zwyhy4 | 64 | 1744 | ✅ |

### 按工具拆解

| 工具 | 调用 | 请求字符 | 回执字符 |
|------|-----:|---------:|---------:|
| ltools_staging_read | 13 | 520 | 40616 |
| ltools_staging_create | 23 | 10251 | 21633 |
| ltools_staging_list | 1 | 2 | 20615 |
| ltools_guide | 17 | 709 | 5818 |
| ltools_staging_write | 10 | 32400 | 5714 |
| ltools_staging_save | 15 | 2287 | 5610 |
| ltools_units | 3 | 68 | 4306 |
| ltools_staging_delete | 23 | 920 | 4165 |
| ltools_staging_check | 3 | 134 | 2761 |
| ltools_staging_run | 2 | 251 | 1728 |
| ltools_actions_list | 2 | 24 | 1198 |
| ltools_knowledge | 2 | 59 | 803 |
| ltools_staging_edit | 1 | 421 | 404 |

## 运行：形态优化

- 时间：2026-12-20 03:15:58
- 工具：35 个 · tools/list 39919 字符 ≈9820 token · allowRealRun：True
- 真跑 / 轨迹：✅ wait=true runId=run_b03502c4 state=ok traces=2/2 outputs=y:3 finished=True
- 真实动作库文本往返：✅ 真实动作库 5 份逐份往返一致

| # | 任务 | 工具调用 | 请求字符 | 回执字符 | 知识字符 | 输入估算 | check | run_output | blocking | 说明 |
|---|------|---------:|---------:|---------:|---------:|---------:|:-----:|:----------:|---------:|------|
| 1 | 等窗口出现并提示 | 3 | 704 | 1913 | 418 | 123014 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过；guide shape=script shapeWhy=默认脚本：文本数据用代码；工具序列：ltools_guide → ltools_staging_create → ltools_staging_save |
| 2 | 剪贴板去空格写回 | 3 | 710 | 1931 | 435 | 123055 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过；guide shape=script shapeWhy=默认脚本：文本数据用代码；工具序列：ltools_guide → ltools_staging_create → ltools_staging_save |
| 3 | 截前台窗口并识字 | 3 | 662 | 1913 | 418 | 122924 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过；guide shape=script shapeWhy=默认脚本：文本数据用代码；工具序列：ltools_guide → ltools_staging_create → ltools_staging_save |
| 4 | 打开网页读标题 | 3 | 726 | 1872 | 378 | 122971 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过；guide shape=script shapeWhy=默认脚本：文本数据用代码；工具序列：ltools_guide → ltools_staging_create → ltools_staging_save |
| 5 | 抓网页列表前 5 条 | 3 | 1102 | 1876 | 378 | 123727 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过；guide shape=script shapeWhy=默认脚本：文本数据用代码；工具序列：ltools_guide → ltools_staging_create → ltools_staging_save |
| 6 | 解析 JSON 取字段 | 3 | 668 | 1900 | 399 | 122904 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过；guide shape=script shapeWhy=默认脚本：文本数据用代码；工具序列：ltools_guide → ltools_staging_create → ltools_staging_save |
| 7 | 剪贴板百分比求和 | 3 | 865 | 1931 | 435 | 123365 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过；guide shape=script shapeWhy=默认脚本：文本数据用代码；工具序列：ltools_guide → ltools_staging_create → ltools_staging_save |
| 8 | 选中文件运行命令 | 3 | 903 | 1931 | 435 | 123441 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过；guide shape=script shapeWhy=默认脚本：文本数据用代码；工具序列：ltools_guide → ltools_staging_create → ltools_staging_save |
| 9 | 激活窗口并按控件名点击 | 3 | 617 | 1917 | 418 | 122838 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过；guide shape=script shapeWhy=默认脚本：文本数据用代码；工具序列：ltools_guide → ltools_staging_create → ltools_staging_save |
| 10 | 用 ui.xaml 显示信息卡 | 3 | 903 | 1868 | 368 | 123311 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过；guide shape=steps shapeWhy=组合：需单步或界面；工具序列：ltools_guide → ltools_staging_create → ltools_staging_save |
| 11 | 列表去重排序显示 | 3 | 810 | 1895 | 399 | 123183 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过；guide shape=script shapeWhy=默认脚本：文本数据用代码；工具序列：ltools_guide → ltools_staging_create → ltools_staging_save |
| 12 | 复制正式动作并最小改动 | 7 | 897 | 4760 | 383 | 294954 | 1 | 0 | ✅ | 0 | 复制 01m9j96kbm9pwd10ndbbaj8b9h 后只改 description，sourceDiff 可用；guide shape=either shapeWhy=保持原形态；工具序列：ltools_guide → ltools_actions_list → ltools_staging_create → ltools_staging_read → ltools_staging_edit → ltools_staging_check → ltools_staging_save |
| 13 | 脚本动作写选区记录 | 3 | 963 | 2116 | 551 | 123885 | 0 | 0 | ✅ | 0 | create(shape=script, text, check) → contracts；guide shape=script shapeWhy=默认脚本：文本数据用代码；工具序列：ltools_guide → ltools_staging_create → ltools_staging_save |
| 14 | 未知单元冷启动（二维码生成） | 5 | 811 | 3069 | 1569 | 206489 | 0 | 0 | ✅ | 0 | guide 未命中（默认脚本）→ units 发现 image.qrcodeGen → create(check) 通过；guide shape=script shapeWhy=默认脚本：文本数据用代码；工具序列：ltools_guide → ltools_units → ltools_units → ltools_staging_create → ltools_staging_save |
| 15 | 带界面的小工具（自绘窗口） | 4 | 1751 | 2913 | 524 | 169313 | 0 | 0 | ✅ | 0 | guide=script／skills/script；create(shape=script, check)：首次通过；真跑 state=ok traces=1 finished=True timedOut=False；guide shape=script shapeWhy=默认脚本：文本数据用代码；工具序列：ltools_guide → ltools_staging_create → ltools_staging_run → ltools_staging_save |
| | 合计 | 52 | 13092 | 33805 | 7508 | 2149374 | 1 | 0 | | | |

- 任务内 check 1 次、run_output 0 次（wait=true 拿终态的不再补跑 run_output；第 12 条的 check 只为 sourceDiff）。

| 指标 | 值 |
|------|----|
| guide 默认 | ✅ 回执 225 字符（预算 500）（225 字符） |
| guide 任务 | ✅ 回执 435 字符（预算 600）（435 字符） |
| knowledge 大纲 | ✅ 449 字符；sections=7（449 字符） |
| knowledge 单节 | ✅ 350 字符；section=find（350 字符） |
| units 索引 | ✅ 2950 字符；units=30（2950 字符） |
| 干净 check | ✅ 434 字符（ok=True）（434 字符） |
| 错误 check | ✅ 662 字符，blocking=1（662 字符） |
| StepText 2 步 | ✅ 238 字符（含注释与变量声明）（238 字符） |
| StepText 写回 | ✅ 一字不差（238 字符） |
| 形态探针·默认脚本 | ✅ guide shape=script why=默认脚本：文本数据用代码（435 字符）；create shape=script why=默认脚本：文本数据用代码（1099 字符）runnable=True（1534 字符） |
| 形态探针·组合步骤 | ✅ guide shape=steps why=组合：需单步或界面（389 字符）；create shape=steps why=组合：需单步或界面（1081 字符）runnable=True（1470 字符） |

| 真实动作 | revision 长度 | 文本字符 | 往返一致 |
|----------|-------------:|---------:|:--------:|
| 01m9j96kbm9pwd10ndbbaj8b9h | 64 | 332 | ✅ |
| 01m98azrc1jtfd8ycpfwqr5ybg | 64 | 494 | ✅ |
| 01m9xkq7yskzdmr464tx43z9gj | 64 | 35968 | ✅ |
| sample-image-print | 64 | 16018 | ✅ |
| 01m9jea1pyre4chnvkywkykp31 | 64 | 575 | ✅ |

### 按工具拆解

| 工具 | 调用 | 请求字符 | 回执字符 |
|------|-----:|---------:|---------:|
| ltools_staging_read | 13 | 520 | 116306 |
| ltools_staging_list | 1 | 2 | 32403 |
| ltools_staging_create | 25 | 10624 | 23956 |
| ltools_guide | 19 | 935 | 7636 |
| ltools_staging_write | 10 | 71984 | 5707 |
| ltools_staging_save | 15 | 2287 | 5610 |
| ltools_units | 3 | 68 | 4306 |
| ltools_staging_delete | 25 | 1000 | 4295 |
| ltools_staging_check | 3 | 134 | 2761 |
| ltools_staging_run | 2 | 251 | 1728 |
| ltools_actions_list | 2 | 24 | 1378 |
| ltools_knowledge | 2 | 59 | 799 |
| ltools_staging_edit | 1 | 421 | 404 |

## 运行：形态复核

- 时间：2026-12-20 03:24:04
- 工具：35 个 · tools/list 39919 字符 ≈9820 token · allowRealRun：True
- 真跑 / 轨迹：✅ wait=true runId=run_d574b5ac state=ok traces=2/2 outputs=y:3 finished=True
- 真实动作库文本往返：✅ 真实动作库 5 份逐份往返一致

| # | 任务 | 工具调用 | 请求字符 | 回执字符 | 知识字符 | 输入估算 | check | run_output | blocking | 说明 |
|---|------|---------:|---------:|---------:|---------:|---------:|:-----:|:----------:|---------:|------|
| 1 | 等窗口出现并提示 | 3 | 704 | 1913 | 418 | 123014 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过；guide shape=script shapeWhy=默认脚本：文本数据用代码；工具序列：ltools_guide → ltools_staging_create → ltools_staging_save |
| 2 | 剪贴板去空格写回 | 3 | 710 | 1931 | 435 | 123055 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过；guide shape=script shapeWhy=默认脚本：文本数据用代码；工具序列：ltools_guide → ltools_staging_create → ltools_staging_save |
| 3 | 截前台窗口并识字 | 3 | 662 | 1913 | 418 | 122924 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过；guide shape=script shapeWhy=默认脚本：文本数据用代码；工具序列：ltools_guide → ltools_staging_create → ltools_staging_save |
| 4 | 打开网页读标题 | 3 | 726 | 1872 | 378 | 122971 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过；guide shape=script shapeWhy=默认脚本：文本数据用代码；工具序列：ltools_guide → ltools_staging_create → ltools_staging_save |
| 5 | 抓网页列表前 5 条 | 3 | 1102 | 1876 | 378 | 123727 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过；guide shape=script shapeWhy=默认脚本：文本数据用代码；工具序列：ltools_guide → ltools_staging_create → ltools_staging_save |
| 6 | 解析 JSON 取字段 | 3 | 668 | 1900 | 399 | 122904 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过；guide shape=script shapeWhy=默认脚本：文本数据用代码；工具序列：ltools_guide → ltools_staging_create → ltools_staging_save |
| 7 | 剪贴板百分比求和 | 3 | 865 | 1931 | 435 | 123365 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过；guide shape=script shapeWhy=默认脚本：文本数据用代码；工具序列：ltools_guide → ltools_staging_create → ltools_staging_save |
| 8 | 选中文件运行命令 | 3 | 903 | 1931 | 435 | 123441 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过；guide shape=script shapeWhy=默认脚本：文本数据用代码；工具序列：ltools_guide → ltools_staging_create → ltools_staging_save |
| 9 | 激活窗口并按控件名点击 | 3 | 617 | 1917 | 418 | 122838 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过；guide shape=script shapeWhy=默认脚本：文本数据用代码；工具序列：ltools_guide → ltools_staging_create → ltools_staging_save |
| 10 | 用 ui.xaml 显示信息卡 | 3 | 903 | 1868 | 368 | 123311 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过；guide shape=steps shapeWhy=组合：需单步或界面；工具序列：ltools_guide → ltools_staging_create → ltools_staging_save |
| 11 | 列表去重排序显示 | 3 | 810 | 1895 | 399 | 123183 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过；guide shape=script shapeWhy=默认脚本：文本数据用代码；工具序列：ltools_guide → ltools_staging_create → ltools_staging_save |
| 12 | 复制正式动作并最小改动 | 7 | 897 | 4760 | 383 | 294954 | 1 | 0 | ✅ | 0 | 复制 01m9j96kbm9pwd10ndbbaj8b9h 后只改 description，sourceDiff 可用；guide shape=either shapeWhy=保持原形态；工具序列：ltools_guide → ltools_actions_list → ltools_staging_create → ltools_staging_read → ltools_staging_edit → ltools_staging_check → ltools_staging_save |
| 13 | 脚本动作写选区记录 | 3 | 963 | 2116 | 551 | 123885 | 0 | 0 | ✅ | 0 | create(shape=script, text, check) → contracts；guide shape=script shapeWhy=默认脚本：文本数据用代码；工具序列：ltools_guide → ltools_staging_create → ltools_staging_save |
| 14 | 未知单元冷启动（二维码生成） | 5 | 811 | 3069 | 1569 | 206489 | 0 | 0 | ✅ | 0 | guide 未命中（默认脚本）→ units 发现 image.qrcodeGen → create(check) 通过；guide shape=script shapeWhy=默认脚本：文本数据用代码；工具序列：ltools_guide → ltools_units → ltools_units → ltools_staging_create → ltools_staging_save |
| 15 | 带界面的小工具（自绘窗口） | 4 | 1751 | 2913 | 524 | 169313 | 0 | 0 | ✅ | 0 | guide=script／skills/script；create(shape=script, check)：首次通过；真跑 state=ok traces=1 finished=True timedOut=False；guide shape=script shapeWhy=默认脚本：文本数据用代码；工具序列：ltools_guide → ltools_staging_create → ltools_staging_run → ltools_staging_save |
| | 合计 | 52 | 13092 | 33805 | 7508 | 2149374 | 1 | 0 | | | |

- 任务内 check 1 次、run_output 0 次（wait=true 拿终态的不再补跑 run_output；第 12 条的 check 只为 sourceDiff）。

| 指标 | 值 |
|------|----|
| guide 默认 | ✅ 回执 225 字符（预算 500）（225 字符） |
| guide 任务 | ✅ 回执 435 字符（预算 600）（435 字符） |
| knowledge 大纲 | ✅ 449 字符；sections=7（449 字符） |
| knowledge 单节 | ✅ 350 字符；section=find（350 字符） |
| units 索引 | ✅ 2950 字符；units=30（2950 字符） |
| 干净 check | ✅ 434 字符（ok=True）（434 字符） |
| 错误 check | ✅ 662 字符，blocking=1（662 字符） |
| StepText 2 步 | ✅ 238 字符（含注释与变量声明）（238 字符） |
| StepText 写回 | ✅ 一字不差（238 字符） |
| 形态探针·默认脚本 | ✅ guide shape=script why=默认脚本：文本数据用代码（435 字符）；create shape=script why=默认脚本：文本数据用代码（1099 字符）runnable=True（1534 字符） |
| 形态探针·组合步骤 | ✅ guide shape=steps why=组合：需单步或界面（389 字符）；create shape=steps why=组合：需单步或界面（1081 字符）runnable=True（1470 字符） |

| 真实动作 | revision 长度 | 文本字符 | 往返一致 |
|----------|-------------:|---------:|:--------:|
| 01m9j96kbm9pwd10ndbbaj8b9h | 64 | 332 | ✅ |
| 01m98azrc1jtfd8ycpfwqr5ybg | 64 | 494 | ✅ |
| 01m9xkq7yskzdmr464tx43z9gj | 64 | 35968 | ✅ |
| sample-image-print | 64 | 16018 | ✅ |
| 01m9jea1pyre4chnvkywkykp31 | 64 | 575 | ✅ |

### 按工具拆解

| 工具 | 调用 | 请求字符 | 回执字符 |
|------|-----:|---------:|---------:|
| ltools_staging_read | 13 | 520 | 116306 |
| ltools_staging_list | 1 | 2 | 44192 |
| ltools_staging_create | 25 | 10624 | 23956 |
| ltools_guide | 19 | 935 | 7636 |
| ltools_staging_write | 10 | 71984 | 5707 |
| ltools_staging_save | 15 | 2287 | 5610 |
| ltools_units | 3 | 68 | 4306 |
| ltools_staging_delete | 25 | 1000 | 4295 |
| ltools_staging_check | 3 | 134 | 2761 |
| ltools_staging_run | 2 | 251 | 1728 |
| ltools_actions_list | 2 | 24 | 1378 |
| ltools_knowledge | 2 | 59 | 799 |
| ltools_staging_edit | 1 | 421 | 404 |

## 运行：暂存区复用

- 时间：2026-12-20 07:03:14
- 工具：35 个 · tools/list 40583 字符 ≈9982 token · allowRealRun：True
- 真跑 / 轨迹：✅ wait=true runId=run_484718cd state=ok traces=2/2 outputs=y:3 finished=True
- 真实动作库文本往返：✅ 真实动作库 5 份逐份往返一致

| # | 任务 | 工具调用 | 请求字符 | 回执字符 | 知识字符 | 输入估算 | check | run_output | blocking | 说明 |
|---|------|---------:|---------:|---------:|---------:|---------:|:-----:|:----------:|---------:|------|
| 1 | 等窗口出现并提示 | 3 | 704 | 1913 | 418 | 125006 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过；guide shape=script shapeWhy=默认脚本：文本数据用代码；工具序列：ltools_guide → ltools_staging_create → ltools_staging_save |
| 2 | 剪贴板去空格写回 | 3 | 710 | 1931 | 435 | 125047 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过；guide shape=script shapeWhy=默认脚本：文本数据用代码；工具序列：ltools_guide → ltools_staging_create → ltools_staging_save |
| 3 | 截前台窗口并识字 | 3 | 662 | 1913 | 418 | 124916 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过；guide shape=script shapeWhy=默认脚本：文本数据用代码；工具序列：ltools_guide → ltools_staging_create → ltools_staging_save |
| 4 | 打开网页读标题 | 3 | 726 | 1872 | 378 | 124963 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过；guide shape=script shapeWhy=默认脚本：文本数据用代码；工具序列：ltools_guide → ltools_staging_create → ltools_staging_save |
| 5 | 抓网页列表前 5 条 | 3 | 1102 | 1876 | 378 | 125719 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过；guide shape=script shapeWhy=默认脚本：文本数据用代码；工具序列：ltools_guide → ltools_staging_create → ltools_staging_save |
| 6 | 解析 JSON 取字段 | 3 | 668 | 1900 | 399 | 124896 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过；guide shape=script shapeWhy=默认脚本：文本数据用代码；工具序列：ltools_guide → ltools_staging_create → ltools_staging_save |
| 7 | 剪贴板百分比求和 | 3 | 865 | 1931 | 435 | 125357 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过；guide shape=script shapeWhy=默认脚本：文本数据用代码；工具序列：ltools_guide → ltools_staging_create → ltools_staging_save |
| 8 | 选中文件运行命令 | 3 | 903 | 1931 | 435 | 125433 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过；guide shape=script shapeWhy=默认脚本：文本数据用代码；工具序列：ltools_guide → ltools_staging_create → ltools_staging_save |
| 9 | 激活窗口并按控件名点击 | 3 | 617 | 1917 | 418 | 124830 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过；guide shape=script shapeWhy=默认脚本：文本数据用代码；工具序列：ltools_guide → ltools_staging_create → ltools_staging_save |
| 10 | 用 ui.xaml 显示信息卡 | 3 | 903 | 1868 | 368 | 125303 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过；guide shape=steps shapeWhy=组合：需单步或界面；工具序列：ltools_guide → ltools_staging_create → ltools_staging_save |
| 11 | 列表去重排序显示 | 3 | 810 | 1895 | 399 | 125175 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过；guide shape=script shapeWhy=默认脚本：文本数据用代码；工具序列：ltools_guide → ltools_staging_create → ltools_staging_save |
| 12 | 复制正式动作并最小改动 | 7 | 897 | 4907 | 437 | 300298 | 1 | 0 | ✅ | 0 | 复制 01m9j96kbm9pwd10ndbbaj8b9h 后只改 description，sourceDiff 可用；guide shape=either shapeWhy=保持原形态；工具序列：ltools_guide → ltools_actions_list → ltools_staging_create → ltools_staging_read → ltools_staging_edit → ltools_staging_check → ltools_staging_save |
| 13 | 脚本动作写选区记录 | 3 | 963 | 2116 | 551 | 125877 | 0 | 0 | ✅ | 0 | create(shape=script, text, check) → contracts；guide shape=script shapeWhy=默认脚本：文本数据用代码；工具序列：ltools_guide → ltools_staging_create → ltools_staging_save |
| 14 | 未知单元冷启动（二维码生成） | 5 | 811 | 3069 | 1569 | 209809 | 0 | 0 | ✅ | 0 | guide 未命中（默认脚本）→ units 发现 image.qrcodeGen → create(check) 通过；guide shape=script shapeWhy=默认脚本：文本数据用代码；工具序列：ltools_guide → ltools_units → ltools_units → ltools_staging_create → ltools_staging_save |
| 15 | 带界面的小工具（自绘窗口） | 4 | 1751 | 2913 | 524 | 171969 | 0 | 0 | ✅ | 0 | guide=script／skills/script；create(shape=script, check)：首次通过；真跑 state=ok traces=1 finished=True timedOut=False；guide shape=script shapeWhy=默认脚本：文本数据用代码；工具序列：ltools_guide → ltools_staging_create → ltools_staging_run → ltools_staging_save |
| | 合计 | 52 | 13092 | 33952 | 7562 | 2184598 | 1 | 0 | | | |

- 任务内 check 1 次、run_output 0 次（wait=true 拿终态的不再补跑 run_output；第 12 条的 check 只为 sourceDiff）。

| 指标 | 值 |
|------|----|
| guide 默认 | ✅ 回执 225 字符（预算 500）（225 字符） |
| guide 任务 | ✅ 回执 435 字符（预算 600）（435 字符） |
| knowledge 大纲 | ✅ 449 字符；sections=7（449 字符） |
| knowledge 单节 | ✅ 350 字符；section=find（350 字符） |
| units 索引 | ✅ 2950 字符；units=30（2950 字符） |
| 干净 check | ✅ 434 字符（ok=True）（434 字符） |
| 错误 check | ✅ 662 字符，blocking=1（662 字符） |
| StepText 2 步 | ✅ 238 字符（含注释与变量声明）（238 字符） |
| StepText 写回 | ✅ 一字不差（238 字符） |
| 形态探针·默认脚本 | ✅ guide shape=script why=默认脚本：文本数据用代码（435 字符）；create shape=script why=默认脚本：文本数据用代码（1099 字符）runnable=True（1534 字符） |
| 形态探针·组合步骤 | ✅ guide shape=steps why=组合：需单步或界面（389 字符）；create shape=steps why=组合：需单步或界面（1081 字符）runnable=True（1470 字符） |
| 改动作复用同源草稿 | ✅ guide shape=either next=staging_list；copy next=ltools_staging_read；staging_list baseActionId 命中；原地 edit 后同源草稿数 10→10（未新建）（103723 字符） |

| 真实动作 | revision 长度 | 文本字符 | 往返一致 |
|----------|-------------:|---------:|:--------:|
| 01m9j96kbm9pwd10ndbbaj8b9h | 64 | 332 | ✅ |
| 01m98azrc1jtfd8ycpfwqr5ybg | 64 | 494 | ✅ |
| 01m9xkq7yskzdmr464tx43z9gj | 64 | 35968 | ✅ |
| sample-image-print | 64 | 16018 | ✅ |
| 01m9jea1pyre4chnvkywkykp31 | 64 | 575 | ✅ |

### 按工具拆解

| 工具 | 调用 | 请求字符 | 回执字符 |
|------|-----:|---------:|---------:|
| ltools_staging_list | 3 | 34 | 150942 |
| ltools_staging_read | 14 | 560 | 116900 |
| ltools_staging_create | 26 | 10781 | 24933 |
| ltools_guide | 20 | 977 | 8127 |
| ltools_staging_write | 10 | 71984 | 5707 |
| ltools_staging_save | 15 | 2287 | 5610 |
| ltools_staging_delete | 26 | 1040 | 4360 |
| ltools_units | 3 | 68 | 4306 |
| ltools_staging_check | 3 | 134 | 2761 |
| ltools_actions_list | 3 | 36 | 2067 |
| ltools_staging_run | 2 | 251 | 1728 |
| ltools_staging_edit | 2 | 845 | 808 |
| ltools_knowledge | 2 | 59 | 799 |

## 运行：P1 配置补丁

- 时间：2026-12-21 04:56:38
- 工具：37 个 · tools/list 42659 字符 ≈10491 token · allowRealRun：True
- 真跑 / 轨迹：✅ wait=true runId=run_8606a3d9 state=ok traces=2/2 outputs=y:3 finished=True
- 真实动作库文本往返：✅ 真实动作库 5 份逐份往返一致

| # | 任务 | 工具调用 | 请求字符 | 回执字符 | 知识字符 | 输入估算 | check | run_output | blocking | 说明 |
|---|------|---------:|---------:|---------:|---------:|---------:|:-----:|:----------:|---------:|------|
| 1 | 等窗口出现并提示 | 3 | 704 | 1913 | 418 | 131234 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过；guide shape=script shapeWhy=默认脚本：文本数据用代码；工具序列：ltools_guide → ltools_staging_create → ltools_staging_save |
| 2 | 剪贴板去空格写回 | 3 | 710 | 1931 | 435 | 131275 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过；guide shape=script shapeWhy=默认脚本：文本数据用代码；工具序列：ltools_guide → ltools_staging_create → ltools_staging_save |
| 3 | 截前台窗口并识字 | 3 | 662 | 1913 | 418 | 131144 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过；guide shape=script shapeWhy=默认脚本：文本数据用代码；工具序列：ltools_guide → ltools_staging_create → ltools_staging_save |
| 4 | 打开网页读标题 | 3 | 726 | 1872 | 378 | 131191 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过；guide shape=script shapeWhy=默认脚本：文本数据用代码；工具序列：ltools_guide → ltools_staging_create → ltools_staging_save |
| 5 | 抓网页列表前 5 条 | 3 | 1102 | 1876 | 378 | 131947 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过；guide shape=script shapeWhy=默认脚本：文本数据用代码；工具序列：ltools_guide → ltools_staging_create → ltools_staging_save |
| 6 | 解析 JSON 取字段 | 3 | 668 | 1900 | 399 | 131124 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过；guide shape=script shapeWhy=默认脚本：文本数据用代码；工具序列：ltools_guide → ltools_staging_create → ltools_staging_save |
| 7 | 剪贴板百分比求和 | 3 | 865 | 1931 | 435 | 131585 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过；guide shape=script shapeWhy=默认脚本：文本数据用代码；工具序列：ltools_guide → ltools_staging_create → ltools_staging_save |
| 8 | 选中文件运行命令 | 3 | 903 | 1931 | 435 | 131661 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过；guide shape=script shapeWhy=默认脚本：文本数据用代码；工具序列：ltools_guide → ltools_staging_create → ltools_staging_save |
| 9 | 激活窗口并按控件名点击 | 3 | 617 | 1917 | 418 | 131058 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过；guide shape=script shapeWhy=默认脚本：文本数据用代码；工具序列：ltools_guide → ltools_staging_create → ltools_staging_save |
| 10 | 用 ui.xaml 显示信息卡 | 3 | 903 | 1868 | 368 | 131531 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过；guide shape=steps shapeWhy=组合：需单步或界面；工具序列：ltools_guide → ltools_staging_create → ltools_staging_save |
| 11 | 列表去重排序显示 | 3 | 810 | 1895 | 399 | 131403 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过；guide shape=script shapeWhy=默认脚本：文本数据用代码；工具序列：ltools_guide → ltools_staging_create → ltools_staging_save |
| 12 | 复制正式动作并最小改动 | 7 | 897 | 4907 | 437 | 314830 | 1 | 0 | ✅ | 0 | 复制 01m9j96kbm9pwd10ndbbaj8b9h 后只改 description，sourceDiff 可用；guide shape=either shapeWhy=保持原形态；工具序列：ltools_guide → ltools_actions_list → ltools_staging_create → ltools_staging_read → ltools_staging_edit → ltools_staging_check → ltools_staging_save |
| 13 | 脚本动作写选区记录 | 3 | 963 | 2116 | 551 | 132105 | 0 | 0 | ✅ | 0 | create(shape=script, text, check) → contracts；guide shape=script shapeWhy=默认脚本：文本数据用代码；工具序列：ltools_guide → ltools_staging_create → ltools_staging_save |
| 14 | 未知单元冷启动（二维码生成） | 5 | 811 | 3069 | 1569 | 220189 | 0 | 0 | ✅ | 0 | guide 未命中（默认脚本）→ units 发现 image.qrcodeGen → create(check) 通过；guide shape=script shapeWhy=默认脚本：文本数据用代码；工具序列：ltools_guide → ltools_units → ltools_units → ltools_staging_create → ltools_staging_save |
| 15 | 带界面的小工具（自绘窗口） | 4 | 1751 | 2913 | 524 | 180273 | 0 | 0 | ✅ | 0 | guide=script／skills/script；create(shape=script, check)：首次通过；真跑 state=ok traces=1 finished=True timedOut=False；guide shape=script shapeWhy=默认脚本：文本数据用代码；工具序列：ltools_guide → ltools_staging_create → ltools_staging_run → ltools_staging_save |
| | 合计 | 52 | 13092 | 33952 | 7562 | 2292550 | 1 | 0 | | | |

- 任务内 check 1 次、run_output 0 次（wait=true 拿终态的不再补跑 run_output；第 12 条的 check 只为 sourceDiff）。

| 指标 | 值 |
|------|----|
| guide 默认 | ✅ 回执 225 字符（预算 500）（225 字符） |
| guide 任务 | ✅ 回执 435 字符（预算 600）（435 字符） |
| knowledge 大纲 | ✅ 449 字符；sections=7（449 字符） |
| knowledge 单节 | ✅ 350 字符；section=find（350 字符） |
| units 索引 | ✅ 2950 字符；units=30（2950 字符） |
| 干净 check | ✅ 434 字符（ok=True）（434 字符） |
| 错误 check | ✅ 662 字符，blocking=1（662 字符） |
| StepText 2 步 | ✅ 238 字符（含注释与变量声明）（238 字符） |
| StepText 写回 | ✅ 一字不差（238 字符） |
| 形态探针·默认脚本 | ✅ guide shape=script why=默认脚本：文本数据用代码（435 字符）；create shape=script why=默认脚本：文本数据用代码（1099 字符）runnable=True（1534 字符） |
| 形态探针·组合步骤 | ✅ guide shape=steps why=组合：需单步或界面（389 字符）；create shape=steps why=组合：需单步或界面（1081 字符）runnable=True（1470 字符） |
| 改动作复用同源草稿 | ✅ guide shape=either next=staging_list；copy next=ltools_staging_read；staging_list baseActionId 命中；原地 edit 后同源草稿数 11→11（未新建）（115511 字符） |

| 真实动作 | revision 长度 | 文本字符 | 往返一致 |
|----------|-------------:|---------:|:--------:|
| 01m9j96kbm9pwd10ndbbaj8b9h | 64 | 332 | ✅ |
| 01m98azrc1jtfd8ycpfwqr5ybg | 64 | 494 | ✅ |
| 01m9xkq7yskzdmr464tx43z9gj | 64 | 35968 | ✅ |
| sample-image-print | 64 | 16018 | ✅ |
| 01m9jea1pyre4chnvkywkykp31 | 64 | 575 | ✅ |

### 按工具拆解

| 工具 | 调用 | 请求字符 | 回执字符 |
|------|-----:|---------:|---------:|
| ltools_staging_list | 3 | 34 | 168624 |
| ltools_staging_read | 14 | 560 | 116900 |
| ltools_staging_create | 26 | 10781 | 24933 |
| ltools_guide | 20 | 977 | 8127 |
| ltools_staging_write | 10 | 71984 | 5707 |
| ltools_staging_save | 15 | 2287 | 5610 |
| ltools_staging_delete | 26 | 1040 | 4510 |
| ltools_units | 3 | 68 | 4306 |
| ltools_staging_check | 3 | 134 | 2761 |
| ltools_actions_list | 3 | 36 | 2067 |
| ltools_staging_run | 2 | 251 | 1728 |
| ltools_staging_edit | 2 | 845 | 808 |
| ltools_knowledge | 2 | 59 | 799 |

## 运行：MCP 扩展 实测

- 时间：2026-12-25 16:13:55
- 工具：43 个 · tools/list 50842 字符 ≈12502 token · allowRealRun：True
- 真跑 / 轨迹：✅ wait=true runId=run_293a8f2d state=ok traces=2/2 outputs=y:3 finished=True
- 真实动作库文本往返：✅ 真实动作库 5 份逐份往返一致

| # | 任务 | 工具调用 | 请求字符 | 回执字符 | 知识字符 | 输入估算 | check | run_output | blocking | 说明 |
|---|------|---------:|---------:|---------:|---------:|---------:|:-----:|:----------:|---------:|------|
| 1 | 等窗口出现并提示 | 3 | 704 | 1957 | 418 | 155783 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过；guide shape=script shapeWhy=默认脚本：文本数据用代码；工具序列：ltools_guide → ltools_staging_create → ltools_staging_save |
| 2 | 剪贴板去空格写回 | 3 | 710 | 1975 | 435 | 155824 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过；guide shape=script shapeWhy=默认脚本：文本数据用代码；工具序列：ltools_guide → ltools_staging_create → ltools_staging_save |
| 3 | 截前台窗口并识字 | 3 | 662 | 1957 | 418 | 155693 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过；guide shape=script shapeWhy=默认脚本：文本数据用代码；工具序列：ltools_guide → ltools_staging_create → ltools_staging_save |
| 4 | 打开网页读标题 | 3 | 726 | 1916 | 378 | 155740 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过；guide shape=script shapeWhy=默认脚本：文本数据用代码；工具序列：ltools_guide → ltools_staging_create → ltools_staging_save |
| 5 | 抓网页列表前 5 条 | 3 | 1102 | 1920 | 378 | 156496 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过；guide shape=script shapeWhy=默认脚本：文本数据用代码；工具序列：ltools_guide → ltools_staging_create → ltools_staging_save |
| 6 | 解析 JSON 取字段 | 3 | 668 | 1944 | 399 | 155673 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过；guide shape=script shapeWhy=默认脚本：文本数据用代码；工具序列：ltools_guide → ltools_staging_create → ltools_staging_save |
| 7 | 剪贴板百分比求和 | 3 | 865 | 1975 | 435 | 156134 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过；guide shape=script shapeWhy=默认脚本：文本数据用代码；工具序列：ltools_guide → ltools_staging_create → ltools_staging_save |
| 8 | 选中文件运行命令 | 3 | 903 | 1975 | 435 | 156210 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过；guide shape=script shapeWhy=默认脚本：文本数据用代码；工具序列：ltools_guide → ltools_staging_create → ltools_staging_save |
| 9 | 激活窗口并按控件名点击 | 3 | 617 | 1961 | 418 | 155607 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过；guide shape=script shapeWhy=默认脚本：文本数据用代码；工具序列：ltools_guide → ltools_staging_create → ltools_staging_save |
| 10 | 用 ui.xaml 显示信息卡 | 3 | 903 | 1912 | 368 | 156080 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过；guide shape=steps shapeWhy=组合：需单步或界面；工具序列：ltools_guide → ltools_staging_create → ltools_staging_save |
| 11 | 列表去重排序显示 | 3 | 810 | 1939 | 399 | 155952 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过；guide shape=script shapeWhy=默认脚本：文本数据用代码；工具序列：ltools_guide → ltools_staging_create → ltools_staging_save |
| 12 | 复制正式动作并最小改动 | 7 | 897 | 5042 | 437 | 372566 | 1 | 0 | ✅ | 0 | 复制 01m9j96kbm9pwd10ndbbaj8b9h 后只改 description，sourceDiff 可用；guide shape=either shapeWhy=保持原形态；工具序列：ltools_guide → ltools_actions_list → ltools_staging_create → ltools_staging_read → ltools_staging_edit → ltools_staging_check → ltools_staging_save |
| 13 | 脚本动作写选区记录 | 3 | 963 | 2160 | 551 | 156654 | 0 | 0 | ✅ | 0 | create(shape=script, text, check) → contracts；guide shape=script shapeWhy=默认脚本：文本数据用代码；工具序列：ltools_guide → ltools_staging_create → ltools_staging_save |
| 14 | 未知单元冷启动（二维码生成） | 5 | 811 | 3113 | 1569 | 261104 | 0 | 0 | ✅ | 0 | guide 未命中（默认脚本）→ units 发现 image.qrcodeGen → create(check) 通过；guide shape=script shapeWhy=默认脚本：文本数据用代码；工具序列：ltools_guide → ltools_units → ltools_units → ltools_staging_create → ltools_staging_save |
| 15 | 带界面的小工具（自绘窗口） | 4 | 1751 | 2957 | 524 | 213005 | 0 | 0 | ✅ | 0 | guide=script／skills/script；create(shape=script, check)：首次通过；真跑 state=ok traces=1 finished=True timedOut=False；guide shape=script shapeWhy=默认脚本：文本数据用代码；工具序列：ltools_guide → ltools_staging_create → ltools_staging_run → ltools_staging_save |
| | 合计 | 52 | 13092 | 34703 | 7562 | 2718521 | 1 | 0 | | | |

- 任务内 check 1 次、run_output 0 次（wait=true 拿终态的不再补跑 run_output；第 12 条的 check 只为 sourceDiff）。

| 指标 | 值 |
|------|----|
| guide 默认 | ✅ 回执 225 字符（预算 500）（225 字符） |
| guide 任务 | ✅ 回执 435 字符（预算 600）（435 字符） |
| knowledge 大纲 | ✅ 449 字符；sections=7（449 字符） |
| knowledge 单节 | ✅ 350 字符；section=find（350 字符） |
| units 索引 | ✅ 2912 字符；units=30（2912 字符） |
| 干净 check | ✅ 434 字符（ok=True）（434 字符） |
| 错误 check | ✅ 662 字符，blocking=1（662 字符） |
| StepText 2 步 | ✅ 238 字符（含注释与变量声明）（238 字符） |
| StepText 写回 | ✅ 一字不差（238 字符） |
| 形态探针·默认脚本 | ✅ guide shape=script why=默认脚本：文本数据用代码（435 字符）；create shape=script why=默认脚本：文本数据用代码（1099 字符）runnable=True（1534 字符） |
| 形态探针·组合步骤 | ✅ guide shape=steps why=组合：需单步或界面（389 字符）；create shape=steps why=组合：需单步或界面（1081 字符）runnable=True（1470 字符） |
| 配置 / 采纳探针 | ✅ guide→skills/config·config_get；config_get panel/superPanel rev=64位；config_patch 缺路径 code=not_found 零落盘=True；未保存 adopt code=draft_not_saved（2049 字符）（2049 字符） |
| 改动作复用同源草稿 | ✅ guide shape=either next=staging_list；copy next=ltools_staging_read；staging_list baseActionId 命中；原地 edit 后同源草稿数 11→11（未新建）（115602 字符） |

| 真实动作 | revision 长度 | 文本字符 | 往返一致 |
|----------|-------------:|---------:|:--------:|
| 01m9j96kbm9pwd10ndbbaj8b9h | 64 | 332 | ✅ |
| 01m98azrc1jtfd8ycpfwqr5ybg | 64 | 494 | ✅ |
| 01m9xkq7yskzdmr464tx43z9gj | 64 | 35968 | ✅ |
| sample-image-print | 64 | 16018 | ✅ |
| 01m9jea1pyre4chnvkywkykp31 | 64 | 575 | ✅ |

### 按工具拆解

| 工具 | 调用 | 请求字符 | 回执字符 |
|------|-----:|---------:|---------:|
| ltools_staging_list | 3 | 34 | 162730 |
| ltools_staging_read | 14 | 560 | 116900 |
| ltools_staging_create | 27 | 11010 | 25573 |
| ltools_guide | 21 | 1049 | 8653 |
| ltools_staging_save | 15 | 2287 | 6270 |
| ltools_staging_write | 10 | 71984 | 5707 |
| ltools_units | 3 | 68 | 4268 |
| ltools_staging_delete | 27 | 1080 | 3861 |
| ltools_staging_check | 3 | 134 | 2761 |
| ltools_actions_list | 3 | 36 | 2340 |
| ltools_staging_run | 2 | 251 | 1728 |
| ltools_staging_edit | 2 | 845 | 808 |
| ltools_knowledge | 2 | 59 | 799 |
| ltools_staging_adopt | 1 | 40 | 325 |
| ltools_config_get | 2 | 78 | 316 |
| ltools_config_patch | 1 | 129 | 242 |

## 运行：条件精简 实测

- 时间：2026-12-26 02:55:59
- 工具：43 个 · tools/list 50842 字符 ≈12502 token · allowRealRun：True
- 真跑 / 轨迹：✅ wait=true runId=run_05ba7104 state=ok traces=2/2 outputs=y:3 finished=True
- 真实动作库文本往返：✅ 真实动作库 5 份逐份往返一致

| # | 任务 | 工具调用 | 请求字符 | 回执字符 | 知识字符 | 输入估算 | check | run_output | blocking | 说明 |
|---|------|---------:|---------:|---------:|---------:|---------:|:-----:|:----------:|---------:|------|
| 1 | 等窗口出现并提示 | 3 | 704 | 1957 | 418 | 155783 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过；guide shape=script shapeWhy=默认脚本：文本数据用代码；工具序列：ltools_guide → ltools_staging_create → ltools_staging_save |
| 2 | 剪贴板去空格写回 | 3 | 710 | 1975 | 435 | 155824 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过；guide shape=script shapeWhy=默认脚本：文本数据用代码；工具序列：ltools_guide → ltools_staging_create → ltools_staging_save |
| 3 | 截前台窗口并识字 | 3 | 662 | 1957 | 418 | 155693 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过；guide shape=script shapeWhy=默认脚本：文本数据用代码；工具序列：ltools_guide → ltools_staging_create → ltools_staging_save |
| 4 | 打开网页读标题 | 3 | 726 | 1916 | 378 | 155740 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过；guide shape=script shapeWhy=默认脚本：文本数据用代码；工具序列：ltools_guide → ltools_staging_create → ltools_staging_save |
| 5 | 抓网页列表前 5 条 | 3 | 1102 | 1920 | 378 | 156496 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过；guide shape=script shapeWhy=默认脚本：文本数据用代码；工具序列：ltools_guide → ltools_staging_create → ltools_staging_save |
| 6 | 解析 JSON 取字段 | 3 | 668 | 1944 | 399 | 155673 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过；guide shape=script shapeWhy=默认脚本：文本数据用代码；工具序列：ltools_guide → ltools_staging_create → ltools_staging_save |
| 7 | 剪贴板百分比求和 | 3 | 865 | 1975 | 435 | 156134 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过；guide shape=script shapeWhy=默认脚本：文本数据用代码；工具序列：ltools_guide → ltools_staging_create → ltools_staging_save |
| 8 | 选中文件运行命令 | 3 | 925 | 1975 | 435 | 156254 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过；guide shape=script shapeWhy=默认脚本：文本数据用代码；工具序列：ltools_guide → ltools_staging_create → ltools_staging_save |
| 9 | 激活窗口并按控件名点击 | 3 | 617 | 1961 | 418 | 155607 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过；guide shape=script shapeWhy=默认脚本：文本数据用代码；工具序列：ltools_guide → ltools_staging_create → ltools_staging_save |
| 10 | 用 ui.xaml 显示信息卡 | 3 | 903 | 1912 | 368 | 156080 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过；guide shape=steps shapeWhy=组合：需单步或界面；工具序列：ltools_guide → ltools_staging_create → ltools_staging_save |
| 11 | 列表去重排序显示 | 3 | 810 | 1939 | 399 | 155952 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过；guide shape=script shapeWhy=默认脚本：文本数据用代码；工具序列：ltools_guide → ltools_staging_create → ltools_staging_save |
| 12 | 复制正式动作并最小改动 | 7 | 897 | 5042 | 437 | 372566 | 1 | 0 | ✅ | 0 | 复制 01m9j96kbm9pwd10ndbbaj8b9h 后只改 description，sourceDiff 可用；guide shape=either shapeWhy=保持原形态；工具序列：ltools_guide → ltools_actions_list → ltools_staging_create → ltools_staging_read → ltools_staging_edit → ltools_staging_check → ltools_staging_save |
| 13 | 脚本动作写选区记录 | 3 | 963 | 2160 | 551 | 156654 | 0 | 0 | ✅ | 0 | create(shape=script, text, check) → contracts；guide shape=script shapeWhy=默认脚本：文本数据用代码；工具序列：ltools_guide → ltools_staging_create → ltools_staging_save |
| 14 | 未知单元冷启动（二维码生成） | 5 | 811 | 3113 | 1569 | 261104 | 0 | 0 | ✅ | 0 | guide 未命中（默认脚本）→ units 发现 image.qrcodeGen → create(check) 通过；guide shape=script shapeWhy=默认脚本：文本数据用代码；工具序列：ltools_guide → ltools_units → ltools_units → ltools_staging_create → ltools_staging_save |
| 15 | 带界面的小工具（自绘窗口） | 4 | 1751 | 2957 | 524 | 213005 | 0 | 0 | ✅ | 0 | guide=script／skills/script；create(shape=script, check)：首次通过；真跑 state=ok traces=1 finished=True timedOut=False；guide shape=script shapeWhy=默认脚本：文本数据用代码；工具序列：ltools_guide → ltools_staging_create → ltools_staging_run → ltools_staging_save |
| | 合计 | 52 | 13114 | 34703 | 7562 | 2718565 | 1 | 0 | | | |

- 任务内 check 1 次、run_output 0 次（wait=true 拿终态的不再补跑 run_output；第 12 条的 check 只为 sourceDiff）。

| 指标 | 值 |
|------|----|
| guide 默认 | ✅ 回执 225 字符（预算 500）（225 字符） |
| guide 任务 | ✅ 回执 435 字符（预算 600）（435 字符） |
| knowledge 大纲 | ✅ 449 字符；sections=7（449 字符） |
| knowledge 单节 | ✅ 350 字符；section=find（350 字符） |
| units 索引 | ✅ 2912 字符；units=30（2912 字符） |
| 干净 check | ✅ 434 字符（ok=True）（434 字符） |
| 错误 check | ✅ 662 字符，blocking=1（662 字符） |
| StepText 2 步 | ✅ 238 字符（含注释与变量声明）（238 字符） |
| StepText 写回 | ✅ 一字不差（238 字符） |
| 形态探针·默认脚本 | ✅ guide shape=script why=默认脚本：文本数据用代码（435 字符）；create shape=script why=默认脚本：文本数据用代码（1099 字符）runnable=True（1534 字符） |
| 形态探针·组合步骤 | ✅ guide shape=steps why=组合：需单步或界面（389 字符）；create shape=steps why=组合：需单步或界面（1081 字符）runnable=True（1470 字符） |
| 配置 / 采纳探针 | ✅ guide→skills/config·config_get；config_get panel/superPanel rev=64位；config_patch 缺路径 code=not_found 零落盘=True；未保存 adopt code=draft_not_saved（2049 字符）（2049 字符） |
| 改动作复用同源草稿 | ✅ guide shape=either next=staging_list；copy next=ltools_staging_read；staging_list baseActionId 命中；原地 edit 后同源草稿数 11→11（未新建）（115602 字符） |

| 真实动作 | revision 长度 | 文本字符 | 往返一致 |
|----------|-------------:|---------:|:--------:|
| 01m9j96kbm9pwd10ndbbaj8b9h | 64 | 332 | ✅ |
| 01m98azrc1jtfd8ycpfwqr5ybg | 64 | 494 | ✅ |
| 01m9xkq7yskzdmr464tx43z9gj | 64 | 35968 | ✅ |
| sample-image-print | 64 | 16018 | ✅ |
| 01m9jea1pyre4chnvkywkykp31 | 64 | 575 | ✅ |

### 按工具拆解

| 工具 | 调用 | 请求字符 | 回执字符 |
|------|-----:|---------:|---------:|
| ltools_staging_list | 3 | 34 | 162730 |
| ltools_staging_read | 14 | 560 | 116900 |
| ltools_staging_create | 27 | 11032 | 25573 |
| ltools_guide | 21 | 1049 | 8653 |
| ltools_staging_save | 15 | 2287 | 6270 |
| ltools_staging_write | 10 | 71984 | 5707 |
| ltools_units | 3 | 68 | 4268 |
| ltools_staging_delete | 27 | 1080 | 3861 |
| ltools_staging_check | 3 | 134 | 2761 |
| ltools_actions_list | 3 | 36 | 2340 |
| ltools_staging_run | 2 | 251 | 1728 |
| ltools_staging_edit | 2 | 845 | 808 |
| ltools_knowledge | 2 | 59 | 799 |
| ltools_staging_adopt | 1 | 40 | 325 |
| ltools_config_get | 2 | 78 | 316 |
| ltools_config_patch | 1 | 129 | 242 |

## 运行：条件恢复 实测

- 时间：2026-12-26 03:24:48
- 工具：43 个 · tools/list 50842 字符 ≈12502 token · allowRealRun：True
- 真跑 / 轨迹：✅ wait=true runId=run_47e83efa state=ok traces=2/2 outputs=y:3 finished=True
- 真实动作库文本往返：✅ 真实动作库 5 份逐份往返一致

| # | 任务 | 工具调用 | 请求字符 | 回执字符 | 知识字符 | 输入估算 | check | run_output | blocking | 说明 |
|---|------|---------:|---------:|---------:|---------:|---------:|:-----:|:----------:|---------:|------|
| 1 | 等窗口出现并提示 | 3 | 704 | 1957 | 418 | 155783 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过；guide shape=script shapeWhy=默认脚本：文本数据用代码；工具序列：ltools_guide → ltools_staging_create → ltools_staging_save |
| 2 | 剪贴板去空格写回 | 3 | 710 | 1975 | 435 | 155824 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过；guide shape=script shapeWhy=默认脚本：文本数据用代码；工具序列：ltools_guide → ltools_staging_create → ltools_staging_save |
| 3 | 截前台窗口并识字 | 3 | 662 | 1957 | 418 | 155693 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过；guide shape=script shapeWhy=默认脚本：文本数据用代码；工具序列：ltools_guide → ltools_staging_create → ltools_staging_save |
| 4 | 打开网页读标题 | 3 | 726 | 1916 | 378 | 155740 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过；guide shape=script shapeWhy=默认脚本：文本数据用代码；工具序列：ltools_guide → ltools_staging_create → ltools_staging_save |
| 5 | 抓网页列表前 5 条 | 3 | 1102 | 1920 | 378 | 156496 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过；guide shape=script shapeWhy=默认脚本：文本数据用代码；工具序列：ltools_guide → ltools_staging_create → ltools_staging_save |
| 6 | 解析 JSON 取字段 | 3 | 668 | 1944 | 399 | 155673 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过；guide shape=script shapeWhy=默认脚本：文本数据用代码；工具序列：ltools_guide → ltools_staging_create → ltools_staging_save |
| 7 | 剪贴板百分比求和 | 3 | 865 | 1975 | 435 | 156134 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过；guide shape=script shapeWhy=默认脚本：文本数据用代码；工具序列：ltools_guide → ltools_staging_create → ltools_staging_save |
| 8 | 选中文件运行命令 | 3 | 903 | 1975 | 435 | 156210 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过；guide shape=script shapeWhy=默认脚本：文本数据用代码；工具序列：ltools_guide → ltools_staging_create → ltools_staging_save |
| 9 | 激活窗口并按控件名点击 | 3 | 617 | 1961 | 418 | 155607 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过；guide shape=script shapeWhy=默认脚本：文本数据用代码；工具序列：ltools_guide → ltools_staging_create → ltools_staging_save |
| 10 | 用 ui.xaml 显示信息卡 | 3 | 903 | 1912 | 368 | 156080 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过；guide shape=steps shapeWhy=组合：需单步或界面；工具序列：ltools_guide → ltools_staging_create → ltools_staging_save |
| 11 | 列表去重排序显示 | 3 | 810 | 1939 | 399 | 155952 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过；guide shape=script shapeWhy=默认脚本：文本数据用代码；工具序列：ltools_guide → ltools_staging_create → ltools_staging_save |
| 12 | 复制正式动作并最小改动 | 7 | 897 | 5042 | 437 | 372566 | 1 | 0 | ✅ | 0 | 复制 01m9j96kbm9pwd10ndbbaj8b9h 后只改 description，sourceDiff 可用；guide shape=either shapeWhy=保持原形态；工具序列：ltools_guide → ltools_actions_list → ltools_staging_create → ltools_staging_read → ltools_staging_edit → ltools_staging_check → ltools_staging_save |
| 13 | 脚本动作写选区记录 | 3 | 963 | 2160 | 551 | 156654 | 0 | 0 | ✅ | 0 | create(shape=script, text, check) → contracts；guide shape=script shapeWhy=默认脚本：文本数据用代码；工具序列：ltools_guide → ltools_staging_create → ltools_staging_save |
| 14 | 未知单元冷启动（二维码生成） | 5 | 811 | 3113 | 1569 | 261104 | 0 | 0 | ✅ | 0 | guide 未命中（默认脚本）→ units 发现 image.qrcodeGen → create(check) 通过；guide shape=script shapeWhy=默认脚本：文本数据用代码；工具序列：ltools_guide → ltools_units → ltools_units → ltools_staging_create → ltools_staging_save |
| 15 | 带界面的小工具（自绘窗口） | 4 | 1751 | 2957 | 524 | 213005 | 0 | 0 | ✅ | 0 | guide=script／skills/script；create(shape=script, check)：首次通过；真跑 state=ok traces=1 finished=True timedOut=False；guide shape=script shapeWhy=默认脚本：文本数据用代码；工具序列：ltools_guide → ltools_staging_create → ltools_staging_run → ltools_staging_save |
| | 合计 | 52 | 13092 | 34703 | 7562 | 2718521 | 1 | 0 | | | |

- 任务内 check 1 次、run_output 0 次（wait=true 拿终态的不再补跑 run_output；第 12 条的 check 只为 sourceDiff）。

| 指标 | 值 |
|------|----|
| guide 默认 | ✅ 回执 225 字符（预算 500）（225 字符） |
| guide 任务 | ✅ 回执 435 字符（预算 600）（435 字符） |
| knowledge 大纲 | ✅ 449 字符；sections=7（449 字符） |
| knowledge 单节 | ✅ 350 字符；section=find（350 字符） |
| units 索引 | ✅ 2912 字符；units=30（2912 字符） |
| 干净 check | ✅ 434 字符（ok=True）（434 字符） |
| 错误 check | ✅ 662 字符，blocking=1（662 字符） |
| StepText 2 步 | ✅ 238 字符（含注释与变量声明）（238 字符） |
| StepText 写回 | ✅ 一字不差（238 字符） |
| 形态探针·默认脚本 | ✅ guide shape=script why=默认脚本：文本数据用代码（435 字符）；create shape=script why=默认脚本：文本数据用代码（1099 字符）runnable=True（1534 字符） |
| 形态探针·组合步骤 | ✅ guide shape=steps why=组合：需单步或界面（389 字符）；create shape=steps why=组合：需单步或界面（1081 字符）runnable=True（1470 字符） |
| 配置 / 采纳探针 | ✅ guide→skills/config·config_get；config_get panel/superPanel rev=64位；config_patch 缺路径 code=not_found 零落盘=True；未保存 adopt code=draft_not_saved（2049 字符）（2049 字符） |
| 改动作复用同源草稿 | ✅ guide shape=either next=staging_list；copy next=ltools_staging_read；staging_list baseActionId 命中；原地 edit 后同源草稿数 11→11（未新建）（115602 字符） |

| 真实动作 | revision 长度 | 文本字符 | 往返一致 |
|----------|-------------:|---------:|:--------:|
| 01m9j96kbm9pwd10ndbbaj8b9h | 64 | 332 | ✅ |
| 01m98azrc1jtfd8ycpfwqr5ybg | 64 | 494 | ✅ |
| 01m9xkq7yskzdmr464tx43z9gj | 64 | 35968 | ✅ |
| sample-image-print | 64 | 16018 | ✅ |
| 01m9jea1pyre4chnvkywkykp31 | 64 | 575 | ✅ |

### 按工具拆解

| 工具 | 调用 | 请求字符 | 回执字符 |
|------|-----:|---------:|---------:|
| ltools_staging_list | 3 | 34 | 162730 |
| ltools_staging_read | 14 | 560 | 116900 |
| ltools_staging_create | 27 | 11010 | 25573 |
| ltools_guide | 21 | 1049 | 8653 |
| ltools_staging_save | 15 | 2287 | 6270 |
| ltools_staging_write | 10 | 71984 | 5707 |
| ltools_units | 3 | 68 | 4268 |
| ltools_staging_delete | 27 | 1080 | 3861 |
| ltools_staging_check | 3 | 134 | 2761 |
| ltools_actions_list | 3 | 36 | 2340 |
| ltools_staging_run | 2 | 251 | 1728 |
| ltools_staging_edit | 2 | 845 | 808 |
| ltools_knowledge | 2 | 59 | 799 |
| ltools_staging_adopt | 1 | 40 | 325 |
| ltools_config_get | 2 | 78 | 316 |
| ltools_config_patch | 1 | 129 | 242 |
