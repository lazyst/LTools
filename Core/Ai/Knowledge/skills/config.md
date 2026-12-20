# 配置读写（自动触发 / 热键）

> 读法：整篇 ≤2,000 字符；读完再动手，中途只查被指向的那一节。
> 适用：改设置、自动触发、热键与预设组 ｜ 仅支持 `triggers`/`hotkeys`，其它域回 `invalid_inputs`。

## 读写基础 {#patch}

- `ltools_config_get(domain, path?)` 读整域或子树并回 `revision`；`ltools_config_patch(domain, ops, expectedRevision?, requestId?)` 写入。
- 路径是 JSON Pointer：`~0`→`~`、`~1`→`/`；数组段用下标、`-`（仅追加）或 `@id`（对象按 `id`、字符串数组按值匹配；多条回 `ambiguous_id`）。
- ops 1–100 条：`{op:"add|replace|remove|move", path, value?, from?}`；`move` 给 `from`。
- 新增对象省略 `id`，服务端生成并回 `assigned`；自带新 `id` 拒绝 `client_id`。
- 带 `expectedRevision` 不符回 `version_conflict`；不带按最新快照原子应用。失败整批零落盘，按 `issues[].path` 改字段；`requestId` 重放上次回执。
- 只读字段写入回 `invalid_config`（`issues[].code=readonly_field`）；坏文件回 `config_invalid` 且不改原文件。

## 热键 {#hotkeys}

- 组：`/groups/-` 新建，`/groups/@组` 改删或 `move` 排序；字段 `name/enabled/scope/filter`。
- 绑定：`/groups/@组/bindings/-` 新建，`/groups/@组/bindings/@绑定` 改删；跨组用 `move from` → `path`。
- `chord` 如 `capslock+ctrl+h`，服务端写回 canonical 小写；空 chord 合法但不参与匹配；`actionId` 必须存在。
- 保留热键（录制 / 普通停止 / 常驻停止，默认 `capslock+f2/f3/f4`）与启用绑定同键回 `reserved_hotkey`；先改一边。
- 内置组（`builtIn=true`）不可删、不能把绑定移入，组内绑定可改可删可新增；`defaultScope/defaultFilter` 可改；`schemaVersion/seedVersion/captureSeedVersion/builtIn` 只读。
- 普通同键冲突与单键 `bare_key` 只进 `warnings`，不拦截写入。

## 自动触发 {#triggers}

- `/enabled` 总开关；规则用 `/rules/-` 新增、`/rules/@规则` 替换或删除、`move` 排序；`lastEditTimeUtc` 服务端写，`schemaVersion` 只读。
- `kind` 三选一：`timer`（`intervalMs`/`dailyAt` `HH:mm`/`cron` 互斥且必填其一）、`startup`（`delaySeconds`）、`event`（`eventType`+`params`）。
- 常驻运行动作只能 `kind=startup`；`actionRef` 必须是存在的动作或功能。
- `eventType` 只认 `window.foreground / clipboard.change / file.change`；参数键必须在事件表内（`title/process/class/prevTitle/prevProcess/excludeOwn`、`text/formats/ignoreOwnWrites`、`path/filter/events/includeSubdirectories/pathMatch`）；`file.change` 必填非空 `path`。
- `delayMs/debounceMs/throttleMs` 非负；`scope` 空对象归一省略；同动作同条件重复只回 `duplicate_rule` warning，允许并存。

## 离开 {#leave}

- 写完回 `config_get` 核 `revision`；写动作 / 草稿回 `skills/edit` 或 `skills/author`，单元规格用 `units`。
