using Microsoft.Extensions.Logging;

namespace FactoryConnect.Api.Reporting;

internal static partial class HistoricalProductionDiagnostics
{
    [LoggerMessage(
        EventId = 1,
        Level = LogLevel.Warning,
        Message = "Historical production SQL timeout. Trace {TraceId}")]
    internal static partial void LogTimeout(
        ILogger logger,
        string traceId);

    [LoggerMessage(
        EventId = 2,
        Level = LogLevel.Warning,
        Message = "Historical production SQL temporarily unavailable. Error {Number}. Trace {TraceId}")]
    internal static partial void LogUnavailable(
        ILogger logger,
        int number,
        string traceId);

    [LoggerMessage(
        EventId = 3,
        Level = LogLevel.Error,
        Message = "Historical production SQL failure. Error {Number}. Trace {TraceId}")]
    internal static partial void LogFailure(
        ILogger logger,
        int number,
        string traceId);
}
