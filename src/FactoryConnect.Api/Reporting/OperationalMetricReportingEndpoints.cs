using FactoryConnect.Abstractions;
using FactoryConnect.Core.Metrics;
using Microsoft.AspNetCore.Mvc;

namespace FactoryConnect.Api.Reporting;

public static class OperationalMetricReportingEndpoints
{
    public static IEndpointRouteBuilder MapOperationalMetricReportingEndpoints(
        this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        var group = endpoints
            .MapGroup("/api/reporting/v1/operational-metrics")
            .WithTags("Operational Metrics");

        group.MapPost("/shifts/query", QueryShiftsAsync)
            .WithName("QueryShiftOperationalMetrics")
            .Produces<OperationalMetricPageResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status500InternalServerError)
            .ProducesProblem(StatusCodes.Status501NotImplemented)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .ProducesProblem(StatusCodes.Status400BadRequest);

        group.MapPost("/production-days/query", QueryProductionDaysAsync)
            .WithName("QueryProductionDayOperationalMetrics")
            .Produces<OperationalMetricPageResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status500InternalServerError)
            .ProducesProblem(StatusCodes.Status501NotImplemented)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .ProducesProblem(StatusCodes.Status400BadRequest);

        group.MapPost("/production-day-shifts/query", QueryProductionDayShiftsAsync)
            .WithName("QueryProductionDayShiftOperationalMetrics")
            .Produces<ProductionDayShiftOperationalMetricPageResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status500InternalServerError)
            .ProducesProblem(StatusCodes.Status501NotImplemented)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapPost("/production-lines/query", QueryProductionLinesAsync)
            .WithName("QueryProductionLineOee")
            .Produces<ProductionLineOeeResponse[]>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ExcludeFromDescription(); // Publish generated client contract with dashboard integration.

        group.MapPost("/factories/query", QueryFactoriesAsync)
            .WithName("QueryFactoryOee")
            .Produces<FactoryOeeResponse[]>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ExcludeFromDescription();

        group.MapPost("/historical-selected/query", QueryHistoricalSelectedAsync)
            .WithName("QueryHistoricalSelectedOee")
            .Produces<HistoricalSelectedOeeResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ExcludeFromDescription();

        group.MapPost("/completion-qualified-selected/query", QueryCompletionQualifiedSelectedAsync)
            .WithName("QueryCompletionQualifiedSelectedOee")
            .Produces<HistoricalSelectedOeeResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ExcludeFromDescription();

        group.MapPost("/historical-factories/query", QueryHistoricalFactoriesAsync)
            .WithName("QueryHistoricalFactoryOee")
            .Produces<HistoricalFactoryOeeResponse[]>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ExcludeFromDescription();

        group.MapPost("/historical-machines/query", QueryHistoricalMachinesAsync)
            .WithName("QueryHistoricalMachineOee")
            .Produces<HistoricalMachineOeeResponse[]>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ExcludeFromDescription();

        group.MapPost("/completion-qualified-machines/query", QueryCompletionQualifiedMachinesAsync)
            .WithName("QueryCompletionQualifiedMachineOee")
            .Produces<HistoricalMachineOeeResponse[]>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ExcludeFromDescription();

        group.MapPost("/historical-lines/query", QueryHistoricalLinesAsync)
            .WithName("QueryHistoricalLineOee")
            .Produces<HistoricalLineOeeResponse[]>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ExcludeFromDescription();

        group.MapPost("/historical-production/query", QueryHistoricalProductionAsync)
            .WithName("QueryHistoricalProduction")
            .Produces<HistoricalProductionResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status500InternalServerError)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
            .ProducesProblem(StatusCodes.Status504GatewayTimeout)
            ;

        group.MapPost("/historical-machine-quality/query", QueryHistoricalMachineQualityAsync)
            .WithName("QueryHistoricalMachineQuality")
            .Produces<HistoricalMachineQualityResponse[]>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ExcludeFromDescription();

        group.MapPost("/historical-machines-availability-loss/query", QueryHistoricalMachineAvailabilityLossAsync)
            .WithName("QueryHistoricalMachineAvailabilityLoss")
            .Produces<HistoricalAvailabilityLossResponse[]>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ExcludeFromDescription();

        group.MapPost("/historical-lines-availability-loss/query", QueryHistoricalLineAvailabilityLossAsync)
            .WithName("QueryHistoricalLineAvailabilityLoss")
            .Produces<HistoricalAvailabilityLossResponse[]>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ExcludeFromDescription();

        group.MapPost("/historical-factories-availability-loss/query", QueryHistoricalFactoryAvailabilityLossAsync)
            .WithName("QueryHistoricalFactoryAvailabilityLoss")
            .Produces<HistoricalAvailabilityLossResponse[]>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ExcludeFromDescription();

        group.MapPost("/historical-machines-downtime/query", QueryHistoricalMachineDowntimeAsync)
            .WithName("QueryHistoricalMachineDowntime")
            .Produces<HistoricalDowntimeResponse[]>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ExcludeFromDescription();

        group.MapPost("/historical-lines-downtime/query", QueryHistoricalLineDowntimeAsync)
            .WithName("QueryHistoricalLineDowntime")
            .Produces<HistoricalDowntimeResponse[]>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ExcludeFromDescription();

        group.MapPost("/historical-factories-downtime/query", QueryHistoricalFactoryDowntimeAsync)
            .WithName("QueryHistoricalFactoryDowntime")
            .Produces<HistoricalDowntimeResponse[]>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ExcludeFromDescription();

        return endpoints;
    }

    internal static async Task<IResult> QueryProductionLinesAsync(
        ProductionLineOeeRequest request,
        [FromServices] ProductionLineOeeReader reader,
        CancellationToken cancellationToken)
    {
        ProductionDayShiftOperationalMetricQuery query;
        try
        {
            if (request.Sources is null || request.Sources.Count is < 1 or > 100 ||
                request.Sources.Any(x => x is null) ||
                request.Sources.Select(x => x.BusinessDate).Distinct().Count() != 1)
                return OperationalMetricReportingProblemDetails.InvalidRequest();
            query = new(request.Sources.Select(x => new ProductionDayShiftReportingSource(
                new OperationalMetricReportingSource(new MachineId(x.MachineId),
                    new OperationalMetricProjectionProcessorId(x.ProcessorId)),
                new ProductionDayId(new SiteId(x.SiteId), x.BusinessDate))),
                OperationalMetricEvaluationContextKey.Unpartitioned);
        }
        catch (ArgumentException)
        {
            return OperationalMetricReportingProblemDetails.InvalidRequest();
        }

        try
        {
            var reports = await reader.ReadAsync(query, cancellationToken);
            return Results.Ok(reports.Select(x => new ProductionLineOeeResponse(
                x.ProductionDayId.SiteId.Value, x.ProductionDayId.BusinessDate,
                x.ProductionLineId.Value, x.ExpectedOccurrences, x.QualifiedOccurrences,
                x.Metrics.Availability, x.Metrics.Performance, x.Metrics.Quality, x.Metrics.Oee,
                "selected-machines")).ToArray());
        }
        catch (ProductionDayShiftRosterCoverageRequiredException)
        {
            return Results.Problem(statusCode: StatusCodes.Status409Conflict,
                title: "Production-day shift roster coverage required");
        }
    }

    internal static async Task<IResult> QueryFactoriesAsync(
        FactoryOeeRequest request,
        [FromServices] ProductionLineOeeReader reader,
        CancellationToken cancellationToken)
    {
        ProductionDayShiftOperationalMetricQuery query;
        try
        {
            if (request.Sources is null || request.Sources.Count is < 1 or > 100 ||
                request.Sources.Any(x => x is null) ||
                request.Sources.Select(x => x.BusinessDate).Distinct().Count() != 1)
                return OperationalMetricReportingProblemDetails.InvalidRequest();
            query = new(request.Sources.Select(x => new ProductionDayShiftReportingSource(
                new OperationalMetricReportingSource(new MachineId(x.MachineId),
                    new OperationalMetricProjectionProcessorId(x.ProcessorId)),
                new ProductionDayId(new SiteId(x.SiteId), x.BusinessDate))),
                OperationalMetricEvaluationContextKey.Unpartitioned);
        }
        catch (ArgumentException)
        {
            return OperationalMetricReportingProblemDetails.InvalidRequest();
        }

        try
        {
            var reports = await reader.ReadFactoryAsync(query, cancellationToken);
            return Results.Ok(reports.Select(x => new FactoryOeeResponse(
                x.ProductionDayId.SiteId.Value, x.ProductionDayId.BusinessDate,
                x.ExpectedOccurrences, x.QualifiedOccurrences,
                x.Metrics.Availability, x.Metrics.Performance, x.Metrics.Quality, x.Metrics.Oee,
                "selected-machines")).ToArray());
        }
        catch (ProductionDayShiftRosterCoverageRequiredException)
        {
            return Results.Problem(statusCode: StatusCodes.Status409Conflict,
                title: "Production-day shift roster coverage required");
        }
    }

    internal static async Task<IResult> QueryHistoricalSelectedAsync(
        HistoricalFactoryOeeRequest request,
        [FromServices] ProductionLineOeeReader reader,
        CancellationToken cancellationToken)
    {
        try
        {
            if (request.Sources is null || request.Sources.Count is < 1 or > 3100 ||
                request.Sources.Any(x => x is null) ||
                request.Sources.Select(x => x.MachineId).Distinct().Count() > 100 ||
                request.Sources.Select(x => x.BusinessDate).Distinct().Count() > 31)
                return OperationalMetricReportingProblemDetails.InvalidRequest();

            var query = new ProductionDayShiftOperationalMetricQuery(
                request.Sources.Select(x => new ProductionDayShiftReportingSource(
                    new OperationalMetricReportingSource(new MachineId(x.MachineId),
                        new OperationalMetricProjectionProcessorId(x.ProcessorId)),
                    new ProductionDayId(new SiteId(x.SiteId), x.BusinessDate))),
                OperationalMetricEvaluationContextKey.Unpartitioned);
            var report = await reader.ReadHistoricalSelectedAsync(query, cancellationToken);
            if (report is null)
                return Results.Problem(statusCode: StatusCodes.Status409Conflict,
                    title: "Historical production-day shift roster coverage required");
            return Results.Ok(new HistoricalSelectedOeeResponse(
                report.From, report.Through, report.ExpectedOccurrences, report.QualifiedOccurrences,
                report.Metrics.Availability, report.Metrics.Performance, report.Metrics.Quality, report.Metrics.Oee,
                "selected-machines"));
        }
        catch (ArgumentException)
        {
            return OperationalMetricReportingProblemDetails.InvalidRequest();
        }
        catch (ProductionDayShiftRosterCoverageRequiredException)
        {
            return Results.Problem(statusCode: StatusCodes.Status409Conflict,
                title: "Historical production-day shift roster coverage required");
        }
    }

    private static OeeBlockerResponse MapOeeBlocker(OeeOccurrenceBlocker blocker) => new(
        blocker.Code, blocker.Source.MachineId.Value, blocker.ProductionDayId.SiteId.Value,
        blocker.ProductionDayId.BusinessDate, blocker.ShiftOccurrenceId?.ShiftId.Value,
        blocker.ShiftOccurrenceId?.StartsAtUtc, blocker.ShiftOccurrenceId?.EndsAtUtc);

    internal static async Task<IResult> QueryCompletionQualifiedSelectedAsync(
        HistoricalFactoryOeeRequest request,
        [FromServices] ProductionLineOeeReader reader,
        CancellationToken cancellationToken)
    {
        try
        {
            if (request.Sources is null || request.Sources.Count is < 1 or > ProductionLineOeeReader.MaxCompletionQualifiedMachineDays ||
                request.Sources.Any(x => x is null) ||
                request.Sources.Select(x => x.MachineId).Distinct().Count() > 100 ||
                request.Sources.Select(x => x.BusinessDate).Distinct().Count() > 31)
                return OperationalMetricReportingProblemDetails.InvalidRequest();

            var query = new ProductionDayShiftOperationalMetricQuery(
                request.Sources.Select(x => new ProductionDayShiftReportingSource(
                    new OperationalMetricReportingSource(new MachineId(x.MachineId),
                        new OperationalMetricProjectionProcessorId(x.ProcessorId)),
                    new ProductionDayId(new SiteId(x.SiteId), x.BusinessDate))),
                OperationalMetricEvaluationContextKey.Unpartitioned);
            var report = await reader.ReadCompletionQualifiedSelectedAsync(query, cancellationToken);
            if (report is null)
                return Results.Problem(statusCode: StatusCodes.Status409Conflict,
                    title: "Historical production-day shift roster coverage required");
            return Results.Ok(new HistoricalSelectedOeeResponse(
                report.From, report.Through, report.ExpectedOccurrences, report.QualifiedOccurrences,
                report.Metrics.Availability, report.Metrics.Performance, report.Metrics.Quality, report.Metrics.Oee,
                "selected-completed-machines", report.Blockers?.Select(MapOeeBlocker).ToArray()));
        }
        catch (ArgumentException)
        {
            return OperationalMetricReportingProblemDetails.InvalidRequest();
        }
        catch (ProductionDayShiftRosterCoverageRequiredException)
        {
            return Results.Problem(statusCode: StatusCodes.Status409Conflict,
                title: "Historical production-day shift roster coverage required");
        }
    }

    internal static async Task<IResult> QueryHistoricalFactoriesAsync(
        HistoricalFactoryOeeRequest request,
        [FromServices] ProductionLineOeeReader reader,
        CancellationToken cancellationToken)
    {
        try
        {
            if (request.Sources is null || request.Sources.Count is < 1 or > 3100 ||
                request.Sources.Any(x => x is null) ||
                request.Sources.Select(x => x.MachineId).Distinct().Count() > 100 ||
                request.Sources.Select(x => x.BusinessDate).Distinct().Count() > 31)
                return OperationalMetricReportingProblemDetails.InvalidRequest();

            var query = new ProductionDayShiftOperationalMetricQuery(
                request.Sources.Select(x => new ProductionDayShiftReportingSource(
                    new OperationalMetricReportingSource(new MachineId(x.MachineId),
                        new OperationalMetricProjectionProcessorId(x.ProcessorId)),
                    new ProductionDayId(new SiteId(x.SiteId), x.BusinessDate))),
                OperationalMetricEvaluationContextKey.Unpartitioned);
            var reports = await reader.ReadHistoricalFactoryAsync(query, cancellationToken);
            if (reports.Count == 0)
                return Results.Problem(statusCode: StatusCodes.Status409Conflict,
                    title: "Historical production-day shift roster coverage required");
            return Results.Ok(reports.Select(x => new HistoricalFactoryOeeResponse(
                x.SiteId.Value, x.From, x.Through, x.ExpectedOccurrences, x.QualifiedOccurrences,
                x.Metrics.Availability, x.Metrics.Performance, x.Metrics.Quality, x.Metrics.Oee,
                "selected-machines")).ToArray());
        }
        catch (ArgumentException)
        {
            return OperationalMetricReportingProblemDetails.InvalidRequest();
        }
        catch (ProductionDayShiftRosterCoverageRequiredException)
        {
            return Results.Problem(statusCode: StatusCodes.Status409Conflict,
                title: "Historical production-day shift roster coverage required");
        }
    }

    internal static async Task<IResult> QueryHistoricalMachinesAsync(
        HistoricalFactoryOeeRequest request,
        [FromServices] ProductionLineOeeReader reader,
        CancellationToken cancellationToken)
    {
        try
        {
            if (request.Sources is null || request.Sources.Count is < 1 or > 3100 ||
                request.Sources.Any(x => x is null) ||
                request.Sources.Select(x => x.MachineId).Distinct().Count() > 100 ||
                request.Sources.Select(x => x.BusinessDate).Distinct().Count() > 31)
                return OperationalMetricReportingProblemDetails.InvalidRequest();

            var query = new ProductionDayShiftOperationalMetricQuery(
                request.Sources.Select(x => new ProductionDayShiftReportingSource(
                    new OperationalMetricReportingSource(new MachineId(x.MachineId),
                        new OperationalMetricProjectionProcessorId(x.ProcessorId)),
                    new ProductionDayId(new SiteId(x.SiteId), x.BusinessDate))),
                OperationalMetricEvaluationContextKey.Unpartitioned);
            var reports = await reader.ReadHistoricalMachinesAsync(query, cancellationToken);
            if (reports.Count == 0)
                return Results.Problem(statusCode: StatusCodes.Status409Conflict,
                    title: "Historical production-day shift roster coverage required");
            return Results.Ok(reports.Select(x => new HistoricalMachineOeeResponse(
                x.SiteId.Value, x.MachineId.Value, x.From, x.Through, x.ExpectedOccurrences, x.QualifiedOccurrences,
                x.Metrics.Availability, x.Metrics.Performance, x.Metrics.Quality, x.Metrics.Oee,
                "selected-machines")).ToArray());
        }
        catch (ArgumentException)
        {
            return OperationalMetricReportingProblemDetails.InvalidRequest();
        }
        catch (ProductionDayShiftRosterCoverageRequiredException)
        {
            return Results.Problem(statusCode: StatusCodes.Status409Conflict,
                title: "Historical production-day shift roster coverage required");
        }
    }

    internal static async Task<IResult> QueryCompletionQualifiedMachinesAsync(
        HistoricalFactoryOeeRequest request,
        [FromServices] ProductionLineOeeReader reader,
        CancellationToken cancellationToken)
    {
        try
        {
            if (request.Sources is null || request.Sources.Count is < 1 or > 100 ||
                request.Sources.Any(x => x is null) ||
                request.Sources.Select(x => x.MachineId).Distinct().Count() > 100 ||
                request.Sources.Select(x => x.BusinessDate).Distinct().Count() != 1)
                return OperationalMetricReportingProblemDetails.InvalidRequest();

            var query = new ProductionDayShiftOperationalMetricQuery(
                request.Sources.Select(x => new ProductionDayShiftReportingSource(
                    new OperationalMetricReportingSource(new MachineId(x.MachineId),
                        new OperationalMetricProjectionProcessorId(x.ProcessorId)),
                    new ProductionDayId(new SiteId(x.SiteId), x.BusinessDate))),
                OperationalMetricEvaluationContextKey.Unpartitioned);
            var reports = await reader.ReadCompletionQualifiedMachinesAsync(query, cancellationToken);
            if (reports.Count == 0)
                return Results.Problem(statusCode: StatusCodes.Status409Conflict,
                    title: "Historical production-day shift roster coverage required");
            return Results.Ok(reports.Select(x => new HistoricalMachineOeeResponse(
                x.SiteId.Value, x.MachineId.Value, x.From, x.Through, x.ExpectedOccurrences, x.QualifiedOccurrences,
                x.Metrics.Availability, x.Metrics.Performance, x.Metrics.Quality, x.Metrics.Oee,
                "selected-completed-machines", x.Blockers?.Select(MapOeeBlocker).ToArray())).ToArray());
        }
        catch (ArgumentException)
        {
            return OperationalMetricReportingProblemDetails.InvalidRequest();
        }
        catch (ProductionDayShiftRosterCoverageRequiredException)
        {
            return Results.Problem(statusCode: StatusCodes.Status409Conflict,
                title: "Historical production-day shift roster coverage required");
        }
    }

    internal static async Task<IResult> QueryHistoricalLinesAsync(
        HistoricalFactoryOeeRequest request,
        [FromServices] ProductionLineOeeReader reader,
        CancellationToken cancellationToken)
    {
        try
        {
            if (request.Sources is null || request.Sources.Count is < 1 or > 3100 ||
                request.Sources.Any(x => x is null) ||
                request.Sources.Select(x => x.MachineId).Distinct().Count() > 100 ||
                request.Sources.Select(x => x.BusinessDate).Distinct().Count() > 31)
                return OperationalMetricReportingProblemDetails.InvalidRequest();

            var query = new ProductionDayShiftOperationalMetricQuery(
                request.Sources.Select(x => new ProductionDayShiftReportingSource(
                    new OperationalMetricReportingSource(new MachineId(x.MachineId),
                        new OperationalMetricProjectionProcessorId(x.ProcessorId)),
                    new ProductionDayId(new SiteId(x.SiteId), x.BusinessDate))),
                OperationalMetricEvaluationContextKey.Unpartitioned);
            var reports = await reader.ReadHistoricalLinesAsync(query, cancellationToken);
            if (reports.Count == 0)
                return Results.Problem(statusCode: StatusCodes.Status409Conflict,
                    title: "Historical production-day shift roster coverage required");
            return Results.Ok(reports.Select(x => new HistoricalLineOeeResponse(
                x.SiteId.Value, x.ProductionLineId.Value, x.From, x.Through, x.ExpectedOccurrences, x.QualifiedOccurrences,
                x.Metrics.Availability, x.Metrics.Performance, x.Metrics.Quality, x.Metrics.Oee,
                "selected-machines")).ToArray());
        }
        catch (ArgumentException)
        {
            return OperationalMetricReportingProblemDetails.InvalidRequest();
        }
        catch (ProductionDayShiftRosterCoverageRequiredException)
        {
            return Results.Problem(statusCode: StatusCodes.Status409Conflict,
                title: "Historical production-day shift roster coverage required");
        }
    }

    internal static async Task<IResult> QueryHistoricalProductionAsync(
        HistoricalProductionHttpRequest request,
        HttpContext http,
        CancellationToken cancellationToken)
    {
        HistoricalProductionRequest query;

        try
        {
            query = HistoricalProductionHttpRequestValidator.Validate(request);
        }
        catch (ArgumentException)
        {
            return OperationalMetricReportingProblemDetails.InvalidRequest();
        }

        cancellationToken.ThrowIfCancellationRequested();

        var options = http.RequestServices.GetService<
            FactoryConnect.Persistence.PersistenceOptions>();

        if (options?.Provider != FactoryConnect.Persistence.PersistenceProviderKey.Normalize("SqlServer"))
        {
            return Results.Problem(
                statusCode: StatusCodes.Status503ServiceUnavailable,
                title: "Historical production reporting unavailable");
        }

        var reader = http.RequestServices
            .GetRequiredService<HistoricalProductionReportingService>();

        try
        {
            var report = await reader.ReadAsync(query, cancellationToken);

            return Results.Ok(
                HistoricalProductionHttpMapper.ToResponse(report));
        }
        catch (HistoricalProductionSelectionLimitException)
        {
            cancellationToken.ThrowIfCancellationRequested();

            return Results.Problem(
                statusCode: StatusCodes.Status400BadRequest,
                title: "Historical production selection too large",
                detail: "Select at most 900 shift occurrences.");
        }
        catch (Microsoft.Data.SqlClient.SqlException exception)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var status = exception.Number switch
            {
                -2 => StatusCodes.Status504GatewayTimeout,

                1205 or 1222 =>
                    StatusCodes.Status503ServiceUnavailable,

                _ when exception.IsTransient =>
                    StatusCodes.Status503ServiceUnavailable,

                _ => StatusCodes.Status500InternalServerError
            };

            var logger = http.RequestServices
                .GetRequiredService<ILoggerFactory>()
                .CreateLogger("FactoryConnect.Reporting.HistoricalProduction");

            switch (status)
            {
                case StatusCodes.Status504GatewayTimeout:
                    HistoricalProductionDiagnostics.LogTimeout(
                        logger, http.TraceIdentifier);
                    break;

                case StatusCodes.Status503ServiceUnavailable:
                    HistoricalProductionDiagnostics.LogUnavailable(
                        logger, exception.Number, http.TraceIdentifier);
                    break;

                default:
                    HistoricalProductionDiagnostics.LogFailure(
                        logger, exception.Number, http.TraceIdentifier);
                    break;
            }

            var title = status switch
            {
                StatusCodes.Status504GatewayTimeout =>
                    "Historical production reporting timed out",

                StatusCodes.Status503ServiceUnavailable =>
                    "Historical production reporting unavailable",

                _ => "Historical production reporting failed"
            };

            return Results.Problem(
                statusCode: status,
                title: title);
        }
    }

    internal static async Task<IResult> QueryHistoricalMachineQualityAsync(
        HistoricalFactoryOeeRequest request,
        [FromServices] QualityRejectionReportReader reader,
        CancellationToken cancellationToken)
    {
        try
        {
            if (request.Sources is null || request.Sources.Count is < 1 or > 3100 ||
                request.Sources.Any(x => x is null) ||
                request.Sources.Select(x => x.MachineId).Distinct().Count() > 100 ||
                request.Sources.Select(x => x.BusinessDate).Distinct().Count() > 31)
                return OperationalMetricReportingProblemDetails.InvalidRequest();

            var query = new ProductionDayShiftOperationalMetricQuery(
                request.Sources.Select(x => new ProductionDayShiftReportingSource(
                    new OperationalMetricReportingSource(new MachineId(x.MachineId),
                        new OperationalMetricProjectionProcessorId(x.ProcessorId)),
                    new ProductionDayId(new SiteId(x.SiteId), x.BusinessDate))),
                OperationalMetricEvaluationContextKey.Unpartitioned);
            var reports = await reader.ReadAsync(query, QualityReportLevel.Machine, cancellationToken);
            if (reports.Count == 0)
                return Results.Problem(statusCode: StatusCodes.Status409Conflict,
                    title: "Historical production-day shift roster coverage required");
            return Results.Ok(reports.Select(x => new HistoricalMachineQualityResponse(
                x.SiteId.Value, x.MachineId!.Value.Value, x.From, x.Through, x.ExpectedOccurrences, x.QualifiedOccurrences,
                x.Metrics.TotalQuantity, x.Metrics.GoodQuantity, x.Metrics.RejectedQuantity,
                x.Metrics.Quality, x.Metrics.RejectionRate, "count", "machine-operation-counts")).ToArray());
        }
        catch (ArgumentException)
        {
            return OperationalMetricReportingProblemDetails.InvalidRequest();
        }
        catch (ProductionDayShiftRosterCoverageRequiredException)
        {
            return Results.Problem(statusCode: StatusCodes.Status409Conflict,
                title: "Historical production-day shift roster coverage required");
        }
    }

    internal static async Task<IResult> QueryHistoricalMachineDowntimeAsync(
        HistoricalFactoryOeeRequest request,
        [FromServices] DowntimeReportReader reader,
        CancellationToken cancellationToken)
    {
        try
        {
            if (request.Sources is null || request.Sources.Count is < 1 or > 3100 ||
                request.Sources.Any(x => x is null) ||
                request.Sources.Select(x => x.MachineId).Distinct().Count() > 100 ||
                request.Sources.Select(x => x.BusinessDate).Distinct().Count() > 31)
                return OperationalMetricReportingProblemDetails.InvalidRequest();

            var query = new ProductionDayShiftOperationalMetricQuery(
                request.Sources.Select(x => new ProductionDayShiftReportingSource(
                    new OperationalMetricReportingSource(new MachineId(x.MachineId),
                        new OperationalMetricProjectionProcessorId(x.ProcessorId)),
                    new ProductionDayId(new SiteId(x.SiteId), x.BusinessDate))),
                OperationalMetricEvaluationContextKey.Unpartitioned);
            var reports = await reader.ReadAsync(query, DowntimeReportLevel.Machine, cancellationToken);
            if (reports.Count == 0)
                return Results.Problem(statusCode: StatusCodes.Status409Conflict,
                    title: "Historical production-day shift roster coverage required");
            return Results.Ok(reports.Select(x => new HistoricalDowntimeResponse(
                x.SiteId.Value, x.MachineId?.Value, x.ProductionLineId?.Value, x.From, x.Through, x.ExpectedOccurrences, x.QualifiedOccurrences,
                x.Metrics?.Classified.Select(r => new DowntimeReasonResponse(r.ReasonCode,r.Seconds)).ToArray(),
                x.Metrics?.UnclassifiedSeconds, x.Metrics is null ? null : x.Metrics.Classified.Sum(r => r.Seconds) + x.Metrics.UnclassifiedSeconds, "machine-seconds", "selected-machines")
            {
                AvailabilityVerification = x.AvailabilityVerification is { } verification
                    ? new HistoricalDowntimeVerificationResponse(verification.StrictOccurrences, verification.PendingOccurrences,
                        verification.VerifiedOccurrences, verification.InvalidOccurrences, verification.MissingOccurrences)
                    : null
            }).ToArray());
        }
        catch (ArgumentException)
        {
            return OperationalMetricReportingProblemDetails.InvalidRequest();
        }
        catch (ProductionDayShiftRosterCoverageRequiredException)
        {
            return Results.Problem(statusCode: StatusCodes.Status409Conflict,
                title: "Historical production-day shift roster coverage required");
        }
    }

    internal static async Task<IResult> QueryHistoricalLineDowntimeAsync(
        HistoricalFactoryOeeRequest request,
        [FromServices] DowntimeReportReader reader,
        CancellationToken cancellationToken)
    {
        try
        {
            if (request.Sources is null || request.Sources.Count is < 1 or > 3100 ||
                request.Sources.Any(x => x is null) ||
                request.Sources.Select(x => x.MachineId).Distinct().Count() > 100 ||
                request.Sources.Select(x => x.BusinessDate).Distinct().Count() > 31)
                return OperationalMetricReportingProblemDetails.InvalidRequest();

            var query = new ProductionDayShiftOperationalMetricQuery(
                request.Sources.Select(x => new ProductionDayShiftReportingSource(
                    new OperationalMetricReportingSource(new MachineId(x.MachineId),
                        new OperationalMetricProjectionProcessorId(x.ProcessorId)),
                    new ProductionDayId(new SiteId(x.SiteId), x.BusinessDate))),
                OperationalMetricEvaluationContextKey.Unpartitioned);
            var reports = await reader.ReadAsync(query, DowntimeReportLevel.Line, cancellationToken);
            if (reports.Count == 0)
                return Results.Problem(statusCode: StatusCodes.Status409Conflict,
                    title: "Historical production-day shift roster coverage required");
            return Results.Ok(reports.Select(x => new HistoricalDowntimeResponse(
                x.SiteId.Value, x.MachineId?.Value, x.ProductionLineId?.Value, x.From, x.Through, x.ExpectedOccurrences, x.QualifiedOccurrences,
                x.Metrics?.Classified.Select(r => new DowntimeReasonResponse(r.ReasonCode,r.Seconds)).ToArray(),
                x.Metrics?.UnclassifiedSeconds, x.Metrics is null ? null : x.Metrics.Classified.Sum(r => r.Seconds) + x.Metrics.UnclassifiedSeconds, "machine-seconds", "selected-machines")
            {
                AvailabilityVerification = x.AvailabilityVerification is { } verification
                    ? new HistoricalDowntimeVerificationResponse(verification.StrictOccurrences, verification.PendingOccurrences,
                        verification.VerifiedOccurrences, verification.InvalidOccurrences, verification.MissingOccurrences)
                    : null
            }).ToArray());
        }
        catch (ArgumentException)
        {
            return OperationalMetricReportingProblemDetails.InvalidRequest();
        }
        catch (ProductionDayShiftRosterCoverageRequiredException)
        {
            return Results.Problem(statusCode: StatusCodes.Status409Conflict,
                title: "Historical production-day shift roster coverage required");
        }
    }

    internal static async Task<IResult> QueryHistoricalFactoryDowntimeAsync(
        HistoricalFactoryOeeRequest request,
        [FromServices] DowntimeReportReader reader,
        CancellationToken cancellationToken)
    {
        try
        {
            if (request.Sources is null || request.Sources.Count is < 1 or > 3100 ||
                request.Sources.Any(x => x is null) ||
                request.Sources.Select(x => x.MachineId).Distinct().Count() > 100 ||
                request.Sources.Select(x => x.BusinessDate).Distinct().Count() > 31)
                return OperationalMetricReportingProblemDetails.InvalidRequest();

            var query = new ProductionDayShiftOperationalMetricQuery(
                request.Sources.Select(x => new ProductionDayShiftReportingSource(
                    new OperationalMetricReportingSource(new MachineId(x.MachineId),
                        new OperationalMetricProjectionProcessorId(x.ProcessorId)),
                    new ProductionDayId(new SiteId(x.SiteId), x.BusinessDate))),
                OperationalMetricEvaluationContextKey.Unpartitioned);
            var reports = await reader.ReadAsync(query, DowntimeReportLevel.Factory, cancellationToken);
            if (reports.Count == 0)
                return Results.Problem(statusCode: StatusCodes.Status409Conflict,
                    title: "Historical production-day shift roster coverage required");
            return Results.Ok(reports.Select(x => new HistoricalDowntimeResponse(
                x.SiteId.Value, x.MachineId?.Value, x.ProductionLineId?.Value, x.From, x.Through, x.ExpectedOccurrences, x.QualifiedOccurrences,
                x.Metrics?.Classified.Select(r => new DowntimeReasonResponse(r.ReasonCode,r.Seconds)).ToArray(),
                x.Metrics?.UnclassifiedSeconds, x.Metrics is null ? null : x.Metrics.Classified.Sum(r => r.Seconds) + x.Metrics.UnclassifiedSeconds, "machine-seconds", "selected-machines")
            {
                AvailabilityVerification = x.AvailabilityVerification is { } verification
                    ? new HistoricalDowntimeVerificationResponse(verification.StrictOccurrences, verification.PendingOccurrences,
                        verification.VerifiedOccurrences, verification.InvalidOccurrences, verification.MissingOccurrences)
                    : null
            }).ToArray());
        }
        catch (ArgumentException)
        {
            return OperationalMetricReportingProblemDetails.InvalidRequest();
        }
        catch (ProductionDayShiftRosterCoverageRequiredException)
        {
            return Results.Problem(statusCode: StatusCodes.Status409Conflict,
                title: "Historical production-day shift roster coverage required");
        }
    }

    internal static async Task<IResult> QueryHistoricalMachineAvailabilityLossAsync(
        HistoricalFactoryOeeRequest request,
        [FromServices] AvailabilityLossReportReader reader,
        CancellationToken cancellationToken)
    {
        try
        {
            if (request.Sources is null || request.Sources.Count is < 1 or > 3100 ||
                request.Sources.Any(x => x is null) ||
                request.Sources.Select(x => x.MachineId).Distinct().Count() > 100 ||
                request.Sources.Select(x => x.BusinessDate).Distinct().Count() > 31)
                return OperationalMetricReportingProblemDetails.InvalidRequest();

            var query = new ProductionDayShiftOperationalMetricQuery(
                request.Sources.Select(x => new ProductionDayShiftReportingSource(
                    new OperationalMetricReportingSource(new MachineId(x.MachineId),
                        new OperationalMetricProjectionProcessorId(x.ProcessorId)),
                    new ProductionDayId(new SiteId(x.SiteId), x.BusinessDate))),
                OperationalMetricEvaluationContextKey.Unpartitioned);
            var reports = await reader.ReadAsync(query, AvailabilityLossReportLevel.Machine, cancellationToken);
            if (reports.Count == 0)
                return Results.Problem(statusCode: StatusCodes.Status409Conflict,
                    title: "Historical production-day shift roster coverage required");
            return Results.Ok(reports.Select(x => new HistoricalAvailabilityLossResponse(
                x.SiteId.Value, x.MachineId?.Value, x.ProductionLineId?.Value, x.From, x.Through, x.ExpectedOccurrences, x.QualifiedOccurrences,
                x.Metrics.PlannedSeconds, x.Metrics.RunningSeconds, x.Metrics.NonRunningPlannedSeconds,
                x.Metrics.LossRatio, "machine-seconds", "selected-machines")).ToArray());
        }
        catch (ArgumentException)
        {
            return OperationalMetricReportingProblemDetails.InvalidRequest();
        }
        catch (ProductionDayShiftRosterCoverageRequiredException)
        {
            return Results.Problem(statusCode: StatusCodes.Status409Conflict,
                title: "Historical production-day shift roster coverage required");
        }
    }

    internal static async Task<IResult> QueryHistoricalLineAvailabilityLossAsync(
        HistoricalFactoryOeeRequest request,
        [FromServices] AvailabilityLossReportReader reader,
        CancellationToken cancellationToken)
    {
        try
        {
            if (request.Sources is null || request.Sources.Count is < 1 or > 3100 ||
                request.Sources.Any(x => x is null) ||
                request.Sources.Select(x => x.MachineId).Distinct().Count() > 100 ||
                request.Sources.Select(x => x.BusinessDate).Distinct().Count() > 31)
                return OperationalMetricReportingProblemDetails.InvalidRequest();

            var query = new ProductionDayShiftOperationalMetricQuery(
                request.Sources.Select(x => new ProductionDayShiftReportingSource(
                    new OperationalMetricReportingSource(new MachineId(x.MachineId),
                        new OperationalMetricProjectionProcessorId(x.ProcessorId)),
                    new ProductionDayId(new SiteId(x.SiteId), x.BusinessDate))),
                OperationalMetricEvaluationContextKey.Unpartitioned);
            var reports = await reader.ReadAsync(query, AvailabilityLossReportLevel.Line, cancellationToken);
            if (reports.Count == 0)
                return Results.Problem(statusCode: StatusCodes.Status409Conflict,
                    title: "Historical production-day shift roster coverage required");
            return Results.Ok(reports.Select(x => new HistoricalAvailabilityLossResponse(
                x.SiteId.Value, x.MachineId?.Value, x.ProductionLineId?.Value, x.From, x.Through, x.ExpectedOccurrences, x.QualifiedOccurrences,
                x.Metrics.PlannedSeconds, x.Metrics.RunningSeconds, x.Metrics.NonRunningPlannedSeconds,
                x.Metrics.LossRatio, "machine-seconds", "selected-machines")).ToArray());
        }
        catch (ArgumentException)
        {
            return OperationalMetricReportingProblemDetails.InvalidRequest();
        }
        catch (ProductionDayShiftRosterCoverageRequiredException)
        {
            return Results.Problem(statusCode: StatusCodes.Status409Conflict,
                title: "Historical production-day shift roster coverage required");
        }
    }

    internal static async Task<IResult> QueryHistoricalFactoryAvailabilityLossAsync(
        HistoricalFactoryOeeRequest request,
        [FromServices] AvailabilityLossReportReader reader,
        CancellationToken cancellationToken)
    {
        try
        {
            if (request.Sources is null || request.Sources.Count is < 1 or > 3100 ||
                request.Sources.Any(x => x is null) ||
                request.Sources.Select(x => x.MachineId).Distinct().Count() > 100 ||
                request.Sources.Select(x => x.BusinessDate).Distinct().Count() > 31)
                return OperationalMetricReportingProblemDetails.InvalidRequest();

            var query = new ProductionDayShiftOperationalMetricQuery(
                request.Sources.Select(x => new ProductionDayShiftReportingSource(
                    new OperationalMetricReportingSource(new MachineId(x.MachineId),
                        new OperationalMetricProjectionProcessorId(x.ProcessorId)),
                    new ProductionDayId(new SiteId(x.SiteId), x.BusinessDate))),
                OperationalMetricEvaluationContextKey.Unpartitioned);
            var reports = await reader.ReadAsync(query, AvailabilityLossReportLevel.Factory, cancellationToken);
            if (reports.Count == 0)
                return Results.Problem(statusCode: StatusCodes.Status409Conflict,
                    title: "Historical production-day shift roster coverage required");
            return Results.Ok(reports.Select(x => new HistoricalAvailabilityLossResponse(
                x.SiteId.Value, x.MachineId?.Value, x.ProductionLineId?.Value, x.From, x.Through, x.ExpectedOccurrences, x.QualifiedOccurrences,
                x.Metrics.PlannedSeconds, x.Metrics.RunningSeconds, x.Metrics.NonRunningPlannedSeconds,
                x.Metrics.LossRatio, "machine-seconds", "selected-machines")).ToArray());
        }
        catch (ArgumentException)
        {
            return OperationalMetricReportingProblemDetails.InvalidRequest();
        }
        catch (ProductionDayShiftRosterCoverageRequiredException)
        {
            return Results.Problem(statusCode: StatusCodes.Status409Conflict,
                title: "Historical production-day shift roster coverage required");
        }
    }

    internal static Task<IResult> QueryShiftsAsync(
        ShiftOperationalMetricQueryRequest request,
        [FromServices] IOperationalMetricQueryReader reader,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(reader);

        ShiftOperationalMetricReportQuery query;
        try
        {
            OperationalMetricHttpRequestValidator.Validate(request);
            query = OperationalMetricHttpMapper.ToQuery(request);
        }
        catch (ArgumentException)
        {
            return Task.FromResult(OperationalMetricReportingProblemDetails.InvalidRequest());
        }

        return OperationalMetricReportingProblemDetails.ExecuteAsync(
            token => reader.ReadAsync(query, token),
            cancellationToken);
    }

    internal static Task<IResult> QueryProductionDaysAsync(
        ProductionDayOperationalMetricQueryRequest request,
        [FromServices] IOperationalMetricQueryReader reader,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(reader);

        ProductionDayOperationalMetricReportQuery query;
        try
        {
            OperationalMetricHttpRequestValidator.Validate(request);
            query = OperationalMetricHttpMapper.ToQuery(request);
        }
        catch (ArgumentException)
        {
            return Task.FromResult(OperationalMetricReportingProblemDetails.InvalidRequest());
        }

        return OperationalMetricReportingProblemDetails.ExecuteAsync(
            token => reader.ReadAsync(query, token),
            cancellationToken);
    }

    internal static Task<IResult> QueryProductionDayShiftsAsync(
        ProductionDayShiftOperationalMetricQueryRequest request,
        [FromServices] IProductionDayShiftOperationalMetricQueryReader reader,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(reader);

        ProductionDayShiftOperationalMetricPageQuery query;
        try
        {
            OperationalMetricHttpRequestValidator.Validate(request);
            query = OperationalMetricHttpMapper.ToQuery(request);
        }
        catch (ArgumentException)
        {
            return Task.FromResult(OperationalMetricReportingProblemDetails.InvalidRequest());
        }

        return OperationalMetricReportingProblemDetails.ExecuteProductionDayShiftsAsync(
            token => reader.ReadAsync(query, token),
            cancellationToken);
    }
}
