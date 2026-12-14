using System.Data;
using FactoryConnect.Abstractions;
using Microsoft.Data.SqlClient;

namespace FactoryConnect.Persistence.SqlServer;

// Discovery is not qualification. Returned identities must still be verified
// against immutable evidence and exact retained observation sources.
public sealed class SqlServerCncPublicationDiscovery(string connectionString)
{
    public async Task<IReadOnlyList<string>> FindAsync(ObservationStreamId stream,
        ObservationPosition first, ObservationPosition last, int maxPublications,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(first);
        ArgumentNullException.ThrowIfNull(last);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxPublications);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(maxPublications, 4096);
        if (first > last)
            throw new ArgumentException("Publication discovery positions must be ordered.", nameof(last));

        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            WITH StreamPublications AS
            (
                SELECT IdentityHash, PublicationOrdinal, AcceptedBefore, AcceptedThrough
                FROM dbo.AcquisitionEvidencePublication
                WHERE MachineId = @Machine AND StreamKeyBinary = @Stream
            ),
            Boundaries AS
            (
                SELECT
                    MIN(CASE WHEN (AcceptedBefore IS NULL OR AcceptedBefore < @First)
                        AND AcceptedThrough >= @First THEN PublicationOrdinal END) AS FirstOrdinal,
                    MIN(CASE WHEN (AcceptedBefore IS NULL OR AcceptedBefore < @Last)
                        AND AcceptedThrough >= @Last THEN PublicationOrdinal END) AS LastOrdinal,
                    COUNT_BIG(CASE WHEN (AcceptedBefore IS NULL OR AcceptedBefore < @First)
                        AND AcceptedThrough >= @First THEN 1 END) AS FirstMatches,
                    COUNT_BIG(CASE WHEN (AcceptedBefore IS NULL OR AcceptedBefore < @Last)
                        AND AcceptedThrough >= @Last THEN 1 END) AS LastMatches
                FROM StreamPublications
            )
            SELECT TOP (@Limit) p.IdentityHash, p.PublicationOrdinal
            FROM StreamPublications p CROSS JOIN Boundaries b
            WHERE b.FirstMatches = 1 AND b.LastMatches = 1
                AND p.PublicationOrdinal BETWEEN b.FirstOrdinal AND b.LastOrdinal
            ORDER BY p.PublicationOrdinal;
            """;
        command.Parameters.Add("@Machine", SqlDbType.UniqueIdentifier).Value = stream.MachineId.Value;
        command.Parameters.Add("@Stream", SqlDbType.VarBinary, 512).Value = OrdinalStringKeyCodec.Encode(stream.StreamKey);
        command.Parameters.Add(SqlServerUInt64.CreateParameter("@First", first.Value));
        command.Parameters.Add(SqlServerUInt64.CreateParameter("@Last", last.Value));
        command.Parameters.Add("@Limit", SqlDbType.Int).Value = maxPublications + 1;
        var identities = new List<string>();
        long? previous = null;
        await using var rows = await command.ExecuteReaderAsync(cancellationToken);
        while (await rows.ReadAsync(cancellationToken))
        {
            var ordinal = rows.GetInt64(1);
            if (identities.Count == maxPublications ||
                (previous is not null && (previous == long.MaxValue || ordinal != previous + 1)))
                return [];
            identities.Add(Convert.ToHexString((byte[])rows[0]));
            previous = ordinal;
        }
        return identities.AsReadOnly();
    }
}
