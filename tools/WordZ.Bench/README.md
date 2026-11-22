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
