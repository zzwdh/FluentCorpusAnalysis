namespace WordZ.Core.Analysis;

/// <summary>Chooses the counting engine for fixed research 2–5-grams without a search node.</summary>
public enum FixedNGramBackend { Auto, Managed, Rust }

public enum AnalysisBackend { Auto, Managed, Rust }

/// <summary>Controls additional document workers, not the accepted corpus size.</summary>
public sealed record AnalysisExecutionOptions
{
    public AnalysisBackend AnalysisBackend { get; init; }
    internal FixedNGramBackend EffectiveFixedBackend => AnalysisBackend switch
    {
        AnalysisBackend.Managed => FixedNGramBackend.Managed,
        AnalysisBackend.Rust => FixedNGramBackend.Rust,
        _ => FixedNGramBackend
    };
    public FixedNGramBackend FixedNGramBackend { get; init; } = FixedNGramBackend.Auto;
    public int MaxDegreeOfParallelism { get; init; } = Math.Clamp(Environment.ProcessorCount - 1, 1, 4);
    /// <summary>Conservative estimate of transient parallel token work. An oversized document runs alone.</summary>
    public long MemoryBudgetBytes { get; init; } = 64L * 1024 * 1024;
    public bool EnergySaver { get; init; }
    /// <summary>Optional host-specific thread policy. The returned scope is disposed on that same worker.</summary>
    public Func<IDisposable>? EnterWorkerScope { get; init; }
}

public sealed partial class TextAnalysisService
{
    private AnalysisExecutionOptions _executionOptions = new();
    public AnalysisExecutionOptions ExecutionOptions
    {
        get => Volatile.Read(ref _executionOptions);
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            if (value.MaxDegreeOfParallelism is < 1 or > 64) throw new ArgumentOutOfRangeException(nameof(value.MaxDegreeOfParallelism));
            if (value.MemoryBudgetBytes < 1) throw new ArgumentOutOfRangeException(nameof(value.MemoryBudgetBytes));
            if (!Enum.IsDefined(value.AnalysisBackend)) throw new ArgumentOutOfRangeException(nameof(value.AnalysisBackend));
            if (!Enum.IsDefined(value.FixedNGramBackend)) throw new ArgumentOutOfRangeException(nameof(value.FixedNGramBackend));
            Volatile.Write(ref _executionOptions, value);
        }
    }

    // A batch holds at most the requested worker count. Results are consumed in source order;
    // no unbounded queue of tokenized documents or partial dictionaries is retained.
    private IEnumerable<T> MapDocumentsOrdered<T>(IReadOnlyList<TextDocument> documents,
        Func<TextDocument, T> action, CancellationToken cancellationToken)
    {
        var disk = documents as Storage.FileCorpusSnapshot;
        int Length(int index) => disk?.GetTextLength(index) ?? documents[index].Text.Length;
        for (var offset = 0; offset < documents.Count;)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // Power state changes affect the next batch without interrupting in-flight work.
            var policy = ExecutionOptions;
            var degree = policy.EnergySaver ? 1 : policy.MaxDegreeOfParallelism;
            var count = 1;
            var estimatedBytes = (long)Length(offset) * 32;
            while (count < degree && offset + count < documents.Count)
            {
                var nextBytes = (long)Length(offset + count) * 32;
                if (estimatedBytes + nextBytes > policy.MemoryBudgetBytes) break;
                estimatedBytes += nextBytes;
                count++;
            }
            var results = new T[count];
            var start = offset;
            void Run(int index)
            {
                cancellationToken.ThrowIfCancellationRequested();
                using var scope = policy.EnterWorkerScope?.Invoke();
                results[index] = action(documents[start + index]);
            }
            if (count == 1) Run(0);
            else
            {
                try
                {
                    Parallel.For(0, count, new ParallelOptions { MaxDegreeOfParallelism = degree, CancellationToken = cancellationToken }, Run);
                }
                catch (AggregateException exception) when (exception.Flatten().InnerExceptions.Count == 1)
                {
                    System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(exception.Flatten().InnerExceptions[0]).Throw();
                    throw;
                }
            }
            for (var index = 0; index < count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                yield return results[index];
                results[index] = default!;
            }
            offset += count;
        }
    }
}
