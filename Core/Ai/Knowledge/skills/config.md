# 配置读写（八个设置域）

> 读法：整篇 ≤3,000；读完再动手，中途只查所指小节。
> 适用：设置、面板、热键、触发、宏、AI 接入 ｜ 域：settings/ui/hotkeys/panel/floating/macros/triggers/ai。

## 读写基础 {#patch}

- `ltools_config_get(domain, path?)` 读回 `revision`；`ltools_config_patch(domain, ops, expectedRevision?, requestId?)` 写。
- JSON Pointer：~0→~、~1→/；数组段下标/-/@id（按 id 或串值，多条 ambiguous_id）。
- ops 1–100：add/replace/remove/move（move 带 from）；省 id 回 assigned，自带 id 拒 client_id。
- 零落盘；CAS 错 version_conflict；只读 readonly_field；掩码 secret_masked；坏文件 config_invalid。

## 各域 {#domains}

- settings：除 schemaVersion 可写；范围/枚举按设置页；translation.apiKey、share.token 写真实值/省略。
- ui：除 schemaVersion；工具/动作/托盘引用须存在；分隔线不在首尾或相邻；样式经 ToolStyleSet（StyleFamilies、#RRGGBB）；选区范围/枚举校验。
- floating：snapDistance 4–48、defaultSize 28–96、defaultOpacity 0.3–1、maxItems 1–200；groupVertical 全局方向记忆（true=竖向，缺省横向）。
- macros：除 hotkeyDefaultsVersion；三热键 HotkeyChord 校验，非法 chord_invalid；留空默认 hotkey_defaulted、互重 duplicate_hotkey warning；同启用绑定键 reserved_hotkey；录制/回放 busy。
- ai：仅 enabled/port（1024–65535）；allowRealRun/token 只读，token 读 ***；禁用 warning service_disabled（断连）。
- 只读：各域 schemaVersion、hotkeys 播种字段/builtIn、triggers.lastEditTimeUtc、macros.hotkeyDefaultsVersion、ai.allowRealRun/token。

## 面板 {#panel}

- 场景/分组/磁贴：/panel/global|context/scenes/-、/scenes/@场景/groups/-、/groups/@组/actions/- 新建可省 id；move 排序/跨组；replace/remove 改删。
- 新场景缺 groups 补默认组「开始」；每场景与 context.common 至少一组，删最后 not_allowed（last_group）。
- 上下文子场景 parentId 仅指上下文根（自指/成环/悬空 parent_invalid）；删该场景级联子场景回 cascaded:{scenes,groups}；失效 activeSceneId 修/清。
- 磁贴引用须存在（action_missing），去重；match 串/null ≤1024（match_invalid）；blocked 非空去重；偏好夹取；superPanel 三方式开关、longPressThresholdMs 100–800、rightDragThresholdPx 4–24。

## 热键 {#hotkeys}

- 组：/groups/- 新建，/groups/@组 改删或 move 排序；字段 name/enabled/scope/filter。
- 绑定：/groups/@组/bindings/- 新建，@绑定 改删；跨组 move from → path。
- chord 如 capslock+ctrl+h 写回 canonical 小写；空 chord 合法不匹配；actionId 须存在。
- 保留热键（录制/普通停止/常驻停止，默认 capslock+f2/f3/f4）与启用绑定同键回 reserved_hotkey。
- 内置组不可删、绑定不可移入，组内绑定可改删增；普通同键冲突、单键 bare_key 只进 warnings。

## 自动触发 {#triggers}

- /enabled 总开关；规则 /rules/- 新建、/rules/@规则 替换/删、move 排序；lastEditTimeUtc 服务端写。
- kind：timer（intervalMs/dailyAt HH:mm/cron 互斥）、startup（delaySeconds）、event（eventType+params）。
- 「常驻动作」= 编辑器右栏「运行」页「常驻运行」（`resident=true`），不是另一类动作；固定单实例，可配值守/再次运行，试运行不受常驻（见`skills/author`）。
- 常驻动作须 kind=startup；actionRef 须存在；eventType 只认 window.foreground/clipboard.change/file.change，参数见表，file.change 必填 path。
- delayMs/debounceMs/throttleMs 非负；scope 空对象归一省略；同条件重复 duplicate_rule warning。

## 采纳 {#adopt}

- staging_adopt：staging_save（改后 draft_not_saved）；报错 adopt_blocked（issues[].path）；CAS/幂等。
- 动作 mode=new：未变复用 reused，否则 created；replace 需 BaseSourceHash 一致，否则 source_changed。
- 子动作 new/replace：替换 callers[]（≤8：kind/owner/where）+ callerCount；依赖未采纳 pending_subaction_adopt。
- groupId 仅动作，落位 placed；无分组 not_found；子动作带它 invalid_inputs。
- staging_delete 任意草稿；被引用子动作草稿 referenced_draft + referencing[]。

## 离开 {#leave}

- 写完回 config_get 核 revision；写动作/草稿回 skills/edit 或 skills/author，单元规格用 units。
