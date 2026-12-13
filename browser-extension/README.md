# LTools 浏览器控制扩展

这是 LTools 的浏览器扩展，随 LTools 发布包提供。它通过 Native Messaging 连接本机的
`LTools.BrowserHost.exe`，不需要开放调试端口，也不另开隔离浏览器。

## 本地安装

1. 在 LTools 设置 → 连接 → 浏览器连接里点「安装 / 修复扩展」。LTools 会把本目录复制到数据根，
   并写好 Native Host 注册表。
2. 打开 `chrome://extensions`（Edge 是 `edge://extensions`）。
3. 打开右上角「开发者模式」。
4. 点「加载已解压的扩展程序」，选择 LTools 打开的扩展目录。
5. 回到 LTools，点「重新检测」，状态应显示已连接。

## 权限说明

- `tabs` / `scripting`：打开、切换、关闭标签页，在页面里定位和操作元素。
- `webNavigation`：认出「我们的点击打开的新标签页」，把活动标签还给你、按需跟随。
- `nativeMessaging`：连接 LTools 的本地桥。
- `cookies` / `downloads`：读写 Cookie、下载文件（进阶能力）。
- `<all_urls>`：在你授权的网页上执行自动化。扩展不会上传页面内容。

## 更新

升级 LTools 后先到设置 → 连接 → 浏览器连接点「安装 / 修复扩展」，把新版本的扩展文件复制到数据根
（状态行会提示「有新版本 vX」，浏览器里加载的旧版本不会自己更新）；再到扩展页点一次「重新加载」。
