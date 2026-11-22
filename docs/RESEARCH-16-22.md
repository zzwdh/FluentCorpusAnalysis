# WordZ 0.5.0 · 第 16–22 项

范围来自此前审阅的 AntConc 差异清单。实现保持 Windows 原生 .NET/SQLite 架构。工作区继续直接呈现参数和结果。

| 编号 | 已实现内容 | 使用入口 | 验证 |
|---|---|---|---|
| 16 | CSV/TSV/TXT 参照词频表独立导入、保存、移除；填写完整语料总词数；可选文件 Range；进入 Word 对比和关键词分析 | 设置 → 语料与索引 → 参照词频表；分析页的参照语料 B | `foundation_16_reference_list_without_body_or_invented_ranges`；导入及未知覆盖数单测 |
| 17 | 作者、年份、体裁及自定义元数据；选中文本批量编辑；CSV 导入/导出；AND/OR 条件及动态子语料；语料库和分析页共享范围 | 语料库选中项 → 更多 → 编辑元数据；设置 → 语料与索引；分析设置 → 元数据条件 | `foundation_17_metadata_scope_analysis_and_library`；事务、重启、备份恢复及旧库迁移测试 |
| 18 | 持久 token/词位索引；正文哈希和完整规则指纹验证；重复分析复用；普通单词查询走词位索引；状态、重建、取消、清理；损坏的派生索引保留后重建 | 分析时自动使用；设置 → 语料与索引 → 持久检索索引 | `foundation_18_persistent_positions_rebuild_and_warm_reuse`；源文/规则失效、索引重启、取消回滚和损坏恢复测试 |
| 19 | 可编辑词形→Headword 映射、导入/导出、成员词形表；读取已有 `word/POS` 标注；Surface/Headword/Pos/HeadwordPos 聚合；成员词形回到原文 | 设置 → 分析 → 词形与标注；词频结果右键 → 查看变体/成员词形 | `foundation_19_headword_members_pos_and_source_positions`；UTF-16 和标注层缓存测试 |
| 20 | 命名停用词表和允许词表；多表启用、并集/交集；标点候选开关；TXT 导入/导出；配置保存 | 设置 → 分析 → 多词表过滤 | `foundation_20_combined_word_lists_and_denominator`；不拼接词序和原始分母测试 |
| 21 | 查询列表 OR、上下文 AND/OR/排除、定向左右词窗、独立匹配方式/大小写、元数据条件；会话和 KWIC/原文联动保留条件；查询列表 TXT 导入/拖入/导出 | KWIC、Plot、Cluster、Collocate 的分析设置；比较页的 Cluster/Collocate 对象 | `advanced_query_list_context_metadata_session`、`advanced_query_linked_reader_constraints`；查询去重、句界、正则、上限测试 |
| 22 | 自定义 Unicode Token 正则、超时和非法匹配检查；中文自定义词条、导入/导出；配置持久化及索引失效 | 设置 → 分析 → 分词规则；应用分词与词表 | `foundation_22_saved_token_and_chinese_rules`；规则隔离、词典隔离、Unicode 边界测试 |

## 计数约定

- 参照词频表的分母使用输入的完整语料总词数，不能用筛选后展示行的频次和代替。未提供文件覆盖数时，文件 Range/NormRange 显示“—”，不能使用文件离散度或大于 0 的 Min Range。
- 多个表面词归并为同一个词头时，仅有汇总覆盖数无法恢复文件并集；这类参照表的文件 Range 也会标为未知。参照独有词没有原文时，不提供虚构的 KWIC 链接；目标侧有正文命中时仍可查看目标语境。
- POS 使用已有标注，缺少标注的聚合项为 `∅`。未标注原文不会自动生成 POS。源文、词形、标注位置保持 UTF-16 映射。
- 词头映射按 Unicode NFC 统一字符表示；不区分大小写时，同一折叠词形不能映射到不同词头。映射表顺序不会改变分析或索引结果。
- 停用表取并集；允许表可选 Any（并集）或 All（交集）。词表过滤作用于候选，不连接被过滤词两边的词，也不改变既定 token 总数。Token 正则或标点纳入规则会改变 token 定义和对应总数。
- 查询列表与主查询取 OR，并对同一源文位置去重。上下文条件按一个词位检查，遵循句界；多词条件应分行组合。词频和普通 NGram 页只提供元数据范围过滤，不把不适用的节点条件伪装为词频过滤。
- 元数据数字比较使用数字值，非数字值不参与大小比较。`NotEquals` 使用“没有该匹配值”的语义，包含缺字段；如需只比较已有字段，可再加 `Exists`。

## 索引与配置

正文仍保存在 `library.db`。元数据、动态子语料和参照词表随该库备份/恢复；v1 库可升级到 v2。分词、映射和组合词表保存在 `lexical-profile.json`。

派生索引位于 `token-index.db`。每篇文本保存当前规则对应的词位；源文或规则指纹变化后重建。默认分词下，ASCII 单词的普通整词查询可直接读取 SQLite 词位；Unicode、自定义 Token 正则、复杂词形视图使用同一套检索语义并复用已保存的 tokens。索引不等于所有正则都有倒排查询路径。

中文自定义词典对连续汉字片段应用最长词条匹配；混合文字的 token 划分可通过自定义正则定义。正则不能产生零长度 token 或切断 UTF-16 代理对。

## 验证记录

- Release 构建成功；核心测试 223 项通过，0 失败：`verification/foundation-core.trx`。
- 最终交付目录实际启动验证，完成 43 个检查点：42 项工作流断言通过，另 1 项记录当前环境通知注册不可用并使用回退；第 16–22 项均通过。记录见 `verification/foundation-ui-04/ui-smoke.json`。
- 桌面验证包含原有分析工作流及结束时恢复全部语料工作区。筛选状态检查等待 WinUI 实际更新后再记录，避免固定等待时间造成误判。
- 界面人工检查状态及文件哈希见 `verification/foundation-delivery.json`。
- 程序：`dist/WordZ-0.5.0-final/WordZ.exe`，需与同目录 DLL、PRI 和许可证一起使用。

官方功能参考：[AntConc 4.4.2 手册，查询、Global Settings 和 Corpus Manager](https://www.laurenceanthony.net/software/antconc/releases/AntConc442/docs/help.pdf)。此记录说明 WordZ 的实现和测试，不表示与 AntConc 可执行程序逐值相同。
