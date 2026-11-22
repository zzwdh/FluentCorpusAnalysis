namespace WordZ.Workflows;

/// <summary>Resumes a failed startup at its first unfinished step, with a single active run.</summary>
public sealed class StartupCoordinator(IEnumerable<Func<CancellationToken, Task>> steps)
{
    private readonly Func<CancellationToken, Task>[] _steps = steps.ToArray();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private int _completedSteps;

    public int CompletedSteps => Volatile.Read(ref _completedSteps);
    public bool IsComplete => CompletedSteps == _steps.Length;

    public async Task RunAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            while (_completedSteps < _steps.Length)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await _steps[_completedSteps](cancellationToken);
                Interlocked.Increment(ref _completedSteps);
            }
        }
        finally { _gate.Release(); }
    }
}
