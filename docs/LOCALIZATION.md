# CorpusAnalysis WinUI 0.6.0

日期：2026-11-02。

## 已确认的功能

- 软件显示名称为 CorpusAnalysis WinUI；程序为 `dist/CorpusAnalysis-WinUI/CorpusAnalysis.WinUI.exe`。保留旧目录和旧版交付文件；继续使用现有数据目录以承接语料与设置。
- 功能名称、分析参数和统计表头中的专业术语保持英文，例如 KWIC、Clusters、Collocates、Keywords、Chi-square、Lemmatization、Stopwords、Frequency、Range 和 LogDice。
- 普通操作、说明、校验消息、设置和辅助功能名称支持简体中文与 English。首次启动跟随系统，设置中可选“跟随系统 / 简体中文 / English”，保存后立即生效。
- 设置及术语词典在辅助页面中显示。主工作区保留原控件和结果，不经由分析会话缓存重建；打开设置和切换语言不取消分析、不改变分析 generation，也不触发重新计算。
- 切换保留当前输入、语料选择、结果、筛选、排序、分页、选中行、列宽与列序；Plot、原文阅读及 Chi-square 的原控件也保留。一般工具间切换仍沿用既有会话策略。
- 仅解释软件专业术语，不提供语料单词的释义查询。离线词典包含 61 个双语词条；可按术语、中文、别名和解释搜索。参数和表头旁提供 `?`，说明可复制。
- 研究说明包含定义、例子、结果解释、误区、适用条件，以及适用指标的 27 组公式、符号与数值演算。解释正文随界面语言切换，术语不翻译。
- CSV、Excel 和 Plot 导出的应用说明随当前界面语言；专业表头、数值与原始语料不改写。

## 资料与实现口径

词条结合本软件实现编写，资料外链以官方或作者资料为主：

- [AntConc 4.4.2 manual](https://www.laurenceanthony.net/software/antconc/releases/AntConc442/docs/help.pdf)
- [Anthony: Common Statistics Used in Corpus Linguistics](https://www.laurenceanthony.net/resources/statistics/common_statistics_used_in_corpus_linguistics.pdf)
- [Evert: Collocation Analysis](https://sigil.r-forge.r-project.org/materials/04_collocation_analysis.pdf)
- [WordSmith: TTR / STTR](https://lexically.net/downloads/version6/HTML/type_token_ratio_proc.htm)
- [Princeton WordNet: Morphy](https://wordnet.princeton.edu/documentation/morphy7wn)

词条写明本应用对完整 STTR 分段、stopwords 分母、共现窗口并集、TScore 分母、退化列联表等规则；外链不代表与其他程序逐值相同。统计实现未因本次界面本地化而更改。

## 验证

- Release 编译与独立发布成功，应用编译 0 警告、0 错误。
- 核心测试：223 / 223 通过，结果见 `verification/localization/localization-core-tests.trx`。
- 语言集成验证：见 `verification/localization/localization-final/localization-smoke.json`。在独立示例数据库上核对品牌/语言持久化、已完成结果及查看状态保持、用户原文保护、嵌套消息、运行中分析继续、Plot 状态与 SVG 语言、词典覆盖和辅助页面导航。
- 原有桌面回归通过，43 项检查记录见 `verification/localization/regression-final/ui-smoke.json`；涵盖各分析工具、会话、导入恢复、文件监控、原文定位和高级查询。两套最终集成检查均以退出码 0 完成，标准错误为空。
- 实际原生窗口检查了简体中文/English 设置切换、词典布局和研究词条内容。验证使用独立数据目录，未使用日常语料库。

需要重跑语言检查时设置 `CORPUSANALYSIS_LOCALIZATION_SMOKE_DIR` 为报告目录，并将 `WORDZ_DATA_DIR` 指向独立测试目录；检查默认完成后关闭。此入口仅供验证，不改变正常启动行为。
