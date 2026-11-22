using System.Runtime.CompilerServices;

namespace WordZ.Workflows;

/// <summary>Bounded prefetch with deterministic consumption and no detached work after cancellation.</summary>
public static class OrderedWorkPipeline
{
    public static async IAsyncEnumerable<(TInput Input, TResult Result)> Run<TInput, TResult>(
        IEnumerable<TInput> inputs, int concurrency, long budget, Func<TInput, long> estimate,
        Func<TInput, CancellationToken, Task<TResult>> prepare,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        concurrency = Math.Clamp(concurrency, 1, 8);
        budget = Math.Max(1, budget);
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using var source = inputs.GetEnumerator();
        var pending = new Queue<(TInput Input, long Weight, Task<TResult> Task)>();
        long retained = 0;
        var hasNext = source.MoveNext();
        try
        {
            while (hasNext || pending.Count > 0)
            {
                lifetime.Token.ThrowIfCancellationRequested();
                while (hasNext && pending.Count < concurrency)
                {
                    var input = source.Current;
                    var weight = Math.Clamp(estimate(input), 1, budget);
                    if (pending.Count > 0 && retained + weight > budget) break;
                    retained += weight;
                    var task = Task.Run(() => prepare(input, lifetime.Token), lifetime.Token);
                    pending.Enqueue((input, weight, task));
                    hasNext = source.MoveNext();
                }
                var next = pending.Peek();
                var result = await next.Task.ConfigureAwait(false);
                lifetime.Token.ThrowIfCancellationRequested();
                yield return (next.Input, result);
                pending.Dequeue();
                retained -= next.Weight;
            }
        }
        finally
        {
            lifetime.Cancel();
            try { await Task.WhenAll(pending.Select(p => p.Task)).ConfigureAwait(false); }
            catch (Exception) { /* Observe all failures; the consuming operation keeps its original failure. */ }
        }
    }
}
