using System.Text.Json;
using FactoryConnect.Api.Reporting;
using Xunit;

namespace FactoryConnect.Integration.Tests;

public sealed class HistoricalProductionNumericSerializationTests
{
    private static readonly JsonSerializerOptions Options =
        new(JsonSerializerDefaults.Web);

    [Theory]
    [InlineData(0L, "0")]
    [InlineData(80L, "80")]
    [InlineData(9007199254740991L, "9007199254740991")]
    [InlineData(9007199254740993L, "9007199254740993")]
    [InlineData(long.MaxValue, "9223372036854775807")]
    public void AcceptedQuantityPreservesExactInteger(
        long quantity,
        string expected)
    {
        var result = CreateResult(quantity);

        var json = JsonSerializer.Serialize(result, Options);

        using var document = JsonDocument.Parse(json);
        var value = document.RootElement.GetProperty(
            "acceptedQuantity");

        Assert.Equal(JsonValueKind.String, value.ValueKind);
        Assert.Equal(expected, value.GetString());

        var restored =
            JsonSerializer.Deserialize<
                HistoricalProductionResultResponse>(
                    json, Options);

        Assert.NotNull(restored);
        Assert.Equal(quantity, restored.AcceptedQuantity);
    }

    [Theory]
    [InlineData(1UL, "1")]
    [InlineData(9007199254740993UL, "9007199254740993")]
    [InlineData(ulong.MaxValue, "18446744073709551615")]
    public void RosterRevisionPreservesExactInteger(
        ulong revision,
        string expected)
    {
        var machineDay = CreateMachineDay(revision);

        var json = JsonSerializer.Serialize(machineDay, Options);

        using var document = JsonDocument.Parse(json);
        var value = document.RootElement.GetProperty(
            "rosterRevision");

        Assert.Equal(JsonValueKind.String, value.ValueKind);
        Assert.Equal(expected, value.GetString());

        var restored =
            JsonSerializer.Deserialize<
                HistoricalProductionMachineDayResponse>(
                    json, Options);

        Assert.NotNull(restored);
        Assert.Equal(revision, restored.RosterRevision);
    }

    [Fact]
    public void MissingNumericEvidenceRemainsNull()
    {
        var machineDay = CreateMachineDay(null);

        var json = JsonSerializer.Serialize(machineDay, Options);

        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;

        Assert.Equal(
            JsonValueKind.Null,
            root.GetProperty("rosterRevision").ValueKind);

        Assert.Equal(
            JsonValueKind.Null,
            root.GetProperty("result")
                .GetProperty("acceptedQuantity").ValueKind);

        var restored =
            JsonSerializer.Deserialize<
                HistoricalProductionMachineDayResponse>(
                    json, Options);

        Assert.NotNull(restored);
        Assert.Null(restored.RosterRevision);
        Assert.Null(restored.Result.AcceptedQuantity);
    }

    private static HistoricalProductionResultResponse
        CreateResult(long? quantity) =>
        new(
            Status: "unavailable",
            Reason: "SerializationTest",
            QuantityUnit: null,
            PlannedQuantity: null,
            AcceptedQuantity: quantity,
            Shortfall: null,
            AttainmentPercent: null,
            ScheduledOccurrences: 0,
            QualifiedOccurrences: 0);

    private static HistoricalProductionMachineDayResponse
        CreateMachineDay(ulong? revision) =>
        new(
            MachineId: Guid.Parse(
                "11111111-1111-1111-1111-111111111111"),
            SiteId: "site-a",
            BusinessDate: new DateOnly(2026, 12, 1),
            ProductionLineId: null,
            RosterRevision: revision,
            RosterStatus: "missing",
            Occurrences:
                Array.Empty<HistoricalProductionOccurrenceResponse>(),
            Result: CreateResult(null));
}
