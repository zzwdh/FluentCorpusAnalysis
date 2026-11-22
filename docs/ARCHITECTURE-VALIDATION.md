# 架构整理验证入口

在项目根目录运行：

```powershell
./eng/Verify.ps1
```

每次创建独立的 `verification/architecture/<时间-GUID>/`，不覆盖旧报告或现有发布目录。顺序固定为：

1. Release 模式执行 Core、Diagnostics、Application 三套测试，解析各自 TRX，拒绝失败或空执行结果。
2. 测试全部通过后，自包含发布到本次目录的 `publish/`，收集许可证，核对主程序版本及关键文件。
3. 使用独立 `app-data/` 运行真实 WinUI 内部完整回归。测试所用 `TEMP/TMP` 指向本次 `temp/`，诊断离线，退出后恢复调用者环境。
4. 等待程序退出，检查退出码、`ui/ui-smoke.json` 的整体成功状态、逐项失败和完整工作流结束标记。默认最多等待 240 秒；超时终止本次进程并记录失败。
5. 写出 `summary.json`，记录三套测试计数、UI 回归结果、工具链/版本、源文件和构建属性的 SHA-256、解析到的 NuGet 包版本及 SHA-512、发布文件版本及 SHA-256。验证期间源文件变化会使本次结果失败。

`summary.json` 的 `success=true` 只表示本次记录的检查通过。通知注册受系统限制时，已有兼容回退会单独计数；此回归不代表真实通知横幅点击、Narrator、多屏热插拔、包身份、Microsoft Store 安装或升级验收。

可选参数：

```powershell
./eng/Verify.ps1 -SkipRestore -Promote
./eng/Verify.ps1 -Performance -SmokeTimeoutSeconds 300
```

`-SkipRestore` 使用现有还原结果，新增项目或依赖后应先还原。`-Performance` 运行现有 Bench 的小型 `--acceleration` 场景，并在真实 WinUI 进程中用 80,000 行结果对比翻页全量重建与页面重绘、双重投影导出与单次快照。结果表报告保存在 `ui/audit-results-performance.json` 并记录于摘要；普通 UI 回归只使用 405 行验证行为。耗时与当前线程托管分配属于本机微基准，不是原生峰值内存或文件写入测量。默认不运行 200 MiB 容量测量，也不设置未经基线支持的性能涨幅门槛。

UI 成功门禁要求结果表翻页/筛选/导出快照、结构化词序列经 KWIC 到原文及工作区恢复、字面星号与开放槽、启动失败后的真实重试按钮，以及损坏设置的保留/恢复操作均通过。检查缺失也会拒绝晋升。

`-Promote` 仅在所有检查成功后，把已验证载荷复制到独立暂存目录，逐文件核对 SHA-256，然后移入新的 `dist/FluentCorpusAnalysis-verified-<时间-GUID>/`。既有发布目录保留。`summary.json` 的 `promotedPath` 指向新程序目录；UI 失败或超时不会晋升到 dist。

`./eng/Build.ps1 -Test` 等同于完整验证后晋升。原有 `-SkipRestore` 参数保留。无 `-Test` 时仅构建到独立暂存目录，成功后移入新的 `dist/FluentCorpusAnalysis-build-<时间-GUID>/`，不产生完整验证通过的声明。`./eng/Run.ps1` 自动重新查找最新完整发布目录；`-PrintPath` 只输出所选程序路径。

运行失败时保留本次日志、测试报告、UI 检查点和失败摘要。核对新版本时应引用本次 `summary.json`，不能以旧版本的验证清单替代。

复用已发布目录打包 Store 包时，必须显式传入目标：`./eng/BuildStoreMsix.ps1 -SkipPublish -PublishDirectory <本次 promotedPath>`。脚本拒绝项目外目录，并检查应用层 DLL 等必要文件；不再默认为旧的固定目录。普通 Store 构建使用独立暂存目录，生成包时不回写旧便携发布。打包本身不代表该包已通过安装或商店验收。
