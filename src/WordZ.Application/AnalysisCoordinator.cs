namespace WordZ.Workflows;

/// <summary>Owns analysis cancellation, result generations and exclusive access to the engine.</summary>
public sealed class AnalysisCoordinator
{
    private readonly object _stateGate = new();
    private readonly SemaphoreSlim _engineGate = new(1, 1);
    private long _generation;
    private AnalysisOperation? _current;

    public long Generation { get { lock (_stateGate) return _generation; } }
    public AnalysisOperation? Current { get { lock (_stateGate) return _current; } }

    public AnalysisOperation Begin()
    {
        AnalysisOperation? previous;
        AnalysisOperation operation;
        lock (_stateGate)
        {
            previous = _current;
            operation = new(this, ++_generation);
            _current = operation;
        }
        previous?.Cancel();
        return operation;
    }

    public void CancelCurrent() => Current?.Cancel();

    /// <summary>Navigation or database replacement makes every previous result ineligible for display.</summary>
    public void Invalidate()
    {
        AnalysisOperation? previous;
        lock (_stateGate) { ++_generation; previous = _current; }
        previous?.Cancel();
    }

    public async Task<IDisposable> EnterExclusiveAsync(CancellationToken cancellationToken = default)
    {
        await _engineGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        return new EngineLease(_engineGate);
    }

    private bool IsCurrent(AnalysisOperation operation)
    {
        lock (_stateGate) return ReferenceEquals(_current, operation) && _generation == operation.Generation;
    }

    private void Complete(AnalysisOperation operation)
    {
        lock (_stateGate) if (ReferenceEquals(_current, operation)) _current = null;
    }

    private sealed class EngineLease(SemaphoreSlim gate) : IDisposable
    {
        private SemaphoreSlim? _gate = gate;
        public void Dispose() => Interlocked.Exchange(ref _gate, null)?.Release();
    }

    public sealed class AnalysisOperation : IDisposable
    {
        private readonly AnalysisCoordinator _owner;
        private readonly CancellationTokenSource _cancellation = new();
        private readonly object _gate = new();
        private IDisposable? _engineLease;
        private bool _entered, _disposed;

        internal AnalysisOperation(AnalysisCoordinator owner, long generation)
        { _owner = owner; Generation = generation; Token = _cancellation.Token; }

        public long Generation { get; }
        public CancellationToken Token { get; }
        public bool IsCancellationRequested => Token.IsCancellationRequested;
        public bool IsCurrent => _owner.IsCurrent(this);

        public void Cancel()
        {
            lock (_gate) if (!_disposed) _cancellation.Cancel();
        }

        public async Task EnterAsync()
        {
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                if (_entered) throw new InvalidOperationException("An analysis operation can enter the engine only once.");
                _entered = true;
            }
            var lease = await _owner.EnterExclusiveAsync(Token).ConfigureAwait(false);
            lock (_gate)
            {
                if (_disposed) { lease.Dispose(); throw new ObjectDisposedException(nameof(AnalysisOperation)); }
                _engineLease = lease;
            }
        }

        public void Dispose()
        {
            try { Cancel(); }
            finally
            {
                IDisposable? lease = null;
                lock (_gate)
                {
                    if (!_disposed)
                    {
                        _disposed = true;
                        lease = _engineLease; _engineLease = null;
                        _cancellation.Dispose();
                    }
                }
                lease?.Dispose();
                _owner.Complete(this);
            }
        }
    }
}
