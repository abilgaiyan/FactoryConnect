using System.Data;
using FactoryConnect.Abstractions;
using Microsoft.Data.SqlClient;

namespace FactoryConnect.Persistence.SqlServer;

public sealed class SqlServerCncBaselineReader(string connectionString, IDurableObservationReader observations)
{
    public async ValueTask<DurableMachineObservation?> ReadAsync(CncQuantityCounterBinding binding,
        ObservationStreamId stream, ObservationPosition? frontier, CancellationToken cancellationToken)
    {
        if (frontier is null) return null;
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT TOP (1) Position FROM dbo.MachineObservation
            WHERE MachineId=@Machine AND StreamKeyBinary=@Stream AND Position<=@Frontier
              AND Source COLLATE Latin1_General_100_BIN2=@Source
              AND Address COLLATE Latin1_General_100_BIN2=@Address
            ORDER BY Position DESC;
            """;
        command.Parameters.Add("@Machine", SqlDbType.UniqueIdentifier).Value = stream.MachineId.Value;
        command.Parameters.Add("@Stream", SqlDbType.VarBinary, 512).Value = OrdinalStringKeyCodec.Encode(stream.StreamKey);
        command.Parameters.Add(SqlServerUInt64.CreateParameter("@Frontier", frontier.Value));
        command.Parameters.Add("@Source", SqlDbType.NVarChar, -1).Value = binding.Source;
        command.Parameters.Add("@Address", SqlDbType.NVarChar, -1).Value = binding.Address;
        var result = await command.ExecuteScalarAsync(cancellationToken);
        if (result is null) return null;
        var position = SqlServerUInt64.Materialize((decimal)result);
        var page = await observations.ReadAsync(new ObservationReadRequest(stream,
            position == 1 ? null : new ObservationPosition(position - 1), 1), cancellationToken);
        if (page.Observations.Count != 1 || page.Observations[0].Position.Value != position)
            throw new InvalidDataException("Retained CNC baseline is missing.");
        var baseline = page.Observations[0];
        _ = CncCounterDeltaEvaluator.Evaluate(binding, null, baseline, false);
        return baseline;
    }
}
