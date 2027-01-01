# AI golden task（v2：计量 + 冷启动）

固定样例回放：**不调用模型**，把预置的整份动作文本 / 脚本体通过真实 MCP 客户端逐条执行，
验证「用最少往返写出可通过校验的草稿」，同时记录 token 相关数字：
每次调用的请求 / 回执字符、每任务总字符、上下文输入估算、模型步数与按工具拆解。
不是自动评分：首次 check 是否 runnable、工具调用数与失败归因仍逐条列出。
另有探针走真实 `guide`（默认 / 任务）、`knowledge`（大纲 / 单节）与 `units` 索引，盯住知识面体积；
改动作复用同源草稿探针走 `guide → staging_list → read → edit`，验证暂存区已有草稿时原地改不新建；
配置 / 采纳探针走 `guide(配置任务) → config_get(panel, /superPanel) → config_patch 缺路径错误（零落盘）→
未保存草稿 staging_adopt（draft_not_saved）并清理`。
第 13 条脚本路径另外记 `ltools_knowledge` 调用数，守住「默认不读手册」。

## 跑法

1. 构建并启动 LTools（设置 → 连接 → AI 助手：启用本机 MCP 服务；真跑冒烟需要「允许 AI 真跑」）。
2. 运行：

```powershell
cd tests\AiGolden
dotnet run -- --label "P4 收口 实测"     # 本轮基线
dotnet run -- --label "P4 收口 复测"     # 复测；同名 label 覆盖
```

3. 结果写进 `golden-results.md`（验收数字 + 每轮明细 + 前后对比）与 `golden-results.json`
   （多轮按 label 保留，markdown 从它重算）。
4. 写作面只有一种内容参数：`create(text, check=true) → save`；第 12 条先 `read` 再 `edit`，
   第 13 条 `shape=script` 的 `text` 是脚本体。另有 `--dump-schema` 只打印全部工具的 JSON Schema（排查 tools/list 体积）。

## 15 条任务

| # | 提示（用户原话） | 期望单元 | 说明 |
|---|------------------|----------|------|
| 1 | 等记事本窗口出现，然后提示我 | `window`（operation=wait）+ `ui.toast` | 超时不报错，看 `done` |
| 2 | 把剪贴板文本去掉首尾空格再写回去 | `clipboard#readText/writeText` + `text#trim` | 快乐路径基准（3 次调用）；引擎覆盖样例 |
| 3 | 截前台窗口，识别里面的文字并提示 | `screen.capture` + `screen.ocr` + `ui.toast` | 截图与识字是两步 |
| 4 | 打开 example.com，读页面标题 | `browser#open` + `browser#getText` | 探索用 newTab |
| 5 | 抓 example.com/list 表格前 5 条并显示 | `browser#open` + `browser#wait` + `browser#extractList` + `ui.textWindow` | `fields` 是 JSON 文本 |
| 6 | 解析一段 JSON，把 user.name 提示出来 | `data#json` + `ui.toast` | 路径写 `user.name`；引擎覆盖样例 |
| 7 | 剪贴板里的百分比数字求和，把合计写回剪贴板 | `clipboard#readText/writeText` + `text#regex` + `data#sum` | 求和用 `data` 的 `sum`；引擎覆盖样例 |
| 8 | 选中一个文件后运行命令，把输出提示出来 | `file`（operation=selection）+ `flow.if` + `app`（operation=runCommand）+ `ui.toast` | `capture:true` 才有输出 |
| 9 | 激活记事本，按名字点「确定」 | `window`（operation=activate）+ `window`（operation=uia） | 控件优先于坐标 |
| 10 | 弹一个信息卡，显示变量 title | `ui.xaml` | 根必须是 `Window` |
| 11 | 列表去重、排序后显示 | `data` + `ui.textWindow` | 两次 `data`（unique / sort）；引擎覆盖样例 |
| 12 | 复制一个正式动作，只改说明，确认差异 | `actions_list` + `staging_create(copyFromActionId)` + `read` + `edit` + `check(detail)` | 只有正式动作时先复制；任务只改草稿、不写正式库；只换 `[action]` 那一行，`detail=true` 看 sourceDiff |
| 13 | 脚本动作写选区记录 | `script.action` | create(shape=script, text=脚本体, check) |
| 14 | 生成二维码并提示（构造无路线命中的任务） | `image.qrcodeGen` + `ui.toast` | guide 未命中 → units 索引 + 规格卡冷启动发现 |
| 15 | 做个带界面的小工具，脚本实现 | `script.action`（`normal+ui` 自绘 WPF） | guide 判 script；create(shape=script, check) → 真跑（窗口起来、计时器自己关）→ save |

## 记录口径

- **工具调用数**：guide / create(text + check) / save = 3（真跑时 4）；
  第 12 条多 actions_list，第 14 条多 units 索引与规格卡，第 15 条真跑一次（窗口自己关）。
- **请求 / 回执字符**：`JsonSerializer.Serialize(arguments)` 与 MCP 回执正文的字符数（UTF-16）。
- **输入估算**：`工具列表字符 × 调用次数 + 每次调用前累计的请求 + 回执`，近似模型实际看到的上下文总量。
- **工具面必须剔除**：P0 起 `tools/list` 随每次请求下发，横比时按每次调用扣除工具面，算不含工具面的数；
  它只作信息展示——旧 -25% 是混合口径的 P0 前目标，剔除后两轮内容持平。不剔除会把 token 乘进每次调用，
  得出「质量回退」的错误结论。
- **按工具拆解**：本轮全部调用（含探针 / 真实动作库往返 / 清理）的聚合。
- **知识字符**：该任务里 `guide` / `units` / `knowledge` 的回执字符合计（每任务实际读到的知识量）。
  硬门禁：单任务 ≤4,000 字符；15 条合计 ≤7,600 字符（形态优化后上限：原 P2 门槛 6,508 是
  `shape` / `shapeWhy` 与形态说明之前的值；形态优化后实测 7,508；改已有动作 `next` 改指 `staging_list` 后
  第 12 条多 54 字符，实测 7,562，留 38 字符余量；门禁仍按布尔断言执行）。
- **首次 check**：`create(check=true)` 回执里的 `ok && runnable`；warning 不算失败，但要读。
- **check / run_output 次数**：每任务单独记；`create(check=true)` 已检过就不再补 check；
  `staging_run(wait:true)` 已拿终态就不再补 `run_output`（第 12 条的 check 只为 `sourceDiff`）。
- **真跑 / 轨迹视图**：额外建一个 `flow.set + data#add` 的无副作用草稿，`staging_run(wait:true)` 一次，
  确认 `state=ok`、`traceTotal≥2`、`outputs.y=3`；`AllowRealRun=false` 时跳过（护栏由 `tests/AiSmoke` 覆盖）。
- **探针**：guide 默认（≤500）/ 任务（≤600）、knowledge 大纲（≤700）/ 单节（≤600）、units 索引（≤3,600）、
  干净 / 错误 check、StepText 2 步往返、形态探针（默认脚本 / 组合步骤：guide `shape` 与 `shapeWhy`、create `shape` /
  `shapeWhy` 与首轮 check 一致）、配置 / 采纳探针（≤2,200：guide 配置路线 `next=config_get`、`config_get(panel, /superPanel)`
  的 64 位 revision、`config_patch` 缺路径 `not_found` 且 revision 不变、未保存草稿 `staging_adopt` 回 `draft_not_saved`、
  临时草稿清理）、改动作复用同源草稿（guide `next=staging_list`、copy `next=staging_read`、
  `staging_list` 带 `baseActionId` 命中、原地 edit 后同源草稿数不变）。
- **任务明细**：每条同时记录 `guide.shape`、`guide.shapeWhy`、工具调用序列与结果。
- **`tools/list` 预算**：≤13,000 token。P0 起工具全暴露，描述与参数 schema 都保留；
  现行 43 个工具实测 12,502 token = `EstimateTokens` 对 50,842 字符的估算（中文按非 ASCII 转义，约放大 1.5 倍），
  仍在 13,000 内（余 498 token）。参数说明不是可压项，允许削减的只有与 `skills` 重复的描述正文。
- **真实动作库文本往返**：最多 5 份正式动作 `read` → `write(text)` → `read`，
  两次文本必须一字不差。

## 当前结果

见 [golden-results.md](golden-results.md)：仓库基线保留 P0 工具面、P4 收口、「形态优化」「形态复核」「暂存区复用」等历史轮；
本轮「P4 收口 实测」15 / 15 首次通过，P4 工具面复测 tools/list 10,889 token（44,284 字符 / 38 个工具），guide 默认 225 / 命中任务 435 字符，
knowledge 大纲 449 / 单节 350、units 索引 2,950 / 3,600，干净 check 434 字符、错误 check 662、2 步 StepText 238，
配置 / 采纳探针 2,049 / 2,200，真跑 `state=ok`；形态探针 2 / 2（默认脚本 435 / 组合步骤 389 字符）、改动作复用同源草稿探针 1 / 1。
知识读取合计 7,562 / 7,600 字符（单任务最大 1,569 / 4,000）。
第 15 条（自绘窗口）guide=script、`shapeWhy` 默认脚本，输入估算 186,773 字符，真跑 `state=ok`。
跨轮只比较两轮共有的任务，新加任务不会把总量顶上去。
