> 检索别名：屏幕区域 · region · rect · x,y,w,h · 前台窗口 · 整屏 · 物理像素
> 读法：别名只给 knowledge(query) 用；只读被指向的一节，读完回任务，不顺着链接再读。

# 字段：屏幕区域（region）

屏幕类单元（`screen.capture` / `findImage` / `findText` / `ocr` / `table` / `waitChange` / `pixel`）
的 `region` 是**同一套**区域语义。

| 写法 | 含义 |
| --- | --- |
| `screen` | 所有显示器的并集（跨屏也能框） |
| `foreground` | 当前前台窗口的客户区（默认） |
| `x,y,w,h` | 绝对物理像素矩形 |
| 空 | 按单元默认（多为 `foreground`） |

- 坐标是**物理像素**，不是 WPF 逻辑像素；缩放 125% 时不要自己乘系数。
- 框选器（`▾ 来源 → 屏幕区域`）填的就是 `x,y,w,h`，可直接复用。
- `findImage` / `findText` 返回的 `x` / `y` 是区域左上角 + 匹配位置后的**屏幕绝对坐标**。
- 区域和图片没有交集 / 宽高为 0 → `precondition`；找不到目标 → `notFound`（命中类）；
  `waitChange` 等到上限是 `changed = false`（等待类，不是失败）。
- 取色（`screen.pixel`）只用 `x` / `y`，不读 `region`。
