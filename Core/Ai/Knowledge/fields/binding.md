> 检索别名：参数绑定 · binding · inputs · direction · Main · 空串 · local · 变量重名 · 传参
> 读法：别名只给 knowledge(query) 用；只读被指向的一节，读完回任务，不顺着链接再读。

# 脚本参数绑定（binding）

脚本动作的输入只来自 `Main` 签名。`staging_run` 的 `inputs` 键是参数名，不是参数标题，也不是变量键。只读这一节，读完回任务。

## Main 参数名

- `string Main(string text, string mode = "upper")` 的参数名是 `text` / `mode`。
- `[ActionParameter("文本")]` 只改界面标题，不改键；`inputs` 仍写 `text`。
- 保存时按签名同步成 `direction: input` 变量；不要手写这些变量，也不要写进 `variables`。

## staging_run(inputs)

- `staging_run(draftId, inputs:{"text":"…","mode":"lower"}, wait=true)`。
- 只传要改的键；没传的键用签名默认值。
- 键写错不报错，脚本收到空值；键只认 `Main` 签名。

## 空串与默认值

- 传 `""` 等于传了空值：变量存在，签名默认值不生效。
- 要让默认值生效，就别传这个键。
- 要允许显式清空，参数不要给默认值。

## 同名 local

- `variables` 里再声明同名 `local`，后写覆盖先写，参数变成空值。
- 症状是运行期「路径为空」或参数框空；删掉同名变量。
- `direction` 缺省是 `local`；手写的参数变量一律 `direction: input`。

## 常见错

- 把参数标题写进 `inputs`：键不存在，脚本收到空值。
- 在 `variables` 里手写 `input` 变量：保存后重复，参数框问两次。
- 同名 `local` 留空：覆盖签名默认值，运行期路径为空。

## 离开

- 脚本形状、返回值与菜单 → `skills/script`；`lt` 成员 → `api`；动作参数框 → `skills/author#params`。
