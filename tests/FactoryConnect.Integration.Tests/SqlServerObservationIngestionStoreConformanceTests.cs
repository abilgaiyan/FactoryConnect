using FactoryConnect.Abstractions;
using FactoryConnect.Persistence.SqlServer;
using Microsoft.Data.SqlClient;
using Xunit;

namespace FactoryConnect.Integration.Tests;

[Trait("Category", "SqlServerIntegration")]
public sealed class SqlServerObservationIngestionStoreConformanceTests :
    ObservationIngestionStoreConformanceTests,
    IClassFixture<SqlServerTestDatabaseFixture>
{
    private readonly SqlServerTestDatabaseFixture _fixture;

    public SqlServerObservationIngestionStoreConformanceTests(
        SqlServerTestDatabaseFixture fixture)
    {
        _fixture = fixture;
    }

    [Theory]
    [InlineData(false, "false")]
    [InlineData(true, "true")]
    public async Task DigitalBooleanCommitPersistsCanonicalValueAndReplaysExactly(
        bool value,
        string expectedPersistedValue)
    {
        var store = new SqlServerObservationIngestionStore(
            _fixture.ConnectionString);
        var streamId = new ObservationStreamId(
            MachineId.New(),
            "MTConnect:CNC-DIGITAL");
        var checkpoint = new ObservationCheckpoint(streamId, 7, 2);
        var batch = new ObservationIngestionBatch(
            null,
            checkpoint,
            [
                new SequencedMachineObservation(
                    1,
                    new MachineObservation
                    {
                        MachineId = streamId.MachineId,
                        Source = "modbus",
                        Address = "DI1",
                        Type = SignalType.Digital,
                        Value = value,
                        Quality = ObservationQuality.Good,
                        Timestamp = DateTimeOffset.UnixEpoch,
                    }),
            ],
            DateTimeOffset.UnixEpoch);

        await store.CommitAsync(batch);
        await store.CommitAsync(batch);

        Assert.Equal(
            checkpoint,
            await store.ReadCheckpointAsync(streamId));
        Assert.Equal(1, ReadObservationCount(store, streamId));

        var durableReader = Assert.IsAssignableFrom<IDurableObservationReader>(store);
        var readBatch = await durableReader.ReadAsync(
            new ObservationReadRequest(
                streamId,
                afterPosition: null,
                batchSize: 10));
        var durable = Assert.Single(readBatch.Observations);

        Assert.False(readBatch.HasMore);
        Assert.Equal(new ObservationPosition(1), durable.Position);
        Assert.Equal(streamId, durable.StreamId);
        Assert.Equal(7UL, durable.InstanceId);
        Assert.Equal(1UL, durable.Sequence);
        Assert.Equal(SignalType.Digital, durable.Observation.Type);
        Assert.Equal(value, Assert.IsType<bool>(durable.Observation.Value));

        await using var connection = new SqlConnection(_fixture.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT ObservationValue
            FROM dbo.MachineObservation
            WHERE MachineId = @MachineId
              AND StreamKeyBinary = @StreamKeyBinary
              AND InstanceId = 7
              AND Sequence = 1;
            """;
        command.Parameters.AddWithValue(
            "@MachineId",
            streamId.MachineId.Value);
        command.Parameters.AddWithValue(
            "@StreamKeyBinary",
            OrdinalStringKeyCodec.Encode(streamId.StreamKey));

        Assert.Equal(
            expectedPersistedValue,
            Assert.IsType<string>(await command.ExecuteScalarAsync()));
    }


    [Fact]
    public async Task CounterPeriodReadRetainsExactPredecessorsAndPinnedBoundary()
    {
        var store = new SqlServerObservationIngestionStore(_fixture.ConnectionString);
        var stream = new ObservationStreamId(MachineId.New(), "MTConnect:COUNTER-PERIOD");
        var start = DateTimeOffset.UnixEpoch.AddDays(10);
        SequencedMachineObservation Sample(ulong sequence, string address, DateTimeOffset timestamp) =>
            new(sequence, new MachineObservation
            {
                MachineId = stream.MachineId, Source = "mtconnect", Address = address,
                Type = SignalType.Numeric, Value = (decimal)sequence,
                Quality = ObservationQuality.Good, Timestamp = timestamp
            });
        await store.CommitAsync(new ObservationIngestionBatch(null,
            new ObservationCheckpoint(stream, 7, 10),
            [
                Sample(1, "count", start.AddDays(-2)),
                Sample(2, "count", start.AddTicks(-1)),
                Sample(3, "count", start),
                Sample(4, "speed", start),
                Sample(5, "count", start.AddHours(2)),
                Sample(6, "count", start.AddMinutes(1)),
                Sample(7, "count ", start.AddHours(2)),
                Sample(8, "count", start.AddMinutes(2)),
                Sample(9, "count", start.AddMinutes(3))
            ], start.AddDays(1)));
        var reader = Assert.IsAssignableFrom<ICounterPeriodObservationReader>(store);
        var result = await reader.ReadCounterPeriodAsync(stream, new ObservationPosition(8),
            start, start.AddHours(1), "mtconnect", "count");
        Assert.Equal(new ulong[] { 2, 3, 4, 5, 6, 8 }, result.Select(x => x.Position.Value));
        Assert.All(result, x => Assert.Equal(stream, x.StreamId));
    }

    protected override IObservationIngestionStore CreateStore() =>
        new SqlServerObservationIngestionStore(
            _fixture.ConnectionString);

    protected override int ReadObservationCount(
        IObservationIngestionStore store,
        ObservationStreamId streamId)
    {
        var sqlStore = Assert.IsType<SqlServerObservationIngestionStore>(store);
        using var connection = new SqlConnection(sqlStore.ConnectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT COUNT(*)
            FROM dbo.MachineObservation
            WHERE MachineId = @MachineId
              AND StreamKeyBinary = @StreamKeyBinary;
            """;
        command.Parameters.AddWithValue(
            "@MachineId",
            streamId.MachineId.Value);
        command.Parameters.AddWithValue(
            "@StreamKeyBinary",
            OrdinalStringKeyCodec.Encode(streamId.StreamKey));

        return Convert.ToInt32(
            command.ExecuteScalar(),
            System.Globalization.CultureInfo.InvariantCulture);
    }
}
