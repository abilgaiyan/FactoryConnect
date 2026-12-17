using System.Data;
using FactoryConnect.Abstractions;
using Microsoft.Data.SqlClient;

namespace FactoryConnect.Persistence.SqlServer;

/// <summary>Immutable non-effective correction evidence, not a quantity publication.</summary>
public sealed record SupervisorPublicationReplacementRequest(
    Guid CandidateId, Guid OriginalPublicationId, Guid ExpectedPredecessorId,
    Guid MachineId, int GoodQuantity, int RejectedQuantity, decimal IdealCycleSeconds,
    Guid ActorUserId, string Reason);

/// <summary>
/// Records a candidate against an existing supervisor-authoritative publication.
/// The caller must supply the authenticated actor; no API or processing route is enabled.
/// </summary>
public sealed class SqlServerSupervisorPublicationReplacementStore(string connectionString)
{
    public async Task<bool> AppendAsync(SupervisorPublicationReplacementRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.CandidateId == Guid.Empty || request.OriginalPublicationId == Guid.Empty ||
            request.ExpectedPredecessorId == Guid.Empty || request.MachineId == Guid.Empty ||
            request.ActorUserId == Guid.Empty || request.CandidateId == request.OriginalPublicationId ||
            request.CandidateId == request.ExpectedPredecessorId ||
            request.GoodQuantity < 0 || request.RejectedQuantity < 0 ||
            (long)request.GoodQuantity + request.RejectedQuantity > int.MaxValue ||
            request.IdealCycleSeconds <= 0 || request.IdealCycleSeconds >= 100000000000000000000000000m ||
            decimal.Round(request.IdealCycleSeconds, 12) != request.IdealCycleSeconds ||
            string.IsNullOrWhiteSpace(request.Reason) || request.Reason.Length > 2000)
            throw new ArgumentException("Invalid replacement candidate.", nameof(request));

        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(
            IsolationLevel.Serializable, cancellationToken);
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            DECLARE @lockResult int;
            EXEC @lockResult = sys.sp_getapplock @Resource = N'FactoryConnect.SupervisorPublicationPosition',
                @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = 10000;
            IF @lockResult < 0 THROW 51150, 'Supervisor publication lineage unavailable.', 1;
            IF NOT EXISTS (SELECT 1 FROM dbo.LocalUser WHERE UserId = @actor AND IsActive = 1
                AND RoleName = N'Administrator')
                THROW 51151, 'Active administrator required for replacement evidence.', 1;
            IF NOT EXISTS (SELECT 1 FROM dbo.SupervisorAcceptedShiftProduction
                WHERE PublicationId = @root AND MachineId = @machine
                AND AuthorityReference = N'supervisor-authoritative-v1')
                THROW 51152, 'Original publication not found for machine.', 1;
            """;
        command.Parameters.Add("@actor", SqlDbType.UniqueIdentifier).Value = request.ActorUserId;
        command.Parameters.Add("@root", SqlDbType.UniqueIdentifier).Value = request.OriginalPublicationId;
        command.Parameters.Add("@machine", SqlDbType.UniqueIdentifier).Value = request.MachineId;
        command.Parameters.Add("@candidate", SqlDbType.UniqueIdentifier).Value = request.CandidateId;
        command.Parameters.Add("@expected", SqlDbType.UniqueIdentifier).Value = request.ExpectedPredecessorId;
        command.Parameters.Add("@good", SqlDbType.BigInt).Value = request.GoodQuantity;
        command.Parameters.Add("@rejected", SqlDbType.BigInt).Value = request.RejectedQuantity;
        var cycle = command.Parameters.Add("@cycle", SqlDbType.Decimal);
        cycle.Precision = 38;
        cycle.Scale = 12;
        cycle.Value = request.IdealCycleSeconds;
        command.Parameters.Add("@reason", SqlDbType.NVarChar, 2000).Value = request.Reason;
        await command.ExecuteNonQueryAsync(cancellationToken);

        // The original remains the effective publication and must still pass its
        // existing frozen-completion / qualification-receipt validation.
        var original = (await SqlServerSupervisorPublicationSourceReader.ReadCoreAsync(
            connection, transaction, new MachineId(request.MachineId), 0, 1,
            request.OriginalPublicationId, cancellationToken)).SingleOrDefault()
            ?? throw new InvalidOperationException("Original publication is not eligible for replacement lineage.");

        command.CommandText = """
            IF EXISTS (SELECT 1 FROM dbo.SupervisorPublicationReplacement WHERE CandidateId = @candidate)
            BEGIN
                IF NOT EXISTS (SELECT 1 FROM dbo.SupervisorPublicationReplacement
                    WHERE CandidateId = @candidate AND OriginalPublicationId = @root
                    AND ISNULL(PreviousCandidateId, OriginalPublicationId) = @expected
                    AND GoodQuantity = @good AND RejectedQuantity = @rejected AND IdealCycleSeconds = @cycle
                    AND ActorUserId = @actor AND Reason = @reason AND DATALENGTH(Reason) = DATALENGTH(@reason))
                    THROW 51153, 'Conflicting replacement retry.', 1;
                SELECT CAST(0 AS int);
                RETURN;
            END;
            IF EXISTS (SELECT 1 FROM dbo.SupervisorAcceptedShiftProduction WHERE PublicationId = @candidate)
                THROW 51153, 'Candidate identity already identifies a publication.', 1;
            DECLARE @head uniqueidentifier = @root, @revision int = 0;
            SELECT TOP (1) @head = CandidateId, @revision = RevisionNumber
            FROM dbo.SupervisorPublicationReplacement
            WHERE OriginalPublicationId = @root ORDER BY RevisionNumber DESC;
            IF @head <> @expected THROW 51154, 'Stale replacement lineage head.', 1;
            SELECT @revision + 1;
            """;
        var revision = (int)(await command.ExecuteScalarAsync(cancellationToken)
            ?? throw new InvalidDataException("Missing replacement lineage result."));
        if (revision == 0)
        {
            await transaction.CommitAsync(cancellationToken);
            return false;
        }

        // The candidate inherits the full scope from the verified original.
        // Positions here are lineage-local validation ordinals, never source cursors.
        var predecessor = original with { PublicationId = request.ExpectedPredecessorId,
            Position = new ObservationPosition((ulong)revision) };
        var candidate = original with { PublicationId = request.CandidateId,
            Position = new ObservationPosition((ulong)revision + 1),
            GoodQuantity = request.GoodQuantity, RejectedQuantity = request.RejectedQuantity,
            IdealCycleSeconds = request.IdealCycleSeconds };
        SupervisorPublicationReplacementCandidate.Validate(request.MachineId, request.MachineId,
            predecessor, candidate, request.ExpectedPredecessorId, request.Reason);

        command.CommandText = """
            INSERT dbo.SupervisorPublicationReplacement
                (CandidateId, OriginalPublicationId, PreviousCandidateId, RevisionNumber,
                 GoodQuantity, RejectedQuantity, IdealCycleSeconds, ActorUserId, Reason, RecordedAtUtc)
            VALUES (@candidate, @root, NULLIF(@expected, @root), @revision,
                @good, @rejected, @cycle, @actor, @reason, TODATETIMEOFFSET(SYSUTCDATETIME(), '+00:00'));
            """;
        command.Parameters.Add("@revision", SqlDbType.Int).Value = revision;
        await command.ExecuteNonQueryAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }
}
