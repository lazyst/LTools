# Golden task 执行结果（真实 MCP 客户端）

由 `tests/AiGolden` 生成：`dotnet run -- --label "P0 基线"`。多轮结果按 label 保留。

## 验收数字

| 项 | 目标 | P0 基线 | P4 常驻面 | 结果 |
|----|------|---------:|---------:|:----:|
| tools/list token | ≤2200 | 2853 | 1845 | ✅ |
| 快乐路径调用 | 3（含 run 4） | 5 | 3 | ✅ |
| 干净 check 字符 | ≤700 | 938 | 424 | ✅ |
| 错误 check 字符 | ≤1500 | 3319 | 652 | ✅ |
| 2 步 StepText 字符 | ≤800 | 0 | 238 | ✅ |
| 每任务总输入 | ≤基线 -25% | 1038029 | 410208（-60.5%） | ✅ |
| 每任务回执字符 | 下降 | 61932 | 26354 | ✅ |
| 任务全绿 | 14/14 | 14/14 | 14/14 | ✅ |

## 运行：P0 基线

- 时间：2026-12-11 01:38:08
- 工具：12 个 · tools/list 11568 字符 ≈2853 token · allowRealRun：True
- 真跑 / 轨迹：✅ wait=true runId=run_2b37ae23 state=ok traces=2/2 outputs=y:空 finished=True
- 真实动作库文本往返：✅ P2 前：跳过真实动作库文本往返

| # | 任务 | 工具调用 | 请求字符 | 回执字符 | 输入估算 | check | run_output | blocking | 说明 |
|---|------|---------:|---------:|---------:|---------:|:-----:|:----------:|---------:|------|
| 1 | 等窗口出现并提示 | 5 | 884 | 5173 | 74136 | — | — | ✅ | 0 | 首次通过 |
| 2 | 剪贴板去空格写回 | 5 | 899 | 4303 | 70562 | — | — | ✅ | 0 | 首次通过 |
| 3 | 截前台窗口并识字 | 5 | 869 | 3863 | 68467 | — | — | ✅ | 0 | 首次通过 |
| 4 | 打开网页读标题 | 5 | 927 | 3769 | 68381 | — | — | ✅ | 0 | 首次通过 |
| 5 | 抓网页列表前 5 条 | 5 | 1308 | 4928 | 70854 | — | — | ✅ | 0 | 首次通过 |
| 6 | 解析 JSON 取字段 | 5 | 839 | 3980 | 70280 | — | — | ✅ | 0 | 首次通过 |
| 7 | 剪贴板百分比求和 | 5 | 1080 | 4931 | 71869 | — | — | ✅ | 0 | 首次通过 |
| 8 | 选中文件运行命令 | 5 | 1227 | 4691 | 70641 | — | — | ✅ | 0 | 首次通过 |
| 9 | 激活窗口并按控件名点击 | 5 | 742 | 3717 | 67690 | — | — | ✅ | 0 | 首次通过 |
| 10 | 用 ui.xaml 显示信息卡 | 5 | 993 | 2969 | 67592 | — | — | ✅ | 0 | 首次通过 |
| 11 | 列表去重排序显示 | 5 | 1011 | 4534 | 71486 | — | — | ✅ | 0 | 首次通过 |
| 12 | 复制正式动作并最小改动 | 6 | 639 | 4794 | 88301 | — | — | ✅ | 0 | 复制 01m8m8x03h87v41y9kz2kjk1dh 后只改 description，sourceDiff 可用 |
| 13 | 脚本动作写选区记录 | 5 | 822 | 4344 | 70788 | — | — | ✅ | 0 | create(shape) → write(source) → check |
| 14 | 未知单元冷启动（二维码生成） | 7 | 956 | 5936 | 106982 | — | — | ✅ | 0 | guide 未命中 → units 发现 image.qrcodeGen → 首次通过 |
| | 合计 | 73 | 13196 | 61932 | 1038029 | — | — | | | |

- 任务内 check — 次、run_output — 次（wait=true 拿终态的不再补跑 run_output；第 12 条的 check 只为 sourceDiff）。

| 指标 | 值 |
|------|----|
| guide(brief) | ✅ 回执 1393 字符（预算 2000）（1393 字符） |
| guide(normal) | ✅ 回执 3509 字符（预算 4000）（3509 字符） |
| units_list 默认 | ✅ 4572 字符；units=30（4572 字符） |
| 干净 check | ❌ 938 字符（ok=True）（938 字符） |
| 错误 check | ❌ 3319 字符，blocking=1（3319 字符） |
| StepText 2 步 | ✅ 本轮服务未提供 stepsText / format=text（P2 前）（0 字符） |

### 按工具拆解

| 工具 | 调用 | 请求字符 | 回执字符 |
|------|-----:|---------:|---------:|
| ltools_guide | 16 | 685 | 24146 |
| ltools_staging_check | 16 | 975 | 23950 |
| ltools_staging_write | 16 | 8749 | 13643 |
| ltools_staging_create | 16 | 1737 | 8306 |
| ltools_units_list | 2 | 43 | 5003 |
| ltools_staging_save | 14 | 2123 | 2324 |
| ltools_staging_list | 1 | 2 | 2205 |
| ltools_staging_delete | 16 | 640 | 1040 |
| ltools_staging_run | 1 | 208 | 837 |
| ltools_units_get | 1 | 25 | 675 |
| ltools_actions_list | 1 | 12 | 501 |
| ltools_staging_patch | 1 | 193 | 458 |

## 运行：P1P2 后

- 时间：2026-12-11 02:12:59
- 工具：10 个 · tools/list 8740 字符 ≈2162 token · allowRealRun：True
- 真跑 / 轨迹：✅ wait=true runId=run_4e6a9bce state=ok traces=2/2 outputs=y:3 finished=True
- 真实动作库文本往返：✅ 真实动作库 5 份逐份往返一致

| # | 任务 | 工具调用 | 请求字符 | 回执字符 | 输入估算 | check | run_output | blocking | 说明 |
|---|------|---------:|---------:|---------:|---------:|:-----:|:----------:|---------:|------|
| 1 | 等窗口出现并提示 | 3 | 829 | 3160 | 32988 | — | — | ✅ | 0 | create(program, check) 首次通过 |
| 2 | 剪贴板去空格写回 | 3 | 844 | 2219 | 31129 | — | — | ✅ | 0 | create(program, check) 首次通过 |
| 3 | 截前台窗口并识字 | 3 | 814 | 1701 | 30034 | — | — | ✅ | 0 | create(program, check) 首次通过 |
| 4 | 打开网页读标题 | 3 | 872 | 1644 | 30037 | — | — | ✅ | 0 | create(program, check) 首次通过 |
| 5 | 抓网页列表前 5 条 | 3 | 1253 | 1648 | 30803 | — | — | ✅ | 0 | create(program, check) 首次通过 |
| 6 | 解析 JSON 取字段 | 3 | 784 | 2324 | 31214 | — | — | ✅ | 0 | create(program, check) 首次通过 |
| 7 | 剪贴板百分比求和 | 3 | 1025 | 2219 | 31491 | — | — | ✅ | 0 | create(program, check) 首次通过 |
| 8 | 选中文件运行命令 | 3 | 1172 | 1700 | 30747 | — | — | ✅ | 0 | create(program, check) 首次通过 |
| 9 | 激活窗口并按控件名点击 | 3 | 687 | 1679 | 29732 | — | — | ✅ | 0 | create(program, check) 首次通过 |
| 10 | 用 ui.xaml 显示信息卡 | 3 | 938 | 1652 | 30179 | — | — | ✅ | 0 | create(program, check) 首次通过 |
| 11 | 列表去重排序显示 | 3 | 956 | 2319 | 31553 | — | — | ✅ | 0 | create(program, check) 首次通过 |
| 12 | 复制正式动作并最小改动 | 6 | 745 | 4343 | 70390 | — | — | ✅ | 0 | 复制 01m8m8x03h87v41y9kz2kjk1dh 后只改 description，sourceDiff 可用 |
| 13 | 脚本动作写选区记录 | 3 | 854 | 2295 | 31258 | — | — | ✅ | 0 | create(shape=script, source, check) → contracts |
| 14 | 未知单元冷启动（二维码生成） | 5 | 899 | 4273 | 58198 | — | — | ✅ | 0 | guide 未命中 → units_list/units_get 发现 image.qrcodeGen → create(check) 通过 |
| | 合计 | 47 | 12672 | 33176 | 499753 | — | — | | | |

- 任务内 check — 次、run_output — 次（wait=true 拿终态的不再补跑 run_output；第 12 条的 check 只为 sourceDiff）。

| 指标 | 值 |
|------|----|
| guide(brief) | ✅ 回执 1414 字符（预算 2000）（1414 字符） |
| guide(normal) | ✅ 回执 3662 字符（预算 4000）（3662 字符） |
| units_list 默认 | ✅ 4572 字符；units=30（4572 字符） |
| 干净 check | ✅ 270 字符（ok=True）（270 字符） |
| 错误 check | ✅ 451 字符，blocking=1（451 字符） |
| StepText 2 步 | ✅ 282 字符（含注释与变量声明）（282 字符） |
| StepText 写回 | ✅ 一字不差（282 字符） |

| 真实动作 | revision 长度 | 文本字符 | 往返一致 |
|----------|-------------:|---------:|:--------:|
| 01m8m8x03h87v41y9kz2kjk1dh | 64 | 145 | ✅ |
| 01m98azrc1jtfd8ycpfwqr5ybg | 64 | 195 | ✅ |
| sample-image-print | 64 | 14092 | ✅ |
| 01m97wbtv5dzrwrrpr76zwyhy4 | 64 | 1745 | ✅ |
| 01m8kjgkb2451815hd26r7j6cz | 64 | 213 | ✅ |

### 按工具拆解

| 工具 | 调用 | 请求字符 | 回执字符 |
|------|-----:|---------:|---------:|
| ltools_staging_open | 12 | 672 | 38246 |
| ltools_guide | 16 | 685 | 24614 |
| ltools_staging_create | 22 | 9291 | 10486 |
| ltools_units_list | 2 | 43 | 5003 |
| ltools_staging_save | 14 | 3271 | 3066 |
| ltools_staging_list | 1 | 2 | 2205 |
| ltools_staging_write | 10 | 31213 | 2022 |
| ltools_staging_delete | 22 | 880 | 1430 |
| ltools_staging_check | 3 | 207 | 1406 |
| ltools_actions_list | 2 | 24 | 1002 |
| ltools_units_get | 1 | 25 | 675 |
| ltools_staging_run | 1 | 208 | 652 |
| ltools_run_output | 1 | 51 | 536 |
| ltools_staging_patch | 1 | 193 | 273 |

## 运行：P3 后

- 时间：2026-12-11 09:34:07
- 工具：10 个 · tools/list 8732 字符 ≈2158 token · allowRealRun：True
- 真跑 / 轨迹：✅ wait=true runId=run_44221881 state=ok traces=2/2 outputs=y:3 finished=True
- 真实动作库文本往返：✅ 真实动作库 5 份逐份往返一致

| # | 任务 | 工具调用 | 请求字符 | 回执字符 | 输入估算 | check | run_output | blocking | 说明 |
|---|------|---------:|---------:|---------:|---------:|:-----:|:----------:|---------:|------|
| 1 | 等窗口出现并提示 | 3 | 829 | 2361 | 31366 | — | — | ✅ | 0 | create(program, check) 首次通过 |
| 2 | 剪贴板去空格写回 | 3 | 844 | 1742 | 30151 | — | — | ✅ | 0 | create(program, check) 首次通过 |
| 3 | 截前台窗口并识字 | 3 | 814 | 1767 | 30142 | — | — | ✅ | 0 | create(program, check) 首次通过 |
| 4 | 打开网页读标题 | 3 | 872 | 1710 | 30145 | — | — | ✅ | 0 | create(program, check) 首次通过 |
| 5 | 抓网页列表前 5 条 | 3 | 1253 | 1714 | 30911 | — | — | ✅ | 0 | create(program, check) 首次通过 |
| 6 | 解析 JSON 取字段 | 3 | 784 | 1847 | 30236 | — | — | ✅ | 0 | create(program, check) 首次通过 |
| 7 | 剪贴板百分比求和 | 3 | 1025 | 1742 | 30513 | — | — | ✅ | 0 | create(program, check) 首次通过 |
| 8 | 选中文件运行命令 | 3 | 1172 | 1766 | 30855 | — | — | ✅ | 0 | create(program, check) 首次通过 |
| 9 | 激活窗口并按控件名点击 | 3 | 687 | 1755 | 29860 | — | — | ✅ | 0 | create(program, check) 首次通过 |
| 10 | 用 ui.xaml 显示信息卡 | 3 | 938 | 1718 | 30287 | — | — | ✅ | 0 | create(program, check) 首次通过 |
| 11 | 列表去重排序显示 | 3 | 956 | 1842 | 30575 | — | — | ✅ | 0 | create(program, check) 首次通过 |
| 12 | 复制正式动作并最小改动 | 6 | 745 | 3544 | 66347 | — | — | ✅ | 0 | 复制 01m8m8x03h87v41y9kz2kjk1dh 后只改 description，sourceDiff 可用 |
| 13 | 脚本动作写选区记录 | 3 | 854 | 1818 | 30280 | — | — | ✅ | 0 | create(shape=script, source, check) → contracts |
| 14 | 未知单元冷启动（二维码生成） | 5 | 899 | 3433 | 54777 | — | — | ✅ | 0 | guide 未命中 → units_list/units_get 发现 image.qrcodeGen → create(check) 通过 |
| | 合计 | 47 | 12672 | 28759 | 486445 | — | — | | | |

- 任务内 check — 次、run_output — 次（wait=true 拿终态的不再补跑 run_output；第 12 条的 check 只为 sourceDiff）。

| 指标 | 值 |
|------|----|
| guide 默认 | ✅ 回执 1620 字符（预算 2000）（1620 字符） |
| guide brief | ✅ 回执 937 字符（预算 2000）（937 字符） |
| guide normal | ✅ 回执 1574 字符（预算 2000）（1574 字符） |
| units_list 默认 | ✅ 2861 字符；units=30（2861 字符） |
| 干净 check | ✅ 270 字符（ok=True）（270 字符） |
| 错误 check | ✅ 451 字符，blocking=1（451 字符） |
| StepText 2 步 | ✅ 282 字符（含注释与变量声明）（282 字符） |
| StepText 写回 | ✅ 一字不差（282 字符） |

| 真实动作 | revision 长度 | 文本字符 | 往返一致 |
|----------|-------------:|---------:|:--------:|
| 01m8m8x03h87v41y9kz2kjk1dh | 64 | 145 | ✅ |
| 01m98azrc1jtfd8ycpfwqr5ybg | 64 | 195 | ✅ |
| sample-image-print | 64 | 14092 | ✅ |
| 01m97wbtv5dzrwrrpr76zwyhy4 | 64 | 1745 | ✅ |
| 01m8kjgkb2451815hd26r7j6cz | 64 | 213 | ✅ |

### 按工具拆解

| 工具 | 调用 | 请求字符 | 回执字符 |
|------|-----:|---------:|---------:|
| ltools_staging_open | 12 | 672 | 38246 |
| ltools_guide | 17 | 703 | 19293 |
| ltools_staging_create | 22 | 9291 | 10486 |
| ltools_units_list | 2 | 43 | 3189 |
| ltools_staging_save | 14 | 3271 | 3066 |
| ltools_staging_list | 1 | 2 | 2205 |
| ltools_staging_write | 10 | 31213 | 2022 |
| ltools_staging_delete | 22 | 880 | 1430 |
| ltools_staging_check | 3 | 207 | 1406 |
| ltools_actions_list | 2 | 24 | 1002 |
| ltools_units_get | 1 | 25 | 737 |
| ltools_staging_run | 1 | 208 | 652 |
| ltools_run_output | 1 | 51 | 536 |
| ltools_staging_patch | 1 | 193 | 273 |

## 运行：P4 后

- 时间：2026-12-11 10:16:59
- 工具：10 个 · tools/list 8786 字符 ≈2170 token · allowRealRun：True
- 真跑 / 轨迹：✅ wait=true runId=run_24460135 state=ok traces=2/2 outputs=y:3 finished=True
- 真实动作库文本往返：✅ 真实动作库 5 份逐份往返一致

| # | 任务 | 工具调用 | 请求字符 | 回执字符 | 输入估算 | check | run_output | blocking | 说明 |
|---|------|---------:|---------:|---------:|---------:|:-----:|:----------:|---------:|------|
| 1 | 等窗口出现并提示 | 3 | 829 | 2481 | 31593 | 0 | 0 | ✅ | 0 | create(program, check) 首次通过 |
| 2 | 剪贴板去空格写回 | 3 | 844 | 1862 | 30378 | 0 | 0 | ✅ | 0 | create(program, check) 首次通过 |
| 3 | 截前台窗口并识字 | 3 | 814 | 1887 | 30369 | 0 | 0 | ✅ | 0 | create(program, check) 首次通过 |
| 4 | 打开网页读标题 | 3 | 872 | 1830 | 30372 | 0 | 0 | ✅ | 0 | create(program, check) 首次通过 |
| 5 | 抓网页列表前 5 条 | 3 | 1253 | 1834 | 31138 | 0 | 0 | ✅ | 0 | create(program, check) 首次通过 |
| 6 | 解析 JSON 取字段 | 3 | 784 | 1967 | 30463 | 0 | 0 | ✅ | 0 | create(program, check) 首次通过 |
| 7 | 剪贴板百分比求和 | 3 | 1025 | 1862 | 30740 | 0 | 0 | ✅ | 0 | create(program, check) 首次通过 |
| 8 | 选中文件运行命令 | 3 | 1172 | 1886 | 31082 | 0 | 0 | ✅ | 0 | create(program, check) 首次通过 |
| 9 | 激活窗口并按控件名点击 | 3 | 687 | 1875 | 30087 | 0 | 0 | ✅ | 0 | create(program, check) 首次通过 |
| 10 | 用 ui.xaml 显示信息卡 | 3 | 938 | 1838 | 30514 | 0 | 0 | ✅ | 0 | create(program, check) 首次通过 |
| 11 | 列表去重排序显示 | 3 | 956 | 1962 | 30802 | 0 | 0 | ✅ | 0 | create(program, check) 首次通过 |
| 12 | 复制正式动作并最小改动 | 6 | 745 | 3808 | 67088 | 1 | 0 | ✅ | 0 | 复制 01m8m8x03h87v41y9kz2kjk1dh 后只改 description，sourceDiff 可用（patch blocking=0 / token=True/True） |
| 13 | 脚本动作写选区记录 | 3 | 854 | 1938 | 30507 | 0 | 0 | ✅ | 0 | create(shape=script, source, check) → contracts |
| 14 | 未知单元冷启动（二维码生成） | 5 | 899 | 3553 | 55112 | 0 | 0 | ✅ | 0 | guide 未命中 → units_list/units_get 发现 image.qrcodeGen → create(check) 通过 |
| | 合计 | 47 | 12672 | 30583 | 490245 | 1 | 0 | | | |

- 任务内 check 1 次、run_output 0 次（wait=true 拿终态的不再补跑 run_output；第 12 条的 check 只为 sourceDiff）。

| 指标 | 值 |
|------|----|
| guide 默认 | ✅ 回执 1620 字符（预算 2000）（1620 字符） |
| guide brief | ✅ 回执 937 字符（预算 2000）（937 字符） |
| guide normal | ✅ 回执 1574 字符（预算 2000）（1574 字符） |
| units_list 默认 | ✅ 2861 字符；units=30（2861 字符） |
| 干净 check | ✅ 328 字符（ok=True）（328 字符） |
| 错误 check | ✅ 510 字符，blocking=1（510 字符） |
| StepText 2 步 | ✅ 282 字符（含注释与变量声明）（282 字符） |
| StepText 写回 | ✅ 一字不差（282 字符） |

| 真实动作 | revision 长度 | 文本字符 | 往返一致 |
|----------|-------------:|---------:|:--------:|
| 01m8m8x03h87v41y9kz2kjk1dh | 64 | 145 | ✅ |
| 01m98azrc1jtfd8ycpfwqr5ybg | 64 | 195 | ✅ |
| sample-image-print | 64 | 14092 | ✅ |
| 01m97wbtv5dzrwrrpr76zwyhy4 | 64 | 1745 | ✅ |
| 01m8kjgkb2451815hd26r7j6cz | 64 | 213 | ✅ |

### 按工具拆解

| 工具 | 调用 | 请求字符 | 回执字符 |
|------|-----:|---------:|---------:|
| ltools_staging_open | 12 | 672 | 38246 |
| ltools_guide | 17 | 703 | 19293 |
| ltools_staging_create | 22 | 9291 | 11844 |
| ltools_staging_save | 14 | 3271 | 3836 |
| ltools_units_list | 2 | 43 | 3189 |
| ltools_staging_list | 1 | 2 | 2835 |
| ltools_staging_write | 10 | 31213 | 2612 |
| ltools_staging_check | 3 | 207 | 1581 |
| ltools_staging_delete | 22 | 880 | 1430 |
| ltools_actions_list | 2 | 24 | 1002 |
| ltools_units_get | 1 | 25 | 737 |
| ltools_staging_run | 1 | 208 | 709 |
| ltools_staging_patch | 1 | 193 | 367 |

## 运行：脚本文件化后

- 时间：2026-12-11 11:44:08
- 工具：10 个 · tools/list 8786 字符 ≈2170 token · allowRealRun：True
- 真跑 / 轨迹：✅ wait=true runId=run_7683878b state=ok traces=2/2 outputs=y:3 finished=True
- 真实动作库文本往返：✅ 真实动作库 5 份逐份往返一致

| # | 任务 | 工具调用 | 请求字符 | 回执字符 | 输入估算 | check | run_output | blocking | 说明 |
|---|------|---------:|---------:|---------:|---------:|:-----:|:----------:|---------:|------|
| 1 | 等窗口出现并提示 | 3 | 829 | 2481 | 31593 | 0 | 0 | ✅ | 0 | create(program, check) 首次通过 |
| 2 | 剪贴板去空格写回 | 3 | 844 | 1862 | 30378 | 0 | 0 | ✅ | 0 | create(program, check) 首次通过 |
| 3 | 截前台窗口并识字 | 3 | 814 | 1887 | 30369 | 0 | 0 | ✅ | 0 | create(program, check) 首次通过 |
| 4 | 打开网页读标题 | 3 | 872 | 1830 | 30372 | 0 | 0 | ✅ | 0 | create(program, check) 首次通过 |
| 5 | 抓网页列表前 5 条 | 3 | 1253 | 1834 | 31138 | 0 | 0 | ✅ | 0 | create(program, check) 首次通过 |
| 6 | 解析 JSON 取字段 | 3 | 784 | 1967 | 30463 | 0 | 0 | ✅ | 0 | create(program, check) 首次通过 |
| 7 | 剪贴板百分比求和 | 3 | 1025 | 1862 | 30740 | 0 | 0 | ✅ | 0 | create(program, check) 首次通过 |
| 8 | 选中文件运行命令 | 3 | 1172 | 1886 | 31082 | 0 | 0 | ✅ | 0 | create(program, check) 首次通过 |
| 9 | 激活窗口并按控件名点击 | 3 | 687 | 1875 | 30087 | 0 | 0 | ✅ | 0 | create(program, check) 首次通过 |
| 10 | 用 ui.xaml 显示信息卡 | 3 | 938 | 1838 | 30514 | 0 | 0 | ✅ | 0 | create(program, check) 首次通过 |
| 11 | 列表去重排序显示 | 3 | 956 | 1962 | 30802 | 0 | 0 | ✅ | 0 | create(program, check) 首次通过 |
| 12 | 复制正式动作并最小改动 | 6 | 745 | 3808 | 67088 | 1 | 0 | ✅ | 0 | 复制 01m8m8x03h87v41y9kz2kjk1dh 后只改 description，sourceDiff 可用（patch blocking=0 / token=True/True） |
| 13 | 脚本动作写选区记录 | 3 | 854 | 1938 | 30507 | 0 | 0 | ✅ | 0 | create(shape=script, source, check) → contracts |
| 14 | 未知单元冷启动（二维码生成） | 5 | 899 | 3553 | 55112 | 0 | 0 | ✅ | 0 | guide 未命中 → units_list/units_get 发现 image.qrcodeGen → create(check) 通过 |
| | 合计 | 47 | 12672 | 30583 | 490245 | 1 | 0 | | | |

- 任务内 check 1 次、run_output 0 次（wait=true 拿终态的不再补跑 run_output；第 12 条的 check 只为 sourceDiff）。

| 指标 | 值 |
|------|----|
| guide 默认 | ✅ 回执 1620 字符（预算 2000）（1620 字符） |
| guide brief | ✅ 回执 937 字符（预算 2000）（937 字符） |
| guide normal | ✅ 回执 1574 字符（预算 2000）（1574 字符） |
| units_list 默认 | ✅ 2861 字符；units=30（2861 字符） |
| 干净 check | ✅ 328 字符（ok=True）（328 字符） |
| 错误 check | ✅ 510 字符，blocking=1（510 字符） |
| StepText 2 步 | ✅ 282 字符（含注释与变量声明）（282 字符） |
| StepText 写回 | ✅ 一字不差（282 字符） |

| 真实动作 | revision 长度 | 文本字符 | 往返一致 |
|----------|-------------:|---------:|:--------:|
| 01m8m8x03h87v41y9kz2kjk1dh | 64 | 145 | ✅ |
| 01m98azrc1jtfd8ycpfwqr5ybg | 64 | 195 | ✅ |
| sample-image-print | 64 | 14092 | ✅ |
| 01m97wbtv5dzrwrrpr76zwyhy4 | 64 | 1745 | ✅ |
| 01m8kjgkb2451815hd26r7j6cz | 64 | 213 | ✅ |

### 按工具拆解

| 工具 | 调用 | 请求字符 | 回执字符 |
|------|-----:|---------:|---------:|
| ltools_staging_open | 12 | 672 | 38246 |
| ltools_guide | 17 | 703 | 19293 |
| ltools_staging_create | 22 | 9291 | 11844 |
| ltools_staging_save | 14 | 3271 | 3836 |
| ltools_units_list | 2 | 43 | 3189 |
| ltools_staging_write | 10 | 31213 | 2612 |
| ltools_staging_list | 1 | 2 | 2523 |
| ltools_staging_check | 3 | 207 | 1581 |
| ltools_staging_delete | 22 | 880 | 1430 |
| ltools_actions_list | 2 | 24 | 1002 |
| ltools_units_get | 1 | 25 | 737 |
| ltools_staging_run | 1 | 208 | 710 |
| ltools_staging_patch | 1 | 193 | 367 |

## 运行：P4 形态判据

- 时间：2026-12-12 00:56:41
- 工具：10 个 · tools/list 8786 字符 ≈2170 token · allowRealRun：True
- 真跑 / 轨迹：✅ wait=true runId=run_14bc6ed5 state=ok traces=2/2 outputs=y:3 finished=True
- 真实动作库文本往返：✅ 真实动作库 5 份逐份往返一致

| # | 任务 | 工具调用 | 请求字符 | 回执字符 | 输入估算 | check | run_output | blocking | 说明 |
|---|------|---------:|---------:|---------:|---------:|:-----:|:----------:|---------:|------|
| 1 | 等窗口出现并提示 | 3 | 829 | 2113 | 30739 | 0 | 0 | ✅ | 0 | create(program, check) 首次通过 |
| 2 | 剪贴板去空格写回 | 3 | 844 | 2108 | 30752 | 0 | 0 | ✅ | 0 | create(program, check) 首次通过 |
| 3 | 截前台窗口并识字 | 3 | 814 | 2128 | 30733 | 0 | 0 | ✅ | 0 | create(program, check) 首次通过 |
| 4 | 打开网页读标题 | 3 | 872 | 2071 | 30736 | 0 | 0 | ✅ | 0 | create(program, check) 首次通过 |
| 5 | 抓网页列表前 5 条 | 3 | 1253 | 2075 | 31502 | 0 | 0 | ✅ | 0 | create(program, check) 首次通过 |
| 6 | 解析 JSON 取字段 | 3 | 784 | 2213 | 30837 | 0 | 0 | ✅ | 0 | create(program, check) 首次通过 |
| 7 | 剪贴板百分比求和 | 3 | 1025 | 2108 | 31114 | 0 | 0 | ✅ | 0 | create(program, check) 首次通过 |
| 8 | 选中文件运行命令 | 3 | 1172 | 2127 | 31446 | 0 | 0 | ✅ | 0 | create(program, check) 首次通过 |
| 9 | 激活窗口并按控件名点击 | 3 | 687 | 2116 | 30451 | 0 | 0 | ✅ | 0 | create(program, check) 首次通过 |
| 10 | 用 ui.xaml 显示信息卡 | 3 | 938 | 2079 | 30878 | 0 | 0 | ✅ | 0 | create(program, check) 首次通过 |
| 11 | 列表去重排序显示 | 3 | 956 | 2208 | 31176 | 0 | 0 | ✅ | 0 | create(program, check) 首次通过 |
| 12 | 复制正式动作并最小改动 | 6 | 745 | 3904 | 68151 | 1 | 0 | ✅ | 0 | 复制 01m9j96kbm9pwd10ndbbaj8b9h 后只改 description，sourceDiff 可用（patch blocking=0 / token=True/True） |
| 13 | 脚本动作写选区记录 | 3 | 1032 | 2184 | 31237 | 0 | 0 | ✅ | 0 | create(shape=script, source, check) → contracts |
| 14 | 未知单元冷启动（二维码生成） | 5 | 911 | 3801 | 55810 | 0 | 0 | ✅ | 0 | guide 未命中 → units_list/units_get 发现 image.qrcodeGen → create(check) 通过 |
| | 合计 | 47 | 12862 | 33235 | 495562 | 1 | 0 | | | |

- 任务内 check 1 次、run_output 0 次（wait=true 拿终态的不再补跑 run_output；第 12 条的 check 只为 sourceDiff）。

| 指标 | 值 |
|------|----|
| guide 默认 | ✅ 回执 1748 字符（预算 2000）（1748 字符） |
| guide brief | ✅ 回执 1065 字符（预算 2000）（1065 字符） |
| guide normal | ✅ 回执 1702 字符（预算 2000）（1702 字符） |
| shape · 等窗口出现 | ✅ shape=steps（期望 steps）（1073 字符） |
| shape · 把剪贴板文字转大写 | ✅ shape=script（期望 script）（1072 字符） |
| units_list 默认 | ✅ 2861 字符；units=30（2861 字符） |
| 干净 check | ✅ 328 字符（ok=True）（328 字符） |
| 错误 check | ✅ 510 字符，blocking=1（510 字符） |
| StepText 2 步 | ✅ 282 字符（含注释与变量声明）（282 字符） |
| StepText 写回 | ✅ 一字不差（282 字符） |

| 真实动作 | revision 长度 | 文本字符 | 往返一致 |
|----------|-------------:|---------:|:--------:|
| 01m9j96kbm9pwd10ndbbaj8b9h | 64 | 239 | ✅ |
| 01m98azrc1jtfd8ycpfwqr5ybg | 64 | 4981 | ✅ |
| sample-image-print | 64 | 14092 | ✅ |
| 01m9jea1pyre4chnvkywkykp31 | 64 | 848 | ✅ |
| 01m97wbtv5dzrwrrpr76zwyhy4 | 64 | 1745 | ✅ |

### 按工具拆解

| 工具 | 调用 | 请求字符 | 回执字符 |
|------|-----:|---------:|---------:|
| ltools_staging_open | 12 | 672 | 50452 |
| ltools_guide | 19 | 853 | 22972 |
| ltools_staging_create | 22 | 9469 | 14440 |
| ltools_staging_save | 14 | 3271 | 3836 |
| ltools_units_list | 2 | 43 | 3189 |
| ltools_staging_write | 10 | 41838 | 2613 |
| ltools_staging_list | 1 | 2 | 2205 |
| ltools_staging_delete | 22 | 880 | 1430 |
| ltools_staging_check | 3 | 207 | 1412 |
| ltools_actions_list | 2 | 24 | 1202 |
| ltools_units_get | 1 | 25 | 737 |
| ltools_staging_run | 1 | 208 | 710 |
| ltools_staging_patch | 1 | 193 | 286 |

## 运行：token 1+2

- 时间：2026-12-12 01:26:12
- 工具：10 个 · tools/list 8786 字符 ≈2170 token · allowRealRun：True
- 真跑 / 轨迹：✅ wait=true runId=run_c75add1c state=ok traces=2/2 outputs=y:3 finished=True
- 真实动作库文本往返：✅ 真实动作库 5 份逐份往返一致

| # | 任务 | 工具调用 | 请求字符 | 回执字符 | 输入估算 | check | run_output | blocking | 说明 |
|---|------|---------:|---------:|---------:|---------:|:-----:|:----------:|---------:|------|
| 1 | 等窗口出现并提示 | 3 | 829 | 2113 | 30739 | 0 | 0 | ✅ | 0 | create(program, check) 首次通过 |
| 2 | 剪贴板去空格写回 | 3 | 844 | 2108 | 30752 | 0 | 0 | ✅ | 0 | create(program, check) 首次通过 |
| 3 | 截前台窗口并识字 | 3 | 814 | 2128 | 30733 | 0 | 0 | ✅ | 0 | create(program, check) 首次通过 |
| 4 | 打开网页读标题 | 3 | 872 | 2071 | 30736 | 0 | 0 | ✅ | 0 | create(program, check) 首次通过 |
| 5 | 抓网页列表前 5 条 | 3 | 1253 | 2075 | 31502 | 0 | 0 | ✅ | 0 | create(program, check) 首次通过 |
| 6 | 解析 JSON 取字段 | 3 | 784 | 2213 | 30837 | 0 | 0 | ✅ | 0 | create(program, check) 首次通过 |
| 7 | 剪贴板百分比求和 | 3 | 1025 | 2108 | 31114 | 0 | 0 | ✅ | 0 | create(program, check) 首次通过 |
| 8 | 选中文件运行命令 | 3 | 1172 | 2127 | 31446 | 0 | 0 | ✅ | 0 | create(program, check) 首次通过 |
| 9 | 激活窗口并按控件名点击 | 3 | 687 | 2116 | 30451 | 0 | 0 | ✅ | 0 | create(program, check) 首次通过 |
| 10 | 用 ui.xaml 显示信息卡 | 3 | 938 | 2079 | 30878 | 0 | 0 | ✅ | 0 | create(program, check) 首次通过 |
| 11 | 列表去重排序显示 | 3 | 956 | 2208 | 31176 | 0 | 0 | ✅ | 0 | create(program, check) 首次通过 |
| 12 | 复制正式动作并最小改动 | 6 | 745 | 3904 | 68151 | 1 | 0 | ✅ | 0 | 复制 01m9j96kbm9pwd10ndbbaj8b9h 后只改 description，sourceDiff 可用（patch blocking=0 / token=True/True） |
| 13 | 脚本动作写选区记录 | 3 | 1032 | 2184 | 31237 | 0 | 0 | ✅ | 0 | create(shape=script, source, check) → contracts |
| 14 | 未知单元冷启动（二维码生成） | 5 | 911 | 3801 | 55810 | 0 | 0 | ✅ | 0 | guide 未命中 → units_list/units_get 发现 image.qrcodeGen → create(check) 通过 |
| | 合计 | 47 | 12862 | 33235 | 495562 | 1 | 0 | | | |

- 任务内 check 1 次、run_output 0 次（wait=true 拿终态的不再补跑 run_output；第 12 条的 check 只为 sourceDiff）。

| 指标 | 值 |
|------|----|
| guide 默认 | ✅ 回执 1748 字符（预算 2000）（1748 字符） |
| guide brief | ✅ 回执 1065 字符（预算 2000）（1065 字符） |
| guide normal | ✅ 回执 1702 字符（预算 2000）（1702 字符） |
| shape · 等窗口出现 | ✅ shape=steps（期望 steps）（1073 字符） |
| shape · 把剪贴板文字转大写 | ✅ shape=script（期望 script）（1072 字符） |
| units_list 默认 | ✅ 2861 字符；units=30（2861 字符） |
| 干净 check | ✅ 328 字符（ok=True）（328 字符） |
| 错误 check | ✅ 510 字符，blocking=1（510 字符） |
| StepText 2 步 | ✅ 282 字符（含注释与变量声明）（282 字符） |
| StepText 写回 | ✅ 一字不差（282 字符） |

| 真实动作 | revision 长度 | 文本字符 | 往返一致 |
|----------|-------------:|---------:|:--------:|
| 01m9j96kbm9pwd10ndbbaj8b9h | 64 | 239 | ✅ |
| 01m98azrc1jtfd8ycpfwqr5ybg | 64 | 4981 | ✅ |
| sample-image-print | 64 | 14092 | ✅ |
| 01m9jea1pyre4chnvkywkykp31 | 64 | 848 | ✅ |
| 01m97wbtv5dzrwrrpr76zwyhy4 | 64 | 1745 | ✅ |

### 按工具拆解

| 工具 | 调用 | 请求字符 | 回执字符 |
|------|-----:|---------:|---------:|
| ltools_staging_open | 12 | 672 | 50452 |
| ltools_guide | 19 | 853 | 22972 |
| ltools_staging_create | 22 | 9469 | 14440 |
| ltools_staging_save | 14 | 3271 | 3836 |
| ltools_units_list | 2 | 43 | 3189 |
| ltools_staging_write | 10 | 41838 | 2613 |
| ltools_staging_list | 1 | 2 | 2205 |
| ltools_staging_delete | 22 | 880 | 1430 |
| ltools_staging_check | 3 | 207 | 1412 |
| ltools_actions_list | 2 | 24 | 1202 |
| ltools_units_get | 1 | 25 | 737 |
| ltools_staging_run | 1 | 208 | 710 |
| ltools_staging_patch | 1 | 193 | 286 |

## 运行：token 3+4

- 时间：2026-12-12 01:48:57
- 工具：11 个 · tools/list 8677 字符 ≈2162 token · allowRealRun：True
- 真跑 / 轨迹：✅ wait=true runId=run_416b4bf3 state=ok traces=2/2 outputs=y:3 finished=True
- 真实动作库文本往返：✅ 真实动作库 5 份逐份往返一致

| # | 任务 | 工具调用 | 请求字符 | 回执字符 | 输入估算 | check | run_output | blocking | 说明 |
|---|------|---------:|---------:|---------:|---------:|:-----:|:----------:|---------:|------|
| 1 | 等窗口出现并提示 | 3 | 829 | 2001 | 30356 | 0 | 0 | ✅ | 0 | create(program, check) 首次通过 |
| 2 | 剪贴板去空格写回 | 3 | 844 | 1996 | 30369 | 0 | 0 | ✅ | 0 | create(program, check) 首次通过 |
| 3 | 截前台窗口并识字 | 3 | 814 | 2016 | 30350 | 0 | 0 | ✅ | 0 | create(program, check) 首次通过 |
| 4 | 打开网页读标题 | 3 | 872 | 1959 | 30353 | 0 | 0 | ✅ | 0 | create(program, check) 首次通过 |
| 5 | 抓网页列表前 5 条 | 3 | 1253 | 1963 | 31119 | 0 | 0 | ✅ | 0 | create(program, check) 首次通过 |
| 6 | 解析 JSON 取字段 | 3 | 784 | 2101 | 30454 | 0 | 0 | ✅ | 0 | create(program, check) 首次通过 |
| 7 | 剪贴板百分比求和 | 3 | 1025 | 1996 | 30731 | 0 | 0 | ✅ | 0 | create(program, check) 首次通过 |
| 8 | 选中文件运行命令 | 3 | 1172 | 2015 | 31063 | 0 | 0 | ✅ | 0 | create(program, check) 首次通过 |
| 9 | 激活窗口并按控件名点击 | 3 | 687 | 2004 | 30068 | 0 | 0 | ✅ | 0 | create(program, check) 首次通过 |
| 10 | 用 ui.xaml 显示信息卡 | 3 | 938 | 1967 | 30495 | 0 | 0 | ✅ | 0 | create(program, check) 首次通过 |
| 11 | 列表去重排序显示 | 3 | 956 | 2096 | 30793 | 0 | 0 | ✅ | 0 | create(program, check) 首次通过 |
| 12 | 复制正式动作并最小改动 | 6 | 745 | 3832 | 67481 | 1 | 0 | ✅ | 0 | 复制 01m9j96kbm9pwd10ndbbaj8b9h 后只改 description，sourceDiff 可用（patch blocking=0 / token=True/True） |
| 13 | 脚本动作写选区记录 | 3 | 1032 | 2072 | 30854 | 0 | 0 | ✅ | 0 | create(shape=script, source, check) → contracts |
| 14 | 未知单元冷启动（二维码生成） | 5 | 911 | 3689 | 55209 | 0 | 0 | ✅ | 0 | guide 未命中 → units_list/units_get 发现 image.qrcodeGen → create(check) 通过 |
| | 合计 | 47 | 12862 | 31707 | 489695 | 1 | 0 | | | |

- 任务内 check 1 次、run_output 0 次（wait=true 拿终态的不再补跑 run_output；第 12 条的 check 只为 sourceDiff）。

| 指标 | 值 |
|------|----|
| guide 默认 | ✅ 回执 1748 字符（预算 2000）（1748 字符） |
| guide brief | ✅ 回执 1065 字符（预算 2000）（1065 字符） |
| guide normal | ✅ 回执 1702 字符（预算 2000）（1702 字符） |
| shape · 等窗口出现 | ✅ shape=steps（期望 steps）（1073 字符） |
| shape · 把剪贴板文字转大写 | ✅ shape=script（期望 script）（1072 字符） |
| units_list 默认 | ✅ 2861 字符；units=30（2861 字符） |
| 干净 check | ✅ 312 字符（ok=True）（312 字符） |
| 错误 check | ✅ 494 字符，blocking=1（494 字符） |
| StepText 2 步 | ✅ 282 字符（含注释与变量声明）（282 字符） |
| StepText 写回 | ✅ 一字不差（282 字符） |

| 真实动作 | revision 长度 | 文本字符 | 往返一致 |
|----------|-------------:|---------:|:--------:|
| 01m9j96kbm9pwd10ndbbaj8b9h | 64 | 239 | ✅ |
| 01m98azrc1jtfd8ycpfwqr5ybg | 64 | 4981 | ✅ |
| sample-image-print | 64 | 14092 | ✅ |
| 01m9jea1pyre4chnvkywkykp31 | 64 | 848 | ✅ |
| 01m97wbtv5dzrwrrpr76zwyhy4 | 64 | 1745 | ✅ |

### 按工具拆解

| 工具 | 调用 | 请求字符 | 回执字符 |
|------|-----:|---------:|---------:|
| ltools_staging_open | 12 | 672 | 50452 |
| ltools_guide | 19 | 853 | 22972 |
| ltools_staging_create | 22 | 9469 | 13712 |
| ltools_units_list | 2 | 43 | 3189 |
| ltools_staging_save | 14 | 3271 | 3052 |
| ltools_staging_write | 10 | 41838 | 2613 |
| ltools_staging_list | 1 | 2 | 2205 |
| ltools_staging_delete | 22 | 880 | 1430 |
| ltools_staging_check | 3 | 207 | 1364 |
| ltools_actions_list | 2 | 24 | 1202 |
| ltools_units_get | 1 | 25 | 737 |
| ltools_staging_run | 1 | 208 | 670 |
| ltools_staging_patch | 1 | 193 | 286 |

## 运行：改法 5

- 时间：2026-12-12 02:08:13
- 工具：11 个 · tools/list 8732 字符 ≈2177 token · allowRealRun：True
- 真跑 / 轨迹：✅ wait=true runId=run_d04b1bc9 state=ok traces=2/2 outputs=y:3 finished=True
- 真实动作库文本往返：✅ 真实动作库 5 份逐份往返一致

| # | 任务 | 工具调用 | 请求字符 | 回执字符 | 输入估算 | check | run_output | blocking | 说明 |
|---|------|---------:|---------:|---------:|---------:|:-----:|:----------:|---------:|------|
| 1 | 等窗口出现并提示 | 3 | 829 | 2001 | 30521 | 0 | 0 | ✅ | 0 | create(program, check) 首次通过 |
| 2 | 剪贴板去空格写回 | 3 | 844 | 2002 | 30546 | 0 | 0 | ✅ | 0 | create(program, check) 首次通过 |
| 3 | 截前台窗口并识字 | 3 | 814 | 2016 | 30515 | 0 | 0 | ✅ | 0 | create(program, check) 首次通过 |
| 4 | 打开网页读标题 | 3 | 872 | 1959 | 30518 | 0 | 0 | ✅ | 0 | create(program, check) 首次通过 |
| 5 | 抓网页列表前 5 条 | 3 | 1253 | 1963 | 31284 | 0 | 0 | ✅ | 0 | create(program, check) 首次通过 |
| 6 | 解析 JSON 取字段 | 3 | 784 | 2107 | 30631 | 0 | 0 | ✅ | 0 | create(program, check) 首次通过 |
| 7 | 剪贴板百分比求和 | 3 | 1025 | 2002 | 30908 | 0 | 0 | ✅ | 0 | create(program, check) 首次通过 |
| 8 | 选中文件运行命令 | 3 | 1172 | 2021 | 31240 | 0 | 0 | ✅ | 0 | create(program, check) 首次通过 |
| 9 | 激活窗口并按控件名点击 | 3 | 687 | 2004 | 30233 | 0 | 0 | ✅ | 0 | create(program, check) 首次通过 |
| 10 | 用 ui.xaml 显示信息卡 | 3 | 938 | 1967 | 30660 | 0 | 0 | ✅ | 0 | create(program, check) 首次通过 |
| 11 | 列表去重排序显示 | 3 | 956 | 2102 | 30970 | 0 | 0 | ✅ | 0 | create(program, check) 首次通过 |
| 12 | 复制正式动作并最小改动 | 6 | 745 | 3832 | 67811 | 1 | 0 | ✅ | 0 | 复制 01m9j96kbm9pwd10ndbbaj8b9h 后只改 description，sourceDiff 可用（patch blocking=0 / token=True/True） |
| 13 | 脚本动作写选区记录 | 3 | 1032 | 2078 | 31031 | 0 | 0 | ✅ | 0 | create(shape=script, source, check) → contracts |
| 14 | 未知单元冷启动（二维码生成） | 5 | 911 | 3689 | 55484 | 0 | 0 | ✅ | 0 | guide 未命中 → units_list/units_get 发现 image.qrcodeGen → create(check) 通过 |
| | 合计 | 47 | 12862 | 31743 | 492352 | 1 | 0 | | | |

- 任务内 check 1 次、run_output 0 次（wait=true 拿终态的不再补跑 run_output；第 12 条的 check 只为 sourceDiff）。

| 指标 | 值 |
|------|----|
| guide 默认 | ✅ 回执 1748 字符（预算 2000）（1748 字符） |
| guide brief | ✅ 回执 1071 字符（预算 2000）（1071 字符） |
| guide normal | ✅ 回执 1694 字符（预算 2000）（1694 字符） |
| shape · 等窗口出现 | ✅ shape=steps（期望 steps）（1073 字符） |
| shape · 把剪贴板文字转大写 | ✅ shape=script（期望 script）（1078 字符） |
| units_list 默认 | ✅ 2861 字符；units=30（2861 字符） |
| 干净 check | ✅ 312 字符（ok=True）（312 字符） |
| 错误 check | ✅ 494 字符，blocking=1（494 字符） |
| StepText 2 步 | ✅ 282 字符（含注释与变量声明）（282 字符） |
| StepText 写回 | ✅ 一字不差（282 字符） |

| 真实动作 | revision 长度 | 文本字符 | 往返一致 |
|----------|-------------:|---------:|:--------:|
| 01m9j96kbm9pwd10ndbbaj8b9h | 64 | 239 | ✅ |
| 01m98azrc1jtfd8ycpfwqr5ybg | 64 | 4981 | ✅ |
| sample-image-print | 64 | 14092 | ✅ |
| 01m9jea1pyre4chnvkywkykp31 | 64 | 848 | ✅ |
| 01m97wbtv5dzrwrrpr76zwyhy4 | 64 | 1745 | ✅ |

### 按工具拆解

| 工具 | 调用 | 请求字符 | 回执字符 |
|------|-----:|---------:|---------:|
| ltools_staging_open | 12 | 672 | 50452 |
| ltools_guide | 19 | 853 | 23012 |
| ltools_staging_create | 22 | 9469 | 13712 |
| ltools_units_list | 2 | 43 | 3189 |
| ltools_staging_save | 14 | 3271 | 3052 |
| ltools_staging_write | 10 | 41838 | 2613 |
| ltools_staging_list | 1 | 2 | 2205 |
| ltools_staging_delete | 22 | 880 | 1430 |
| ltools_staging_check | 3 | 207 | 1364 |
| ltools_actions_list | 2 | 24 | 1202 |
| ltools_units_get | 1 | 25 | 737 |
| ltools_staging_run | 1 | 208 | 671 |
| ltools_staging_patch | 1 | 193 | 286 |

## 运行：P1 知识面

- 时间：2026-12-12 15:26:12
- 工具：9 个 · tools/list 7673 字符 ≈1909 token · allowRealRun：True
- 真跑 / 轨迹：✅ wait=true runId=run_76cca68f state=ok traces=2/2 outputs=y:3 finished=True
- 真实动作库文本往返：✅ 真实动作库 5 份逐份往返一致

| # | 任务 | 工具调用 | 请求字符 | 回执字符 | 输入估算 | check | run_output | blocking | 说明 |
|---|------|---------:|---------:|---------:|---------:|:-----:|:----------:|---------:|------|
| 1 | 等窗口出现并提示 | 3 | 826 | 1183 | 25699 | 0 | 0 | ✅ | 0 | create(program, check) 首次通过 |
| 2 | 剪贴板去空格写回 | 3 | 841 | 1175 | 25706 | 0 | 0 | ✅ | 0 | create(program, check) 首次通过 |
| 3 | 截前台窗口并识字 | 3 | 811 | 1192 | 25681 | 0 | 0 | ✅ | 0 | create(program, check) 首次通过 |
| 4 | 打开网页读标题 | 3 | 869 | 1132 | 25678 | 0 | 0 | ✅ | 0 | create(program, check) 首次通过 |
| 5 | 抓网页列表前 5 条 | 3 | 1250 | 1136 | 26444 | 0 | 0 | ✅ | 0 | create(program, check) 首次通过 |
| 6 | 解析 JSON 取字段 | 3 | 781 | 1229 | 25689 | 0 | 0 | ✅ | 0 | create(program, check) 首次通过 |
| 7 | 剪贴板百分比求和 | 3 | 1022 | 1175 | 26068 | 0 | 0 | ✅ | 0 | create(program, check) 首次通过 |
| 8 | 选中文件运行命令 | 3 | 1169 | 1182 | 26376 | 0 | 0 | ✅ | 0 | create(program, check) 首次通过 |
| 9 | 激活窗口并按控件名点击 | 3 | 684 | 1186 | 25411 | 0 | 0 | ✅ | 0 | create(program, check) 首次通过 |
| 10 | 用 ui.xaml 显示信息卡 | 3 | 935 | 1149 | 25838 | 0 | 0 | ✅ | 0 | create(program, check) 首次通过 |
| 11 | 列表去重排序显示 | 3 | 953 | 1224 | 26028 | 0 | 0 | ✅ | 0 | create(program, check) 首次通过 |
| 12 | 复制正式动作并最小改动 | 6 | 742 | 2298 | 53769 | 1 | 0 | ✅ | 0 | 复制 01m9j96kbm9pwd10ndbbaj8b9h 后只改 description，sourceDiff 可用（patch blocking=0 / token=True/True） |
| 13 | 脚本动作写选区记录 | 3 | 1029 | 1251 | 26191 | 0 | 0 | ✅ | 0 | create(shape=script, source, check) → contracts |
| 14 | 未知单元冷启动（二维码生成） | 5 | 908 | 2330 | 44367 | 0 | 0 | ✅ | 0 | guide 未命中 → units 发现 image.qrcodeGen → create(check) 通过 |
| | 合计 | 47 | 12820 | 18842 | 408945 | 1 | 0 | | | |

- 任务内 check 1 次、run_output 0 次（wait=true 拿终态的不再补跑 run_output；第 12 条的 check 只为 sourceDiff）。

| 指标 | 值 |
|------|----|
| guide 默认 | ✅ 回执 848 字符（预算 2000）（848 字符） |
| guide brief | ✅ 回执 244 字符（预算 2000）（244 字符） |
| guide 任务 | ✅ 回执 942 字符（预算 2000）（942 字符） |
| shape · 等窗口出现 | ✅ shape=steps（期望 steps）（255 字符） |
| shape · 把剪贴板文字转大写 | ✅ shape=script（期望 script）（251 字符） |
| units 索引 | ✅ 2839 字符；units=30（2839 字符） |
| 干净 check | ✅ 312 字符（ok=True）（312 字符） |
| 错误 check | ✅ 494 字符，blocking=1（494 字符） |
| StepText 2 步 | ✅ 282 字符（含注释与变量声明）（282 字符） |
| StepText 写回 | ✅ 一字不差（282 字符） |

| 真实动作 | revision 长度 | 文本字符 | 往返一致 |
|----------|-------------:|---------:|:--------:|
| 01m9j96kbm9pwd10ndbbaj8b9h | 64 | 239 | ✅ |
| 01m98azrc1jtfd8ycpfwqr5ybg | 64 | 4981 | ✅ |
| sample-image-print | 64 | 14092 | ✅ |
| 01m9jea1pyre4chnvkywkykp31 | 64 | 848 | ✅ |
| 01m97wbtv5dzrwrrpr76zwyhy4 | 64 | 1745 | ✅ |

### 按工具拆解

| 工具 | 调用 | 请求字符 | 回执字符 |
|------|-----:|---------:|---------:|
| ltools_staging_open | 12 | 672 | 50452 |
| ltools_staging_create | 22 | 9469 | 13712 |
| ltools_guide | 19 | 769 | 5812 |
| ltools_units | 3 | 68 | 4079 |
| ltools_staging_save | 14 | 3271 | 3052 |
| ltools_staging_write | 10 | 41838 | 2613 |
| ltools_staging_list | 1 | 2 | 2205 |
| ltools_staging_delete | 22 | 880 | 1430 |
| ltools_staging_check | 3 | 207 | 1364 |
| ltools_actions_list | 2 | 24 | 1202 |
| ltools_staging_run | 1 | 208 | 671 |
| ltools_staging_patch | 1 | 193 | 286 |

## 运行：P2 基线

- 时间：2026-12-12 16:14:54
- 工具：10 个 · tools/list 7426 字符 ≈1845 token · allowRealRun：True
- 真跑 / 轨迹：✅ wait=true runId=run_1244b2a6 state=ok traces=2/2 outputs=y:3 finished=True
- 真实动作库文本往返：✅ 真实动作库 5 份逐份往返一致

| # | 任务 | 工具调用 | 请求字符 | 回执字符 | 输入估算 | check | run_output | blocking | 说明 |
|---|------|---------:|---------:|---------:|---------:|:-----:|:----------:|---------:|------|
| 1 | 等窗口出现并提示 | 3 | 692 | 1052 | 24671 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 2 | 剪贴板去空格写回 | 3 | 696 | 1044 | 24656 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 3 | 截前台窗口并识字 | 3 | 648 | 1061 | 24595 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 4 | 打开网页读标题 | 3 | 712 | 1001 | 24604 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 5 | 抓网页列表前 5 条 | 3 | 1084 | 1005 | 25352 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 6 | 解析 JSON 取字段 | 3 | 656 | 1098 | 24679 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 7 | 剪贴板百分比求和 | 3 | 847 | 1044 | 24958 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 8 | 选中文件运行命令 | 3 | 877 | 1051 | 25032 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 9 | 激活窗口并按控件名点击 | 3 | 611 | 1055 | 24505 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 10 | 用 ui.xaml 显示信息卡 | 3 | 895 | 1018 | 24998 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 11 | 列表去重排序显示 | 3 | 794 | 1093 | 24950 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 12 | 复制正式动作并最小改动 | 7 | 897 | 3543 | 63806 | 1 | 0 | ✅ | 0 | 复制 01m9j96kbm9pwd10ndbbaj8b9h 后只改 description，sourceDiff 可用 |
| 13 | 脚本动作写选区记录 | 3 | 945 | 1120 | 25263 | 0 | 0 | ✅ | 0 | create(shape=script, text, check) → contracts |
| 14 | 未知单元冷启动（二维码生成） | 5 | 801 | 2199 | 42899 | 0 | 0 | ✅ | 0 | guide 未命中 → units 发现 image.qrcodeGen → create(check) 通过 |
| | 合计 | 48 | 11155 | 18384 | 404968 | 1 | 0 | | | |

- 任务内 check 1 次、run_output 0 次（wait=true 拿终态的不再补跑 run_output；第 12 条的 check 只为 sourceDiff）。

| 指标 | 值 |
|------|----|
| guide 默认 | ✅ 回执 826 字符（预算 2000）（826 字符） |
| guide brief | ✅ 回执 244 字符（预算 2000）（244 字符） |
| guide 任务 | ✅ 回执 920 字符（预算 2000）（920 字符） |
| shape · 等窗口出现 | ✅ shape=steps（期望 steps）（255 字符） |
| shape · 把剪贴板文字转大写 | ✅ shape=script（期望 script）（251 字符） |
| units 索引 | ✅ 2839 字符；units=30（2839 字符） |
| 干净 check | ✅ 216 字符（ok=True）（216 字符） |
| 错误 check | ✅ 406 字符，blocking=1（406 字符） |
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
| ltools_staging_read | 13 | 520 | 50971 |
| ltools_staging_create | 22 | 8715 | 11337 |
| ltools_guide | 19 | 769 | 5768 |
| ltools_units | 3 | 68 | 4079 |
| ltools_staging_save | 14 | 2123 | 2632 |
| ltools_staging_write | 10 | 41188 | 2441 |
| ltools_staging_list | 1 | 2 | 2205 |
| ltools_staging_check | 3 | 134 | 2073 |
| ltools_staging_delete | 22 | 880 | 1430 |
| ltools_actions_list | 2 | 24 | 1202 |
| ltools_staging_run | 1 | 122 | 585 |
| ltools_staging_edit | 1 | 421 | 277 |

## 运行：P2

- 时间：2026-12-12 16:21:24
- 工具：10 个 · tools/list 7426 字符 ≈1845 token · allowRealRun：True
- 真跑 / 轨迹：✅ wait=true runId=run_7fdd1e36 state=ok traces=2/2 outputs=y:3 finished=True
- 真实动作库文本往返：✅ 真实动作库 5 份逐份往返一致

| # | 任务 | 工具调用 | 请求字符 | 回执字符 | 输入估算 | check | run_output | blocking | 说明 |
|---|------|---------:|---------:|---------:|---------:|:-----:|:----------:|---------:|------|
| 1 | 等窗口出现并提示 | 3 | 692 | 1052 | 24671 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 2 | 剪贴板去空格写回 | 3 | 696 | 1044 | 24656 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 3 | 截前台窗口并识字 | 3 | 648 | 1061 | 24595 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 4 | 打开网页读标题 | 3 | 712 | 1001 | 24604 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 5 | 抓网页列表前 5 条 | 3 | 1084 | 1005 | 25352 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 6 | 解析 JSON 取字段 | 3 | 656 | 1098 | 24679 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 7 | 剪贴板百分比求和 | 3 | 847 | 1044 | 24958 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 8 | 选中文件运行命令 | 3 | 877 | 1051 | 25032 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 9 | 激活窗口并按控件名点击 | 3 | 611 | 1055 | 24505 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 10 | 用 ui.xaml 显示信息卡 | 3 | 895 | 1018 | 24998 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 11 | 列表去重排序显示 | 3 | 794 | 1093 | 24950 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 12 | 复制正式动作并最小改动 | 7 | 897 | 3543 | 63806 | 1 | 0 | ✅ | 0 | 复制 01m9j96kbm9pwd10ndbbaj8b9h 后只改 description，sourceDiff 可用 |
| 13 | 脚本动作写选区记录 | 3 | 945 | 1120 | 25263 | 0 | 0 | ✅ | 0 | create(shape=script, text, check) → contracts |
| 14 | 未知单元冷启动（二维码生成） | 5 | 801 | 2199 | 42899 | 0 | 0 | ✅ | 0 | guide 未命中 → units 发现 image.qrcodeGen → create(check) 通过 |
| | 合计 | 48 | 11155 | 18384 | 404968 | 1 | 0 | | | |

- 任务内 check 1 次、run_output 0 次（wait=true 拿终态的不再补跑 run_output；第 12 条的 check 只为 sourceDiff）。

| 指标 | 值 |
|------|----|
| guide 默认 | ✅ 回执 826 字符（预算 2000）（826 字符） |
| guide brief | ✅ 回执 244 字符（预算 2000）（244 字符） |
| guide 任务 | ✅ 回执 920 字符（预算 2000）（920 字符） |
| shape · 等窗口出现 | ✅ shape=steps（期望 steps）（255 字符） |
| shape · 把剪贴板文字转大写 | ✅ shape=script（期望 script）（251 字符） |
| units 索引 | ✅ 2839 字符；units=30（2839 字符） |
| 干净 check | ✅ 216 字符（ok=True）（216 字符） |
| 错误 check | ✅ 406 字符，blocking=1（406 字符） |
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
| ltools_staging_read | 13 | 520 | 50971 |
| ltools_staging_create | 22 | 8715 | 11337 |
| ltools_guide | 19 | 769 | 5768 |
| ltools_units | 3 | 68 | 4079 |
| ltools_staging_save | 14 | 2123 | 2632 |
| ltools_staging_list | 1 | 2 | 2545 |
| ltools_staging_write | 10 | 41188 | 2441 |
| ltools_staging_check | 3 | 134 | 2073 |
| ltools_staging_delete | 22 | 880 | 1430 |
| ltools_actions_list | 2 | 24 | 1202 |
| ltools_staging_run | 1 | 122 | 585 |
| ltools_staging_edit | 1 | 421 | 277 |

## 运行：P3 回执与规则

- 时间：2026-12-12 17:36:49
- 工具：10 个 · tools/list 7426 字符 ≈1845 token · allowRealRun：True
- 真跑 / 轨迹：✅ wait=true runId=run_8658517a state=ok traces=2/2 outputs=y:3 finished=True
- 真实动作库文本往返：✅ 真实动作库 5 份逐份往返一致

| # | 任务 | 工具调用 | 请求字符 | 回执字符 | 输入估算 | check | run_output | blocking | 说明 |
|---|------|---------:|---------:|---------:|---------:|:-----:|:----------:|---------:|------|
| 1 | 等窗口出现并提示 | 3 | 704 | 1607 | 24996 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 2 | 剪贴板去空格写回 | 3 | 710 | 1599 | 24985 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 3 | 截前台窗口并识字 | 3 | 662 | 1616 | 24924 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 4 | 打开网页读标题 | 3 | 726 | 1556 | 24933 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 5 | 抓网页列表前 5 条 | 3 | 1102 | 1560 | 25689 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 6 | 解析 JSON 取字段 | 3 | 668 | 1653 | 25004 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 7 | 剪贴板百分比求和 | 3 | 865 | 1599 | 25295 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 8 | 选中文件运行命令 | 3 | 903 | 1606 | 25385 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 9 | 激活窗口并按控件名点击 | 3 | 617 | 1610 | 24818 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 10 | 用 ui.xaml 显示信息卡 | 3 | 903 | 1573 | 25315 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 11 | 列表去重排序显示 | 3 | 810 | 1648 | 25283 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 12 | 复制正式动作并最小改动 | 7 | 897 | 4298 | 64675 | 1 | 0 | ✅ | 0 | 复制 01m9j96kbm9pwd10ndbbaj8b9h 后只改 description，sourceDiff 可用 |
| 13 | 脚本动作写选区记录 | 3 | 963 | 1675 | 25600 | 0 | 0 | ✅ | 0 | create(shape=script, text, check) → contracts |
| 14 | 未知单元冷启动（二维码生成） | 5 | 811 | 2754 | 43306 | 0 | 0 | ✅ | 0 | guide 未命中 → units 发现 image.qrcodeGen → create(check) 通过 |
| | 合计 | 48 | 11341 | 26354 | 410208 | 1 | 0 | | | |

- 任务内 check 1 次、run_output 0 次（wait=true 拿终态的不再补跑 run_output；第 12 条的 check 只为 sourceDiff）。

| 指标 | 值 |
|------|----|
| guide 默认 | ✅ 回执 870 字符（预算 2000）（870 字符） |
| guide brief | ✅ 回执 287 字符（预算 2000）（287 字符） |
| guide 任务 | ✅ 回执 964 字符（预算 2000）（964 字符） |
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
| ltools_guide | 19 | 769 | 6587 |
| ltools_staging_write | 10 | 41226 | 4481 |
| ltools_units | 3 | 68 | 4079 |
| ltools_staging_check | 3 | 134 | 2747 |
| ltools_staging_list | 1 | 2 | 2545 |
| ltools_staging_delete | 22 | 880 | 1430 |
| ltools_actions_list | 2 | 24 | 1202 |
| ltools_staging_run | 1 | 122 | 802 |
| ltools_staging_edit | 1 | 421 | 477 |

## 运行：P4 常驻面

- 时间：2026-12-12 17:51:47
- 工具：10 个 · tools/list 7426 字符 ≈1845 token · allowRealRun：True
- 真跑 / 轨迹：✅ wait=true runId=run_de1c3024 state=ok traces=2/2 outputs=y:3 finished=True
- 真实动作库文本往返：✅ 真实动作库 5 份逐份往返一致

| # | 任务 | 工具调用 | 请求字符 | 回执字符 | 输入估算 | check | run_output | blocking | 说明 |
|---|------|---------:|---------:|---------:|---------:|:-----:|:----------:|---------:|------|
| 1 | 等窗口出现并提示 | 3 | 704 | 1607 | 24996 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 2 | 剪贴板去空格写回 | 3 | 710 | 1599 | 24985 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 3 | 截前台窗口并识字 | 3 | 662 | 1616 | 24924 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 4 | 打开网页读标题 | 3 | 726 | 1556 | 24933 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 5 | 抓网页列表前 5 条 | 3 | 1102 | 1560 | 25689 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 6 | 解析 JSON 取字段 | 3 | 668 | 1653 | 25004 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 7 | 剪贴板百分比求和 | 3 | 865 | 1599 | 25295 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 8 | 选中文件运行命令 | 3 | 903 | 1606 | 25385 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 9 | 激活窗口并按控件名点击 | 3 | 617 | 1610 | 24818 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 10 | 用 ui.xaml 显示信息卡 | 3 | 903 | 1573 | 25315 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 11 | 列表去重排序显示 | 3 | 810 | 1648 | 25283 | 0 | 0 | ✅ | 0 | create(text, check) 首次通过 |
| 12 | 复制正式动作并最小改动 | 7 | 897 | 4298 | 64675 | 1 | 0 | ✅ | 0 | 复制 01m9j96kbm9pwd10ndbbaj8b9h 后只改 description，sourceDiff 可用 |
| 13 | 脚本动作写选区记录 | 3 | 963 | 1675 | 25600 | 0 | 0 | ✅ | 0 | create(shape=script, text, check) → contracts |
| 14 | 未知单元冷启动（二维码生成） | 5 | 811 | 2754 | 43306 | 0 | 0 | ✅ | 0 | guide 未命中 → units 发现 image.qrcodeGen → create(check) 通过 |
| | 合计 | 48 | 11341 | 26354 | 410208 | 1 | 0 | | | |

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
