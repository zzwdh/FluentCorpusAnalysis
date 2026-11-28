# FluentCorpusAnalysis native engine capacity harness

Run from the repository root after restoring the existing Core dependencies:

```powershell
dotnet run --project tools/WordZ.Bench/WordZ.Bench.csproj -c Release -- --output verification/capacity-200mb.json
```

This console tool adds no external dependencies. It starts three isolated native .NET workers:

1. 200 exact 1 MiB UTF-8 English documents with repeated vocabulary and one rare marker per document: frequencies, KWIC, NGram 3 and collocations.
2. One exact 5 MiB UTF-8 Chinese document: dictionary segmentation, original offsets and frequencies.
3. One exact 10 MiB UTF-8 English document with unique alphanumeric words: frequencies and NGram 3.

The JSON records real timings, cumulative OS process peaks, current working sets, managed allocation/collection counts, expected and actual result counts, input scope, exceptions and worker exit codes. It writes checkpoints after each completed operation. Do not present the repeated-vocabulary result as a guarantee for arbitrary corpora, high result cardinality or UI behavior. See `docs/ANALYSIS.md` for the measured run and semantic boundaries.

### Comparing fixed N-gram engines

Build the Release benchmark with its native library, then run this command from the project root.

```powershell
dotnet build tools/WordZ.Bench/WordZ.Bench.csproj -c Release
./tools/WordZ.Bench/CompareFixedNGrams.ps1
```

The default matrix tests five trigram fixtures and two endpoints. It also measures the complete result projection for window sizes 2, 4 and 5 on repeated English and high-cardinality English. Each pair runs in alternating order in fresh processes. Short inputs additionally run in Auto mode and verify that the Rust library stays unloaded. Adjust the matrix with `-WindowSizes`, `-Fixtures`, `-Routes` and `-Repetitions`.

The report in `verification/rust-migration/fixed-ngrams.json` records every trial, minima, maxima, medians, binary hashes and ordered result digests. The engine endpoint includes tokenization and result sorting. The projection endpoint includes the same application rows and lookup details used by WinUI. File import, WinUI controls, layout and painting fall outside both measurements. Memory peaks include fixture creation and warmup. CPU timing has limited precision on short queries.

### Comparing the analysis engines

Build this project in Release on Windows x64, then run `./tools/WordZ.Bench/CompareAnalysisEngines.ps1`. The comparison times 19 corpus and operation combinations using independent managed and Rust processes, including first model use, warmed Chinese segmentation and WordNet lemmatization, SQLite index construction and a repeated cached query. Application projections include the lookup and detail rows. The plot case also computes all layers’ 10-bin statistics. The report in `verification/rust-engine-wide/analysis.json` contains the output digests, library hashes, five raw samples per backend and case, CPU and elapsed times, managed allocations and process memory peaks.
