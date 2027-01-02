# 自测与冒烟

一句话：**纯逻辑进 `--selftest`（CI 门禁），真窗口 / 真注入 / 真进程进 `tests/`（不进 CI）。**

## 1. 自测

```powershell
dotnet build -c Release
LTools.exe --selftest                                  # 退出码非 0 = 失败
LTools.exe --selftest --filter capturePro --verbose     # 只跑一组
```

- 代码在 `Core/SelfTest/`（`Suites/*.cs`，按功能分文件）；报告写到 `%TEMP%\ltools-selftest\report.txt`。
- 自测的数据根隔离到 `%TEMP%\ltools-selftest\data-<id>\`（跑完即删）：测试里的 `configs/` / `logs/` / `actions/` / `ai/` / `cache/` 等只写这次临时目录，绝不碰 exe 所在目录、发布数据根、仓库根或用户配置。
- 布局断言在 `helpers` 组：`AppPaths.ResolveDataRoot` 的发布 `app/` 标记 / 开发仓库根 / 无标记回退矩阵、旧布局程序文件残留检测（根部 `LTools.exe` 是合法入口启动器不算残留，只告警不删除）；在带 `LTools.app.json` 的发布目录跑 `--selftest` 时额外实测发布布局数据根指向 `app/` 的上级、随包资源路径、根部入口启动器 `LTools.exe` 存在且声明 `requireAdministrator`（`publish/app/LTools.exe --selftest`；`tools/release-package.ps1 -Phase Selftest` 还会校验自测前后 `publish` 零改动）。
- 纯逻辑：几何、像素、归一化、解析、字节序列、序列化往返、声明校验。不碰真窗口 / 真鼠标 / 真实剪贴板。
- 主要分组：`engine` / `model` / `validator` / `steptext` / `structure` / `contract` / `declaration` /
  `templates` / `purity` / `helpers` / `json` / `list` / `markdown` / `hotkeys` / `macro` / `note` / `backup` /
  `capturePro` / `categoryNav` / `actionIcon` / `iconStore` / `menuCone` / `snapTree` / `tableDetect` / `uiaPick` / `findTargets` /
  `panelCopy` / `panelDrop` / `panelHint` / `panelPopup` / `notice` / `tileLayout` / `simpleAction` / `actionParams` / `screen`（显示器几何 / DPI / 落点纯逻辑）/
  `settingsSearch` / `share` / `guide` / `trash` / `infoHelper` / `knowledge` / `textWindow` / `editorEditing` / `link` /
  `actionGroups` / `assembly` / `csharp` / `scriptAction` / `process` / `schema` / `subactions` / `ui` / `chain` / `features` /
  `browser` / `mcp` / `parallel` / `job`，以及运行内核的 `runAdmission` / `runHandle` / `runChild` / `runUnits` / `runCore` / `runGate` / `runHook` / `runQueue` / `runTarget` / `runLog` / …
- `--selftest` 在 `OnStartup` 最前面分流（不建托盘 / 钩子 / 互斥体）；退出码靠 `Environment.ExitCode`。

**改引擎 / 校验器 / `StepText` / 动作单元声明时先加或改断言。**

## 2. 冒烟

`tests/README.md` 是权威清单与跑法。通用：

```powershell
cd tests\<工程>
dotnet build -v q
dotnet run --no-build              # 全量
dotnet run --no-build -- <段名>     # 只跑一段
```

| 工程 | 覆盖 |
| --- | --- |
| `CaptureOverlaySmoke` | 截图 / 贴图 / 录屏 / 结果窗 / 采集历史（段：`behavior` `drawing` `smart` `record` `result` …） |
| `PanelDragSmoke` / `PanelCopySmoke` / `PanelHostSmoke` / `StashAdoptSmoke` | 面板拖放 / 分组空白处右键归属该分组新建（非默认组不落默认组）/ 复制粘贴与复制到 / 宿主只读 / 采纳（含生成 DLL 的草稿 → 动作 → `.ltact` 导出 / 导入链路）；`PanelDragSmoke` 另含超级面板动作组菜单入口 |
| `BackupSmoke` | 完整备份 v2（`.ltbak`）：9 项自包含勾选（默认 6 项 / 全选 / 全不选 / 恢复默认 / 切页恢复默认）、逐项大小与合计展示、默认包保留旧 guides/captures/pins、settings 单项导入不动其它配置并刷新设置窗、全部域原子导入与失败回滚、v1 与缺声明文件坏包拒绝、导入旧数据统一归组到 `backups/import/` 与设置页管理（列表 / 打开 / 删除确认 / 刷新）、真设置窗与超级面板刷新、真进程 `config.changed(reload)` 重读并重启 MCP / 本地接口服务、AI 与本地接口偏好合并（保留本机令牌与本地知识包 / 审计）、`worker.token` 保留本机当前值 |
| `DpiSmoke` | UiHost / ScriptHost 清单（asInvoker + PerMonitorV2）/ 进程 DPI 感知 / 隐藏待命面板重算不放大 / 面板 DPI 同步·夹小恢复·手动改大小偏好 / Toast 物理边距 |
| `PanelManageDragSmoke` | 面板管理：分组手柄重排 / 同组磁贴 / 拖拽滚轮与边缘自动滚动 / 悬停切场景跨场景落位 / 重开与超级面板顺序 / 分组菜单「从动作组添加」 |
| `ActionGroupSmoke` | 动作组管理页：新建 / 重名与空名校验 / 取消 / 改名提交 / 清空 / Esc / 右上角 ×、改名、说明、多选添加与移除、拖动排序、复制、搜索、解散、删除影响清单、添加到场景、合并到场景分组、导出 / 导入入口、空组导出提示、预览取消零写入与确认真实导入、同名副本、坏包中文提示、`.ltag` 拖放识别、窄窗、设置导航 |
| `MenuConeSmoke` | 右键菜单预测锥 |
| `ParamFormSmoke` | 参数表单两态 / 来源弹层 / 长文本框高亮与格式化 / 子动作页新建 / 试运行面板高度与变量占位 / 应用选择器搜索与图标 / 步骤组折叠·拖动·复制粘贴·撤销重做·运行选中·异步开关 / 动作编辑器切走自动保存（默认开启·开关持久化·失焦/切步骤/切走/关窗落盘·校验失败拦截·关闭后手动保存与关窗确认·撤销重做·空名称内部编辑不拦而退出仍校验·保存后保留选中与焦点）/ 全局输入框点击定位（真鼠标点内边距·占位·清除 ×·多行·VariableTextBox·可编辑 ComboBox） |
| `TextWindowSmoke` | 文本编辑器置前 / 最小化 / 居中兜底 / 参数编辑器模态回填 / 正文字号默认 16·缩放写 ui.json·重开与兄弟窗口同步 / Markdown 工具栏·续写·查找替换·预览双击选词与失焦选区·Ctrl+P 预览切换·跳行 / 通用编辑辅助（自动配对·成对退格·Enter·Tab·换行符·撤销·只读不接管） |
| `LaunchForegroundSmoke` | `app#launch` 启动真窗口应用后新窗口成为系统前台（普通权限挡板占前台）/ 后台等待不阻塞返回 PID / `args`·`workdir` 原样 / 单实例转交已有窗口兜底置前 / 3.5 秒冷启动仍置前 / 等待期间用户切走不抢回 / 无窗口后台存活进程不误拉已有窗口 |
| `HotkeyScopeSmoke` | 热键生效范围与对话框 |
| `MacroPlaybackSmoke` | 键鼠回放内容与设置初值（真注入 + 真钩子） |
| `MouseGestureSmoke` | 鼠标手势来源分类（真 `WH_MOUSE_LL` + 远程无标签 / 触控 / 自身注入）与面板鼠标弹出方式（阈值前右键移动 / 阈值后移动失效·长按开关两路 / 短按还原 / 中键与让路） |
| `MouseDragSmoke` | `dragTo` / `drag` 与拖动取值器 |
| `RunConcurrencySmoke` / `IndicatorSmoke` | 并发运行 / 子运行 / 并行分支 / 异步步骤组 / 值守 / 运行指示器（含穿透、悬停 ✕ 稳定不重建可点击与「显示顶部运行提示」总开关即时切换）/ 脚本↔组合互调与成环 |
| `ApiSmoke` | 本地接口：真 Kestrel + HttpClient（鉴权 / Host / Content-Type / 404 / SSE / 只读档） |
| `UiGallery` | UiKit 组件外观 / 主题 / 分段等分 / 用户窗口隐式样式 Tab·Radio·ProgressBar（出 PNG，不进 CI） |
| `UserUiSmoke` | 用户 XAML 真窗口：绑定 / 事件 / Debounce / 隐式样式 / 10 套模板加载出图与事件 / 样张裁剪拖放（模板 PNG 在 `%TEMP%\opencode\ui-templates`） |
| `ScriptSmoke` | C# 脚本：普通权限令牌 / WPF 窗口 / dotnet 文件应用（inherit + normal）/ 真 COM 附着 / `assembly → csharp`、`assembly → dotnet` 组合链 |
| `LinkSmoke` | 链路握手 / 请求 / 事件 / 面板命令 / 交互回传 |
| `AiSmoke` | AI 写作闭环：guide / units / create / patch / check / save / history / diff / export / preview / restore / run 护栏 + 配置读写 / 采纳 / 删除，含 revision 冲突与错误包形状 |
| `TableSmoke` / `FindTargetsSmoke` | 表格识别 / 多目标定位 |
| `BrowserSmoke` | 真 Edge / 本地测试站 / P0 + M2 + M4 浏览器单元（命令行加载扩展；不进 CI） |
| `UiaPickSmoke` | 控件树与控件选择（两个进程） |
| `QuickNoteSmoke` / `NotePreviewSmoke` | 速记编辑（含通用编辑辅助 / 配对开关 / 续行 / 缩进 / 撤销）/ 预览与滚动位置 |
| `GuideSmoke` | 操作指南录制与渲染 |
| `TrashSmoke` | 设置 →「回收站」：真列表 / 种类胶囊筛选 / 搜索 / 恢复按钮 / 离线提示 / 设置搜索索引 + 执行器侧恢复 / 删除 / 清空 |
| `ShareSmoke` | 局域网共享（真 Kestrel / 真拖放 / `--uihost`） |
| `RecordFfmpegSmoke` | 录屏 ffmpeg 命令 |
| `WorkspaceSmoke` | 草稿工作区与相对工作目录 |

## 3. 写法约定

- `Check(条件, "中文断言文案")`：失败只记一条、不中断，最后汇总。
- 反射驱动 internal 类型（`Field` / `Member` / `Invoke` / `CallStatic`），**不复制产品代码**；
  带可选参数的方法一律 `CallStatic`（反射不补默认值）。
- 断言「看得见的行为」：几何、像素、落盘字节、控件状态、光标 / 窗口真实响应。
- 每段自带 `-- <段名>` 入口；改哪块跑哪段。
- 需要配置的段把 `ConfigStore.ConfigPath` 指到临时目录，跑完恢复并 `Invalidate()`。

## 4. 手工验收

自动化覆盖不到的仍要真机点：

- 125% / 100% 缩放下的截图与拖边框；
- 速记里的中文输入法组字；
- 带指针截图、Esc 退出确认、另存 PDF、长截图间隔；
- 快捷键录入（按住 CapsLock 再按 H）、组生效范围；
- 托盘菜单、开机自启、共享的真手机访问。
