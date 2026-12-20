# 边界与停止

## 边界（不可越） {#boundary}

正式动作内容只读；草稿与设置域（当前 triggers / hotkeys）经工具读写，写前读、校验失败不落盘、保留热键硬冲突。采纳只能由用户在面板暂存区点；保存不是采纳。真跑受「允许 AI 真跑」控制；`real_run_disabled` 不重试；`stateUnknown` 先 `staging_check` / `config_get` 读回，不重试。

## 形态 {#shape}

动作分脚本动作（C#，shape=script）与组合动作（步骤树，shape=steps）；新建默认脚本，改已有保持，用户指定按用户。
文本、数据、文件、网络、循环用脚本，经 lt.Actions.RunStep/lt.Window/lt.Screen 调单元。
仅 1–2 个单元，或需逐步查看、单步重试、调整顺序、弹 ui.xaml 界面用组合；脚本不能弹界面、逐步查看、单步重试或调整顺序。
不询问用户；交付按 shapeWhy 复述理由。

## 问不问 {#ask}

缺目标、路径、账号、不可逆确认才问；形态、命名、默认值、实现方式不问。令牌、密码不写默认值，用 `direction: input`。一次只查一个意图；没命中就说没命中。

## 何时停 {#stop}

`check` 无 error 即交付；`runnable=true` 才允许跑。需要人（拾取、选文件、登录、管理员）：完成其余部分，列出缺口，结束。没有可用单元也不值得写脚本：说明不支持，不编造。
