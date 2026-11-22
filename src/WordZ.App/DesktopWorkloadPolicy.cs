namespace WordZ.App;

/// <summary>Only synchronous worker bodies enter scopes; UI threads retain Windows' normal QoS.</summary>
internal sealed class DesktopWorkloadPolicy : IDisposable
{
    private readonly object _gate = new();
    private readonly Dictionary<int, WorkerState> _workers = [];
    private DesktopWorkloadSnapshot _snapshot = new(1, false, false, 0);
    private bool _disposed;
    public DesktopWorkloadSnapshot Snapshot => Volatile.Read(ref _snapshot);

    public void Update(string mode, bool reduceOnBattery, bool lowPower, bool foreground)
    {
        var next = DesktopWorkloadRules.Calculate(mode, reduceOnBattery, lowPower, foreground, Environment.ProcessorCount);
        lock (_gate)
        {
            Volatile.Write(ref _snapshot, next);
            foreach (var worker in _workers.Values) worker.Native.Update(next.Efficiency, next.HighPerformance);
        }
    }

    public IDisposable Enter()
    {
        lock (_gate)
        {
            if (_disposed) return EmptyScope.Instance;
            var threadId = Environment.CurrentManagedThreadId;
            if (!_workers.TryGetValue(threadId, out var worker))
            {
                var state = _snapshot;
                worker = new(WindowsIntegration.BeginThreadPowerScope(state.Efficiency, state.HighPerformance));
                _workers.Add(threadId, worker);
            }
            worker.Depth++;
            return new WorkScope(this, threadId);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            foreach (var scope in _workers.Values) scope.Native.Dispose();
            _workers.Clear();
        }
    }

    private sealed class WorkerState(WindowsIntegration.ThreadPowerScope native)
    {
        public WindowsIntegration.ThreadPowerScope Native { get; } = native;
        public int Depth;
    }

    private sealed class WorkScope(DesktopWorkloadPolicy owner, int threadId) : IDisposable
    {
        private bool _disposed;
        public void Dispose()
        {
            lock (owner._gate)
            {
                if (_disposed) return;
                _disposed = true;
                if (!owner._workers.TryGetValue(threadId, out var worker) || --worker.Depth != 0) return;
                owner._workers.Remove(threadId);
                worker.Native.Dispose();
            }
        }
    }

    private sealed class EmptyScope : IDisposable
    {
        public static readonly EmptyScope Instance = new();
        public void Dispose() { }
    }
}
