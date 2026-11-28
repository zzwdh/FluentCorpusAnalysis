# CorpusAnalysis WinUI 0.6.1

日期：2026-11-02。

## 界面与偏好

侧栏移除“语料 / 检索与语境 / 词汇探索 / 对比研究”四个分组标题，保留全部导航入口及顺序。

设置 → 隐私与诊断提供两个独立开关：

| 设置 | 默认值 | 内容 |
| --- | --- | --- |
| 自动错误上报 | 开启 | 软件故障的异常类型、HResult、固定操作名、程序方法及可用的行号 |
| 使用数据遥测 | 关闭 | 八种分析功能的固定名称、成功/取消/错误状态、耗时区间 |

偏好写入现有数据目录的 `settings.json`，字段为 `AutomaticErrorReporting` 和 `TelemetryEnabled`。旧设置文件保持原偏好并采用上述新增默认值。中英文切换不改变这两个选项，也不打断分析。

关闭选项会立即撤销对应排队事件并取消尚在发送的请求；重新开启不会恢复旧队列。即使设置文件无法写入，本次运行也立即采用新选项，并提示无法持久保存。已经被服务端接收的数据无法通过本机开关撤回。

## Sentry 范围

固定使用用户最后提供的 DSN，项目 ID **4512360117501952**；此前提供的项目 DSN 已从源代码替换。SDK 固定为 Sentry .NET 6.12.0，release 为 `corpusanalysis-winui@0.6.1`，environment 为 `production`。

应用构造白名单事件，再交给独立 SDK 客户端发送；不把原始 Exception、全局 Scope 或日志交给 SDK 自动处理。自动捕获 WinUI、AppDomain、未观察到的 Task 异常，以及 UI、导入、文件夹监控等处理路径的软件故障。同一个异常实例去重；用户取消、已知输入校验和可预期的外部文件问题不当作软件故障。

共同字段仅含软件版本、Windows/.NET 版本及架构。语料正文、查询词、文件名、完整路径、数据库、异常 Message/Data/HelpLink、用户和设备标识、Breadcrumbs、日志附件、会话回放及内存转储均不上传。方法名和行号来自代码，不上传源码路径；原始错误记录仍可仅保存在本机 Diagnostics 目录。

发送队列只驻留内存，无离线磁盘缓存。没有增加原生内存转储或性能追踪。遥测事件只记录固定分析维度，不记录输入参数或统计结果。

## Microsoft Store 评分

设置 → 数据与更新 → 版本与更新提供“评分与评论”。用户主动点击后，在 UI 线程调用 `StoreContext.RequestRateAndReviewAppAsync`，绑定当前 WinUI 窗口。处理成功、用户关闭、网络错误及其他错误，并防止重复打开。

便携版无包身份时禁用按钮；管理员权限运行也会禁用并解释原因。只有具备 Store 许可的商店安装版本能够完成真实评分，侧载包仅有包身份并不足够。实际 Store 对话框仍需在商店安装版本中验收，当前交付是便携版。

官方接口依据：[RequestRateAndReviewAppAsync](https://learn.microsoft.com/en-us/uwp/api/windows.services.store.storecontext.requestrateandreviewappasync)、[桌面应用的窗口归属](https://learn.microsoft.com/en-us/windows/apps/develop/ui/display-ui-objects)。SDK 依据：[SentryClient](https://github.com/getsentry/sentry-dotnet/blob/6.12.0/src/Sentry/SentryClient.cs)、[HttpTransport](https://github.com/getsentry/sentry-dotnet/blob/6.12.0/src/Sentry/Internal/Http/HttpTransport.cs)。

## 验证

- 223 项核心测试通过。
- 18 项诊断隐私测试通过：设置默认值与持久化、敏感字符串排除、全局 Scope 隔离、独立开关、排队撤销、发送中取消、事件白名单及错误分类。
- 实际发布目录运行：5 项新增界面检查、6 项语言与分析状态检查、43 项原有 UI 回归均通过；三个应用进程正常退出。
- 最新 DSN 的实际发布程序发送验证事件 `82888e76e216491ab70336c020774503`，接收接口返回 HTTP 200；记录为 `verification/diagnostics/sentry/sentry-verification.json`。该事件没有用户语料和查询内容。
- 当前 Sentry 连接限定在其他项目，无法读回新项目的事件；HTTP 接收成功与控制台入库核对分别记录，后者尚未完成。

测试报告位于 `verification/diagnostics`。`eng/Build.ps1 -Test` 同时运行核心与诊断测试。开发验证入口只在显式设置环境变量时触发：`CORPUSANALYSIS_DIAGNOSTICS_SMOKE_DIR` 运行新增界面检查，`CORPUSANALYSIS_DIAGNOSTICS_OFFLINE=1` 禁止诊断网络发送，`CORPUSANALYSIS_SENTRY_VERIFY_DIR` 生成一条固定验证错误并记录 HTTP 结果。普通启动不触发验证事件或评分提示。
