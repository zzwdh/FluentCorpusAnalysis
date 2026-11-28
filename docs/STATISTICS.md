# WordZ 统计口径与核对样本

统计入口位于 `WordZ.Core.Statistics`。Windows x64 默认使用 Rust 实现列联表、研究指标批处理和分布计算，托管实现可用于对照。本文记录当前实现选择，公式资料核对于 2026-10-29。公式参考 AntConc，尚未使用 AntConc 可执行程序做逐值对照验收。

## 1. 固定资料来源

- [AntConc 4.4.2 官方手册，2026-07-20](https://www.laurenceanthony.net/software/antconc/releases/AntConc442/docs/help.pdf)，统计部分印刷页 40–42：MI、LogDice、LogRatio、卡方及四项/两项 Log Likelihood；搭配设置见页 17。
- [Laurence Anthony，Common statistics used in corpus linguistics，2023-09-27](https://www.laurenceanthony.net/resources/statistics/common_statistics_used_in_corpus_linguistics.pdf)，页 1–2 定义列联表及搭配上下文模型，页 3 说明零词频的 0.5 修正，页 4–5 列统计公式。
- [Stefan Evert，Unit #4: Collocation analysis in R，2016-06-23](https://sigil.r-forge.r-project.org/materials/04_collocation_analysis.pdf)，页 4 明确给出常用 t-score 的分母为观测共现次数的平方根。
- [NIST，Chi-Square Distribution](https://www.itl.nist.gov/div898/handbook/eda/section3/eda3666.htm) 与 [DLMF §8.2](https://dlmf.nist.gov/8.2)：卡方概率分布及不完全伽马函数。
- [SciPy `chi2_contingency` 官方说明](https://docs.scipy.org/doc/scipy/reference/generated/scipy.stats.contingency.chi2_contingency.html)及其[实现](https://github.com/scipy/scipy/blob/main/scipy/stats/contingency.py)：Yates 修正向期望值移动，修正量不超过实际偏差。

## 2. 共同列联表与概率

`ContingencyTable.Analyze(a,b,c,d,yates)` 使用行优先的 `[[a,b],[c,d]]`。每格期望值为该格行总数乘列总数，再除以总数。

- Pearson χ²：四格的 `(观测−期望)²/期望` 之和。
- Yates：先把每格绝对偏差缩小 0.5，最低缩到零，再计算 χ²。不会跨过期望值。仅影响 Pearson，不改变 LL。
- LL：**四项** G²，即 `2 Σ O ln(O/E)`；观测为零的项按极限取零。
- 两种 p 值均使用自由度 1 的渐近上尾概率 `Q(1/2, statistic/2)`。实现按自变量区间使用级数/连分式，上尾不通过 `1−CDF` 相减取得。

出现空表或零行/列边际时，返回 `IsDegenerate=true`、统计量 0、p 值 1。这是无可检验分布时的程序约定，界面应标明退化情况，不能解读为证明两个分布相同。负数、NaN、无穷、总数溢出被拒绝。任何期望格小于 5 时置 `HasSmallExpectedCounts`；小频数仍返回渐近值，未实现 Fisher 精确检验。逐词 p 值没有多重比较修正，不能显示成“已校正”。

## 3. 普通对比与关键词

两者复用 `FrequencyComparison.Compare`。对每个词建立：

| | 该词 | 其他词 |
| --- | ---: | ---: |
| 目标 | 目标词频 | 目标总词数−目标词频 |
| 参照 | 参照词频 | 参照总词数−参照词频 |

结果包含双方原始词频、每百万词频、四项 LL、LL 的 p 值、带正负号的 LogRatio，以及方向。

`LogRatio = log₂((目标词频/目标总词数)/(参照词频/参照总词数))`。仅为计算这个效应指标，把为零的一侧词频替换成 0.5；总词数保持不变，LL、原始词频与每百万词频都不修正。双方交换后 LogRatio 反号、LL 保持。`DominantCorpus` 按未修正的相对词频决定，通过整数交叉乘积精确比较，避免大整数转浮点后丢失方向。

两边总词数必须大于零；空库抛出明确参数异常。允许传入筛选后的部分词表，但其频次总和不能超过各自总词数。词表取 ordinal 并集，双侧均为零的条目不返回；词形归一化和分词由分析层负责。默认按 LL 降序、相同 LL 按词的 ordinal 顺序返回。正向关键词筛选属于上层呈现。

## 4. 搭配窗口、原始频次与统计样本

每个命中分别产生左右窗口；一个窗口中同一词重复出现时，原始 `Frequency` 每次都计数。`HitWindowCount` 按“该命中窗口是否包含此词”计一次；`CoOccurrenceRate = HitWindowCount/HitCount`。因此窗口率与原始频次数的分母不同。

统计量采用**窗口 token 位置并集**，确保同一位置被多个命中窗口覆盖时只进入统计样本一次。当前抽取策略：每个窗口只排除其自身节点；另一节点位于该窗口中时允许作为搭配候选，以保留 self-collocation。

- `UniqueExposureTokens`：窗口位置并集大小。
- `UniqueWindowFrequency`：候选词在该并集中的唯一位置数。
- `CorpusFrequency`：候选词在整个选择语料中的词频。
- `TotalTokens`：整个选择语料的 token 总数。

传入 `CollocationMeasures.Calculate(UniqueWindowFrequency, UniqueExposureTokens, CorpusFrequency, TotalTokens)`，构造：

| | 候选词 | 其他词 |
| --- | ---: | ---: |
| 并集窗口内 | joint | exposure−joint |
| 并集窗口外 | candidate−joint | N−exposure−candidate+joint |

四格必须非负。该模型允许重复命中窗口产生大于节点次数的原始共现频次，同时保持统计边际有效；不能把原始 `Frequency` 或节点命中次数代替这两个并集计数。例如 `cat cat cat` 检索 `cat`、左右各 1 词，原始共现次数为 4，但唯一窗口位置数和唯一候选位置数均为 3。保留候选行，统计表标为退化，不因密集重叠而丢行。

令 `O=joint`、`R=exposure`、`C=candidate`、`E=R×C/N`：

- MI：`log₂(O/E)`。
- TScore：`(O−E)/sqrt(O)`。
- LogDice：`14+log₂(2O/(R+C))`。
- LogLikelihood：上述有效表的四项 G²。

**TScore 资料差异**：AntConc 4.4.2 手册印刷页 41 的分母写作 `sqrt(O12)`；Evert 2016 页 4 明示 `sqrt(O11)`。WordZ 采用后者这一常用定义；没有据此断言 AntConc 程序本身存在同样差异。重叠窗口的去重方式及实际计数实现也没有通过官方二进制验证，当前承诺是上述模型内部一致且可检验。

零 joint、正边际时 MI/LogDice 为负无穷，TScore 未定义（NaN）；零分母也会产生明确的未定义值。调用端应显示“—”等缺失标识，避免当成普通 JSON 数字写出。实际候选抽取仅产生 joint 大于零的行；边际为零或覆盖全库时仍保留退化标志。

## 5. 固定数值与测试

以下数值独立用直接公式与 Python 标准库 `math.erfc(sqrt(statistic/2))` 核对，正式测试位于 `tests/WordZ.Core.Tests/StatisticsTests.cs`。它们是公式样本，不是 AntConc 运行记录。

| 样本 | 指标 | 期望值 |
| --- | --- | ---: |
| `[[10,20],[30,40]]` | Pearson χ² | 0.7936507936507936 |
| 同上 | Pearson p | 0.37299848361348714 |
| 同上，Yates | χ² | 0.44642857142857145 |
| 同上，Yates | p | 0.5040358664525048 |
| 同上 | 四项 G² | 0.8043486460964835 |
| 目标 30/1000、参照 10/2000 | G² | 29.46272930097768 |
| 同上 | p | 5.700241182520336e-8 |
| 同上 | LogRatio | 2.584962500721156 |
| 目标 5/1000、参照 0/2000 | G² | 11.002826691003126 |
| 同上 | 修正后 LogRatio | 4.321928094887363 |
| joint=20、exposure=100、candidate=200、N=10000 | E | 2 |
| 同上 | MI | 3.321928094887362 |
| 同上 | TScore | 4.024922359499621 |
| 同上 | LogDice | 11.09310940439148 |
| 同上 | G² | 61.354578493570344 |
| 同上 | p | 4.766814897231113e-15 |

测试还覆盖大整数方向、零词频修正对称性、词表并集、空库拒绝、退化表、小期望频数提示、极小上尾概率、转置/交换不变性、密集窗口计数与非法边际拒绝。上尾概率样本最低约 `1.80e-219`；机器表示范围以下的概率会下溢为 0，显示时应避免写成数学上的严格零概率。
