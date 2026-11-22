# WordZ 0.4.0 · AntConc 对比项 1–15

本次范围以审阅后的 1–15 项为准。参照 [AntConc 4.4.2 官方手册](https://www.laurenceanthony.net/software/antconc/releases/AntConc442/docs/help.pdf)，实现为 Windows 原生工作流。根据随后反馈，所有页面移除重复分类眉题、大标题和宣传说明；空态改为紧凑文本，工作区直接显示参数和结果。

| 项 | 已实现的行为 | 验证入口 |
|---|---|---|
| 1 | 词表、关键词、NGram、Cluster、搭配词双击进入全部 KWIC；KWIC 双击进入选中命中原文。搭配联动保留原节点、候选词、左右窗口和来源语料。 | `workflow_all_kwic_and_context`、`workflow_collocate_linkage` |
| 2 | KWIC 按三个词位依次排序；L1/R1 为离命中最近的词，支持 L1–L8/R1–R8、命中词及正反序。 | `workflow_sort_kpf_sample_row_session` |
| 3 | 分别设置每侧语境长度，单位为字符或词；调整语境后重检保留联动条件和来源。 | `workflow_all_kwic_and_context` |
| 4 | KPF 模式频次、模式筛选、固定种子抽样、保留所选、剔除所选、恢复全部；会话保留这些视图状态。 | `workflow_sort_kpf_sample_row_session` |
| 5 | 原文支持全文检索、所有命中字符着色、命中总数/序号、上一/下一命中、长文片段翻页，以及进入全部语料检索。UTF-16 边界保留完整字符。 | `workflow_full_reader_unicode_navigation`、`workflow_reader_corpus_search` |
| 6 | Plot 主查询加最多四个叠加查询；条码图、直方图、统计表；分箱数、排序、等宽/相对长度；Juilland D、Range、SD、标准 SD；SVG、CSV、Excel 导出。 | `research_6_plot_overlays_dispersion_styles_export` |
| 7 | 词频同时显示 Range（句）与 Range（文件），各有明确分母的 NormRange；保留 Rank、词、频次和可选基数标准频次。 | `research_7_8_file_sentence_range_numeric_filters` |
| 8 | Min Freq、Min Range 为计算参数；词频、词串、搭配可选择文件/句子单位，关键词比较的 Min Range 按文件计算。 | 同上、Core 数值测试 |
| 9 | Keyword Source：Word、Cluster、NGram、Collocate，各使用相同计数对象的目标/参照分母；显示分母及其说明。 | `research_9_12_sources_directions_methods_effects_thresholds` |
| 10 | Positive、Negative、Both；参照独有词可作为负关键词，联动进入参照来源语料。 | 同上 |
| 11 | Pearson χ²、LL4、LL2、Text Dispersion 4/2；最大 p、Bonferroni；同时输出原始和筛选所用 p，显示检验族 m。搭配关联也可选前三种统计量。 | 同上、独立四格手算与校正族测试 |
| 12 | LogRatio、MI、MI2、MI3、Dice、LogDice、TScore、ZScore；效应门槛。LogRatio 按绝对值，其余按原值；0 表示不设门槛。 | 同上、效应公式测试 |
| 13 | 搭配词输出 Freq L、Freq R、Freq LR，且 LR=L+R；另外保留窗口数、共现率和统计共现数。 | `research_13_directional_collocation` |
| 14 | NGram 可指定最多两个开放词位，至少保留一个固定词；显示联合变体、各槽 Types/TTR/Entropy，变体表可复制、导出、进入 KWIC。 | `research_14_slots_variants_ttr_entropy` |
| 15 | Cluster 节点位置可选左、右、任一边缘、任意位置；生成与联动检索使用相同条件。 | `research_15_cluster_node_positions` |

## 计数与边界

- KWIC、原文和表格联动保留原文 UTF-16 位置，原文正文不被改写。全文阅读每次呈现约五万字符，检索及命中导航覆盖整篇正文。
- 词频 NormRange 以选定标准基数缩放；关键词表的 NormRange 明确显示为文件覆盖比例。Plot 的 Range 为有效分箱覆盖比例，另有 SD 和 CV，不与句/文件 Range 混用。
- 搭配 Freq L/R/LR 逐命中窗口累计，可重复曝光；关联统计使用窗口词位并集。Collocate 作为关键词比较对象时使用逐窗口词位次数作为分母。
- Bonferroni 的 m 在预设频次/覆盖条件后确定，方向、显著性、效应和展示筛选不会缩小比较族。
- 不足完整 STTR 分段、空比较分母及无定义离散度显示“—”；有定义的无限效应界面显示 ±∞，导出保留文本值。

完整公式和计数约定见 [RESEARCH-STATISTICS.md](RESEARCH-STATISTICS.md)。本次进行了官方文档核对、独立公式及应用验证，未执行 AntConc 可执行程序的逐值比对。TScore 延续 `(O−E)/sqrt(O)`；与两份官方纸面分母写法的差异已在公式文档列明。

## 验证记录

- Release 编译成功。
- 核心回归：170 项通过，0 失败，`verification/research-core.trx`。
- 隔离语料桌面集成：第二轮 34 个检查点通过，`verification/research-ui-02/ui-smoke.json`；包括新增的零命中查询保留、Reader 全库检索后组合条件保留。Plot SVG/CSV 均已实际生成。
- 首轮桌面鼠标检查发现较矮窗口的 KWIC 工具栏挤占结果表，已将行管理、抽样和 KPF 收入弹出面板。随后按用户要求删除共享页眉及装饰性文案，实际窗口确认共享页眉已消失。
- 最后的统计概况压缩、参数区密度调整已成功编译；随后用户以 Esc 停止桌面控制，未对这两处密度调整做最终视觉复查。核心 DLL 与已通过测试的版本 SHA-256 相同。
- 便携版：`dist/WordZ-0.4.0-workbench/WordZ.exe`，与目录内 DLL、资源及许可证共同使用。
