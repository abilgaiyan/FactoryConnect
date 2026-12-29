using System.Security.Claims;
using FactoryConnect.Abstractions;
using FactoryConnect.Core.Machines;
using FactoryConnect.Core.Metrics;
using FactoryConnect.Api.Commissioning;
using FactoryConnect.Persistence.SqlServer;

namespace FactoryConnect.Api.Machines;

/// <summary>Local commissioning access to supervisor declarations; never publishes OEE.</summary>
public sealed record LocalSupervisorEntryCreateRequest(Guid EntryId, string ShiftScheduleAssignmentId,
    string ShiftId, DateTimeOffset ShiftStartsAtUtc, DateTimeOffset ShiftEndsAtUtc,
    string ProductionOrder, string PartNumber, string Operation, string? Note,
    long? GoodQuantity = null, long? RejectedQuantity = null);
public sealed record LocalSupervisorReviewRequest(Guid DecisionId, string Decision, string Reason);

public sealed record LocalSupervisorRevisionRequest(Guid RevisionId, Guid? ExpectedRevisionId, int RevisionNumber,
    string ProductionOrder, string PartNumber, string Operation, string? Note,
    long? GoodQuantity, long? RejectedQuantity, string CorrectionReason);

public static class SupervisorProductionEntryEndpoints
{
    private static readonly Action<ILogger, Guid, string, ulong, string, Exception?> LogDemoEvidenceReadFailure =
        LoggerMessage.Define<Guid, string, ulong, string>(LogLevel.Error,
            new EventId(1, "ApprovedDemoEvidenceReadFailure"),
            "Approved demo evidence read failed for machine {MachineId}, shift {ShiftId}, position {Position}, trace {TraceId}");

    public static IEndpointRouteBuilder MapSupervisorProductionEntryEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/api/supervisor/v1/machines/{machineId:guid}/shift-completion", ReadShiftCompletionAsync)
            .RequireMachineAccess().RequireAuthorization("OperationalRead").WithName("ReadShiftCompletion").WithGroupName("supervisor-local-v1");
        endpoints.MapPost("/api/supervisor/v1/machines/{machineId:guid}/shift-completion", AppendShiftCompletionAsync)
            .RequireMachineAccess().RequireAuthorization("SupervisorWrite").WithName("AppendShiftCompletion").WithGroupName("supervisor-local-v1");
        endpoints.MapGet("/api/supervisor/v1/machines/{machineId:guid}/shift-completion-readiness", ReadShiftCompletionReadinessAsync)
            .RequireMachineAccess().RequireAuthorization("OperationalRead").WithName("ReadShiftCompletionReadiness").WithGroupName("supervisor-local-v1");
        endpoints.MapGet("/api/supervisor/v1/machines/{machineId:guid}/entries", ReadAsync).RequireMachineAccess().RequireAuthorization("OperationalRead")
            .WithName("ReadSupervisorProductionEntries")
            .WithGroupName("supervisor-local-v1")
            .Produces<IReadOnlyList<SupervisorProductionEntryRecord>>()
            .ProducesProblem(403)
            .ProducesProblem(503);
        endpoints.MapGet("/api/supervisor/v1/machines/{machineId:guid}/declared-ideal-time", ReadDeclaredIdealTimeAsync)
            .RequireMachineAccess().RequireAuthorization("OperationalRead").WithName("ReadLocalDeclaredIdealTime")
            .WithGroupName("supervisor-local-v1");
        endpoints.MapGet("/api/supervisor/v1/machines/{machineId:guid}/accepted-ideal-time", ReadAcceptedIdealTimeAsync)
            .RequireMachineAccess().RequireAuthorization("OperationalRead").WithName("ReadLocalAcceptedIdealTime")
            .WithGroupName("supervisor-local-v1");
        endpoints.MapGet("/api/supervisor/v1/machines/{machineId:guid}/approved-demo-evidence", ReadApprovedDemoEvidenceAsync)
            .RequireMachineAccess().RequireAuthorization("OperationalRead").WithName("ReadApprovedDemoEvidence")
            .WithGroupName("supervisor-local-v1");
        endpoints.MapGet("/api/supervisor/v1/machines/{machineId:guid}/accepted-quality", ReadAcceptedQualityAsync)
            .RequireMachineAccess().RequireAuthorization("OperationalRead").WithName("ReadLocalAcceptedQuality")
            .WithGroupName("supervisor-local-v1");
        endpoints.MapPost("/api/supervisor/v1/machines/{machineId:guid}/entries", CreateAsync).RequireMachineAccess().RequireAuthorization("SupervisorWrite")
            .WithName("CreateLocalSupervisorProductionEntry")
            .WithGroupName("supervisor-local-v1")
            .Produces<SupervisorProductionEntryRecord>(201)
            .ProducesProblem(403)
            .ProducesProblem(409)
            .ProducesProblem(503);
        endpoints.MapGet("/api/supervisor/v1/machines/{machineId:guid}/reviews", ReadReviewsAsync).RequireMachineAccess().RequireAuthorization("OperationalRead")
            .WithName("ReadLocalSupervisorReviews")
            .WithGroupName("supervisor-local-v1");
        endpoints.MapPost("/api/supervisor/v1/machines/{machineId:guid}/entries/{entryId:guid}/review", ReviewAsync).RequireMachineAccess().RequireAuthorization("SupervisorWrite")
            .WithName("DecideLocalSupervisorReview")
            .WithGroupName("supervisor-local-v1");
        endpoints.MapGet("/api/supervisor/v1/machines/{machineId:guid}/entries/{entryId:guid}/revisions", ReadRevisionsAsync).RequireMachineAccess().RequireAuthorization("OperationalRead")
            .WithName("ReadLocalSupervisorRevisions").WithGroupName("supervisor-local-v1");
        endpoints.MapPost("/api/supervisor/v1/machines/{machineId:guid}/entries/{entryId:guid}/revisions", CreateRevisionAsync).RequireMachineAccess().RequireAuthorization("SupervisorWrite")
            .WithName("CreateLocalSupervisorRevision").WithGroupName("supervisor-local-v1");
        endpoints.MapGet("/api/supervisor/v1/machines/{machineId:guid}/revision-reviews", ReadRevisionReviewsAsync).RequireMachineAccess().RequireAuthorization("OperationalRead")
            .WithName("ReadLocalRevisionReviews").WithGroupName("supervisor-local-v1");
        endpoints.MapPost("/api/supervisor/v1/machines/{machineId:guid}/revisions/{revisionId:guid}/review", ReviewRevisionAsync).RequireMachineAccess().RequireAuthorization("SupervisorWrite")
            .WithName("DecideLocalRevisionReview").WithGroupName("supervisor-local-v1");
        endpoints.MapGet("/api/supervisor/v1/machines/{machineId:guid}/downtime-reviews", ReadDowntimeReviewsAsync).RequireMachineAccess().RequireAuthorization("OperationalRead")
            .WithName("ReadLocalSupervisorDowntimeReviews")
            .WithGroupName("supervisor-local-v1");
        endpoints.MapPost("/api/supervisor/v1/machines/{machineId:guid}/downtime-explanations/{explanationId:guid}/review", ReviewDowntimeExplanationAsync).RequireMachineAccess().RequireAuthorization("SupervisorWrite")
            .WithName("ReviewLocalSupervisorDowntimeExplanation")
            .WithGroupName("supervisor-local-v1");
        endpoints.MapPost("/api/supervisor/v1/machines/{machineId:guid}/downtime-explanations", CreateDowntimeExplanationAsync).RequireMachineAccess().RequireAuthorization("SupervisorWrite")
            .WithName("CreateLocalSupervisorDowntimeExplanation")
            .WithGroupName("supervisor-local-v1");
        endpoints.MapGet("/api/supervisor/v1/machines/{machineId:guid}/downtime-explanations",
            ReadDowntimeExplanationsAsync).RequireMachineAccess().RequireAuthorization("OperationalRead")
            .WithName("ReadLocalSupervisorDowntimeExplanations")
            .WithGroupName("supervisor-local-v1");
        endpoints.MapGet("/api/supervisor/v1/downtime-reasons", ReadDowntimeReasonsAsync).RequireAuthorization("OperationalRead")
            .WithName("ReadLocalSupervisorDowntimeReasons")
            .WithGroupName("supervisor-local-v1");
        endpoints.MapGet("/api/supervisor/v1/downtime-reasons/all", ReadAllDowntimeReasonsAsync).RequireAuthorization("OperationalRead")
            .WithName("ReadAllLocalDowntimeReasons").WithGroupName("supervisor-local-v1");
        endpoints.MapPut("/api/supervisor/v1/downtime-reasons/{reasonCode}", UpsertDowntimeReasonAsync).RequireAuthorization("AdministratorWrite")
            .WithName("UpsertLocalDowntimeReason").WithGroupName("supervisor-local-v1");
        endpoints.MapPost("/api/supervisor/v1/machines/{machineId:guid}/entries/{entryId:guid}/qualify", QualifyAsync)
            .RequireMachineAccess().RequireAuthorization("AdministratorWrite").WithName("QualifySupervisorRevision")
            .WithGroupName("supervisor-local-v1");
        endpoints.MapPost("/api/supervisor/v1/machines/{machineId:guid}/qualification-receipts/{receiptId:guid}/verify", VerifyQualificationAsync)
            .RequireMachineAccess().RequireAuthorization("AdministratorWrite").WithName("VerifySupervisorQualification")
            .WithGroupName("supervisor-local-v1");
        endpoints.MapPost("/api/supervisor/v1/machines/{machineId:guid}/qualification-receipts/{receiptId:guid}/publish", PublishQualificationAsync)
            .RequireMachineAccess().RequireAuthorization("AdministratorWrite").WithName("PublishVerifiedSupervisorProduction")
            .WithGroupName("supervisor-local-v1");
        return endpoints;
    }

    private static async Task<IResult> ReadShiftCompletionAsync(Guid machineId, string assignmentId,
        string shiftId, DateTimeOffset shiftStartsAtUtc, DateTimeOffset shiftEndsAtUtc, int? beforeRevision,
        HttpContext context, IConfiguration configuration, CancellationToken cancellationToken)
    {
        if (!SupervisorOperationalAccess.Allows(context, configuration))
            return Results.Problem(statusCode: 403, title: "Local commissioning access required");
        var connectionString = configuration["Commissioning:ReadOnlyConnectionString"];
        if (string.IsNullOrWhiteSpace(connectionString))
            return Results.Problem(statusCode: 503, title: "Commissioning SQL reader not configured");
        try
        {
            var history = await new SqlServerSupervisorShiftCompletionStore(connectionString)
                .ReadAsync(machineId, assignmentId, shiftId, shiftStartsAtUtc, shiftEndsAtUtc, beforeRevision, cancellationToken);
            return Results.Ok(new { machineId, assignmentId, shiftId, shiftStartsAtUtc, shiftEndsAtUtc,
                history.Current, history.Items, history.HasMore });
        }
        catch (ArgumentException)
        {
            return Results.BadRequest(new { reason = "InvalidShiftCompletionScope" });
        }
        catch (Exception ex) when (ex is Microsoft.Data.SqlClient.SqlException or InvalidOperationException)
        {
            return Results.Problem(statusCode: 503, title: "Shift completion history unavailable");
        }
    }

    public sealed record ShiftCompletionRequest(Guid CompletionRevisionId, Guid? ExpectedHeadRevisionId,
        string ShiftScheduleAssignmentId, string ShiftId, DateTimeOffset ShiftStartsAtUtc,
        DateTimeOffset ShiftEndsAtUtc, int RevisionNumber, bool IsCompleted, string? Reason);

    private static async Task<IResult> AppendShiftCompletionAsync(Guid machineId, ShiftCompletionRequest request,
        HttpContext context, IConfiguration configuration, CancellationToken cancellationToken)
    {
        if (context.Request.Headers["X-FC-Request"] != "shift-completion")
            return Results.BadRequest(new { reason = "MissingRequestProtection" });
        var actor = context.User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!SupervisorOperationalAccess.Allows(context, configuration) ||
            !SupervisorLocalWriteConfiguration.IsEnabled(configuration, "SupervisorLocalEntry") ||
            context.User.Identity?.IsAuthenticated != true || string.IsNullOrWhiteSpace(actor) || actor.Length > 200)
            return Results.Problem(statusCode: 403, title: "Local supervisor write authority required");
        var connectionString = SupervisorLocalWriteConfiguration.ConnectionString(configuration, "SupervisorLocalEntry");
        if (string.IsNullOrWhiteSpace(connectionString))
            return Results.Problem(statusCode: 503, title: "Local supervisor writer not configured");
        try
        {
            var revision = new SupervisorShiftCompletionRevision(request.CompletionRevisionId, machineId,
                request.ShiftScheduleAssignmentId, request.ShiftId, request.ShiftStartsAtUtc, request.ShiftEndsAtUtc,
                request.RevisionNumber, request.IsCompleted, actor, request.Reason);
            var inserted = await new SqlServerSupervisorShiftCompletionStore(connectionString)
                .AppendAsync(revision, request.ExpectedHeadRevisionId, cancellationToken);
            var publicationStatus = "not-requested";
            if (request.IsCompleted && configuration.GetValue<bool>("SupervisorAuthoritativeProduction:EnableWrites"))
            {
                // Completion is already durable. Retrying the same request retries publication
                // without appending another completion or inventing verification evidence.
                try
                {
                    var published = await new SqlServerSupervisorAuthoritativePublicationWriter(connectionString)
                        .PublishAsync(request.CompletionRevisionId, cancellationToken);
                    publicationStatus = published ? "published" : "held";
                }
                catch (Microsoft.Data.SqlClient.SqlException)
                {
                    publicationStatus = "pending";
                }
            }
            return Results.Ok(new { request.CompletionRevisionId, alreadyExists = !inserted, publicationStatus });
        }
        catch (ArgumentException)
        {
            return Results.BadRequest(new { reason = "InvalidShiftCompletionRevision" });
        }
        catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is 51120 or 51121 or 51122 or 51123)
        {
            return Results.Problem(statusCode: 409, title: "Shift completion conflicts with current scope or revision");
        }
        catch (InvalidOperationException)
        {
            return Results.Problem(statusCode: 409, title: "Shift completion readiness not established");
        }
        catch (Microsoft.Data.SqlClient.SqlException)
        {
            return Results.Problem(statusCode: 503, title: "Shift completion SQL unavailable");
        }
    }

    public sealed record PublicationRequest(Guid VerificationId, Guid PublicationId, bool PublicationConfirmed = false);

    private static async Task<IResult> PublishQualificationAsync(Guid machineId, Guid receiptId,
        PublicationRequest request, HttpContext context, IConfiguration configuration, CancellationToken cancellationToken)
    {
        if (context.Request.Headers["X-FC-Request"] != "publish-production")
            return Results.BadRequest(new { reason = "MissingRequestProtection" });
        var actor = context.User.FindFirstValue(ClaimTypes.NameIdentifier);
        var qualifier = configuration["SupervisorQualification:AuthorizedActor"];
        var verifier = configuration["SupervisorVerification:AuthorizedActor"];
        if (!CommissioningAccess.Allows(context, configuration) ||
            !configuration.GetValue<bool>("SupervisorPublication:EnableWrites") ||
            context.User.Identity?.IsAuthenticated != true ||
            string.IsNullOrWhiteSpace(actor) || actor.Length > 200 ||
            string.IsNullOrWhiteSpace(qualifier) || qualifier.Length > 200 ||
            string.IsNullOrWhiteSpace(verifier) || verifier.Length > 200 ||
            string.Equals(qualifier, verifier, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(actor, verifier, StringComparison.Ordinal) ||
            !string.Equals(actor, configuration["SupervisorPublication:AuthorizedActor"], StringComparison.Ordinal))
            return Results.Problem(statusCode: 403, title: "Explicit verified publication authority required");
        if (!request.PublicationConfirmed)
            return Results.BadRequest(new { reason = "ExplicitPublicationConfirmationRequired" });
        if (machineId == Guid.Empty)
            return Results.BadRequest(new { reason = "InvalidMachineIdentity" });
        var connectionString = configuration["SupervisorPublication:WriteConnectionString"];
        if (string.IsNullOrWhiteSpace(connectionString))
            return Results.Problem(statusCode: 503, title: "Publication writer not configured");
        try
        {
            var inserted = await new SqlServerVerifiedSupervisorPublicationWriter(connectionString)
                .PublishAsync(receiptId, request.VerificationId, request.PublicationId,
                    machineId, qualifier, verifier, cancellationToken);
            return inserted ? Results.Ok(new { request.PublicationId }) :
                Results.Problem(statusCode: 409, title: "Receipt not eligible for publication");
        }
        catch (ArgumentException)
        {
            return Results.BadRequest(new { reason = "InvalidPublication" });
        }
        catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number is 51038 or 51039 or 51040 or 51041)
        {
            return Results.Problem(statusCode: 409, title: "Publication conflicts with accepted evidence");
        }
        catch (Microsoft.Data.SqlClient.SqlException)
        {
            return Results.Problem(statusCode: 503, title: "Publication SQL unavailable");
        }
    }

    public sealed record VerificationRequest(Guid VerificationId, long VerifiedQuantity, string PopulationKey,
        bool CompleteCoverageConfirmed, bool PopulationReconciled, bool OriginalDeclaration = false);

    private static async Task<IResult> VerifyQualificationAsync(Guid machineId, Guid receiptId,
        VerificationRequest request, HttpContext context, IConfiguration configuration, CancellationToken cancellationToken)
    {
        if (context.Request.Headers["X-FC-Request"] != "verify-production")
            return Results.BadRequest(new { reason = "MissingRequestProtection" });
        var actor = context.User.FindFirstValue(ClaimTypes.NameIdentifier);
        var qualifier = configuration["SupervisorQualification:AuthorizedActor"];
        if (!CommissioningAccess.Allows(context, configuration) ||
            !configuration.GetValue<bool>("SupervisorVerification:EnableWrites") ||
            context.User.Identity?.IsAuthenticated != true ||
            string.IsNullOrWhiteSpace(actor) || actor.Length > 200 ||
            string.IsNullOrWhiteSpace(qualifier) ||
            string.Equals(actor, qualifier, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(actor, configuration["SupervisorVerification:AuthorizedActor"], StringComparison.Ordinal))
            return Results.Problem(statusCode: 403, title: "Explicit independent verification authority required");
        if (machineId == Guid.Empty || !request.CompleteCoverageConfirmed || !request.PopulationReconciled)
            return Results.BadRequest(new { reason = "CompleteCoverageAndReconciliationRequired" });
        var connectionString = configuration["SupervisorVerification:WriteConnectionString"];
        if (string.IsNullOrWhiteSpace(connectionString))
            return Results.Problem(statusCode: 503, title: "Verification writer not configured");
        try
        {
            var writer = new SqlServerSupervisorVerificationWriter(connectionString);
            var inserted = request.OriginalDeclaration
                ? await writer.VerifyOriginalAsync(receiptId, request.VerificationId, request.VerifiedQuantity,
                    request.PopulationKey, actor, machineId, actor, cancellationToken)
                : await writer.VerifyAsync(receiptId, request.VerificationId, request.VerifiedQuantity,
                    request.PopulationKey, actor, machineId, actor, cancellationToken);
            return inserted ? Results.Ok(new { request.VerificationId }) :
                Results.Problem(statusCode: 409, title: "Receipt not eligible for verification");
        }
        catch (ArgumentException)
        {
            return Results.BadRequest(new { reason = "InvalidVerification" });
        }
        catch (Microsoft.Data.SqlClient.SqlException)
        {
            return Results.Problem(statusCode: 503, title: "Verification SQL unavailable");
        }
    }

    public sealed record QualificationRequest(Guid RevisionId, Guid ReceiptId, string PopulationKey,
        bool PopulationReconciled, bool OriginalDeclaration = false);

    private static async Task<IResult> QualifyAsync(Guid machineId, Guid entryId, QualificationRequest request,
        HttpContext context, IConfiguration configuration, CancellationToken cancellationToken)
    {
        if (context.Request.Headers["X-FC-Request"] != "qualify-production")
            return Results.BadRequest(new { reason = "MissingRequestProtection" });
        var actor = context.User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!CommissioningAccess.Allows(context, configuration) ||
            !configuration.GetValue<bool>("SupervisorQualification:EnableWrites") ||
            context.User.Identity?.IsAuthenticated != true ||
            string.IsNullOrWhiteSpace(actor) || actor.Length > 200 ||
            !string.Equals(actor, configuration["SupervisorQualification:AuthorizedActor"], StringComparison.Ordinal))
            return Results.Problem(statusCode: 403, title: "Explicit qualification authority required");
        if (machineId == Guid.Empty || !request.PopulationReconciled)
            return Results.BadRequest(new { reason = "PopulationReconciliationRequired" });
        var connectionString = configuration["SupervisorQualification:WriteConnectionString"];
        if (string.IsNullOrWhiteSpace(connectionString))
            return Results.Problem(statusCode: 503, title: "Qualification writer not configured");
        try
        {
            if (request.OriginalDeclaration && request.RevisionId != Guid.Empty)
                return Results.BadRequest(new { reason = "OriginalDeclarationCannotSpecifyRevision" });
            var writer = new SqlServerSupervisorQualificationWriter(connectionString);
            var inserted = request.OriginalDeclaration
                ? await writer.QualifyOriginalAsync(entryId, request.ReceiptId, request.PopulationKey,
                    actor, machineId, actor, cancellationToken)
                : await writer.QualifyAsync(entryId, request.RevisionId, request.ReceiptId, request.PopulationKey,
                    actor, machineId, actor, cancellationToken);
            return inserted ? Results.Ok(new { request.ReceiptId }) :
                Results.Problem(statusCode: 409, title: "Revision not eligible for qualification");
        }
        catch (ArgumentException)
        {
            return Results.BadRequest(new { reason = "InvalidQualification" });
        }
        catch (Microsoft.Data.SqlClient.SqlException)
        {
            return Results.Problem(statusCode: 503, title: "Qualification SQL unavailable");
        }
    }

    public sealed record LocalDowntimeReasonRequest(string DisplayName, string? Description, bool IsActive);

    private static async Task<IResult> ReadAllDowntimeReasonsAsync(
        HttpContext context, IConfiguration configuration, CancellationToken cancellationToken)
    {
        if (!SupervisorOperationalAccess.Allows(context, configuration))
            return Results.Problem(statusCode: 403, title: "Local commissioning access required");
        var connectionString = configuration["Commissioning:ReadOnlyConnectionString"];
        if (string.IsNullOrWhiteSpace(connectionString))
            return Results.Problem(statusCode: 503, title: "Commissioning SQL reader not configured");
        try
        {
            return Results.Ok(await new SqlServerSupervisorDowntimeReasonStore(connectionString)
                .ListAsync(activeOnly: false, cancellationToken: cancellationToken));
        }
        catch (Microsoft.Data.SqlClient.SqlException)
        {
            return Results.Problem(statusCode: 503, title: "Downtime reason catalog unavailable");
        }
    }

    private static async Task<IResult> UpsertDowntimeReasonAsync(
        string reasonCode, LocalDowntimeReasonRequest request,
        HttpContext context, IConfiguration configuration, TimeProvider clock,
        CancellationToken cancellationToken)
    {
        if (!SupervisorOperationalAccess.Allows(context, configuration) ||
            !SupervisorLocalWriteConfiguration.IsEnabled(configuration, "SupervisorLocalDowntimeReasons"))
            return Results.Problem(statusCode: 403, title: "Local downtime reason administration disabled");
        var connectionString = SupervisorLocalWriteConfiguration.ConnectionString(configuration, "SupervisorLocalDowntimeReasons");
        if (string.IsNullOrWhiteSpace(connectionString))
            return Results.Problem(statusCode: 503, title: "Local downtime reason writer not configured");
        try
        {
            var reason = new SupervisorDowntimeReasonRecord(reasonCode, request.DisplayName,
                request.Description, request.IsActive);
            await new SqlServerSupervisorDowntimeReasonStore(connectionString)
                .UpsertAsync(reason, clock.GetUtcNow(), cancellationToken);
            return Results.Ok(reason);
        }
        catch (ArgumentException)
        {
            return Results.BadRequest(new { reason = "InvalidDowntimeReason" });
        }
        catch (Microsoft.Data.SqlClient.SqlException)
        {
            return Results.Problem(statusCode: 503, title: "Downtime reason catalog write unavailable");
        }
    }

    private static async Task<IResult> ReadDowntimeReasonsAsync(
        HttpContext context, IConfiguration configuration, CancellationToken cancellationToken)
    {
        if (!SupervisorOperationalAccess.Allows(context, configuration))
            return Results.Problem(statusCode: 403, title: "Local commissioning access required");
        var connectionString = configuration["Commissioning:ReadOnlyConnectionString"];
        if (string.IsNullOrWhiteSpace(connectionString))
            return Results.Problem(statusCode: 503, title: "Commissioning SQL reader not configured");
        try
        {
            return Results.Ok(await new SqlServerSupervisorDowntimeReasonStore(connectionString)
                .ListAsync(cancellationToken: cancellationToken));
        }
        catch (Microsoft.Data.SqlClient.SqlException)
        {
            return Results.Problem(statusCode: 503, title: "Local downtime reason SQL unavailable");
        }
    }


    private static async Task<IResult> CreateAsync(
        Guid machineId, LocalSupervisorEntryCreateRequest request,
        HttpContext context, IConfiguration configuration, TimeProvider clock,
        CancellationToken cancellationToken)
    {
        // Deliberately restricted to an explicitly enabled local commissioning session.
        // This is not a factory-network or authenticated supervisor write endpoint.
        if (!SupervisorOperationalAccess.Allows(context, configuration) ||
            !SupervisorLocalWriteConfiguration.IsEnabled(configuration, "SupervisorLocalEntry"))
            return Results.Problem(statusCode: 403, title: "Local supervisor writes are disabled");

        var actor = context.User.FindFirstValue(ClaimTypes.NameIdentifier);
        var connectionString = SupervisorLocalWriteConfiguration.ConnectionString(configuration, "SupervisorLocalEntry");
        if (string.IsNullOrWhiteSpace(actor) || actor.Length > 200 ||
            string.IsNullOrWhiteSpace(connectionString))
            return Results.Problem(statusCode: 503, title: "Local supervisor writer not configured");

        if (machineId == Guid.Empty || request.EntryId == Guid.Empty ||
            request.ShiftStartsAtUtc.Offset != TimeSpan.Zero ||
            request.ShiftEndsAtUtc.Offset != TimeSpan.Zero ||
            request.ShiftEndsAtUtc <= request.ShiftStartsAtUtc ||
            request.ShiftEndsAtUtc - request.ShiftStartsAtUtc > TimeSpan.FromHours(24))
            return Results.BadRequest(new { reason = "InvalidEntryIdentityOrUtcShift" });

        var entry = new SupervisorProductionEntryRecord(request.EntryId, machineId,
            request.ShiftScheduleAssignmentId, request.ShiftId,
            request.ShiftStartsAtUtc, request.ShiftEndsAtUtc,
            request.ProductionOrder, request.PartNumber, request.Operation,
            request.Note, actor, clock.GetUtcNow(), request.GoodQuantity, request.RejectedQuantity);
        try
        {
            var inserted = await new SqlServerSupervisorProductionEntryWriter(connectionString)
                .AppendAsync(entry, cancellationToken);
            if (inserted)
                return Results.Created($"/api/supervisor/v1/machines/{machineId:D}/entries", entry);

            // The original timestamp remains durable in SQL; do not fabricate it.
            return Results.Ok(new { entryId = request.EntryId, alreadyExists = true });
        }
        catch (ArgumentException)
        {
            return Results.BadRequest(new { reason = "InvalidSupervisorEntry" });
        }
        catch (Microsoft.Data.SqlClient.SqlException exception) when (exception.Number is 51024 or 51025)
        {
            return Results.Problem(statusCode: 409, title: "Supervisor entry conflicts with roster or existing entry");
        }
        catch (Microsoft.Data.SqlClient.SqlException)
        {
            return Results.Problem(statusCode: 503, title: "Supervisor entry SQL write unavailable");
        }
    }

    private static async Task<IResult> ReadApprovedDemoEvidenceAsync(
        Guid machineId, string assignmentId, string shiftId,
        DateTimeOffset shiftStartsAtUtc, DateTimeOffset shiftEndsAtUtc,
        string siteId, string processorId, ulong position,
        HttpContext context, IConfiguration configuration, ILoggerFactory loggerFactory, CancellationToken cancellationToken)
    {
        if (!SupervisorOperationalAccess.Allows(context, configuration))
            return Results.Problem(statusCode: 403, title: "Local commissioning access required");
        if (string.IsNullOrWhiteSpace(siteId) || string.IsNullOrWhiteSpace(processorId) || position == 0 || machineId == Guid.Empty || string.IsNullOrWhiteSpace(assignmentId) || assignmentId.Length > 200 ||
            string.IsNullOrWhiteSpace(shiftId) || shiftId.Length > 200 ||
            shiftStartsAtUtc.Offset != TimeSpan.Zero || shiftEndsAtUtc.Offset != TimeSpan.Zero ||
            shiftStartsAtUtc >= shiftEndsAtUtc || shiftEndsAtUtc - shiftStartsAtUtc > TimeSpan.FromDays(1))
            return Results.BadRequest(new { reason = "InvalidExactShift" });
        var connectionString = configuration["Commissioning:ReadOnlyConnectionString"];
        if (string.IsNullOrWhiteSpace(connectionString))
            return Results.Problem(statusCode: 503, title: "Commissioning SQL reader not configured");
        try
        {
            var completed = await new SqlServerCompletedShiftIdealTimeReader(connectionString)
                .ReadForShiftAsync(machineId, assignmentId, shiftId, shiftStartsAtUtc, shiftEndsAtUtc, cancellationToken);
            var result = completed is null
                ? await new SqlServerSupervisorApprovedDemoEvidenceReader(connectionString)
                    .ReadAsync(machineId, assignmentId, shiftId, shiftStartsAtUtc, shiftEndsAtUtc, cancellationToken)
                : null;
            if (completed is null && result is null)
                return Results.Ok(new { status = "approved-demo-evidence-unavailable" });
            var machine = new MachineId(machineId);
            var processor = new MetricAggregationProcessorId(processorId);
            var revision = new MetricAggregationCheckpoint(processor, MetricInputStreamId.ForMachine(machine), new MetricInputPosition(position));
            var shift = new ShiftOccurrenceId(new SiteId(siteId), new ShiftScheduleAssignmentId(assignmentId),
                new ShiftId(shiftId), shiftStartsAtUtc, shiftEndsAtUtc);
            var key = new OperationalMetricEvaluationKey(machine, new OperationalMetricPeriodId.Shift(shift),
                BuiltInOperationalMetricDefinitions.AvailabilityId, OperationalMetricEvaluationContextKey.Unpartitioned);
            var time = await new SqlServerSupervisorDemoTimeReader(connectionString)
                .ReadAsync(key, processor, revision, cancellationToken);
            if (completed is not null)
                return Results.Ok(new { status = "supervisor-approved-demo-evidence", evidence = completed,
                    evidenceSource = "completed-publication", time.ActualProductionSeconds, time.PlannedOperatingSeconds });
            return Results.Ok(new { status = "supervisor-approved-demo-evidence", evidence = result,
                evidenceSource = "approved-entry-preview", time.ActualProductionSeconds, time.PlannedOperatingSeconds });
        }
        catch (ArgumentException)
        {
            return Results.BadRequest(new { reason = "InvalidExactShift" });
        }
        catch (Exception ex) when (ex is Microsoft.Data.SqlClient.SqlException or InvalidOperationException)
        {
            LogDemoEvidenceReadFailure(loggerFactory.CreateLogger("FactoryConnect.SupervisorDemo"),
                machineId, shiftId, position, context.TraceIdentifier, ex);
            return Results.Problem(statusCode: 503, title: "Approved demo evidence unavailable");
        }
    }

    private static async Task<IResult> ReadAcceptedQualityAsync(
        Guid machineId, string assignmentId, string shiftId,
        DateTimeOffset shiftStartsAtUtc, DateTimeOffset shiftEndsAtUtc,
        HttpContext context, IConfiguration configuration, CancellationToken cancellationToken)
    {
        if (!SupervisorOperationalAccess.Allows(context, configuration))
            return Results.Problem(statusCode: 403, title: "Local commissioning access required");
        if (machineId == Guid.Empty || string.IsNullOrWhiteSpace(assignmentId) || assignmentId.Length > 200 ||
            string.IsNullOrWhiteSpace(shiftId) || shiftId.Length > 200 ||
            shiftStartsAtUtc.Offset != TimeSpan.Zero || shiftEndsAtUtc.Offset != TimeSpan.Zero ||
            shiftStartsAtUtc >= shiftEndsAtUtc || shiftEndsAtUtc - shiftStartsAtUtc > TimeSpan.FromDays(1))
            return Results.BadRequest(new { reason = "InvalidExactShift" });
        var connectionString = configuration["Commissioning:ReadOnlyConnectionString"];
        if (string.IsNullOrWhiteSpace(connectionString))
            return Results.Problem(statusCode: 503, title: "Commissioning SQL reader not configured");
        try
        {
            var result = await new SqlServerAcceptedShiftQualityReader(connectionString)
                .ReadForShiftAsync(machineId, assignmentId, shiftId, shiftStartsAtUtc, shiftEndsAtUtc, cancellationToken);
            return result is null ? Results.Ok(new { status = "quality-unavailable" }) : Results.Ok(result);
        }
        catch (ArgumentException)
        {
            return Results.BadRequest(new { reason = "InvalidExactShift" });
        }
        catch (Exception ex) when (ex is Microsoft.Data.SqlClient.SqlException or InvalidOperationException)
        {
            return Results.Problem(statusCode: 503, title: "Accepted quality evidence unavailable");
        }
    }

    private static async Task<IResult> ReadAcceptedIdealTimeAsync(
        Guid machineId, string assignmentId, string shiftId,
        DateTimeOffset shiftStartsAtUtc, DateTimeOffset shiftEndsAtUtc,
        HttpContext context, IConfiguration configuration, CancellationToken cancellationToken)
    {
        if (!SupervisorOperationalAccess.Allows(context, configuration))
            return Results.Problem(statusCode: 403, title: "Local commissioning access required");
        if (machineId == Guid.Empty || string.IsNullOrWhiteSpace(assignmentId) || assignmentId.Length > 200 ||
            string.IsNullOrWhiteSpace(shiftId) || shiftId.Length > 200 ||
            shiftStartsAtUtc.Offset != TimeSpan.Zero || shiftEndsAtUtc.Offset != TimeSpan.Zero ||
            shiftStartsAtUtc >= shiftEndsAtUtc || shiftEndsAtUtc - shiftStartsAtUtc > TimeSpan.FromDays(1))
            return Results.BadRequest(new { reason = "InvalidExactShift" });
        var connectionString = configuration["Commissioning:ReadOnlyConnectionString"];
        if (string.IsNullOrWhiteSpace(connectionString))
            return Results.Problem(statusCode: 503, title: "Commissioning SQL reader not configured");
        try
        {
            var result = await new SqlServerSupervisorAcceptedIdealTimeReader(connectionString)
                .ReadAsync(machineId, assignmentId, shiftId, shiftStartsAtUtc, shiftEndsAtUtc, cancellationToken);
            return Results.Ok(result);
        }
        catch (ArgumentException)
        {
            return Results.BadRequest(new { reason = "InvalidExactShift" });
        }
        catch (Exception ex) when (ex is Microsoft.Data.SqlClient.SqlException or InvalidOperationException)
        {
            return Results.Problem(statusCode: 503, title: "Accepted ideal time evidence unavailable");
        }
    }

    private static async Task<IResult> ReadDeclaredIdealTimeAsync(
        Guid machineId, string assignmentId, string shiftId,
        DateTimeOffset shiftStartsAtUtc, DateTimeOffset shiftEndsAtUtc,
        HttpContext context, IConfiguration configuration, CancellationToken cancellationToken)
    {
        if (!SupervisorOperationalAccess.Allows(context, configuration))
            return Results.Problem(statusCode: 403, title: "Local commissioning access required");
        if (machineId == Guid.Empty || string.IsNullOrWhiteSpace(assignmentId) || assignmentId.Length > 200 ||
            string.IsNullOrWhiteSpace(shiftId) || shiftId.Length > 200 ||
            shiftStartsAtUtc.Offset != TimeSpan.Zero || shiftEndsAtUtc.Offset != TimeSpan.Zero ||
            shiftStartsAtUtc >= shiftEndsAtUtc || shiftEndsAtUtc - shiftStartsAtUtc > TimeSpan.FromDays(1))
            return Results.BadRequest(new { reason = "InvalidExactShift" });
        var connectionString = configuration["Commissioning:ReadOnlyConnectionString"];
        if (string.IsNullOrWhiteSpace(connectionString))
            return Results.Problem(statusCode: 503, title: "Commissioning SQL reader not configured");
        try
        {
            var entries = await new SqlServerSupervisorProductionEntryReader(connectionString)
                .ListAsync(machineId, shiftStartsAtUtc, shiftEndsAtUtc, limit: 100, cancellationToken: cancellationToken);
            var cycles = await new SqlServerSupervisorShiftIdealCycleStore(connectionString)
                .ListAsync(machineId, assignmentId, shiftStartsAtUtc, shiftEndsAtUtc, cancellationToken);
            return Results.Ok(new
            {
                status = "original-declarations-only",
                potentiallyTruncated = entries.Count == 100,
                items = entries.Where(e => e.ShiftScheduleAssignmentId == assignmentId && e.ShiftId == shiftId)
                    .Select(e => SupervisorDeclaredIdealTime.Calculate(e, cycles)).ToArray()
            });
        }
        catch (Microsoft.Data.SqlClient.SqlException)
        {
            return Results.Problem(statusCode: 503, title: "Declared ideal time SQL read unavailable");
        }
    }

    private static async Task<IResult> ReadShiftCompletionReadinessAsync(Guid machineId,
        string assignmentId, string shiftId, DateTimeOffset shiftStartsAtUtc, DateTimeOffset shiftEndsAtUtc,
        HttpContext context, IConfiguration configuration, TimeProvider clock, CancellationToken cancellationToken)
    {
        if (!SupervisorOperationalAccess.Allows(context, configuration))
            return Results.Problem(statusCode: 403, title: "Local commissioning access required");
        if (machineId == Guid.Empty || string.IsNullOrWhiteSpace(assignmentId) || assignmentId.Length > 200 ||
            string.IsNullOrWhiteSpace(shiftId) || shiftId.Length > 200 ||
            shiftStartsAtUtc.Offset != TimeSpan.Zero || shiftEndsAtUtc.Offset != TimeSpan.Zero ||
            shiftStartsAtUtc >= shiftEndsAtUtc || shiftEndsAtUtc - shiftStartsAtUtc > TimeSpan.FromDays(1))
            return Results.BadRequest(new { reason = "InvalidExactShift" });
        var now = clock.GetUtcNow();
        var connectionString = configuration["Commissioning:ReadOnlyConnectionString"];
        if (string.IsNullOrWhiteSpace(connectionString))
            return Results.Problem(statusCode: 503, title: "Commissioning SQL reader not configured");
        try
        {
            var ended = shiftEndsAtUtc <= now;
            var reviews = await new SqlServerSupervisorShiftReviewReadinessReader(connectionString)
                .ReadAsync(machineId, assignmentId, shiftId, shiftStartsAtUtc, shiftEndsAtUtc, cancellationToken);
            var evidence = ended ? await new SqlServerSupervisorApprovedDemoEvidenceReader(connectionString)
                .ReadAsync(machineId, assignmentId, shiftId, shiftStartsAtUtc, shiftEndsAtUtc, cancellationToken) : null;
            var cycles = await new SqlServerSupervisorShiftIdealCycleStore(connectionString)
                .ListApplicableAsync(machineId, assignmentId, shiftStartsAtUtc, shiftEndsAtUtc, shiftId, now, cancellationToken);
            var currentTarget = await new SqlServerSupervisorShiftTargetStore(connectionString)
                .ReadCurrentAsync(machineId, assignmentId, shiftStartsAtUtc, shiftEndsAtUtc, shiftId, now, cancellationToken);
            var currentCycles = cycles.Where(c => c.ShiftId == shiftId && c.ShiftScheduleAssignmentId == assignmentId && c.RecordedAtUtc <= now)
                .GroupBy(c => (c.ProductionOrder, c.PartNumber, c.Operation))
                .Select(g => g.OrderByDescending(c => c.RevisionNumber).First()).ToArray();
            var reviewedIds = await new SqlServerSupervisorCycleReviewStore(connectionString)
                .ReadReviewedCycleIdsAsync(currentCycles.Select(c => c.CycleRevisionId).ToArray(), now, cancellationToken);
            return Results.Ok(new { machineId, assignmentId, shiftId, shiftStartsAtUtc, shiftEndsAtUtc,
                currentCycleCount = currentCycles.Length,
                unreviewedCurrentCycleCount = currentCycles.Count(c => !reviewedIds.Contains(c.CycleRevisionId)),
                currentTarget = currentTarget is null ? null : new { currentTarget.TargetRevisionId, currentTarget.RevisionNumber, currentTarget.TargetQuantity, currentTarget.QuantityUnit },
                checkedAtUtc = now, scheduledShiftEnded = ended,
                productionReviews = reviews,
                approvedSingleDeclaration = evidence is not null,
                effectiveIdealCycleSeconds = evidence?.IdealCycleSeconds,
                cycleSource = evidence?.CycleSource,
                completionEligibilityEstablished = false });
        }
        catch (Exception ex) when (ex is Microsoft.Data.SqlClient.SqlException or InvalidOperationException or ArgumentException)
        {
            return Results.Problem(statusCode: 503, title: "Shift readiness evidence unavailable");
        }
    }

    private static async Task<IResult> ReadAsync(
        Guid machineId, DateTimeOffset shiftStartsAtUtc, DateTimeOffset shiftEndsAtUtc,
        HttpContext context, IConfiguration configuration, CancellationToken cancellationToken)
    {
        // No authenticated supervisor access model exists in V1 yet. Keep this local-only.
        if (!SupervisorOperationalAccess.Allows(context, configuration))
            return Results.Problem(statusCode: 403, title: "Local commissioning access required");

        if (machineId == Guid.Empty ||
            shiftStartsAtUtc.Offset != TimeSpan.Zero || shiftEndsAtUtc.Offset != TimeSpan.Zero ||
            shiftStartsAtUtc >= shiftEndsAtUtc ||
            shiftEndsAtUtc - shiftStartsAtUtc > TimeSpan.FromHours(24))
            return Results.BadRequest(new { reason = "InvalidMachineOrUtcShift" });

        var connectionString = configuration["Commissioning:ReadOnlyConnectionString"];
        if (string.IsNullOrWhiteSpace(connectionString))
            return Results.Problem(statusCode: 503, title: "Commissioning SQL reader not configured");

        var reader = new SqlServerSupervisorProductionEntryReader(connectionString);
        try
        {
            return Results.Ok(await reader.ListAsync(machineId, shiftStartsAtUtc, shiftEndsAtUtc,
                cancellationToken: cancellationToken));
        }
        catch (Microsoft.Data.SqlClient.SqlException)
        {
            return Results.Problem(statusCode: 503, title: "Supervisor entry SQL read unavailable");
        }
    }
    private static async Task<IResult> ReviewAsync(Guid machineId, Guid entryId,
        LocalSupervisorReviewRequest request, HttpContext context, IConfiguration configuration,
        TimeProvider clock, CancellationToken cancellationToken)
    {
        if (!SupervisorOperationalAccess.Allows(context, configuration) ||
            !SupervisorLocalWriteConfiguration.IsEnabled(configuration, "SupervisorLocalReview"))
            return Results.Problem(statusCode: 403, title: "Local review decisions are disabled");
        var reviewer = context.User.FindFirstValue(ClaimTypes.NameIdentifier);
        var connectionString = SupervisorLocalWriteConfiguration.ConnectionString(configuration, "SupervisorLocalReview");
        if (string.IsNullOrWhiteSpace(reviewer) || reviewer.Length > 200 ||
            string.IsNullOrWhiteSpace(connectionString))
            return Results.Problem(statusCode: 503, title: "Local reviewer not configured");
        if (machineId == Guid.Empty || entryId == Guid.Empty || request.DecisionId == Guid.Empty)
            return Results.BadRequest(new { reason = "InvalidReviewIdentity" });
        try
        {
            // Bind the decision to the machine path, not just a client-supplied entry ID.
            var store = new SqlServerSupervisorProductionEntryReviewStore(connectionString);
            // Machine membership is checked in the transactional decision query.
            var inserted = await store.DecideAsync(machineId, entryId, request.DecisionId,
                request.Decision, request.Reason, reviewer, clock.GetUtcNow(), cancellationToken);
            return inserted ? Results.Created($"/api/supervisor/v1/machines/{machineId:D}/reviews",
                new { entryId, request.DecisionId, request.Decision }) :
                Results.Ok(new { entryId, request.DecisionId, alreadyExists = true });
        }
        catch (ArgumentException)
        {
            return Results.BadRequest(new { reason = "InvalidReviewDecision" });
        }
        catch (Microsoft.Data.SqlClient.SqlException exception) when (exception.Number is 51026 or 51027 or 51028)
        {
            return Results.Problem(statusCode: 409, title: "Review target, author or prior decision conflict");
        }
        catch (Microsoft.Data.SqlClient.SqlException)
        {
            return Results.Problem(statusCode: 503, title: "Local review SQL unavailable");
        }
    }

    private static async Task<IResult> ReadReviewsAsync(Guid machineId,
        DateTimeOffset shiftStartsAtUtc, DateTimeOffset shiftEndsAtUtc,
        HttpContext context, IConfiguration configuration, CancellationToken cancellationToken)
    {
        if (!SupervisorOperationalAccess.Allows(context, configuration))
            return Results.Problem(statusCode: 403, title: "Local commissioning access required");
        var connectionString = configuration["Commissioning:ReadOnlyConnectionString"];
        if (string.IsNullOrWhiteSpace(connectionString))
            return Results.Problem(statusCode: 503, title: "Commissioning SQL reader not configured");
        try
        {
            return Results.Ok(await new SqlServerSupervisorProductionEntryReviewStore(connectionString)
                .ListAsync(machineId, shiftStartsAtUtc, shiftEndsAtUtc, cancellationToken));
        }
        catch (ArgumentException)
        {
            return Results.BadRequest(new { reason = "InvalidMachineOrUtcShift" });
        }
        catch (Microsoft.Data.SqlClient.SqlException)
        {
            return Results.Problem(statusCode: 503, title: "Local review SQL unavailable");
        }
    }

    private static async Task<IResult> ReadRevisionsAsync(Guid machineId, Guid entryId,
        HttpContext context, IConfiguration configuration, CancellationToken cancellationToken)
    {
        if (!SupervisorOperationalAccess.Allows(context, configuration))
            return Results.Problem(statusCode: 403, title: "Local commissioning access required");
        var connectionString = configuration["Commissioning:ReadOnlyConnectionString"];
        if (string.IsNullOrWhiteSpace(connectionString))
            return Results.Problem(statusCode: 503, title: "Commissioning SQL reader not configured");
        try
        {
            return Results.Ok(await new SqlServerSupervisorProductionEntryRevisionStore(connectionString)
                .ListAsync(machineId, entryId, cancellationToken));
        }
        catch (ArgumentException)
        {
            return Results.BadRequest(new { reason = "InvalidRevisionTarget" });
        }
        catch (Microsoft.Data.SqlClient.SqlException)
        {
            return Results.Problem(statusCode: 503, title: "Local revision SQL unavailable");
        }
    }

    private static async Task<IResult> CreateRevisionAsync(Guid machineId, Guid entryId,
        LocalSupervisorRevisionRequest request, HttpContext context, IConfiguration configuration,
        TimeProvider clock, CancellationToken cancellationToken)
    {
        if (!SupervisorOperationalAccess.Allows(context, configuration) ||
            !SupervisorLocalWriteConfiguration.IsEnabled(configuration, "SupervisorLocalRevision"))
            return Results.Problem(statusCode: 403, title: "Local correction writes are disabled");
        var actor = context.User.FindFirstValue(ClaimTypes.NameIdentifier);
        var connectionString = SupervisorLocalWriteConfiguration.ConnectionString(configuration, "SupervisorLocalRevision");
        if (string.IsNullOrWhiteSpace(actor) || actor.Length > 200 ||
            string.IsNullOrWhiteSpace(connectionString))
            return Results.Problem(statusCode: 503, title: "Local correction writer not configured");
        try
        {
            var revision = new SupervisorProductionEntryRevisionRecord(
                request.RevisionId, entryId, request.ExpectedRevisionId, request.RevisionNumber,
                request.ProductionOrder, request.PartNumber, request.Operation, request.Note,
                request.GoodQuantity, request.RejectedQuantity, request.CorrectionReason,
                actor, clock.GetUtcNow());
            var inserted = await new SqlServerSupervisorProductionEntryRevisionStore(connectionString)
                .AppendAsync(machineId, request.ExpectedRevisionId, revision, cancellationToken);
            return inserted
                ? Results.Created($"/api/supervisor/v1/machines/{machineId:D}/entries/{entryId:D}/revisions",
                    new { entryId, request.RevisionId, status = "Pending" })
                : Results.Ok(new { entryId, request.RevisionId, alreadyExists = true });
        }
        catch (ArgumentException)
        {
            return Results.BadRequest(new { reason = "InvalidSupervisorCorrection" });
        }
        catch (Microsoft.Data.SqlClient.SqlException exception) when (exception.Number is 51030 or 51031 or 51032 or 2601 or 2627)
        {
            return Results.Problem(statusCode: 409, title: "Correction target, idempotency or revision head conflict");
        }
        catch (Microsoft.Data.SqlClient.SqlException)
        {
            return Results.Problem(statusCode: 503, title: "Local correction SQL unavailable");
        }
    }

    private static async Task<IResult> ReadRevisionReviewsAsync(Guid machineId,
        DateTimeOffset shiftStartsAtUtc, DateTimeOffset shiftEndsAtUtc,
        HttpContext context, IConfiguration configuration, Guid? entryId, CancellationToken cancellationToken)
    {
        if (!SupervisorOperationalAccess.Allows(context, configuration))
            return Results.Problem(statusCode: 403, title: "Local commissioning access required");
        var connectionString = configuration["Commissioning:ReadOnlyConnectionString"];
        if (string.IsNullOrWhiteSpace(connectionString))
            return Results.Problem(statusCode: 503, title: "Commissioning SQL reader not configured");
        try
        {
            return Results.Ok(await new SqlServerSupervisorProductionEntryRevisionReviewStore(connectionString)
                .ListAsync(machineId, shiftStartsAtUtc, shiftEndsAtUtc, entryId, cancellationToken));
        }
        catch (ArgumentException)
        {
            return Results.BadRequest(new { reason = "InvalidMachineOrUtcShift" });
        }
        catch (Microsoft.Data.SqlClient.SqlException)
        {
            return Results.Problem(statusCode: 503, title: "Local revision review SQL unavailable");
        }
    }

    private static async Task<IResult> ReviewRevisionAsync(Guid machineId, Guid revisionId,
        LocalSupervisorReviewRequest request, HttpContext context, IConfiguration configuration,
        TimeProvider clock, CancellationToken cancellationToken)
    {
        if (!SupervisorOperationalAccess.Allows(context, configuration) ||
            !SupervisorLocalWriteConfiguration.IsEnabled(configuration, "SupervisorLocalReview"))
            return Results.Problem(statusCode: 403, title: "Local review decisions are disabled");
        var reviewer = context.User.FindFirstValue(ClaimTypes.NameIdentifier);
        var connectionString = SupervisorLocalWriteConfiguration.ConnectionString(configuration, "SupervisorLocalReview");
        if (string.IsNullOrWhiteSpace(reviewer) || reviewer.Length > 200 ||
            string.IsNullOrWhiteSpace(connectionString))
            return Results.Problem(statusCode: 503, title: "Local reviewer not configured");
        try
        {
            var inserted = await new SqlServerSupervisorProductionEntryRevisionReviewStore(connectionString)
                .DecideAsync(machineId, revisionId, request.DecisionId, request.Decision,
                    request.Reason, reviewer, clock.GetUtcNow(), cancellationToken);
            return inserted
                ? Results.Created($"/api/supervisor/v1/machines/{machineId:D}/revision-reviews",
                    new { revisionId, request.DecisionId, request.Decision })
                : Results.Ok(new { revisionId, request.DecisionId, alreadyExists = true });
        }
        catch (ArgumentException)
        {
            return Results.BadRequest(new { reason = "InvalidRevisionReviewDecision" });
        }
        catch (Microsoft.Data.SqlClient.SqlException exception) when (exception.Number is 51036 or 51037 or 51038)
        {
            return Results.Problem(statusCode: 409, title: "Revision review target, author or prior decision conflict");
        }
        catch (Microsoft.Data.SqlClient.SqlException)
        {
            return Results.Problem(statusCode: 503, title: "Local revision review SQL unavailable");
        }
    }

    private static async Task<IResult> ReadDowntimeExplanationsAsync(
        Guid machineId, DateTimeOffset fromUtc, DateTimeOffset toUtc,
        HttpContext context, IConfiguration configuration, CancellationToken cancellationToken)
    {
        if (!SupervisorOperationalAccess.Allows(context, configuration))
            return Results.Problem(statusCode: 403, title: "Local commissioning access required");
        var connectionString = configuration["Commissioning:ReadOnlyConnectionString"];
        if (string.IsNullOrWhiteSpace(connectionString))
            return Results.Problem(statusCode: 503, title: "Commissioning SQL reader not configured");
        try
        {
            return Results.Ok(await new SqlServerSupervisorDowntimeExplanationStore(connectionString)
                .ListAsync(machineId, fromUtc, toUtc, cancellationToken));
        }
        catch (ArgumentException)
        {
            return Results.BadRequest(new { reason = "InvalidMachineOrUtcInterval" });
        }
        catch (Microsoft.Data.SqlClient.SqlException)
        {
            return Results.Problem(statusCode: 503, title: "Local downtime explanation SQL unavailable");
        }
    }

    public sealed record LocalDowntimeExplanationRequest(
        Guid ExplanationId, string StateProcessorId, long ObservationPosition,
        DateTimeOffset ActivityStartsAtUtc, DateTimeOffset ActivityEndsAtUtc,
        string ReasonCode, string Explanation);

    private static async Task<IResult> CreateDowntimeExplanationAsync(
        Guid machineId, LocalDowntimeExplanationRequest request,
        HttpContext context, IConfiguration configuration, TimeProvider clock,
        ICurrentStateOwnerResolver owners, ICurrentStateAuthorityCutProvider cuts,
        IProductionContextActivityReader reader, CancellationToken cancellationToken)
    {
        if (!SupervisorOperationalAccess.Allows(context, configuration) ||
            !SupervisorLocalWriteConfiguration.IsEnabled(configuration, "SupervisorLocalDowntime"))
            return Results.Problem(statusCode: 403, title: "Local downtime explanation writes disabled");
        var actor = context.User.FindFirstValue(ClaimTypes.NameIdentifier);
        var connectionString = SupervisorLocalWriteConfiguration.ConnectionString(configuration, "SupervisorLocalDowntime");
        if (string.IsNullOrWhiteSpace(actor) || actor.Length > 200 ||
            string.IsNullOrWhiteSpace(connectionString))
            return Results.Problem(statusCode: 503, title: "Local downtime writer not configured");
        if (machineId == Guid.Empty || request.ExplanationId == Guid.Empty ||
            request.ObservationPosition <= 0 ||
            request.ActivityStartsAtUtc.Offset != TimeSpan.Zero ||
            request.ActivityEndsAtUtc.Offset != TimeSpan.Zero ||
            request.ActivityStartsAtUtc >= request.ActivityEndsAtUtc ||
            request.StateProcessorId != "machine-state-activity")
            return Results.BadRequest(new { reason = "InvalidDowntimeActivityIdentity" });

        try
        {
            if (owners.Resolve(new MachineId(machineId)) is not CurrentStateExactlyOneOwner owner ||
                owner.Binding.MachineId != new MachineId(machineId) ||
                owner.Binding.StateProcessorId != new ObservationProcessorId(request.StateProcessorId))
                return Results.Problem(statusCode: 503, title: "Downtime activity owner unavailable");
            var cutResult = await cuts.ReadAuthorityCutAsync(owner.Binding, cancellationToken);
            if (cutResult is not StableCurrentStateAuthorityCut stable ||
                stable.Cut.Binding != owner.Binding ||
                (stable.Cut.Evaluation is { } evaluation &&
                 (evaluation.StateProcessorId != owner.Binding.StateProcessorId ||
                  evaluation.ObservationStreamId != owner.Binding.ObservationStreamId)))
                return Results.Problem(statusCode: 503, title: "Stable downtime activity cut unavailable");

            var valid = await SupervisorDowntimeActivityVerifier.VerifyAsync(
                reader, owner.Binding.ObservationStreamId, owner.Binding.StateProcessorId,
                stable.Cut.Evaluation?.EvaluatedThrough, machineId, request.ObservationPosition,
                request.ActivityStartsAtUtc, request.ActivityEndsAtUtc, cancellationToken);
            if (!valid)
                return Results.Problem(statusCode: 409, title: "No matching qualified durable downtime activity");

            var record = new SupervisorDowntimeExplanationRecord(request.ExplanationId, machineId,
                request.StateProcessorId, request.ObservationPosition,
                request.ActivityStartsAtUtc, request.ActivityEndsAtUtc,
                request.ReasonCode, request.Explanation, actor, clock.GetUtcNow());
            var inserted = await new SqlServerSupervisorDowntimeExplanationStore(connectionString)
                .AppendAsync(record, cancellationToken);
            return inserted
                ? Results.Created($"/api/supervisor/v1/machines/{machineId:D}/downtime-explanations",
                    new { request.ExplanationId, status = "Pending" })
                : Results.Ok(new { request.ExplanationId, alreadyExists = true });
        }
        catch (ArgumentException)
        {
            return Results.BadRequest(new { reason = "InvalidDowntimeExplanation" });
        }
        catch (Microsoft.Data.SqlClient.SqlException exception) when (exception.Number == 51044)
        {
            return Results.Problem(statusCode: 409, title: "Downtime reason is inactive or not configured");
        }
        catch (Microsoft.Data.SqlClient.SqlException exception) when (exception.Number is 51040 or 2601 or 2627)
        {
            return Results.Problem(statusCode: 409, title: "Downtime explanation already exists or conflicts");
        }
        catch (Microsoft.Data.SqlClient.SqlException)
        {
            return Results.Problem(statusCode: 503, title: "Downtime explanation SQL unavailable");
        }
        catch (InvalidDataException)
        {
            return Results.Problem(statusCode: 503, title: "Authoritative downtime activity invalid");
        }
    }

    private static async Task<IResult> ReadDowntimeReviewsAsync(
        Guid machineId, DateTimeOffset fromUtc, DateTimeOffset toUtc,
        HttpContext context, IConfiguration configuration, CancellationToken cancellationToken)
    {
        if (!SupervisorOperationalAccess.Allows(context, configuration))
            return Results.Problem(statusCode: 403, title: "Local commissioning access required");
        var connectionString = configuration["Commissioning:ReadOnlyConnectionString"];
        if (string.IsNullOrWhiteSpace(connectionString))
            return Results.Problem(statusCode: 503, title: "Commissioning SQL reader not configured");
        try
        {
            return Results.Ok(await new SqlServerSupervisorDowntimeExplanationReviewStore(connectionString)
                .ListAsync(machineId, fromUtc, toUtc, cancellationToken));
        }
        catch (ArgumentException)
        {
            return Results.BadRequest(new { reason = "InvalidMachineOrUtcInterval" });
        }
        catch (Microsoft.Data.SqlClient.SqlException)
        {
            return Results.Problem(statusCode: 503, title: "Local downtime review SQL unavailable");
        }
    }

    private static async Task<IResult> ReviewDowntimeExplanationAsync(
        Guid machineId, Guid explanationId, LocalSupervisorReviewRequest request,
        HttpContext context, IConfiguration configuration, TimeProvider clock,
        CancellationToken cancellationToken)
    {
        if (!SupervisorOperationalAccess.Allows(context, configuration) ||
            !SupervisorLocalWriteConfiguration.IsEnabled(configuration, "SupervisorLocalReview"))
            return Results.Problem(statusCode: 403, title: "Local downtime review writes disabled");
        var reviewer = context.User.FindFirstValue(ClaimTypes.NameIdentifier);
        var connectionString = SupervisorLocalWriteConfiguration.ConnectionString(configuration, "SupervisorLocalReview");
        if (string.IsNullOrWhiteSpace(reviewer) || reviewer.Length > 200 ||
            string.IsNullOrWhiteSpace(connectionString))
            return Results.Problem(statusCode: 503, title: "Local reviewer not configured");
        try
        {
            var inserted = await new SqlServerSupervisorDowntimeExplanationReviewStore(connectionString)
                .DecideAsync(machineId, explanationId, request.DecisionId, request.Decision,
                    request.Reason, reviewer, clock.GetUtcNow(), cancellationToken);
            return inserted
                ? Results.Created($"/api/supervisor/v1/machines/{machineId:D}/downtime-reviews",
                    new { explanationId, request.DecisionId, request.Decision })
                : Results.Ok(new { explanationId, request.DecisionId, alreadyExists = true });
        }
        catch (ArgumentException)
        {
            return Results.BadRequest(new { reason = "InvalidDowntimeReviewDecision" });
        }
        catch (Microsoft.Data.SqlClient.SqlException exception) when (exception.Number is 51041 or 51042 or 51043 or 2601 or 2627)
        {
            return Results.Problem(statusCode: 409, title: "Downtime review target, author or decision conflict");
        }
        catch (Microsoft.Data.SqlClient.SqlException)
        {
            return Results.Problem(statusCode: 503, title: "Local downtime review SQL unavailable");
        }
    }

}
