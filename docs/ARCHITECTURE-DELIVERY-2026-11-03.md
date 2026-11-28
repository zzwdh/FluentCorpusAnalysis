# CorpusAnalysis WinUI 架构整理交付记录

日期：2026-11-03。版本保持 0.7.0，Windows x64 自包含便携交付。

## 运行与证据

- 本次程序：`dist/CorpusAnalysis-WinUI-verified-20261103-174248-8db307eb/CorpusAnalysis.WinUI.exe`。必须保留同目录 DLL、PRI 和许可证。
- 自动运行入口：`./eng/Run.ps1`；`-PrintPath` 可核对所选程序。
- 最终验证摘要：[summary.json](../verification/architecture/20261103-174248-8db307eb/summary.json)。
- 架构边界：[ARCHITECTURE.md](ARCHITECTURE.md)；验证方法：[ARCHITECTURE-VALIDATION.md](ARCHITECTURE-VALIDATION.md)。
- 整理前源码快照：`work/architecture-before-20261103-170344`；旧发布目录保留。

## 完成的整理

| 范围 | 最终边界与行为 |
| --- | --- |
| 应用层 | 新增 WordZ.Application 项目，命名空间 WordZ.Workflows，只引用 Core。原生控件、导航、会话呈现及 Windows 回调继续由 App 负责。 |
| 分析任务 | AnalysisCoordinator 统一普通分析、联动 KWIC、建议词表与索引工作的引擎使用权；任务取消和结果代次可以独立测试，旧任务清理不会清掉新任务。 |
| 请求与结果 | AnalysisRequest 深复制查询、规则与来源集合；AnalysisCalculator 提供八类分析的结果投影；结果原文联动信息稳定，同批 KWIC 共享不可变查询计划。 |
| 导出 | ResultFormatting 和 TabularExportSnapshot 统一数值格式、特殊统计值、列序与导出快照，在文件选择器让出执行权之前固定数据。 |
| 导入与恢复 | LibraryOperationCoordinator 管理修改互斥、取消、恢复等待、关闭及 picker 代次；LibraryImportService 管理有界预读取、目录映射、去重和按序单写入。 |
| 分词索引 | TokenIndexFingerprint 只描述实际 token 身份与位置；完整 TokenizationFingerprint 继续参与会话判断。只改停用/允许词表可复用已有词位索引。 |
| 验证与交付 | Verify 先执行三套测试，再隔离发布与真实窗口回归，全部通过才晋升新 dist，并记录源码、构建配置、依赖和产物哈希。Store 跳过发布时必须显式提供目录，避免同版本号误用旧程序。 |

完整回归还发现并修复通知任务缓存淘汰依赖普通字典枚举顺序的问题。RecentTaskMap 维护明确的捕获顺序；独立测试覆盖连续100次淘汰，窗口回归增加40次捕获后恢复精确任务。工作区持久化格式保持兼容。

## 本次实际验证

| 检查 | 结果 |
| --- | --- |
| core | 246/246，失败 0 |
| diagnostics | 33/33，失败 0 |
| application | 36/36，失败 0 |
| 合计 | 315/315，较整理前265项新增50项 |
| 完整窗口回归 | 50项成功检查，1项系统通知注册回退，共51个检查点，整体成功 |
| 小型性能检查 | acceleration serial / parallel / cache 三个独立进程场景通过；原始记录为本次目录 acceleration.json |
| 验证报告拒绝规则 | 10项通过，见 verification/verification-rules/20261103-171853-d4f90605/results.json |
| 打包输入保护 | 3项拒绝检查通过，见 verification/architecture/packaging-guards.json |

构建、核心算法、导入导出、跨页旧结果隔离、任务取消与恢复、冷启动参数重载、通知任务路由、原文定位、UIA、绘图及文件激活均由对应测试覆盖。测试使用项目内独立数据目录、独立临时目录和离线诊断，没有使用真实语料库。

性能样本是既有小型合成引擎场景。它验证相关路径可以完成，不据此承诺真实语料或界面的固定提速比例。查询快照复用与过滤配置复用索引有独立行为测试。

## 交付边界

本次没有重新生成、签名、安装、上传或发布 Microsoft Store 包。此前 artifacts/store/0.7.0 下的包不包含本轮整理。真实通知横幅点击、Narrator、多屏和商店安装升级仍需相应环境验收。

Core 统计公式及现有 SQLite 持久化设计保留。算法内部进一步拆分、缓存锁并发调整和全量界面模式迁移可按后续需求继续，不是本轮验收条件。
