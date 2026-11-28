# Analysis semantics

## Runtime and source positions

`WordZ.Core.Analysis.TextAnalysisService` runs in the desktop process. On Windows x64, the default backend loads ABI 5 of `fluent_corpus_engine.dll`. Rust implements the default token span scanner, offline Chinese segmentation and English lemmatization, frequency and STTR counters, sequence windows of length 1–100 including open slots and clusters, concordance span projection, collocation aggregation and statistical kernels. The managed host supplies Unicode classification, normalization and .NET regex matching, coordinates the SQLite index, and projects research results for WinUI. `AnalysisExecutionOptions.AnalysisBackend` can force either backend for differential verification. The Rust scanner also scans eligible unindexed ASCII surface-frequency requests directly into per-word counts. Plot overlays share document tokens and source coordinates. The bundled SQLite provider passes up to 128 postings at a time to a writer that reuses one prepared insert in the document transaction, with both native and managed writers. The desktop index schema and text-coordinate format are compatible with existing databases.
`TextDocument.Text` remains immutable. Every `Start` and `Length` is a zero-based UTF-16 offset into that exact source string, suitable for Windows text controls. A word's displayed spelling (`Surface`) and its grouping key (`Normalized`) are separate. KWIC, Plot and Locator use original source positions and text, including when lemmatization changes a word's length.

Documents with the same `Id` are counted once when a selection combines folders or named sets. Different document IDs remain separate even when their text happens to match.

## Large selections and result lifetimes

The desktop opens a consistent SQLite read transaction for selections of at least 8 MiB and copies the selected document versions to a delete-on-close UTF-16 file. Target and reference sets share the same captured versions. Linked KWIC and reader offsets are relative to the captured text. The read transaction ends before analysis starts. An ASCII corpus needs two bytes of snapshot storage per input byte.

Frequency and KWIC accept up to 1 GiB of selected UTF-8 text across documents. The import limit for an individual file is 200 MiB. The other desktop analysis tools accept up to 200 MiB. Frequency counts one document at a time and merges word totals, document and sentence ranges into a temporary SQLite database. Results are ranked on disk using ordinal UTF-16 ordering for tied counts. Sorting and filtering the result retains an array of row numbers. The original file and the largest single document’s analysis data still require disk and memory respectively.

The KWIC result stores source ranges and builds the visible 200-row page on demand. Filtering, exclusions, sorting and CSV/XLSX export use the same snapshot. Eligible groups of whole-word ASCII literals, phrases and context terms share a native query plan. Other query forms retain the established matching and timeout semantics. The token index can reuse term positions for repeated whole-word lookups. Cross-document open-slot sequences and large keyword rankings use batch aggregators.

## Tokenization

- Han runs use accurate-mode Jieba with its HMM enabled. `Faithlife.JiebaNet.Segmenter` 0.1.1 embeds its dictionary and model resources. Rust reads a precompiled index of those dictionary entries and BMES probabilities, while the managed backend reads the original resources. Both support the application's custom Chinese words.
- Other words use Unicode letters/numbers and combining marks. Supplementary-plane letters retain correct UTF-16 spans. Internal straight/curly apostrophes are retained. Whitespace and punctuation are excluded from token counts.
- Grouping keys use NFC normalization and invariant lowercase unless case-sensitive analysis is selected. Source spelling and offsets retain the original normalization.
- Sentence breaks are `. ! ? 。 ！ ？ ; ；` and line breaks. This is a deterministic boundary heuristic, not a language-specific sentence model. In particular, periods in abbreviations and decimal numbers also form boundaries.
- NGram, Cluster and collocation windows respect these sentence boundaries by default. The core option `RespectSentenceBoundaries=false` allows crossing sentence boundaries; documents are never joined.

## English lemmatization

The opt-in English switch uses offline WordNet 3.0 exception tables and lexicon-validated Morphy suffix rules. All four parts of speech are bundled. Missing resources raise a repairable installation error; there is no silent stemming fallback.

The resolver checks exception tables in verb, noun, adjective, adverb order. It then processes those categories in the same order, preserving an existing lemma in the current category before trying its suffix rules. A generated form is accepted only when found in that category's WordNet index. Unknown words remain unchanged. Existing lemmas such as `news`, `gas` and `species` are not blindly shortened. The core is English-only; other languages continue to use their surface forms.

This implementation has **no contextual part-of-speech or sense disambiguation**. An ambiguous form such as `saw` can resolve to `see`, and `leaves` can resolve differently from what a particular sentence intends. Its dictionary and priority order make the result reproducible; it is not a claim of complete linguistic normalization. Specialized vocabulary absent from WordNet may remain inflected.

With lemmatization enabled, search runs on a temporary normalized view whose spans map back to the immutable source. Thus literal `run` finds source `run`, `ran` and `running`; KWIC still displays those original spellings. Literal query words are also lemmatized. Wildcard and regex expressions are applied as written to the normalized view, so their patterns should target the normalized forms. With the switch disabled, search operates directly on the source text.

## Search and KWIC

- Literal mode escapes regex punctuation; whitespace between phrase words accepts one or more whitespace characters. It does not skip punctuation.
- Wildcard `*` matches zero or more word characters, and `?` matches one word character. They do not span whitespace. Other punctuation is literal.
- Regex mode uses .NET regex syntax, invariant culture and a finite per-match timeout (default 2 seconds; accepted range 1–60,000 ms). An invalid expression or timeout is an explicit failure. Cancellation is checked while tokenizing, between matches and during result aggregation; an in-progress regex can take up to its configured timeout before returning control.
- Whole-word search requires both endpoints to coincide with tokenizer boundaries, including Chinese segmentation boundaries. Case sensitivity is independently selectable.
- Empty/whitespace queries are rejected. Zero-length regex matches are ignored. Exceeding the configured match cap raises an error rather than silently truncating the result.
- KWIC contexts use a configurable number of source UTF-16 characters, adjusted at context edges to avoid cutting a surrogate pair. Plot can reuse `TextMatch.Start` with the source length. Locator uses the same source span.

## NGram and Cluster

NGram counts each consecutive N-token span once, grouped by normalized word sequence. N is 1–100 in the core. When stopwords are enabled, spans containing any stopword are omitted; tokens are never skipped to manufacture a sequence. Displayed phrases join token keys with spaces, including Chinese tokens.

Cluster uses the same consecutive spans, but includes only spans containing an entire search match. A span containing multiple search matches is counted once, not once per match. Document counts are the number of distinct documents containing the sequence.

## Frequency list and corpus overview

`AnalyzeCorpus` computes the frequency list and overall metrics in one tokenization pass per document. A selection containing the same document ID more than once is deduplicated. Punctuation-only and empty spans do not add sentences; the sentence denominator counts groups containing at least one token. As elsewhere, sentence boundaries follow the documented punctuation heuristic.

| Field | Definition |
| --- | --- |
| Rank | Sequential rank after frequency descending / normalized word ordinal ascending sorting. Ties have distinct ranks. |
| Word / Frequency | Normalized grouping key and occurrence count. |
| NormalizedFrequency | `Frequency / all Tokens × selected base`, default 10,000. |
| SentenceRange | Number of distinct `(document, sentence)` groups containing the word. Multiple occurrences in a sentence count once. |
| NormRange | `SentenceRange / all nonempty sentences × selected base`. Uses the same base as normalized frequency. |
| DocumentCount | Number of distinct selected documents containing the word. |
| Tokens / Types | All token occurrences / distinct normalized grouping keys. |
| TTR | `Types / Tokens`, returned as a fraction; empty corpus returns 0. |
| STTR | Mean segment TTR over complete consecutive segments of the selected size (default 1,000 tokens). |

STTR segments reset at each document boundary. Each document's incomplete final segment is excluded, and `SttrSegmentCount` records the number of included segments. If no complete segment exists, STTR is `null` and the UI displays “—”. It is never replaced with whole-corpus TTR. TTR and STTR use fractions (0–1), suitable for percentage formatting in the UI/export. They use the selected case and lemmatization settings.

The fixed-segment STTR method follows the [WordSmith official description](https://lexically.net/downloads/version6/HTML/type_token_ratio_proc.htm). WordZ explicitly reports an unavailable value for undersized texts, and keeps the complete corpus population for overview metrics even when its displayed frequency list filters stopwords; these are stated application choices.

## Stopwords and suggestions

`TokenizationOptions.Stopwords` accepts a word set. `NormalizeStopwords` applies the same NFC, case and optional English lemmatization rules as the analysis. The list is opt-in; no implicit language stop list changes the user's counts.

Stopwords filter frequency rows, collocation candidate rows and search suggestions. `WordFrequencies.TotalTokens`, corpus overview Tokens/Types/TTR/STTR, collocation corpus margins and context exposure remain the complete original token population. `CorpusOverview.IncludedTokens` and `IncludedTypes` separately count the retained frequency-list population. This keeps normalized-frequency and comparison denominators stable. NGram/Cluster omit a candidate span containing a stopword, without joining words on opposite sides of that word.

Tokenization and literal/regex search always preserve every original token and source offset, including stopwords. A user can still explicitly search for a stopword. Collocation window positions and widths also retain stopwords, so enabling a stop list does not widen context or alter statistical margins.

`SuggestWords` matches the normalized prefix, orders suggestions by frequency descending then word ordinal, and respects the stop list. Partial prefixes are not lemmatized. The overload accepting `IReadOnlyList<WordFrequencyRow>` reuses a previously calculated vocabulary, avoiding tokenization for every keystroke.

## Collocation counts and statistics

Left and right window widths are independent token counts. Each hit window excludes its own matched token span. A different search hit inside its context is eligible, preserving self-collocation such as `cat cat`. Windows are clipped to their document and, by default, sentence.

The result deliberately exposes three different counts:

| Property | Population and rule |
| --- | --- |
| `Frequency` | Raw candidate occurrences summed over every hit's window. A position inside two windows can count twice. |
| `HitWindowCount` | Number of search-hit windows containing the candidate, at most once per window. |
| `CoOccurrenceRate` | `HitWindowCount / HitCount`; denominator includes every search match. |
| `UniqueWindowFrequency` | Number of distinct source candidate-token positions in the union of all windows. |
| `UniqueExposureTokens` | Size of that union for all candidate tokens. |
| `CorpusFrequency` / `TotalTokens` | Candidate frequency and total token population in all selected documents. |

`NodeTokenCount` is the sum of token spans covered by hits. It is a diagnostic count, not the context-population margin for association statistics.

For each candidate, statistical association uses the **unique-position population**, not raw repeated-window frequency:

```text
a = candidate.UniqueWindowFrequency
b = result.UniqueExposureTokens - a
c = candidate.CorpusFrequency - a
d = result.TotalTokens - result.UniqueExposureTokens - c
```

Call `CollocationMeasures.Calculate(a, result.UniqueExposureTokens, candidate.CorpusFrequency, result.TotalTokens)`. All four cells must be nonnegative and sum to `TotalTokens`. Overlapping windows therefore cannot inflate the joint count beyond its statistical margins. Raw frequency remains available for the user's requested frequency sorting, and the window incidence rate retains its separate definition. This explicit sampling model is not a claim of binary-identical AntConc results; statistical formula details are documented in `CollocationMeasures`.

Example: `cat x x cat x`, query `cat`, left 1/right 2. Candidate `x` has raw frequency 4, hit-window count 2, rate 1, corpus frequency 3 and unique-window frequency 3. The context union has 3 token positions. Its table is `[[3,0],[0,2]]`, despite raw frequency exceeding corpus frequency.

## Offline data provenance and redistribution

- [WordNet 3.0 license and commercial use](https://wordnet.princeton.edu/license-and-commercial-use).
- [Princeton Morphy documentation and detachment rules](https://wordnet.princeton.edu/documentation/morphy7wn).
- The bundled index and exception files come from the [NLTK official WordNet data archive](https://github.com/nltk/nltk_data/blob/gh-pages/packages/corpora/wordnet.zip), which contains the WordNet 3.0 database and its Princeton license. Only the four index files and four exception tables are embedded, recompressed with gzip; definitions/synsets are not required by this resolver.
- Source archive SHA-256: `cbda5ea6eef7f36a97a43d4a75f85e07fccbb4f23657d27b4ccbc93e2646ab59`. Temporary download archives are excluded from the deliverable.
- The original Princeton license is retained at `src/WordZ.Core/Analysis/Data/WORDNET-LICENSE.txt`; retain it in source and distributed notices.
- [Faithlife Jieba package](https://www.nuget.org/packages/Faithlife.JiebaNet.Segmenter/0.1.1) and its [embedded-resource release notes](https://github.com/Faithlife/jieba.NET/blob/master/ReleaseNotes.md). Its MIT notice is retained at `src/WordZ.Core/Analysis/Data/JIEBA-LICENSE.txt`.

## Regression coverage

`tests/WordZ.Core.Tests/AnalysisTests.cs` covers mixed Chinese/English and Unicode offsets, lemmatized source recovery, lexical safeguards, literal/phrase/wildcard/regex behavior, regex timeout, cancellation, sentence/document boundaries, Cluster counting, named-set deduplication, window incidence, overlapping contexts, self-collocation and valid statistical margins. These are executable checks; a test source file alone is not a claim that a particular build passed. Final build/test records should identify the SDK and executed command.

`CorpusProfileTests.cs` additionally covers tied frequency ranks, sentence incidence across documents, selectable normalization bases, complete-segment STTR, empty corpora, stopword denominator/source-position preservation, contiguous sequence filtering, collocation margins, cached vocabulary suggestions and cancellation.

## Capacity sample measured on 2026-10-30

The Release `tools/WordZ.Bench` console harness ran successfully on Windows x64, .NET `11.0.0-rc.2.26504.105`, with 20 logical processors and about 63.5 GiB total memory visible to the GC. Its measured report is `verification/capacity-200mb.json`; per-fixture checkpoints are next to it. Each fixture runs in its own process. The reported peak is the cumulative operating-system process peak within that fixture, including its source text and previous steps, rather than isolated allocation for a single operation. The timed intervals exclude fixture construction and forced pre-step collection; the JSON also records allocation churn and collection counts.

| Fixture / analysis | Time (s) | Process peak (MiB) | Checked result |
| --- | ---: | ---: | --- |
| 200 MiB English / word frequencies | 7.053 | 655.8 | 33,007,400 tokens; 216 types |
| 200 MiB English / rare-marker KWIC | 7.622 | 665.0 | 200 hits, all original source spans validated |
| 200 MiB English / NGram 3 | 10.701 | 669.0 | 25,241,000 occurrences; 213 rows |
| 200 MiB English / rare-marker collocation | 8.670 | 669.0 | 200 hits; 5 rows; 1,000 unique context positions |
| 5 MiB Chinese / tokenize and validate offsets | 1.438 | 204.3 | 810,750 tokens; dictionary segmentation and all source spans checked |
| 5 MiB Chinese / word frequencies | 1.008 | 204.4 | 810,750 tokens; 15 types |
| 10 MiB diverse English / word frequencies | 0.514 | 329.3 | 873,813 tokens and types |
| 10 MiB diverse English / NGram 3 | 1.063 | 434.7 | 873,811 distinct sequences, each occurring once |

The 200 MiB input consists of **200 exact 1 MiB UTF-8 ASCII documents with highly repeated vocabulary**, plus one unique marker per document. Sentence lengths independently determine the expected token and sequence counts. The Chinese input also repeats general vocabulary. The diverse input uses unique synthetic `lex########` tokens. These are bounded, reproducible engine checks, **not a guarantee for arbitrary 200 MiB corpora**, all Chinese domains, lemmatized capacity, UI responsiveness, or low-memory machines. In particular, a small high-diversity input already creates far more rows than the much larger repeated-vocabulary input.

To reproduce from the repository root after normal dependency restore:

```powershell
dotnet run --project tools/WordZ.Bench/WordZ.Bench.csproj -c Release -- --output verification/capacity-200mb.json
```

The harness preserves failure/checkpoint records and nonzero exit codes; it does not reduce input size to turn an allocation failure into a passing result.
