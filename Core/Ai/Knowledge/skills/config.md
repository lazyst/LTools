# 配置读写（八个设置域）

> 读法：整篇 ≤3,000 字符；读完再动手，中途只查被指向的那一节。
> 适用：改设置、面板、热键、自动触发、宏、AI 接入 ｜ 域：`settings/ui/hotkeys/panel/floating/macros/triggers/ai`。

## 读写基础 {#patch}

- `ltools_config_get(domain, path?)` 读域/子树回 `revision`；`ltools_config_patch(domain, ops, expectedRevision?, requestId?)` 写。
- JSON Pointer：`~0`→`~`、`~1`→`/`；数组段下标/`-`/`@id`（按 `id` 或串值；多条 `ambiguous_id`）。
- `ops` 1–100：add/replace/remove/move（`move` 带 `from`）；新对象省 `id` 回 `assigned`，自带新 `id` 拒 `client_id`。
- 零落盘；CAS 错 `version_conflict`；只读 `readonly_field`；掩码 `secret_masked`；坏文件 `config_invalid`。

## 各域 {#domains}

- `settings`：除 `schemaVersion` 全字段可写（范围/枚举按设置页）；`translation.apiKey`、`share.token` 写真实新值或省略保留。
- `ui`：除 `schemaVersion` 全字段；工具键、动作键、托盘引用须存在；分隔线不在首尾或相邻；样式经 `ToolStyleSet` 归一（族 `StyleFamilies`、色 `#RRGGBB`）；选区范围/枚举校验。
- `floating`：偏好 `snapDistance` 4–48、`defaultSize` 28–96、`defaultOpacity` 0.3–1、`maxItems` 1–200。
- `macros`：除 `hotkeyDefaultsVersion` 全字段；三热键 `HotkeyChord` 校验（非法 `chord_invalid`），留空回落默认并 warning `hotkey_defaulted`，互重只 warning `duplicate_hotkey`；与启用绑定同键回 `reserved_hotkey`；录制/回放中回 `busy`。
- `ai`：仅 `enabled/port`（1024–65535）；`allowRealRun/token` 只读，`token` 读出 `***`；禁用时先回执并 warning `service_disabled`（连接将断开）。
- 只读：各域 `schemaVersion`、`hotkeys.seedVersion/captureSeedVersion/builtIn`、`triggers.lastEditTimeUtc`、`macros.hotkeyDefaultsVersion`、`ai.allowRealRun/token`。

## 面板 {#panel}

- 场景/分组/磁贴：`/panel/global|context/scenes/-`、`/scenes/@场景/groups/-`、`/groups/@组/actions/-` 新建（省略 id）；`move` 排序或跨组；`replace/remove` 改删。
- 新场景缺 `groups` 补默认组「开始」；每场景与 `context.common` 至少一组，删最后回 `not_allowed`（`last_group`）。
- 上下文子场景 `parentId` 只能指向上下文根场景（不自指/成环/悬空，`parent_invalid`）；删上下文场景级联子场景并回 `cascaded:{scenes,groups}`；失效 `activeSceneId` 修/清。
- 磁贴引用须存在（`action_missing`），重复 Normalize 去重；`match` 字段串/null ≤1024（`match_invalid`）；`blocked` 非空去重；偏好夹取；`superPanel.longPressThresholdMs` 100–800。

## 热键 {#hotkeys}

- 组：`/groups/-` 新建，`/groups/@组` 改删或 `move` 排序；字段 `name/enabled/scope/filter`。
- 绑定：`/groups/@组/bindings/-` 新建，`/groups/@组/bindings/@绑定` 改删；跨组用 `move from` → `path`。
- `chord` 如 `capslock+ctrl+h` 写回 canonical 小写；空 chord 合法不参与匹配；`actionId` 必须存在。
- 保留热键（录制/普通停止/常驻停止，默认 `capslock+f2/f3/f4`）与启用绑定同键回 `reserved_hotkey`。
- 内置组不可删、不能把绑定移入，组内绑定可改删增；普通同键冲突与单键 `bare_key` 只进 `warnings`。

## 自动触发 {#triggers}

- `/enabled` 总开关；规则 `/rules/-` 新建、`/rules/@规则` 替换或删除、`move` 排序；`lastEditTimeUtc` 服务端写。
- `kind`：`timer`（`intervalMs`/`dailyAt` `HH:mm`/`cron` 互斥必填其一）、`startup`（`delaySeconds`）、`event`（`eventType`+`params`）。
- 常驻运行动作只能 `kind=startup`；`actionRef` 必须存在；`eventType` 只认 `window.foreground / clipboard.change / file.change`，参数键在事件表内，`file.change` 必填非空 `path`。
- `delayMs/debounceMs/throttleMs` 非负；`scope` 空对象归一省略；同动作同条件重复只回 `duplicate_rule` warning。

## 离开 {#leave}

- 写完回 `config_get` 核 `revision`；写动作 / 草稿回 `skills/edit` 或 `skills/author`，单元规格用 `units`。
