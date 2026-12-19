using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.Data.SqlClient;

namespace FactoryConnect.Integration.Tests;

// Independent observation of SqlClient command execution events, scoped to one fixture.
internal sealed class CompletionAuthoritySqlCounter : IObserver<DiagnosticListener>,
    IObserver<KeyValuePair<string, object?>>, IDisposable
{
    private readonly string _application = "FC-CompletionCount:" + Guid.NewGuid().ToString("N");
    private readonly ConcurrentDictionary<SqlCommand, long> _pending = new();
    private readonly ConcurrentQueue<Execution> _completed = new();
    private readonly ConcurrentBag<IDisposable> _subscriptions = new();
    private readonly IDisposable _all;

    internal CompletionAuthoritySqlCounter(string connectionString)
    {
        ConnectionString = new SqlConnectionStringBuilder(connectionString)
        { ApplicationName = _application }.ConnectionString;
        _all = DiagnosticListener.AllListeners.Subscribe(this);
    }

    internal string ConnectionString { get; }
    internal sealed record Execution(double ElapsedMilliseconds, bool Failed);
    internal Execution[] Executions => _completed.ToArray();
    internal int PendingCount => _pending.Count;
    internal Exception? ListenerError { get; private set; }

    public void OnNext(DiagnosticListener value)
    {
        if (value.Name == "SqlClientDiagnosticListener") _subscriptions.Add(value.Subscribe(this));
    }

    public void OnNext(KeyValuePair<string, object?> value)
    {
        if (value.Value?.GetType().GetProperty("Command")?.GetValue(value.Value) is not SqlCommand command) return;
        if (value.Key.EndsWith("WriteCommandBefore", StringComparison.Ordinal))
        {
            if (command.Connection is null ||
                new SqlConnectionStringBuilder(command.Connection.ConnectionString).ApplicationName != _application) return;
            if (!_pending.TryAdd(command, Stopwatch.GetTimestamp()))
                ListenerError = new InvalidOperationException("Duplicate completion SQL start event.");
        }
        else if (value.Key.EndsWith("WriteCommandAfter", StringComparison.Ordinal) ||
                 value.Key.EndsWith("WriteCommandError", StringComparison.Ordinal))
        {
            if (_pending.TryRemove(command, out var started))
                _completed.Enqueue(new Execution(Stopwatch.GetElapsedTime(started).TotalMilliseconds,
                    value.Key.EndsWith("WriteCommandError", StringComparison.Ordinal)));
        }
    }

    public void OnError(Exception error) => ListenerError = error;
    public void OnCompleted() { }

    public void Dispose()
    {
        _all.Dispose();
        foreach (var subscription in _subscriptions) subscription.Dispose();
    }
}
