# FluentCorpusAnalysis

Windows 11 原生语料分析工作台，使用 WinUI 3、C#/.NET 11、SQLite，中文分词与英文词形还原均离线运行。

2026-11-15 软件名称统一为 **FluentCorpusAnalysis**。新构建程序为 `FluentCorpusAnalysis.exe`；已有语料、设置和商店包身份继续沿用。详见 [更名说明](docs/RENAME-2026-11-15.md)。

2026-11-15 统一 Fluent 动效：工具切换淡入、设置与词典层级过渡、结果和状态轻量呈现，并即时响应应用及 Windows 动画偏好。详见 [动效说明与验证](docs/FLUENT-MOTION-2026-11-15.md)。

0.8.0 重点改善阅读与图表：柔和浅色、炭灰深色与高对比度主题，可保存的阅读字号和密度，明确的选中与焦点提示；图表增加样式面板、共享尺度、位置刻度、悬停详情和图例筛选，并整理常用操作与高级参数。使用入口见 [阅读与图表说明](docs/READING-CHARTS-2026-11-04.md)，本次交付见 [0.8.0 发布记录](docs/RELEASE-0.8.0.md)。

0.7.0 的原生能力与加速包括系统文件激活、窗口与工作区恢复、任务通知跳转、电源事件调度、表格无障碍、多核分析、索引热缓存、批量读取/导入、SIMD 和 Win2D 绘图，详见 [原生能力与加速记录](docs/NATIVE-ACCELERATION-2026-11-02.md)。

## 从源码运行

需要 Windows 11 x64、PowerShell 7 和 `.NET SDK 11.0.100`（或同一功能带的更新补丁）。首次构建需要从 NuGet 还原依赖。

```powershell
./eng/Run.ps1
```

启动脚本会使用现有的完整发布目录，首次启动时会先构建。运行 `./eng/Run.ps1 -PrintPath` 可以查看可执行文件路径。手动构建使用 `./eng/Build.ps1`，输出位于 `dist/`。

Microsoft Store 候选包可通过 `./eng/BuildStoreMsix.ps1` 生成，输出位于 `artifacts/store/`。打包需要 Windows SDK 的 MakeAppx，操作见 [商店打包说明](store/UPLOAD-README.md)。

导入 TXT、DOCX、文本 PDF，或将文件、文件夹拖入语料库。“载入示例”可用于试用。数据默认保存在 `%LOCALAPPDATA%/WordZ`，设置中可打开目录、备份和恢复。

## 分析

0.6 统一使用英文专业术语；普通界面支持简体中文与 English，首次跟随系统，可在设置的“外观 → 语言”中立即切换。设置和术语词典使用辅助页面，保留原分析控件、输入、结果及查看状态，运行中的分析继续完成。导出说明跟随界面语言，专业表头始终英文。

“术语词典”内置 61 个双语词条、27 组适用指标的公式/符号/计算示例，可用英文、中文和别名搜索。参数与表头旁的 `?` 可直接打开说明；正文可复制、离线可读，资料链接在系统浏览器中打开。参见 `docs/LOCALIZATION.md`。

0.5 增加审阅清单的 16–22 项：参照词频表、元数据和动态子语料、持久词位索引、Headword/POS、组合词表、高级查询、自定义分词与中文词典。逐项入口和测试见 `docs/RESEARCH-16-22.md`。此前 1–15 项见 `docs/RESEARCH-1-15.md`。

工作区已移除重复分类眉题、页面大标题、宣传说明及大图标空态，页面直接显示操作和结果。统计概况改为紧凑信息行，参数区减少留白。当前工具名称保留在导航和窗口标题栏；KWIC 行管理与抽样收入弹出面板。

- **词频与概况**：Rank、词、频次、标准频次、Range（句/文件）、对应 NormRange；基数可选 100 / 1K / 10K / 100K / 1M。整体输出 Tokens、Types、TTR、STTR，可分别导出词表和概况。
- **检索**：KWIC 三词位排序、KPF、抽样、保留/剔除/恢复；Plot 条码/直方图/统计表、叠加与 SVG 导出；全文检索、全部命中字符着色及导航。
- **统计**：四种关键词来源、正/负/双向、5 种统计量、8 种效应、p 和 Bonferroni；搭配左右频次；NGram 开放槽、变体、TTR/Entropy；Cluster 节点位置。
- **表格**：排序、筛选、分页、拖动列宽、表头换序、布局保存、复制、CSV / XLSX 导出。表头右键也可调整列序和列宽。
- **停用词**：设置中逐行编辑或导入 TXT；分析页可开关。
- **语料后端**：参照词频表独立导入；元数据批量编辑/CSV 导入导出；动态子语料；持久词位索引和重建/取消/清理。
- **规则与查询**：Headword 映射、已有 POS 标注聚合和成员词形；多停用/允许词表；查询列表、上下文组合、元数据条件；Token 正则和中文自定义词典。

句子和文件 Range 分别统计出现该词的句/文件数，对应 NormRange 各用非空句子/文本总数作分母；标准频次用全部 Tokens 作分母。整体指标保留停用词。STTR 为每篇文本中完整 N 词分段的 TTR 均值，不足一段显示“—”。详细公式见 `docs/ANALYSIS.md`、`docs/RESEARCH-STATISTICS.md`。

## 语料与 Windows

0.6.1 移除侧栏的四个分组标题。设置新增“隐私与诊断”：自动错误上报默认开启，使用数据遥测默认关闭，可独立切换并立即生效；两类数据均通过专用 Sentry 项目发送，不上传语料、查询词、文件名、完整路径或原始错误消息。设置的“数据与更新”中新增 Microsoft Store 原生评分入口。当前便携版会禁用该入口并显示说明。接入范围和验证记录见 `docs/DIAGNOSTICS-AND-STORE.md`。

文件夹、语料集、回收站、正文去重、数据库检查与优化；监控文件夹可在应用打开时同步新增与修改的文件。

设置支持跟随 Windows / 浅色 / 深色 / 高对比度主题、阅读字号与密度、动画、无障碍模式、后台完成通知和低电量负载调节。任务进度显示在任务栏。Store 更新接口已接入；当前便携版无商店身份，商店版的更新下载和安装需在关联的商店包中验收。

## 开发与验证

开发使用 `global.json` 所指定的 .NET 11 正式版 SDK（`11.0.100` 或同一功能带的更新补丁）和 C# 15。可全局安装 SDK，也可将 Windows x64 SDK 解压到 `work/dotnet-sdk-11.0.100/`。

应用采用蓝色折叠带 W Logo；母版和资源生成说明见 [Logo 维护说明](branding/README.md)，运行 `./eng/GenerateAssets.ps1` 可重新生成透明 PNG、高分屏资源和多尺寸 ICO。

项目分为 `WordZ.App`（WinUI 与桌面集成）、`WordZ.Application`（命名空间 `WordZ.Workflows`，分析请求/任务协调、结果投影与导入编排）和 `WordZ.Core`（分析、统计、存储及文件读写）。实现边界与后续维护入口见 [架构说明](docs/ARCHITECTURE.md)。

目录按用途维护：

| 目录 | 内容 |
| --- | --- |
| `src/`、`tests/`、`tools/` | 产品源码、自动测试与性能基准工具 |
| `eng/`、`packaging/` | 构建、验证、资源生成脚本与商店包配置 |
| `branding/`、`store/`、`docs/` | Logo 母版、商店资料与维护文档 |
| `dist/`、`artifacts/store/` | 可运行程序与商店候选包 |
| `verification/`、`work/` | 验证证据、历史源码快照与临时工作文件 |

确认没有构建、测试或打包任务运行后，可以清理 `bin/`、`obj/` 及已完成打包的临时载荷副本。已有历史快照、验证报告和商店候选包保存在本地。清理前先确认这些文件有备份。清理 `bin/` 或 `obj/` 后，下次使用正常构建或还原流程，不传 `-SkipRestore`，以重新生成依赖清单与编译缓存。

```powershell
./eng/Verify.ps1
./eng/Build.ps1 -Test
./eng/Run.ps1
```

`Verify.ps1` 先运行 Core、Diagnostics、Application 三套测试，再隔离发布并运行完整 UI 回归，保留独立报告；`Build.ps1 -Test` 在同一验证通过后生成新的可运行目录。既有交付和报告保留，`eng/Run.ps1` 自动选择完整发布目录并兼容旧版程序。参数、证据摘要与环境验收边界见 [验证入口说明](docs/ARCHITECTURE-VALIDATION.md)。

此前原生能力与加速验证见 `docs/NATIVE-ACCELERATION-2026-11-02.md`，隐私验证见 `docs/DIAGNOSTICS-AND-STORE.md`，语言切换见 `docs/LOCALIZATION.md`，此前功能验证见 `docs/RESEARCH-16-22.md`。本轮架构整理的运行结果以新验证摘要为准。
