# Windows 集成

## 设置与外观

设置保存在数据目录的 `settings.json`。主题提供跟随 Windows、浅色和深色，监听 `UISettings.ColorValuesChanged` 在运行期间切换。系统对比度主题由 WinUI 处理。动画开关同时尊重 Windows 的动画偏好及应用无障碍模式。无障碍模式增大控件目标、减少动效；WinUI 保留系统文本缩放、键盘导航与 UI Automation，标题和任务状态带对应语义。

## 任务与电量

`ITaskbarList3` 显示任务栏不定进度；批次可用 `SetDesktopProgress` 提供实际进度。开始与结束使用引用计数，任务完成、取消和关闭恢复任务栏状态。Windows 节电模式开启或电池供电且剩余电量不超过 20% 时，设置允许且窗口不在前台才在忙碌期间通过 `SetProcessInformation(ProcessPowerThrottling)` 请求 EcoQoS。窗口重新激活或任务结束时立即恢复系统管理。前台使用串行后台分析和文件批次间节流，保持交互响应；不会伪造完成百分比。

## 系统通知

后台任务完成优先通过 Windows App SDK `AppNotificationManager` 提交本地通知；窗口在前台时使用应用内结果。通知点击激活窗口，设置提供测试入口。通过 `IsSupported` 检测运行方式；Windows 可能因通知设置、专注模式或管理员运行状态抑制通知。当前自包含部署指南说明本地 AppNotificationManager 不需要 Singleton，推送服务才依赖它；API 个别页面仍有旧注释，以运行结果为准。

Windows App SDK 2.5.1 的注册存在[上游资源 DLL 缺失报告](https://github.com/microsoft/windowsappsdk/issues/6774)。若运行方式不支持或注册/提交失败，应用回退到 `Shell_NotifyIconW` 系统通知，无需下载、安装运行时或复制框架资源 DLL。回退图标是暂时的：通知点击、隐藏、超时及关闭窗口均清除，并有两分钟兜底清除计时器；点击通知或图标激活现有窗口。回退遵循安静时间且不播放提示音。两条路径都失败时，手动测试入口显示错误；后台任务不弹干扰性错误。

原生互操作结构与入口可在无 UI 的探针中核验，但通知能否实际显示、点击回到当前窗口、系统抑制行为需要人工 UI 验收；遵照用户停止 UI 操作的要求，本次没有执行该验收。

## Microsoft Store 更新

设置支持启动检查、手动检查以及下载安装。应用使用 `StoreContext.GetAppAndOptionalStorePackageUpdatesAsync`，发现更新时显示提示；安装由 `RequestDownloadAndInstallStorePackageUpdatesAsync` 交给 Windows 原生许可和安装流程。`StoreContext` 关联当前窗口。网络或商店错误只在手动操作时展开。

便携版没有包身份，更新操作禁用且不发起 Store 检查。商店分支需要实际关联并发布的 MSIX 身份；当前工程仍是便携构建，未生成、签名、上传或发布商店包。编译或本地 UI 测试不能证明 Store 端下载、安装和升级已经验收。

## 官方 API 依据

- [运行期间切换 RequestedTheme](https://learn.microsoft.com/en-us/windows/windows-app-sdk/api/winrt/microsoft.ui.xaml.frameworkelement.requestedtheme)
- [UISettings 的主题和动画事件](https://learn.microsoft.com/en-us/uwp/api/windows.ui.viewmanagement.uisettings)
- [任务栏进度](https://learn.microsoft.com/en-us/windows/win32/api/shobjidl_core/nf-shobjidl_core-itaskbarlist3-setprogressstate)
- [SetProcessInformation 与 EcoQoS](https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-setprocessinformation)
- [Windows App SDK 通知注册](https://learn.microsoft.com/en-us/windows/windows-app-sdk/api/winrt/microsoft.windows.appnotifications.appnotificationmanager.register)
- [自包含部署的附加依赖](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/self-contained-deploy/deploy-self-contained-apps)
- [Shell 通知及临时图标生命周期](https://learn.microsoft.com/en-us/windows/win32/shell/notification-area)
- [NOTIFYICONDATAW 与版本 4 回调](https://learn.microsoft.com/en-us/windows/win32/api/shellapi/ns-shellapi-notifyicondataw)
- [Store 更新 API](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/package-updates-from-store)
