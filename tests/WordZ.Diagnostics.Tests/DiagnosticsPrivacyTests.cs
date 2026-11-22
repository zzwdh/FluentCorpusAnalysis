using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Sentry;
using Sentry.Extensibility;
using Sentry.Protocol.Envelopes;
using WordZ.App;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace WordZ.Diagnostics.Tests;

public sealed class DiagnosticsPrivacyTests
{
    private const string PrivateValue = "PRIVATE_CORPUS_QUERY_AND_FILENAME_317c3b";

    [Fact]
    public void ExceptionPayloadContainsCodeIdentityWithoutOriginalContent()
    {
        var exception = CreateSensitiveException();
        var payload = Serialize(DiagnosticsService.BuildErrorEvent(exception, "analysis", false));
        Assert.Contains("InvalidOperationException", payload);
        Assert.DoesNotContain(PrivateValue, payload);
        Assert.DoesNotContain("private-document.txt", payload);
        Assert.DoesNotContain("private-user", payload);
        Assert.DoesNotContain("DiagnosticsPrivacyTests.cs", payload);
        using var document = JsonDocument.Parse(payload);
        foreach (var value in StringValues(document.RootElement))
        {
            Assert.DoesNotContain(@"D:\", value);
            Assert.DoesNotContain(@"C:\", value);
        }
    }

    [Fact]
    public void InputCannotBecomeUsageDimensions()
    {
        var payload = Serialize(DiagnosticsService.BuildUsageEvent(PrivateValue, PrivateValue, TimeSpan.FromMilliseconds(1234)));
        Assert.DoesNotContain(PrivateValue, payload);
        using var document = JsonDocument.Parse(payload);
        Assert.Equal("unknown", document.RootElement.GetProperty("tags").GetProperty("analysis.route").GetString());
        Assert.Equal("unknown", document.RootElement.GetProperty("tags").GetProperty("analysis.outcome").GetString());
        Assert.Equal("1-5s", document.RootElement.GetProperty("tags").GetProperty("analysis.duration").GetString());
    }

    [Fact]
    public void ConsentRevocationDropsQueuedErrorsWithoutDisablingUsage()
    {
        using var consent = new DiagnosticConsent(true, true);
        var error = SentryId.Create(); var usage = SentryId.Create();
        consent.Register(error, false); consent.Register(usage, true);
        consent.Update(false, true);
        Assert.False(consent.TryBeginSend(error, out _));
        Assert.True(consent.TryBeginSend(usage, out var usageToken));
        Assert.False(usageToken.IsCancellationRequested);
    }

    [Fact]
    public void ConsentRevocationDropsQueuedUsageWithoutDisablingErrors()
    {
        using var consent = new DiagnosticConsent(true, true);
        var error = SentryId.Create(); var usage = SentryId.Create();
        consent.Register(error, false); consent.Register(usage, true);
        consent.Update(true, false);
        Assert.False(consent.TryBeginSend(usage, out _));
        Assert.True(consent.TryBeginSend(error, out var errorToken));
        Assert.False(errorToken.IsCancellationRequested);
    }

    [Fact]
    public void ConsentRevocationCancelsInFlightAndReenableDoesNotResurrectQueue()
    {
        using var consent = new DiagnosticConsent(true, true);
        var inFlight = SentryId.Create(); var queued = SentryId.Create();
        consent.Register(inFlight, true); consent.Register(queued, true);
        Assert.True(consent.TryBeginSend(inFlight, out var token));
        consent.Update(true, false);
        Assert.True(token.IsCancellationRequested);
        consent.Update(true, true);
        Assert.False(consent.TryBeginSend(queued, out _));
        var newUsage = SentryId.Create(); consent.Register(newUsage, true);
        Assert.True(consent.TryBeginSend(newUsage, out var newToken));
        Assert.False(newToken.IsCancellationRequested);
    }

    [Fact]
    public void UnregisteredSdkEnvelopeIsNeverAuthorized()
    {
        using var consent = new DiagnosticConsent(true, true);
        Assert.False(consent.TryBeginSend(SentryId.Create(), out _));
    }

    [Fact]
    public async Task TransportGateRejectsExtraEnvelopeItemsAndCancelsRevokedSend()
    {
        using var consent = new DiagnosticConsent(true, true);
        var recording = new RecordingTransport();
        var gate = new DiagnosticsService.ConsentTransport(consent, recording);
        var first = DiagnosticsService.BuildErrorEvent(CreateSensitiveException(), "analysis", false);
        consent.Register(first.EventId, false);
        using (var invalid = new Envelope(
            new Dictionary<string, object?> { ["event_id"] = first.EventId },
            new[] { EnvelopeItem.FromEvent(first), EnvelopeItem.FromEvent(new SentryEvent()) }))
            await gate.SendEnvelopeAsync(invalid);
        Assert.Empty(recording.Payloads);

        var pending = new WaitingTransport();
        gate = new DiagnosticsService.ConsentTransport(consent, pending);
        var second = DiagnosticsService.BuildUsageEvent("frequency", "success", TimeSpan.FromSeconds(2));
        consent.Register(second.EventId, true);
        using var envelope = Envelope.FromEvent(second);
        var send = gate.SendEnvelopeAsync(envelope);
        await pending.Started.Task.WaitAsync(TimeSpan.FromSeconds(3));
        consent.Update(true, false);
        await send.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.True(pending.Cancelled);
        Assert.Equal("canceled", gate.LastDelivery?.Outcome);
    }

    [Fact]
    public void HandledExpectedInputAndCancellationDoNotHideGenuineFaults()
    {
        Assert.True(DiagnosticsService.IsExpectedHandled(new OperationCanceledException(PrivateValue), "analysis"));
        Assert.True(DiagnosticsService.IsExpectedHandled(new FileNotFoundException(PrivateValue), "import.read"));
        Assert.True(DiagnosticsService.IsExpectedHandled(new InvalidDataException(PrivateValue), "import.read"));
        Assert.False(DiagnosticsService.IsExpectedHandled(CreateSensitiveException(), "analysis"));
        Assert.False(DiagnosticsService.IsExpectedHandled(new NullReferenceException(PrivateValue), "ui.operation"));
        Assert.False(DiagnosticsService.IsExpectedHandled(new InvalidDataException(PrivateValue), "import.persist"));
    }

    [Fact]
    public async Task SdkScopeCannotReintroduceSensitiveFieldsIntoSentPayload()
    {
        var transport = new RecordingTransport();
        using var globalSdk = SentrySdk.Init(options =>
        {
            options.Dsn = "https://public@example.invalid/1";
            options.Transport = new RecordingTransport();
            options.IsGlobalModeEnabled = true;
            options.ShutdownTimeout = TimeSpan.Zero;
        });
        using var lifetime = DiagnosticsService.Initialize(new AppSettings { AutomaticErrorReporting = true, TelemetryEnabled = false }, transport);
        SentrySdk.ConfigureScope(scope =>
        {
            scope.User.Email = PrivateValue + "@example.invalid";
            scope.Request.Url = "https://example.invalid/" + PrivateValue;
            scope.SetTag("private-tag", PrivateValue);
            scope.SetExtra("private-query", PrivateValue);
        });
        SentrySdk.AddBreadcrumb(PrivateValue);
        DiagnosticsService.CaptureUnhandled(CreateSensitiveException(), "verification");
        await DiagnosticsService.FlushAsync(TimeSpan.FromSeconds(5));
        var payload = Assert.Single(transport.Payloads);
        Assert.Contains("InvalidOperationException", payload);
        Assert.DoesNotContain(PrivateValue, payload);
        Assert.DoesNotContain("private-document.txt", payload);
        Assert.DoesNotContain("private-tag", payload);
        Assert.DoesNotContain("private-query", payload);
        Assert.DoesNotContain("\"breadcrumbs\"", payload);
        Assert.DoesNotContain("\"user\"", payload);
        Assert.DoesNotContain("\"request\"", payload);
    }

    [Fact]
    public async Task BothSwitchesOffStopsAllAppCaptures()
    {
        var transport = new RecordingTransport();
        using var lifetime = DiagnosticsService.Initialize(new AppSettings { AutomaticErrorReporting = true, TelemetryEnabled = true }, transport);
        DiagnosticsService.ApplyPreferences(new AppSettings { AutomaticErrorReporting = false, TelemetryEnabled = false });
        DiagnosticsService.CaptureUnhandled(CreateSensitiveException(), "verification");
        DiagnosticsService.TrackAnalysis("frequency", "success", TimeSpan.FromSeconds(1));
        await DiagnosticsService.FlushAsync(TimeSpan.FromSeconds(5));
        Assert.Empty(transport.Payloads);
    }

    [Fact]
    public async Task ErrorAndUsageCollectionRespectIndependentChoices()
    {
        var transport = new RecordingTransport();
        using var lifetime = DiagnosticsService.Initialize(new AppSettings { AutomaticErrorReporting = true, TelemetryEnabled = false }, transport);
        DiagnosticsService.CaptureUnhandled(CreateSensitiveException(), "verification");
        DiagnosticsService.TrackAnalysis("frequency", "success", TimeSpan.FromSeconds(1));
        await DiagnosticsService.FlushAsync(TimeSpan.FromSeconds(5));
        Assert.Single(transport.Payloads);
        DiagnosticsService.ApplyPreferences(new AppSettings { AutomaticErrorReporting = false, TelemetryEnabled = true });
        DiagnosticsService.CaptureUnhandled(CreateSensitiveException(), "verification");
        DiagnosticsService.TrackAnalysis("frequency", "success", TimeSpan.FromSeconds(1));
        await DiagnosticsService.FlushAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(2, transport.Payloads.Count);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Exception CreateSensitiveException()
    {
        try
        {
            throw new InvalidOperationException(PrivateValue + @" D:\private-user\private-document.txt",
                new ArgumentException(PrivateValue, PrivateValue)) { HelpLink = "https://example.invalid/" + PrivateValue };
        }
        catch (Exception exception)
        {
            exception.Data[PrivateValue] = PrivateValue;
            return exception;
        }
    }

    private static string Serialize(SentryEvent @event)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream)) @event.WriteTo(writer, null);
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static IEnumerable<string> StringValues(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.String) yield return element.GetString()!;
        else if (element.ValueKind == JsonValueKind.Array)
            foreach (var child in element.EnumerateArray()) foreach (var value in StringValues(child)) yield return value;
        else if (element.ValueKind == JsonValueKind.Object)
            foreach (var property in element.EnumerateObject()) foreach (var value in StringValues(property.Value)) yield return value;
    }

    private sealed class RecordingTransport : ITransport
    {
        public ConcurrentQueue<string> Payloads { get; } = new();
        public async Task SendEnvelopeAsync(Envelope envelope, CancellationToken cancellationToken = default)
        {
            using var stream = new MemoryStream();
            await envelope.SerializeAsync(stream, null, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            Payloads.Enqueue(Encoding.UTF8.GetString(stream.ToArray()));
        }
    }

    private sealed class WaitingTransport : ITransport
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Cancelled { get; private set; }
        public async Task SendEnvelopeAsync(Envelope envelope, CancellationToken cancellationToken = default)
        {
            Started.TrySetResult();
            try { await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken); }
            catch (OperationCanceledException) { Cancelled = true; throw; }
        }
    }
}
