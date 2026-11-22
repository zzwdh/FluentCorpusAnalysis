# Windows 原生能力与加速开发记录

开发始于 2026-11-02，交付复核于 2026-11-03 完成。用户选择范围：A1–A6、B1–B5。本次更新默认可运行目录 `dist/CorpusAnalysis-WinUI`，保持现有 0.6.1 开发版本号；没有重新生成、上传或发布 Microsoft Store 包。

## 已实现

| 项目 | 最终行为 | 主要实现 |
| --- | --- | --- |
| A1 系统激活 | 按本地数据库目录注册单实例，重复启动唤回现有窗口；命令行绝对路径和 Windows 文件激活进入受控导入队列。MSIX 模板声明 TXT/DOCX/PDF 的可选打开方式，不改系统默认关联。 | `DesktopActivationRouter.cs`、`Program.cs`、`MainWindow.DesktopActivation.cs`、清单模板 |
| A2 窗口恢复 | 保存正常位置、尺寸、最大化状态、原工作区和 DPI；启动时选择最近显示器，按当前 DPI 调整并限制在可见工作区。 | `DesktopWindowPlacement.cs` |
| A3 通知任务跳转 | 先订阅并注册系统通知，再读取激活信息；通知携带页面和随机任务 GUID，多实例期间通过有界本地收件箱转交。当前运行保留有界结果快照，关闭重开后恢复该任务参数；语料变化后要求重新计算。通知参数不包含查询、语料或路径。 | `DesktopNotificationRegistration.cs`、`MainWindow.DesktopActivation.cs`、`MainWindow.Workspace.cs` |
| A4 电源调度 | 自动/节能/高性能；订阅电池、供电来源、节电模式变化，注册失败才轮询。只对同步后台工作线程设置 QoS；电源变化更新活跃工作线程，下一批调整并发/内存预算。嵌套工作范围共享句柄，最后退出才恢复。 | `DesktopPowerMonitor.cs`、`DesktopWorkloadPolicy.cs`、`MainWindow.Settings.cs` |
| A5 表格无障碍 | UIA Grid/Table、GridItem/TableItem、只读 Value，关联当前列序的表头；支持单元格浏览、选择、排序、复制和原文定位。 | `AccessibleResultTable.cs`、`MainWindow.Results.Accessibility.cs` |
| A6 工作区恢复 | 原子保存页面、选中文本、各分析参数、结果筛选/排序/分页及阅读位置；每 10 秒和操作边界保存，参数修改防抖保存。重开恢复参数与位置，重新计算后应用结果视图，不序列化正文或旧计算结果。 | `WorkspaceStateStore.cs`、`MainWindow.Workspace.cs` |
| B1 多核 | 按文档分批处理、按原输入顺序合并；限并发并估算额外工作内存；大文档可独立串行处理。中文/自定义分词器保留线程安全锁。 | `AnalysisExecutionOptions.cs`、Core 分析入口 |
| B2 索引复用 | 持久词位索引增加有界 LRU 热缓存、不可变 token 快照；核对正文与完整分词配置；删除、裁剪、清理同步失效。 | `SqliteAnalysisTokenCache.cs` |
| B3 读取与导入 | 一次连接、快照内分批读取多篇正文；有界、有序预解析文件，数据库保持单写入。仅 TXT 并行预取；DOCX/PDF 按最坏扩展情况独立处理。取消后等待预读取全部结束。 | `CorpusRepository.cs`、`OrderedWorkPipeline.cs`、`MainWindow.Library.cs` |
| B4 SIMD | ASCII 检测和常见字符扫描使用 .NET `Ascii.IsValid` / `SearchValues` 的运行时向量化；Unicode、组合字符、撇号保留原规则和 UTF-16 位置。 | `TextAnalysisService.cs` |
| B5 绘图 | Plot 文档列表虚拟化，仅为可见容器建立 Win2D 批量几何；设备/COM 故障回退 XAML。保留点击定位、SVG、CSV/XLSX 导出。 | `GpuPlotSurface.cs`、`MainWindow.Plot.cs` |

## 操作方式

- 设置 → 监控与任务 → 任务性能：自动、节能、高性能。自动最多 4 个工作器，高性能最多 8 个，均考虑处理器数量；节能为 1 个。
- 结果表：方向键浏览单元格，Home/End 跳转首末列，PageUp/PageDown 翻页，Shift 连续选行，Ctrl+Space 切换选择，F2 进入表头，Enter 排序或定位；Ctrl+C 复制行，Ctrl+Shift+C 复制当前单元格。
- 原有主题、动画、通知、拖入、监控文件夹、任务栏进度与 Store 接口继续保留。
- 工作区和任务参数仅保存在本地数据目录。冷启动恢复不会自动运行上次任务，也不承诺从计算中断点继续。

## 验证

- Release x64 自包含发布通过，最终应用构建 0 警告、0 错误。
- Core：232/232，通过文件 `verification/acceleration-core-tests.trx`。
- 设置、诊断隐私、通知参数、负载规则、工作区文件和预读取：33/33，通过文件 `verification/native-performance/native-performance-diagnostics.trx`。
- 完整应用内部回归：50 项功能检查通过，另 1 项记录系统通知注册受限并启用兼容回退，整体结果为成功；证据文件 `verification/native-performance/final-validation/ui-smoke.json`。覆盖八种分析、查询/词典/定位原有功能，以及真实 UIA providers、Win2D 出帧与强制兼容路径、虚拟化、窗口状态保存、嵌套线程策略、精确任务恢复、工作区重载后重算、跨进程含空格路径文件打开。
- 发现并修复了页面切换期间 AutoSuggestBox 原生事件桥的空委托问题：强持有当前事件委托，页面离开时解绑；短期保留退役委托以覆盖已排队的原生回调，避免保留旧页面和结果树。完整回归通过。
- 电源事件更新热缓存预算放在后台，避免 UI 线程等待大文档写索引持有的锁。
- 交付校验清单：`verification/native-performance/delivery.json`，记录主要发布文件、源文件及验证报告的 SHA-256，便于核对本轮程序与测试证据。

测试使用独立目录与合成语料，诊断离线，不修改用户现有语料库。最终签名/商店安装包、真实商店升级、系统通知横幅实际点击、多屏热插拔及 Narrator 逐项人工体验仍需相应环境验收。截图读取未获自动审批，本次没有完成截图视觉验收。程序内通知激活/任务路由已验证；本机 AppNotificationManager 注册返回拒绝访问，保留已有 Shell 通知回退。

## 性能测量与适用范围

原始数据 `verification/acceleration-20261102.json`，复现命令：

```powershell
dotnet run --project tools/WordZ.Bench/WordZ.Bench.csproj -c Release -- --acceleration --output verification/acceleration-20261102.json
```

Windows x64、20 逻辑处理器、约 63.5 GiB 可用内存；16 篇合计 8 MiB 的重复词汇合成英文，输入正文预先载入；两种模式均使用新 SIMD 路径，因此比较仅隔离文档并行。

| 操作 | 1 工作器 | 最多 4 工作器 |
| --- | ---: | ---: |
| 整体统计 | 0.518 s | 0.443 s |
| KWIC | 0.416 s | 0.422 s |
| NGram 3 | 0.700 s | 0.514 s |
| 搭配 | 0.413 s | 0.396 s |
| 累计进程峰值 | 138.9 MiB | 213.3 MiB |

256 KiB 索引样本：首次索引与统计 0.207 s，清理内存后的磁盘恢复 0.042 s，热缓存复用 0.001 s。样本分别在独立进程执行，峰值为该进程累计峰值，不是每个算法独立额外分配。

以上是一次小型合成引擎测试，KWIC 没有提速，并行提高内存占用；不代表任意语料、界面、导入速度或固定倍数。SIMD 没有单独的旧实现 A/B 数据，Win2D 出帧不代表已测得海量图形帧率，也未将词频/TTR 等运算改成 GPU/NPU 模型。

## 官方依据与新依赖

- [AppInstance](https://learn.microsoft.com/windows/apps/windows-app-sdk/applifecycle/applifecycle-single-instance)
- [线程 QoS](https://learn.microsoft.com/windows/win32/api/processthreadsapi/nf-processthreadsapi-setthreadinformation)
- [.NET SIMD](https://learn.microsoft.com/dotnet/standard/simd)
- [Win2D](https://learn.microsoft.com/windows/apps/develop/win2d/)
- 新依赖固定为 `Microsoft.Graphics.Win2D 1.4.0`；MIT 许可证随发布目录 `Licenses` 一同分发，原文来源为 [Microsoft Win2D](https://github.com/microsoft/Win2D/blob/master/LICENSE.txt)。
