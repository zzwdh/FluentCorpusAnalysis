# 架构边界

本轮把分析请求、结果投影及语料操作协调从窗口中提取为可独立测试的应用层。项目名为 `WordZ.Application`，代码命名空间为 `WordZ.Workflows`，避免与 WinUI 的 `Application` 类型冲突；该项目只引用 Core，不依赖 WinUI 或 Windows 桌面接口。

```mermaid
flowchart TD
    App["WordZ.App<br/>控件、导航、会话呈现、Windows 回调"]
    Workflows["WordZ.Application / WordZ.Workflows<br/>请求快照、任务协调、结果投影、导入编排"]
    Core["WordZ.Core<br/>分词与统计、SQLite、索引、文件读写"]
    App --> Workflows
    App --> Core
    Workflows --> Core
```

箭头表示项目引用方向。App 继续直接使用 Core 的语料、分析及绘图模型；本轮没有引入仓储接口层或桌面服务容器。

## 分析请求与引擎访问

`AnalysisCoordinator` 管理当前分析、取消与结果代次。新分析取消上一操作，但必须等上一操作释放引擎使用权后再进入；导航或语料替换会使旧代次的结果失去显示资格。操作完成或失败时释放使用权，旧操作的清理不会清除新操作。

普通分析、结果联动 KWIC、建议词表构建和索引重建通过同一个协调器取得引擎使用权（lease）。调用方在 `finally` 中释放，避免窗口中的不同工作流同时使用共享引擎的缓存与配置。各分析内部已有的按文档并行仍由 Core 控制。

`AnalysisRequest` 在进入后台计算前保存来源文档列表、查询、分词选项、研究参数与参照词表。`AnalysisOptionsSnapshot` 复制高级查询、上下文条件、序列词、停用/允许词表、Headword 映射和中文词典等可变集合；后续编辑调用者的集合不会改变已排队请求。标准集合的比较器会保留；调用者仍需避免在快照创建期间并发修改输入。

快照方法只复用自己创建并拥有存储的不可变查询集合；普通只读包装仍按外部可变输入复制。同批 KWIC 结果共享一次冻结的查询计划，避免把最多 256 个查询逐行重复复制。

Core 为已拥有存储的分词选项缓存准备结果，包括正则、Headword、中文词典、候选谓词和配置指纹。一次分析只准备一次，逐文档复用；外部可变选项仍先创建快照，记录复制产生的新配置会重新准备。

词序列以带长度的结构化键区分 token 边界，显示文本不承担身份判断。结果到 KWIC、原文阅读及工作区恢复保留实际 token 和开放槽位置；显式空开放槽列表表示字面星号，旧查询缺少该字段时保留原先的星号推断行为。工作区新增可选查询和分词规则，旧版工作区仍可读取。

工作区恢复遇到无效或超时的保存查询时，回退为原文阅读，继续完成启动。工作区仍有 4 MiB 上限；若完整词典/词表使文件超限，则保存其余状态和原文位置，清除待恢复查询并显示提示，避免按不同规则重新执行查询。

`AnalysisCalculator` 接收请求并调用 Core，覆盖 Frequency、KWIC、Plot、NGram、Clusters、Collocates、Corpus Comparison、Keywords 八类分析，返回独立于控件的列、行、绘图数据和原文联动信息。它负责应用所需的结果投影，不重新实现分词或统计公式。

`ResultFormatting` 集中处理单元格显示及特殊统计值的导出规则。`TabularExportSnapshot` 在文件选择器可能让出执行权前复制所选列序和行值，导出保留原始数值，并明确处理 NaN、无穷和 p 值下溢。窗口负责把这些模型呈现为表格、绘图及导出对话框。

`RecentTaskMap` 为通知参数与结果缓存维护明确的捕获顺序，重复保存同一任务时更新其位置。容量淘汰不依赖普通字典的枚举顺序，防止反复删除和插入后误删最新任务。工作区文件仍写入原有字典结构，保持本地数据兼容；结果缓存继续受任务数量、正文字符和行数预算约束。

## 语料修改与导入

`LibraryOperationCoordinator` 统一管理修改互斥、导入取消、恢复预约、文件选择器代次与关闭状态。恢复先取消并等待导入和结束回调清理完成，再替换数据库；失败、取消和窗口关闭均有明确的门禁释放路径。

元数据导入及其他库修改也经过同一协调器。选择文件前记录库代次，在互斥入口内原子校验，恢复前产生的读取结果不能写入恢复后的库。

`LibraryImportService` 负责有界预读取、目录映射、去重写入及逐文件失败汇总。TXT 可按预算并行读取，按输入顺序单写入数据库；DOCX/PDF 保留保守的扩展内存预算。取消会等待已启动的预读取结束，已提交的文档按原行为保留，后续文档停止写入。拖入、文件选择器和系统文件激活的界面入口仍由 App 提供。

## 索引身份与会话身份

Core 分别提供两个指纹：

| 指纹 | 用途 | 规则范围 |
| --- | --- | --- |
| `TokenIndexFingerprint` | 持久 token 索引和对应内存缓存 | 会改变 token、词汇注释或原文位置的规则，如大小写、词形还原、POS、Token 正则、Headword 和中文词典 |
| `TokenizationFingerprint` | 完整分析配置身份，供会话和结果复用判断 | 包含上述规则，以及停用/允许词表、允许词表组合和句界策略 |

修改只影响候选筛选的词表或跨句组合策略，可以复用相同 token；完整分析配置身份仍会改变，避免旧结果被当作新配置的结果。会话还需要结合查询、来源范围及语料修订判断，相关呈现与恢复状态继续由 App 保存。新的 token 索引指纹与旧完整配置键区分，不把旧键直接当作新索引命中。

## 保留行为与本轮范围

- 统计继续使用全部 Tokens 及原有句/文件分母；候选过滤不改变整体统计的分母。
- 原文位置、结果到 KWIC/原文的联动、NGram 开放槽变体及多重比较的检验族规则继续保留。
- 参照词频表没有的文件 Range 保持未知，不生成不存在的原文联动。
- 窗口继续持有控件、导航、会话呈现、工作区恢复和 Windows 回调；Smoke 探针保留真实 UI 回归入口。
- 本轮没有完成全量 MVVM，也没有把 Core 分析算法内部按功能全面拆分。后续整理应沿已有请求和结果边界逐项推进。

## 验证入口

`eng/Verify.ps1` 统一运行三套 Release 测试、隔离发布和完整 WinUI 回归，并生成绑定本轮源文件、构建配置、依赖和产物哈希的摘要。命令与失败处理见 [验证入口说明](ARCHITECTURE-VALIDATION.md)。

| 入口 | 重点边界 |
| --- | --- |
| `tests/WordZ.Application.Tests/AnalysisCoordinatorTests.cs` | 替换分析、排队取消、代次失效及引擎使用权释放 |
| `tests/WordZ.Application.Tests/AnalysisProjectionTests.cs` | 八类分析投影、分母、开放槽、参照词表、请求和结果来源快照 |
| `tests/WordZ.Application.Tests/TabularExportSnapshotTests.cs` | 列序、原始数值、特殊统计值及无效列映射 |
| `tests/WordZ.Application.Tests/RecentTaskMapTests.cs` | 连续淘汰后保留最新任务、同任务更新顺序及持久化快照 |
| `tests/WordZ.Application.Tests/LibraryOperationCoordinatorTests.cs` | 修改互斥、恢复等待、选择器过期、关闭与失败清理 |
| `tests/WordZ.Application.Tests/LibraryImportServiceTests.cs` | 读取乱序与写入有序、预读取清理、失败/去重及部分提交 |
| `tests/WordZ.Core.Tests/AnalysisOptionsBoundaryTests.cs` | 两类指纹、嵌套配置快照及比较器语义 |
| `tests/WordZ.Diagnostics.Tests` | 隐私、设置、桌面规则、工作区与预读取规则 |
| `src/WordZ.App/MainWindow.*Smoke.cs` | 实际控件、导航、恢复、原文联动及原生集成回归 |
| `eng/TestVerificationRules.ps1` | 缺失、旧、失败或不完整 UI 报告的拒绝路径，无需启动应用 |

本文件描述实现边界，不替代某次运行结果。通过数量和实际程序目录以相应 `summary.json` 为准；真实通知横幅、Narrator、多屏及 Microsoft Store 安装升级仍需对应环境验收。
