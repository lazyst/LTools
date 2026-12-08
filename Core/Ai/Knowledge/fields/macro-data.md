> 检索别名：键鼠录制数据 · macro data · input.macro · 回放数据 · 紧凑文本

# 字段：键鼠录制数据（input.macro）

> 键鼠宏是「1 步 · 键鼠回放」的动作；数据内联在步骤的 `data` 参数里，不是单独文件。

## 形状

```json
{
  "unit": "input.macro",
  "in": {
    "data": "<录制数据文本>",
    "speed": 1,
    "loops": 1,
    "gapMs": 0,
    "countdownMs": 0,
    "content": "all"
  }
}
```

- `data`：录制数据（紧凑文本，由录制器产出）；不要手写。
- `speed`：0.1–5 倍，1 = 录制时节奏。
- `loops`：1–99；`-1` = 无限循环（停止热键结束）。
- `gapMs`：两轮之间额外等待（毫秒）。
- `countdownMs`：回放前等待（毫秒；0 = 立刻）。
- `content`：`all` / `keyboard` / `mouse`；过滤在回放时做，不用重录。

## 纪律

- 组合动作里的这一步自带一份数据拷贝；要复用就从别的键鼠回放「复制数据」。
- **不能** `staging_create(copyFromActionId:)` 复制 `type=macro` 的动作（会报错）；要改让用户在编辑器里处理。
- 回放会真的动键鼠：开跑前确认目标窗口在前台，不可逆操作放到最后。
- 数据可能很大（`actions_list` 给 `macro.dataChars`），不要整份塞进对话；用 `probeable` 之外的步骤验证。
