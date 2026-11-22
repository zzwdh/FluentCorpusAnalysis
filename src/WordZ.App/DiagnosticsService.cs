using System.Diagnostics;
using System.Globalization;
using System.Net.Http;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Sentry;
using Sentry.Extensibility;
using Sentry.Http;
using Sentry.Protocol;
using Sentry.Protocol.Envelopes;

namespace WordZ.App;

/// <summary>
/// Sends only explicitly constructed diagnostic records. Raw exceptions, app scopes,
/// breadcrumbs, attachments, sessions and SDK enrichment never enter this client.
/// </summary>
internal static class DiagnosticsService
{
    internal const string ProjectDsn = "https://53a7293f42abfab5cfc9e0e8ce060b98@o4512193823244288.ingest.us.sentry.io/4512360117501952";
    private static readonly object Sync = new();
    private static State? _state;
    private static readonly HashSet<string> Operations = new(StringComparer.Ordinal)
    {
        "application", "ui.operation", "winui", "appdomain", "unobserved-task",
        "application.winui", "application.domain", "application.task", "runtime.unhandled", "task.unobserved", "winui.unhandled", "analysis",
        "import.prepare", "import.read", "import.persist", "watcher.initialize", "watcher.process",
        "settings", "store-review", "store.review", "library", "export", "verification.connection"
    };
    private static readonly HashSet<string> Routes = new(StringComparer.Ordinal)
        { "frequency", "kwic", "plot", "compare", "keyword", "ngram", "cluster", "collocate" };

    internal sealed record DeliverySnapshot(string EventId, string Outcome, int? HttpStatusCode);
    internal static DeliverySnapshot? LastDeliverySnapshot => Volatile.Read(ref _state)?.Transport.LastDelivery;

    internal static IDisposable Initialize(AppSettings settings) => Initialize(settings, null);

    // The injected transport is used by offline privacy tests; it still passes through
    // the same consent gate used by production HTTP sends.
    internal static IDisposable Initialize(AppSettings settings, ITransport? transport)
    {
        lock (Sync)
        {
            _state?.Dispose();
            try
            {
                _state = new State(settings, transport);
                return new Lifetime(_state);
            }
            catch
            {
                _state = null;
                return new Lifetime(null);
            }
        }
    }

    internal static void ApplyPreferences(AppSettings settings)
    {
        try { Volatile.Read(ref _state)?.Consent.Update(settings.AutomaticErrorReporting, settings.TelemetryEnabled); }
        catch { /* Diagnostics must never interrupt a settings change. */ }
    }

    internal static void CaptureHandled(Exception exception, string operation)
    {
        try
        {
            if (!IsExpectedHandled(exception, operation))
                Volatile.Read(ref _state)?.CaptureError(exception, operation, false);
        }
        catch { /* Preserve the application's original error handling. */ }
    }

    internal static void CaptureUnhandled(Exception exception, string operation)
    {
        try
        {
            if (Volatile.Read(ref _state) is { } state && state.CaptureError(exception, operation, true) is not null)
                state.Client.FlushAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false).GetAwaiter().GetResult();
        }
        catch { /* Never replace an unhandled exception with a reporting failure. */ }
    }

    internal static void TrackAnalysis(string route, string outcome, TimeSpan duration)
    {
        try
        {
            if (Routes.Contains(route) && outcome is "success" or "canceled" or "error")
                Volatile.Read(ref _state)?.Capture(BuildUsageEvent(route, outcome, duration), true);
        }
        catch { /* Optional telemetry cannot affect analysis results. */ }
    }

    internal static async Task FlushAsync(TimeSpan timeout)
    {
        try
        {
            if (Volatile.Read(ref _state) is { } state)
                await state.Client.FlushAsync(timeout).ConfigureAwait(false);
        }
        catch { /* Offline operation remains fully supported. */ }
    }

    internal static string? CaptureVerificationError()
    {
        try { ThrowVerificationError(); }
        catch (InvalidOperationException exception)
        {
            try { return Volatile.Read(ref _state)?.CaptureError(exception, "verification.connection", false); }
            catch { return null; }
        }
        return null;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowVerificationError() => throw new InvalidOperationException("FluentCorpusAnalysis diagnostic connection verification");

    internal static SentryEvent BuildErrorEvent(Exception exception, string operation, bool unhandled)
    {
        var result = BuildBaseEvent(false);
        var safeOperation = Operations.Contains(operation) ? operation : "application";
        var terminal = unhandled && safeOperation is not ("task.unobserved" or "unobserved-task" or "application.task");
        result.Level = terminal ? SentryLevel.Fatal : SentryLevel.Error;
        result.SetTag("operation", safeOperation);
        result.SetTag("hresult", unchecked((uint)exception.HResult).ToString("X8", CultureInfo.InvariantCulture));
        var exceptions = new List<SentryException>();
        var seen = new HashSet<Exception>(ReferenceEqualityComparer.Instance);
        for (Exception? current = exception; current is not null && exceptions.Count < 8 && seen.Add(current); current = current.InnerException)
        {
            var type = current.GetType();
            var frames = new StackTrace(current, true).GetFrames()
                .Select(frame => (Method: frame.GetMethod(), Line: frame.GetFileLineNumber()))
                .Where(frame => frame.Method is not null && IsTrustedAssembly(frame.Method.Module.Assembly.GetName().Name))
                .Take(64)
                .Reverse()
                .Select(frame => new SentryStackFrame
                {
                    Function = SafeCodeIdentifier(frame.Method!.Name),
                    Module = SafeCodeIdentifier(frame.Method.DeclaringType?.FullName ?? "global"),
                    Package = SafeCodeIdentifier(frame.Method.Module.Assembly.GetName().Name ?? "unknown"),
                    LineNumber = frame.Line > 0 ? frame.Line : null,
                    InApp = frame.Method.DeclaringType?.Namespace?.StartsWith("WordZ.", StringComparison.Ordinal) == true
                }).ToArray();
            var stack = new SentryStackTrace();
            foreach (var frame in frames) stack.Frames.Add(frame);
            exceptions.Add(new SentryException
            {
                Type = SafeCodeIdentifier(type.FullName ?? type.Name),
                Module = SafeCodeIdentifier(type.Assembly.GetName().Name ?? "unknown"),
                // Messages can contain query text and paths. Only a fixed value is sent.
                Value = "Diagnostic details redacted",
                Stacktrace = frames.Length == 0 ? null : stack,
                Mechanism = new Mechanism { Type = "corpusanalysis.sanitized", Handled = !unhandled }
            });
        }
        exceptions.Reverse();
        result.SentryExceptions = exceptions;
        return result;
    }

    internal static SentryEvent BuildUsageEvent(string route, string outcome, TimeSpan duration)
    {
        var result = BuildBaseEvent(true);
        result.Level = SentryLevel.Info;
        result.Message = new SentryMessage { Message = "Analysis completed" };
        result.SetTag("analysis.route", Routes.Contains(route) ? route : "unknown");
        result.SetTag("analysis.outcome", outcome is "success" or "canceled" or "error" ? outcome : "unknown");
        result.SetTag("analysis.duration", duration.TotalSeconds switch
        {
            < 1 => "under-1s", < 5 => "1-5s", < 30 => "5-30s", < 120 => "30-120s", _ => "over-120s"
        });
        return result;
    }

    private static SentryEvent BuildBaseEvent(bool usage)
    {
        var result = new SentryEvent
        {
            Release = "corpusanalysis-winui@" + (typeof(DiagnosticsService).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "unknown"),
            Environment = "production", Platform = "csharp"
        };
        result.Sdk.Name = "sentry.dotnet";
        result.Sdk.Version = typeof(SentryClient).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "7.0.1";
        result.SetTag("diagnostic.kind", usage ? "usage" : "error");
        result.SetTag("os.version", System.Environment.OSVersion.Version.ToString());
        result.SetTag("runtime.version", System.Environment.Version.ToString());
        result.SetTag("architecture", RuntimeInformation.ProcessArchitecture.ToString());
        return result;
    }

    private static bool IsTrustedAssembly(string? name) => name is "FluentCorpusAnalysis" or "CorpusAnalysis.WinUI" or "WordZ.App" or "WordZ.Core" or "System.Private.CoreLib"
        || name?.StartsWith("System.", StringComparison.Ordinal) == true
        || name?.StartsWith("Microsoft.", StringComparison.Ordinal) == true;

    private static string SafeCodeIdentifier(string value)
        => new(value.Take(256).Select(c => char.IsAsciiLetterOrDigit(c) || "._+`<>[],$|=".Contains(c) ? c : '_').ToArray());

    internal static bool IsExpectedHandled(Exception exception, string operation)
    {
        if (exception is AggregateException aggregate)
            return aggregate.InnerExceptions.Count > 0 && aggregate.InnerExceptions.All(inner => IsExpectedHandled(inner, operation));
        if (exception is OperationCanceledException or RegexMatchTimeoutException or RegexParseException
            or FileNotFoundException or DirectoryNotFoundException or UnauthorizedAccessException)
            return true;
        if (exception is IOException && (unchecked((uint)exception.HResult) & 0xffff) is 2 or 3 or 5 or 32 or 33)
            return true;
        if (operation is "import.read" or "watcher.process")
        {
            if (exception is InvalidDataException or FormatException or System.Text.DecoderFallbackException or System.Xml.XmlException
                || exception.GetType().FullName?.StartsWith("UglyToad.PdfPig.", StringComparison.Ordinal) == true)
                return true;
        }
        if (exception is not (ArgumentException or InvalidOperationException)) return false;
        var origin = new StackTrace(exception, false).GetFrames().Select(frame => frame.GetMethod())
            .FirstOrDefault(method => method is not null && method.DeclaringType?.FullName is not
                ("System.ThrowHelper" or "System.ArgumentException" or "System.ArgumentNullException" or "System.ArgumentOutOfRangeException"));
        var originType = origin?.DeclaringType?.FullName ?? "";
        var originName = origin?.Name ?? "";
        if (origin is null) return exception is InvalidOperationException && operation == "ui.operation";
        // Match the throwing method, not caller text or translated error messages.
        // Calculation invariants (e.g. Tokenize) are deliberately absent from this list.
        if (originType.StartsWith("WordZ.App.MainWindow", StringComparison.Ordinal))
            return new[] { "RunAnalysisAsync", "RunImportOperationAsync", "CheckLibraryCanChange", "RejectBusyLibraryOperation", "ReadInteger", "ReadOpenSlots" }
                .Any(name => originName == name || originType.Contains("<" + name + ">", StringComparison.Ordinal));
        if (originType.StartsWith("WordZ.Core.Analysis.TextAnalysisService", StringComparison.Ordinal))
        {
            if (exception is ArgumentException)
                return originName is "SearchCore" or "TokenizePatternCore"
                    || new[] { "Validate", "CreateTokenRegex", "CreateSearchRegex", "ReadOpenSlots", "Prepare" }.Any(prefix => originName.StartsWith(prefix, StringComparison.Ordinal));
            // These methods throw InvalidOperationException only for the configured
            // match limit; tokenization and statistical invariants remain reportable.
            return originName is "SearchCore" or "SearchAdvancedCore" or "ResearchKwic" or "ResearchMatchesCore";
        }
        if (originType == "WordZ.Core.Storage.SqliteAnalysisTokenCache" && exception is InvalidOperationException)
            return originName == "TrySearchLiteral";
        return false;
    }

    private sealed class Lifetime(State? state) : IDisposable
    {
        private State? _owned = state;
        public void Dispose()
        {
            lock (Sync)
            {
                var owned = Interlocked.Exchange(ref _owned, null);
                if (owned is null) return;
                if (ReferenceEquals(_state, owned)) _state = null;
                owned.Dispose();
            }
        }
    }

    private sealed class State : IDisposable
    {
        internal readonly DiagnosticConsent Consent;
        internal readonly SentryClient Client;
        internal readonly ConsentTransport Transport;
        private readonly ConditionalWeakTable<Exception, ReportStamp> _reported = new();
        private readonly HttpTransport? _http;
        private readonly bool _offline;
        private int _disposed;

        internal State(AppSettings settings, ITransport? transport)
        {
            _offline = transport is null && System.Environment.GetEnvironmentVariable("CORPUSANALYSIS_DIAGNOSTICS_OFFLINE") == "1";
            Consent = new DiagnosticConsent(settings.AutomaticErrorReporting, settings.TelemetryEnabled);
            var options = new SentryOptions
            {
                Dsn = ProjectDsn, SendDefaultPii = false, IsEnvironmentUser = false,
                AttachStacktrace = false, MaxBreadcrumbs = 0, AutoSessionTracking = false,
                SendClientReports = false, EnableBackpressureHandling = false,
                TracesSampleRate = 0, CacheDirectoryPath = null, Debug = false,
                ShutdownTimeout = TimeSpan.FromSeconds(2), MaxQueueItems = 30
            };
            options.SetBeforeSendLog(_ => null);
            // SentryClient does not register integrations. CaptureEnvelope bypasses all
            // event/exception processors and global scopes, keeping the whitelist exact.
            if (transport is null) transport = _http = new HttpTransport(options);
            Transport = new ConsentTransport(Consent, transport);
            options.Transport = Transport;
            Client = new SentryClient(options);
        }

        internal string? CaptureError(Exception exception, string operation, bool unhandled)
        {
            var stamp = _reported.GetValue(exception, _ => new ReportStamp());
            lock (stamp)
            {
                if (stamp.Reported) return null;
                var id = Capture(BuildErrorEvent(exception, operation, unhandled), false);
                if (id is not null) stamp.Reported = true;
                return id;
            }
        }

        internal string? Capture(SentryEvent value, bool usage)
        {
            if (_offline || Volatile.Read(ref _disposed) != 0 || !Consent.Register(value.EventId, usage)) return null;
            var envelope = Envelope.FromEvent(value);
            if (Client.CaptureEnvelope(envelope)) return value.EventId.ToString();
            Consent.Forget(value.EventId);
            envelope.Dispose();
            return null;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            try { Client.Dispose(); } catch { }
            Consent.Dispose();
            _http?.Dispose();
        }
    }

    private sealed class ReportStamp { internal bool Reported; }

    internal sealed class ConsentTransport(DiagnosticConsent consent, ITransport inner) : ITransport
    {
        private DeliverySnapshot? _lastDelivery;
        internal DeliverySnapshot? LastDelivery => Volatile.Read(ref _lastDelivery);
        public async Task SendEnvelopeAsync(Envelope envelope, CancellationToken cancellationToken = default)
        {
            var id = envelope.TryGetEventId();
            if (id is null || envelope.Items.Count != 1 || envelope.Items[0].TryGetType() != "event"
                || !consent.TryBeginSend(id.Value, out var consentToken)) return;
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, consentToken);
            try
            {
                linked.Token.ThrowIfCancellationRequested();
                await inner.SendEnvelopeAsync(envelope, linked.Token).ConfigureAwait(false);
                var snapshot = inner is HttpTransport http ? http.LastDelivery : new DeliverySnapshot(id.Value.ToString(), "sent", null);
                Volatile.Write(ref _lastDelivery, snapshot);
            }
            catch (OperationCanceledException)
            {
                Volatile.Write(ref _lastDelivery, new DeliverySnapshot(id.Value.ToString(), "canceled", null));
            }
            catch
            {
                Volatile.Write(ref _lastDelivery, new DeliverySnapshot(id.Value.ToString(), "network-error", null));
            }
        }
    }

    private sealed class HttpTransport(SentryOptions options) : HttpTransportBase(options), ITransport, IDisposable
    {
        private readonly HttpClient _http = new(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(10) };
        internal DeliverySnapshot? LastDelivery { get; private set; }
        public async Task SendEnvelopeAsync(Envelope envelope, CancellationToken cancellationToken = default)
        {
            var processed = ProcessEnvelope(envelope);
            if (processed.Items.Count == 0)
            {
                LastDelivery = new DeliverySnapshot(envelope.TryGetEventId()?.ToString() ?? "", "rate-limited", null);
                return;
            }
            using var request = CreateRequest(processed);
            using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            LastDelivery = new DeliverySnapshot(envelope.TryGetEventId()?.ToString() ?? "", response.IsSuccessStatusCode ? "accepted" : "rejected", (int)response.StatusCode);
            await HandleResponseAsync(response, processed, cancellationToken).ConfigureAwait(false);
        }
        public void Dispose() => _http.Dispose();
    }
}

/// <summary>
/// Revocable permissions bind each queued event to the consent version in effect
/// when it was captured. Turning off then on cannot revive an old queued event.
/// </summary>
internal sealed class DiagnosticConsent : IDisposable
{
    private readonly object _sync = new();
    private readonly Dictionary<SentryId, (bool Usage, int Version)> _pending = new();
    private bool _errors, _usage, _disposed;
    private int _errorVersion, _usageVersion;
    private CancellationTokenSource _errorCancellation = new(), _usageCancellation = new();

    internal DiagnosticConsent(bool errors, bool usage)
    {
        _errors = errors; _usage = usage;
        if (!errors) _errorCancellation.Cancel();
        if (!usage) _usageCancellation.Cancel();
    }

    internal bool Register(SentryId id, bool usage)
    {
        lock (_sync)
        {
            if (_disposed || !(usage ? _usage : _errors) || _pending.Count >= 64) return false;
            _pending[id] = (usage, usage ? _usageVersion : _errorVersion);
            return true;
        }
    }

    internal void Forget(SentryId id) { lock (_sync) _pending.Remove(id); }

    internal bool TryBeginSend(SentryId id, out CancellationToken token)
    {
        lock (_sync)
        {
            token = default;
            if (_disposed || !_pending.Remove(id, out var entry)) return false;
            if (entry.Usage ? !_usage || entry.Version != _usageVersion : !_errors || entry.Version != _errorVersion) return false;
            token = entry.Usage ? _usageCancellation.Token : _errorCancellation.Token;
            return !token.IsCancellationRequested;
        }
    }

    internal void Update(bool errors, bool usage)
    {
        lock (_sync)
        {
            if (_disposed) return;
            if (errors != _errors)
            {
                _errors = errors; _errorVersion++;
                _errorCancellation.Cancel(); _errorCancellation.Dispose();
                _errorCancellation = new();
                if (!errors) _errorCancellation.Cancel();
            }
            if (usage != _usage)
            {
                _usage = usage; _usageVersion++;
                _usageCancellation.Cancel(); _usageCancellation.Dispose();
                _usageCancellation = new();
                if (!usage) _usageCancellation.Cancel();
            }
            foreach (var id in _pending.Where(pair => pair.Value.Usage ? !_usage || pair.Value.Version != _usageVersion : !_errors || pair.Value.Version != _errorVersion).Select(pair => pair.Key).ToArray())
                _pending.Remove(id);
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true; _pending.Clear();
            _errorCancellation.Cancel(); _usageCancellation.Cancel();
            _errorCancellation.Dispose(); _usageCancellation.Dispose();
        }
    }
}
