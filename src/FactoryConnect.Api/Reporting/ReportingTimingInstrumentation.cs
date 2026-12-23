using System.Diagnostics;

namespace FactoryConnect.Api.Reporting;

/// <summary>Opt-in metadata-only timing logs for one correlated reporting request.</summary>
internal static partial class ReportingTimingInstrumentation
{
    internal static void UseReportingTimings(this WebApplication app)
    {
        if (!app.Configuration.GetValue<bool>("ReportingDiagnostics:Enabled")) return;
        var logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("FactoryConnect.Reporting.Timing");
        var profile = new DowntimeRequestProfile();
        var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == "FactoryConnect.Reporting",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            ActivityStarted = activity => Write(activity, "started"),
            ActivityStopped = activity => Write(activity, "stopped")
        };
        ActivitySource.AddActivityListener(listener);
        app.Lifetime.ApplicationStopped.Register(profile.Dispose);
        app.Lifetime.ApplicationStopped.Register(listener.Dispose);
        app.Use(async (context, next) =>
        {
            if (!context.Request.Path.StartsWithSegments("/api/reporting"))
            {
                await next(context);
                return;
            }
            using var capture = profile.Begin(context);
            var started = Stopwatch.GetTimestamp();
            var traceId = Activity.Current?.TraceId.ToString() ?? context.TraceIdentifier;
            using var scope = logger.BeginScope(new Dictionary<string, object?>
            {
                ["RequestId"] = context.TraceIdentifier, ["TraceId"] = traceId
            });
            RequestReceived(logger);
            context.Response.OnCompleted(() =>
            {
                if (logger.IsEnabled(LogLevel.Information))
                {
                    var elapsedMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                    ResponseCompleted(logger, context.TraceIdentifier, traceId, context.Response.StatusCode, elapsedMs);
                }
                return Task.CompletedTask;
            });
            try { await next(context); }
            finally
            {
                if (logger.IsEnabled(LogLevel.Information))
                {
                    var elapsedMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                    PipelineEnded(logger, context.Response.StatusCode, context.RequestAborted.IsCancellationRequested, elapsedMs);
                }
            }
        });

        void Write(Activity activity, string phase)
        {
            if (!logger.IsEnabled(LogLevel.Information)) return;
            profile.Record(activity, phase);
            var traceId = activity.TraceId.ToString();
            var spanId = activity.SpanId.ToString();
            var parentSpanId = activity.ParentSpanId.ToString();
            var processor = FindTag(activity, "processor.id");
            var revision = FindTag(activity, "revision.position");
            var inputCount = activity.GetTagItem("input.count");
            var completed = activity.GetTagItem("stage.completed");
            var rootReconstructionInvocations = activity.GetTagItem("RootReconstructionInvocations");
            var verifiedResultCacheHits = activity.GetTagItem("VerifiedResultCacheHits");
            var verifiedResultCacheMisses = activity.GetTagItem("VerifiedResultCacheMisses");
            var uniqueVerifiedResultEnvelopes = activity.GetTagItem("UniqueVerifiedResultEnvelopes");
            var aggregateLookupCacheHits = activity.GetTagItem("AggregateLookupCacheHits");
            var aggregateLookupCacheMisses = activity.GetTagItem("AggregateLookupCacheMisses");
            var referenceTimeAuthorityValidationExecutions = activity.GetTagItem("ReferenceTimeAuthorityValidationExecutions");
            var referenceTimeAuthorityCacheHits = activity.GetTagItem("ReferenceTimeAuthorityCacheHits");
            var referenceTimePeriodEvaluations = activity.GetTagItem("ReferenceTimePeriodEvaluations");
            var referenceTimeEvidenceContract = activity.GetTagItem("ReferenceTimeEvidenceContract");
            StageTiming(logger, activity.OperationName, phase, traceId, spanId, parentSpanId,
                activity.Duration.TotalMilliseconds, processor, revision, inputCount, completed,
                rootReconstructionInvocations, verifiedResultCacheHits, verifiedResultCacheMisses,
                uniqueVerifiedResultEnvelopes, aggregateLookupCacheHits, aggregateLookupCacheMisses,
                referenceTimeAuthorityValidationExecutions,
                referenceTimeAuthorityCacheHits, referenceTimePeriodEvaluations, referenceTimeEvidenceContract);
        }
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "Reporting HTTP request received")]
    private static partial void RequestReceived(ILogger logger);

    [LoggerMessage(EventId = 2, Level = LogLevel.Information, SkipEnabledCheck = true,
        Message = "Reporting HTTP response completed RequestId={RequestId} TraceId={TraceId} Status={Status} ElapsedMs={ElapsedMs}")]
    private static partial void ResponseCompleted(ILogger logger, string requestId, string traceId, int status, double elapsedMs);

    [LoggerMessage(EventId = 3, Level = LogLevel.Information, SkipEnabledCheck = true,
        Message = "Reporting HTTP pipeline ended Status={Status} Aborted={Aborted} ElapsedMs={ElapsedMs}")]
    private static partial void PipelineEnded(ILogger logger, int status, bool aborted, double elapsedMs);

    [LoggerMessage(EventId = 4, Level = LogLevel.Information, SkipEnabledCheck = true,
        Message = "Reporting stage={Stage} Phase={Phase} TraceId={TraceId} SpanId={SpanId} ParentSpanId={ParentSpanId} ElapsedMs={ElapsedMs} Processor={Processor} Revision={Revision} InputCount={InputCount} Completed={Completed} RootReconstructionInvocations={RootReconstructionInvocations} VerifiedResultCacheHits={VerifiedResultCacheHits} VerifiedResultCacheMisses={VerifiedResultCacheMisses} UniqueVerifiedResultEnvelopes={UniqueVerifiedResultEnvelopes} AggregateLookupCacheHits={AggregateLookupCacheHits} AggregateLookupCacheMisses={AggregateLookupCacheMisses} ReferenceTimeAuthorityValidationExecutions={ReferenceTimeAuthorityValidationExecutions} ReferenceTimeAuthorityCacheHits={ReferenceTimeAuthorityCacheHits} ReferenceTimePeriodEvaluations={ReferenceTimePeriodEvaluations} ReferenceTimeEvidenceContract={ReferenceTimeEvidenceContract}")]
    private static partial void StageTiming(ILogger logger, string stage, string phase, string traceId,
        string spanId, string parentSpanId, double elapsedMs, object? processor, object? revision,
        object? inputCount, object? completed, object? rootReconstructionInvocations,
        object? verifiedResultCacheHits, object? verifiedResultCacheMisses,
        object? uniqueVerifiedResultEnvelopes, object? aggregateLookupCacheHits,
        object? aggregateLookupCacheMisses, object? referenceTimeAuthorityValidationExecutions, object? referenceTimeAuthorityCacheHits,
        object? referenceTimePeriodEvaluations, object? referenceTimeEvidenceContract);

    private static object? FindTag(Activity? activity, string key)
    {
        for (var current = activity; current is not null; current = current.Parent)
            if (current.GetTagItem(key) is { } value) return value;
        return null;
    }
}
