namespace WordZ.Workflows;

public enum LibraryOperationFailure { Busy, RestorePending, RestoreBusy, PickerExpired }

public sealed class LibraryOperationException(LibraryOperationFailure failure, string? operationName = null)
    : InvalidOperationException(failure.ToString())
{
    public LibraryOperationFailure Failure { get; } = failure;
    public string? OperationName { get; } = operationName;
}

/// <summary>Owns library mutation, import, restoration and shutdown lifetimes independently of a window.</summary>
public sealed class LibraryOperationCoordinator
{
    private readonly object _sync = new();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly CancellationTokenSource _lifetime = new();
    private ImportRun? _import;
    private bool _closed, _restorePending, _restoring, _busy;
    private long _epoch;
    private string? _operationName;

    private sealed class ImportRun(CancellationToken lifetime)
    {
        public readonly CancellationTokenSource Cancellation = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        public readonly TaskCompletionSource Completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Finalizing;
    }

    public CancellationToken LifetimeToken => _lifetime.Token;
    public bool IsClosed { get { lock (_sync) return _closed; } }
    public bool IsBusy { get { lock (_sync) return _busy; } }
    public bool RestorePending { get { lock (_sync) return _restorePending; } }
    public long Epoch { get { lock (_sync) return _epoch; } }
    public string? OperationName { get { lock (_sync) return _operationName; } }
    public bool ImportInProgress { get { lock (_sync) return _import is not null; } }
    public Task? ImportCompletion { get { lock (_sync) return _import?.Completion.Task; } }
    public bool CanCancelImport { get { lock (_sync) return _import is { Finalizing: false } run && !run.Cancellation.IsCancellationRequested; } }

    public void CheckCanChange()
    {
        lock (_sync) CheckCanChangeCore();
    }

    public void CheckPickerEpoch(long epoch)
    {
        lock (_sync)
        {
            CheckCanChangeCore();
            if (epoch != _epoch) throw new LibraryOperationException(LibraryOperationFailure.PickerExpired);
        }
    }

    public void CheckAvailable()
    {
        lock (_sync)
        {
            CheckCanChangeCore();
            if (_busy) throw new LibraryOperationException(LibraryOperationFailure.Busy, _operationName);
        }
    }

    public void CheckRestoreAvailable()
    {
        lock (_sync)
        {
            CheckCanChangeCore();
            if (_busy && _import is null) throw new LibraryOperationException(LibraryOperationFailure.RestoreBusy, _operationName);
        }
    }

    private void CheckCanChangeCore(bool allowRestore = false)
    {
        _lifetime.Token.ThrowIfCancellationRequested();
        if (_restorePending && !allowRestore) throw new LibraryOperationException(LibraryOperationFailure.RestorePending);
    }

    private void Enter(string name, bool allowRestore = false, CancellationToken cancellationToken = default, long? expectedEpoch = null)
    {
        lock (_sync)
        {
            CheckCanChangeCore(allowRestore);
            cancellationToken.ThrowIfCancellationRequested();
            if (expectedEpoch is { } epoch && epoch != _epoch)
                throw new LibraryOperationException(LibraryOperationFailure.PickerExpired);
            if (!_gate.Wait(0)) throw new LibraryOperationException(LibraryOperationFailure.Busy, _operationName);
            _busy = true;
            _operationName = name;
        }
    }

    private void Exit()
    {
        lock (_sync)
        {
            _operationName = null;
            _busy = false;
            _gate.Release();
        }
    }

    public async Task RunOperationAsync(string name, Func<CancellationToken, Task> action, CancellationToken cancellationToken = default, long? expectedEpoch = null)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token, cancellationToken);
        Enter(name, cancellationToken: linked.Token, expectedEpoch: expectedEpoch);
        try { linked.Token.ThrowIfCancellationRequested(); await action(linked.Token); }
        catch (OperationCanceledException) when (IsClosed) { }
        finally { Exit(); }
    }

    /// <summary>The completion signal includes all awaited workflow continuations and the final UI callback.</summary>
    public async Task RunImportAsync(string name, Func<CancellationToken, Task> workflow, Action? started = null, Action? finished = null)
    {
        ImportRun run;
        lock (_sync)
        {
            Enter(name);
            run = new(_lifetime.Token);
            _import = run;
        }
        try
        {
            started?.Invoke();
            run.Cancellation.Token.ThrowIfCancellationRequested();
            await workflow(run.Cancellation.Token);
        }
        finally
        {
            lock (_sync) run.Finalizing = true;
            try { finished?.Invoke(); }
            finally
            {
                lock (_sync)
                {
                    Exit();
                    _import = null;
                    run.Completion.TrySetResult();
                    run.Cancellation.Dispose();
                }
            }
        }
    }

    public void CancelImport()
    {
        lock (_sync)
            if (_import is { Finalizing: false } run) run.Cancellation.Cancel();
    }

    public async Task RunRestoreAsync(string name, Func<CancellationToken, Task> replacement, Action? cancellingImport = null)
    {
        var reserved = false;
        try
        {
            Task? importCompletion;
            lock (_sync)
            {
                CheckRestoreAvailable();
                _restorePending = true;
                reserved = true;
                importCompletion = _import?.Completion.Task;
                if (_import is { Finalizing: false } run) run.Cancellation.Cancel();
            }
            if (importCompletion is not null)
            {
                cancellingImport?.Invoke();
                await importCompletion;
            }
            if (IsClosed) return;
            Enter(name, allowRestore: true);
            lock (_sync) _restoring = true;
            try { _lifetime.Token.ThrowIfCancellationRequested(); await replacement(_lifetime.Token); }
            catch (OperationCanceledException) when (IsClosed) { }
            finally
            {
                lock (_sync) _restoring = false;
                Exit();
            }
        }
        finally { if (reserved) lock (_sync) _restorePending = false; }
    }

    /// <summary>Invalidate stale picker/selection IDs after the replacement commits, before refreshing the view.</summary>
    public void CompleteReplacement()
    {
        lock (_sync)
        {
            if (!_restoring) throw new InvalidOperationException("No library restoration is active.");
            _epoch++;
            _restorePending = false;
        }
    }

    public async Task WaitForIdleAsync(CancellationToken cancellationToken = default)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token, cancellationToken);
        await _gate.WaitAsync(linked.Token);
        _gate.Release();
    }

    public void Close()
    {
        lock (_sync)
        {
            if (_closed) return;
            _closed = true;
            _epoch++;
            _lifetime.Cancel();
        }
    }
}
