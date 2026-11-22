# 研究统计口径

实现：`Statistics/ResearchComparison.cs`、`Statistics/ResearchPlot.cs`。本文件说明数值含义和可复核边界；界面展示与视图切换由 App 层处理。

## 比较来源与分母

`KeywordComparison.Compare(ResearchFrequencyList target, ResearchFrequencyList reference, KeywordComparisonOptions? options, CancellationToken)` 同时支持四种来源。两侧须使用一致的分词、词形、停用词、窗口长度、开放词位及节点规则。

| 来源 | Frequency | Population |
| --- | --- | --- |
| Word | 词的出现次数 | 全部分析 token 数 |
| NGram | 固定长度及固定开放词位 mask 的窗口次数 | 满足连续性、句界规则的全部有效起点数 |
| Cluster | 含检索节点、符合节点位置规则的窗口次数 | 满足相同节点和位置规则的全部有效窗口数 |
| Collocate | 各节点上下文窗口内的出现次数；重叠窗口可重复计数 | 各窗口的 token 曝光次数之和，采用同样的重复计数规则 |

停用词筛除结果行，不缩小上述分母。开放词位的每个有效窗口只归入一个 pattern。各来源均要求 `sum(Frequency) <= Population`。

`DocumentRange` 是出现该条目的文件数；`SentenceRange` 保留为独立字段。比较页的 `MinimumRange` 和 TextDispersion 使用文件 Range。

- `NormalizedFrequency = Frequency / Population × NormalizationBase`，默认每 10K，可指定其他正有限基数。
- `NormalizedRange = DocumentRange / DocumentCount`，是 0–1 的文件覆盖比例。界面若显示百分比，应乘 100；它不采用词频的 10K 基数。
- 句 Range 不等于文件 Range，也不等于文件覆盖比例。

计数必须非负，条目身份须唯一。非零 Frequency 必须有文件覆盖；频次、文件范围、句范围及左右频次不能超出其对应上限。非法分布会抛出参数异常。空语料合法；分母为零时对应标准频次/覆盖比例为 `null`。

## 似然与方向

词频表为 `[[a,b],[c,d]]`：`a=目标频次`，`b=目标 Population−a`，`c=参照频次`，`d=参照 Population−c`。行和为 `R1,R2`，列和为 `C1,C2`，总和为 `N`；每个期望值 `Eij=Ri×Cj/N`。

| 选项 | 计算 |
| --- | --- |
| `LogLikelihood4` | `2 × Σ全部四格 Oij ln(Oij/Eij)` |
| `LogLikelihood2` | `2 × [a ln(a/E11) + c ln(c/E21)]`，省略补集列 |
| `PearsonChiSquare` | `Σ全部四格 (Oij−Eij)²/Eij`，不加 Yates 校正 |
| `TextDispersion4` | 将频次换成文件 Range，行和换成文件总数，使用四项 LL |
| `TextDispersion2` | 同一文件 presence/absence 表，使用两项 LL |

零观测的 `O ln(O/E)` 按极限取 0。实现用等价的 deviance 形式减少接近零差异时的数值抵消。p 值使用一自由度卡方分布的上尾，直接计算上尾以减少极小 p 值的相消误差；这是渐近推断。`HasSmallExpectedCounts` 表示任一期望格小于 5。

零行和或零列和没有可检验的独立性变化，返回 `IsDegenerate=true`，`Likelihood/RawPValue/AdjustedPValue=null`。有定义的描述性效应仍可保留，例如两侧词频均占 100% 时 LogRatio 为 0。

`Direction` 依据两侧频次/Population：Target 为正关键词，Reference 为负关键词，相等为 Equal。方向比较使用整数交叉乘积，避免大计数的浮点舍入错误；任一 Population 为零时为 `null`。`RangeDirection` 独立比较文件覆盖率。选择 TextDispersion 仅更换似然表，效应和关键词正负方向仍基于频次表，因此频次方向和覆盖方向可以不同。

## 效应及零值

所有效应基于上述频次表；`E=E11`。

| 选项 | 公式 |
| --- | --- |
| `LogRatio` | `log2((a/R1)/(c/R2))` |
| `MI` | `log2(a/E)` |
| `MI2` | `log2(a²/E)` |
| `MI3` | `log2(a³/E)` |
| `Dice` | `2a/(R1+C1)` |
| `LogDice` | `14+log2(Dice)` |
| `TScore` | `(a−E)/sqrt(a)` |
| `ZScore` | `(a−E)/sqrt(E)` |

LogRatio 仅把零观测的 `a` 或 `c` 替换为 0.5，原 Population 不变，并设置 `EffectUsesZeroCorrection`。在正期望下，`a=0` 时 MI/MI2/MI3/LogDice 的数学极限为负无穷，Dice 为 0，TScore 为 `null`。零样本或零期望的无定义效应返回 `null`。

TScore 延续本项目既有的常规 `sqrt(O11)` 分母；AntConc 4.4.2 手册与作者 2023 资料均印为 `sqrt(O12)`。此处明确保留差异，不将纸面公式或本地测试称为 AntConc 可执行程序的数值一致性验证。

`MinimumEffect` 对原始效应值设置下限。`MinimumAbsoluteEffect` 只接受以 0 为中性值的 LogRatio、MI、TScore、ZScore；对 MI2/MI3/Dice/LogDice 使用绝对值门槛会抛出参数异常。例如很负的 LogDice 代表稀弱关联，绝对值不能解释为强效应。

`ResearchAssociation.Analyze(joint, uniqueExposureTokens, corpusFrequency, corpusPopulation, likelihood, effect)` 用于搭配关联。其表为 `[[joint, uniqueExposure−joint], [corpusFrequency−joint, corpusPopulation−uniqueExposure−corpusFrequency+joint]]`，要求每格非负。这里使用窗口并集的独特 source token 曝光，不能传入重复窗口频次。该 API 没有文件 presence 数据，因此拒绝 TextDispersion；两语料 Collocate 关键词比较仍使用前述 raw-window Population。

## 筛选和 Bonferroni 比较族

1. 合并两侧全部条目，去掉两侧频次均为 0 的条目。
2. 应用预先设置的数字门槛：`max(目标频次,参照频次) >= MinimumFrequency`、`max(目标文件Range,参照文件Range) >= MinimumRange`。这样默认门槛仍保留目标频次为 0 的负关键词。
3. 对此候选族计算所选似然。`CandidateItemCount` 包括不可检验行；`TestedItemCount=m` 只计具有有效原始 p 值的行。
4. 未启用校正时 `AdjustedPValue=RawPValue`；启用时 `AdjustedPValue=min(1,m×RawPValue)`。两列始终分开保留，不可检验行均为 `null`。
5. 再应用方向、`MaximumPValue`（比较校正后的 p，采用 `<=`）、原始/绝对效应门槛、`EffectTopCount`、`TopCount`。这些展示选择不缩小比较族 m。

`EffectTopCount` 按原始效应由大到小选 N 项，随后仍按似然降序展示；`TopCount` 限制最终似然排序的行数。二者用途不同。未定义的效应不会通过效应筛选；未定义的 p 不会通过 p 筛选。相同分数用条目字典序稳定排序。

## Plot 分箱

`ResearchPlot.Analyze(document, tokens, matches, binCount=10, normalizationBase=10000, cancellationToken)` 返回每份文档的统计。它对一个检索集合计算；多检索叠加由界面分别调用，再绘制多组位置。

界面复用首次分词的紧凑坐标缓存：`AnalyzeTokenStarts(document, tokenStarts, matches, binCount, normalizationBase, cancellationToken, tokenEnds)`。最后的 `tokenEnds` 可用具名参数传入，保留词内部分命中与词后空白的准确区分；若不传，按相邻起点形成连续区间，空白命中归前一 token。旧 `Analyze` 验证完整 token 后委托相同的坐标算法。

- 有 token 时按 token 序号等分，`bin=floor(tokenIndex×有效bin数/token总数)`；每箱 token 数最多相差 1。箱区间为半开区间，并同时返回原文 UTF-16 起止位置。
- 以命中起点分箱，不依赖可能陈旧的命中 TokenIndex。空白命中归到下一 token，末尾归到最后一个 token。
- 相同 `(Start,Length)` 命中只计一次；相互重叠但跨度不同的命中分别计数。
- 有效 bin 数最多为 token 数；无 token 的文档改用字符位置，并明确标记 `CoordinateBasis=Characters`。空文档保留一个空箱。`RequestedBinCount` 保留用户输入，`BinCount` 返回实际数量。
- `Frequency` 为去重后的命中数；`NormalizedFrequency=命中数/token数×NormalizationBase`。每箱标准频次使用该箱 token 数；无 token 时均为 `null`。

设实际箱数为 `n`、箱频次为 `xi`、`μ=Σxi/n`：

| 字段 | 定义 |
| --- | --- |
| `OccupiedBins` | 频次大于 0 的箱数 |
| `Range` | `OccupiedBins/n`，0–1 比例 |
| `StandardDeviation` | 总体标准差 `sqrt(Σ(xi−μ)²/n)`，不是样本标准差 |
| `NormalizedStandardDeviation` | `σ/μ`，即 CV |
| `JuillandsD` | `1−CV/sqrt(n−1)`；浮点尾差限制在 0–1 |

没有命中时 Frequency/Range/SD 为 0，CV/D 为 `null`；仅一箱时 D 为 `null`。均匀频次的 D 为 1，全部命中聚在一个箱时 D 为 0。计算使用箱的原始频次；极短文档的箱 token 数差异会影响这些值。

AntConc 手册列出了这些 Plot 指标和分箱设置，没有完整规定箱边界、短文档与零命中的数值约定。本实现将这些约定显式固定，并用独立手算例测试。图条按文档等宽或实际相对长度显示、图形/表格模式、叠加与导出由 App 层负责，不改变以上统计口径。

## 依据和验证范围

- [AntConc 4.4.2 官方手册](https://www.laurenceanthony.net/software/antconc/releases/AntConc442/docs/help.pdf)，2026-07-20：Plot、Collocate、Keyword 与 Statistics。
- [Laurence Anthony：Common statistics used in corpus linguistics](https://www.laurenceanthony.net/resources/statistics/common_statistics_used_in_corpus_linguistics.pdf)，2023-09-27：2×2 表、效应、LL2/4 与以 Range 替换频次的 TextDispersion。
- 独立数值例与边界测试见 `ResearchStatisticsTests.cs`、`ResearchPlotTests.cs`。例如 `[[10,20],[30,40]]` 的期望表为 `[[12,18],[28,42]]`，LL4≈0.8043486461，LL2≈0.4931411533，Pearson≈0.7936507937。

目前验证范围为官方资料核对、本地公式和边界测试；没有运行 AntConc 二进制逐项对数。原有 Statistics API 保留。
