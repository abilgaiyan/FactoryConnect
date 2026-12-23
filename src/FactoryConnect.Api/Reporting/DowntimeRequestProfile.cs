using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using Microsoft.Data.SqlClient;

namespace FactoryConnect.Api.Reporting;

// Temporary local diagnostics. Never records SQL text, parameters or connection strings.
internal sealed class DowntimeRequestProfile : IObserver<DiagnosticListener>,
    IObserver<KeyValuePair<string, object?>>, IDisposable
{
    private static readonly JsonSerializerOptions SerializerOptions =
        new() { WriteIndented = true };

    private readonly AsyncLocal<Capture?> _current = new();
    private readonly ConcurrentBag<IDisposable> _subscriptions = new();
    private readonly IDisposable _all;
    private readonly string? _directory = Environment.GetEnvironmentVariable("FC_DOWNTIME_PROFILE_DIR");
    internal DowntimeRequestProfile() => _all = DiagnosticListener.AllListeners.Subscribe(this);
    internal IDisposable? Begin(HttpContext context)
    {
        if (string.IsNullOrWhiteSpace(_directory) ||
            !context.Request.Path.Value!.EndsWith("-downtime/query", StringComparison.Ordinal)) return null;
        var capture = new Capture(this, context, _directory);
        _current.Value = capture;
        return capture;
    }
    internal void Record(Activity activity, string phase)
    {
        if (_current.Value is not { } c || phase != "stopped") return;
        c.Spans.Enqueue(new { Name = activity.OperationName, Span = activity.SpanId.ToString(),
            Parent = activity.ParentSpanId.ToString(), Start = activity.StartTimeUtc,
            Ms = activity.Duration.TotalMilliseconds,
            Tags = activity.TagObjects.ToDictionary(x => x.Key, x => x.Value?.ToString()) });
    }
    public void OnNext(DiagnosticListener value)
    {
        if (value.Name == "SqlClientDiagnosticListener") _subscriptions.Add(value.Subscribe(this));
    }
    public void OnNext(KeyValuePair<string, object?> value)
    {
        if (_current.Value is not { } c) return;
        try
        {
            if (value.Value?.GetType().GetProperty("Command")?.GetValue(value.Value) is not SqlCommand command) return;
            if (value.Key.EndsWith("WriteCommandBefore", StringComparison.Ordinal))
            {
                if (!c.Pending.TryAdd(command, new(Stopwatch.GetTimestamp(), Activity.Current?.SpanId.ToString(),
                    command.CommandType.ToString(), command.CommandText == "dbo.ReadHistoricalShiftEvidence")))
                    Interlocked.Increment(ref c.Errors);
            }
            else if (value.Key.EndsWith("WriteCommandAfter", StringComparison.Ordinal) ||
                     value.Key.EndsWith("WriteCommandError", StringComparison.Ordinal))
            {
                if (c.Pending.TryRemove(command, out var start))
                    c.Commands.Enqueue(new { start.Span, start.Kind, start.HistoricalProcedure,
                        StartMs = Stopwatch.GetElapsedTime(c.Started, start.Tick).TotalMilliseconds,
                        Ms = Stopwatch.GetElapsedTime(start.Tick).TotalMilliseconds,
                        Failed = value.Key.EndsWith("WriteCommandError", StringComparison.Ordinal) });
                else Interlocked.Increment(ref c.Errors);
            }
        }
        catch (Exception) { Interlocked.Increment(ref c.Errors); }
    }
    public void OnError(Exception error) { if (_current.Value is { } c) Interlocked.Increment(ref c.Errors); }
    public void OnCompleted() { }
    public void Dispose() { _all.Dispose(); foreach (var s in _subscriptions) s.Dispose(); }
    private sealed record CommandStart(long Tick, string? Span, string Kind, bool HistoricalProcedure);
    private sealed class Capture(DowntimeRequestProfile owner, HttpContext context, string directory) : IDisposable
    {
        internal readonly long Started = Stopwatch.GetTimestamp();
        internal readonly ConcurrentDictionary<SqlCommand, CommandStart> Pending = new();
        internal readonly ConcurrentQueue<object> Commands = new();
        internal readonly ConcurrentQueue<object> Spans = new();
        internal int Errors;
        public void Dispose()
        {
            owner._current.Value = null;
            try
            {
                Directory.CreateDirectory(directory);
                var path = Path.Combine(directory, "downtime-" + Guid.NewGuid().ToString("N") + ".json");
                File.WriteAllText(path, JsonSerializer.Serialize(new { context.TraceIdentifier,
                    Trace = Activity.Current?.TraceId.ToString(), Status = context.Response.StatusCode,
                    Aborted = context.RequestAborted.IsCancellationRequested,
                    PipelineMs = Stopwatch.GetElapsedTime(Started).TotalMilliseconds,
                    Pending = Pending.Count, Errors, Commands = Commands.ToArray(), Spans = Spans.ToArray() },
                    SerializerOptions));
            }
            catch (Exception error) { Console.Error.WriteLine("Downtime profile write failed: " + error.GetType().Name); }
        }
    }
}
