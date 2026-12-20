using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FactoryConnect.Api.Reporting;
using FactoryConnect.Core.Metrics;
using FactoryConnect.Persistence;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace FactoryConnect.Integration.Tests;

public sealed class HistoricalProductionHttpEndpointTests
{
    private const string Route =
        "/api/reporting/v1/operational-metrics/historical-production/query";

    [Theory]
    [InlineData("calculated", 80L, 80)]
    [InlineData("zero", 0L, 0)]
    public async Task PreservesCalculatedQuantitiesAndEvidenceIdentities(
        string scenario, long accepted, int percent)
    {
        var fixture = new HistoricalProductionHttpTestFixture
        {
            Scenario = scenario
        };

        await using var app = await CreateAppAsync(fixture);
        using var client = app.GetTestClient();

        using var response = await client.PostAsJsonAsync(
            Route, HistoricalProductionHttpTestFixture.CreateRequest());

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var report = await response.Content
            .ReadFromJsonAsync<HistoricalProductionResponse>();

        Assert.NotNull(report);
        Assert.Equal(1, fixture.Calls);
        Assert.NotNull(fixture.CapturedRequest);

        var source = Assert.Single(fixture.CapturedRequest.Sources);

        Assert.Equal(
            HistoricalProductionHttpTestFixture.Machine,
            source.MachineId.Value);

        Assert.Equal(
            HistoricalProductionHttpTestFixture.Site,
            source.SiteId.Value);

        Assert.Equal(
            HistoricalProductionHttpTestFixture.BusinessDate,
            report.FromInclusive);

        Assert.Equal(report.FromInclusive, report.ThroughInclusive);

        Assert.Equal(1, report.ExpectedMachineDays);
        Assert.Equal(1, report.CoveredMachineDays);
        Assert.Equal(0, report.UnscheduledMachineDays);
        Assert.Equal(1, report.ExpectedDays);
        Assert.Equal(1, report.CoveredDays);
        Assert.Equal(1, report.QualifiedDays);

        AssertCalculated(report.Total, accepted, percent);

        var daily = Assert.Single(report.Daily);
        AssertCalculated(daily.Result, accepted, percent);

        var machineDay = Assert.Single(report.MachineDays);

        Assert.Equal("scheduled", machineDay.RosterStatus);
        Assert.Equal(1UL, machineDay.RosterRevision);
        Assert.Equal(
            HistoricalProductionHttpTestFixture.Line,
            machineDay.ProductionLineId);

        AssertCalculated(machineDay.Result, accepted, percent);

        var occurrence = Assert.Single(machineDay.Occurrences);

        Assert.Equal(
            HistoricalProductionHttpTestFixture.Machine,
            occurrence.MachineId);

        Assert.Equal(
            HistoricalProductionHttpTestFixture.Site,
            occurrence.SiteId);

        Assert.Equal(
            HistoricalProductionHttpTestFixture.TargetRevision,
            occurrence.TargetRevisionId);

        Assert.Equal(2, occurrence.TargetRevisionNumber);

        Assert.Equal(
            HistoricalProductionHttpTestFixture.Publication,
            occurrence.AcceptedPublicationId);

        Assert.Equal("assignment",
            occurrence.ShiftScheduleAssignmentId);

        Assert.Equal("shift", occurrence.ShiftId);

        Assert.Equal(
            TimeSpan.FromHours(8),
            occurrence.EndsAtUtc - occurrence.StartsAtUtc);

        AssertCalculated(occurrence.Result, accepted, percent);
    }

    [Theory]
    [InlineData("missing-target", "TargetMissing")]
    [InlineData("missing-accepted", "AcceptedProductionMissing")]
    [InlineData("unit-mismatch", "QuantityUnitMismatch")]
    public async Task MissingOrContradictoryEvidenceRemainsUnavailable(
        string scenario, string reason)
    {
        var fixture = new HistoricalProductionHttpTestFixture
        {
            Scenario = scenario
        };

        await using var app = await CreateAppAsync(fixture);
        using var client = app.GetTestClient();

        using var response = await client.PostAsJsonAsync(
            Route, HistoricalProductionHttpTestFixture.CreateRequest());

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var report = await response.Content
            .ReadFromJsonAsync<HistoricalProductionResponse>();

        Assert.NotNull(report);
        Assert.Equal(1, fixture.Calls);
        Assert.Equal(1, report.CoveredMachineDays);
        Assert.Equal(0, report.QualifiedDays);

        Assert.Equal("unavailable", report.Total.Status);
        AssertNullQuantities(report.Total);

        var machineDay = Assert.Single(report.MachineDays);
        var occurrence = Assert.Single(machineDay.Occurrences);

        Assert.Equal("unavailable", occurrence.Result.Status);
        Assert.Equal(reason, occurrence.Result.Reason);
        Assert.Equal(1, occurrence.Result.ScheduledOccurrences);
        Assert.Equal(0, occurrence.Result.QualifiedOccurrences);

        AssertNullQuantities(occurrence.Result);
    }

    [Theory]
    [InlineData("missing-roster", "missing", "unavailable", 0, 0)]
    [InlineData("unscheduled", "unscheduled", "unscheduled", 1, 1)]
    public async Task DistinguishesMissingAndExplicitEmptyRosters(
        string scenario,
        string rosterStatus,
        string resultStatus,
        int covered,
        int unscheduled)
    {
        var fixture = new HistoricalProductionHttpTestFixture
        {
            Scenario = scenario
        };

        await using var app = await CreateAppAsync(fixture);
        using var client = app.GetTestClient();

        using var response = await client.PostAsJsonAsync(
            Route, HistoricalProductionHttpTestFixture.CreateRequest());

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var report = await response.Content
            .ReadFromJsonAsync<HistoricalProductionResponse>();

        Assert.NotNull(report);
        Assert.Equal(1, fixture.Calls);
        Assert.Equal(1, report.ExpectedMachineDays);
        Assert.Equal(covered, report.CoveredMachineDays);
        Assert.Equal(unscheduled, report.UnscheduledMachineDays);
        Assert.Equal(resultStatus, report.Total.Status);

        AssertNullQuantities(report.Total);

        var machineDay = Assert.Single(report.MachineDays);

        Assert.Equal(rosterStatus, machineDay.RosterStatus);
        Assert.Empty(machineDay.Occurrences);
        Assert.Equal(resultStatus, machineDay.Result.Status);

        if (scenario == "missing-roster")
        {
            Assert.Equal("MissingRosterCoverage", report.Total.Reason);
            Assert.Null(machineDay.RosterRevision);
        }
        else
        {
            Assert.Null(report.Total.Reason);
            Assert.Equal(1UL, machineDay.RosterRevision);
        }
    }

    [Theory]
    [InlineData("missing-from")]
    [InlineData("missing-through")]
    [InlineData("reversed-range")]
    [InlineData("oversized-range")]
    [InlineData("empty-sources")]
    [InlineData("null-sources")]
    [InlineData("null-source")]
    [InlineData("duplicate-machine")]
    [InlineData("empty-machine")]
    [InlineData("empty-site")]
    [InlineData("oversized-site")]
    [InlineData("oversized-machine-days")]
    [InlineData("oversized-machine-count")]
    public async Task RejectsInvalidRequestsBeforeReadingEvidence(
        string scenario)
    {
        var fixture = new HistoricalProductionHttpTestFixture();

        await using var app = await CreateAppAsync(fixture);
        using var client = app.GetTestClient();

        var request = HistoricalProductionHttpTestFixture.CreateRequest();

        var date = request.FromInclusive;
        var source = request.Sources!.Single()!;

        object invalid = scenario switch
        {
            "missing-from" => new
            {
                throughInclusive = date,
                sources = request.Sources
            },

            "missing-through" => new
            {
                fromInclusive = date,
                sources = request.Sources
            },

            "reversed-range" => request with
            {
                ThroughInclusive = date.AddDays(-1)
            },

            "oversized-range" => request with
            {
                ThroughInclusive = date.AddDays(31)
            },

            "empty-sources" => request with
            {
                Sources = []
            },

            "null-sources" => request with
            {
                Sources = null
            },

            "null-source" => request with
            {
                Sources = [null]
            },

            "duplicate-machine" => request with
            {
                Sources = [source, source]
            },

            "empty-machine" => request with
            {
                Sources = [source with { MachineId = Guid.Empty }]
            },

            "empty-site" => request with
            {
                Sources = [source with { SiteId = " " }]
            },

            "oversized-site" => request with
            {
                Sources = [source with { SiteId = new string('x', 257) }]
            },

            "oversized-machine-days" => request with
            {
                ThroughInclusive = date.AddDays(30),
                Sources = Enumerable.Range(0, 10)
                    .Select(_ => source with
                    {
                        MachineId = Guid.NewGuid()
                    }).ToArray()
            },

            "oversized-machine-count" => request with
            {
                Sources = Enumerable.Range(0, 101)
                    .Select(_ => source with
                    {
                        MachineId = Guid.NewGuid()
                    }).ToArray()
            },

            _ => throw new ArgumentException(
                "Unknown scenario.", nameof(scenario))
        };

        using var response = await client.PostAsJsonAsync(Route, invalid);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0, fixture.Calls);
    }

    [Fact]
    public async Task UnsupportedProviderDoesNotResolveSqlEvidenceReader()
    {
        await using var app = await CreateAppAsync(
            null, "unsupported-provider");

        using var client = app.GetTestClient();

        using var response = await client.PostAsJsonAsync(
            Route, HistoricalProductionHttpTestFixture.CreateRequest());

        Assert.Equal(
            HttpStatusCode.ServiceUnavailable,
            response.StatusCode);
    }

    [Fact]
    public async Task MissingProviderDoesNotResolveSqlEvidenceReader()
    {
        await using var app = await CreateAppAsync(null, null);
        using var client = app.GetTestClient();

        using var response = await client.PostAsJsonAsync(
            Route, HistoricalProductionHttpTestFixture.CreateRequest());

        Assert.Equal(
            HttpStatusCode.ServiceUnavailable,
            response.StatusCode);
    }

    [Fact]
    public async Task CancellationReachesHistoricalEvidenceReader()
    {
        var fixture = new HistoricalProductionHttpTestFixture
        {
            Scenario = "cancel"
        };

        await using var app = await CreateAppAsync(fixture);
        using var client = app.GetTestClient();
        using var cancellation = new CancellationTokenSource();

        var pending = client.PostAsJsonAsync(
            Route,
            HistoricalProductionHttpTestFixture.CreateRequest(),
            cancellation.Token);

        await fixture.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            async () => await pending);

        await fixture.CancellationObserved.Task.WaitAsync(
            TimeSpan.FromSeconds(5));
    }

    [Theory]
    [InlineData("selection-limit", HttpStatusCode.BadRequest)]
    [InlineData("internal-argument-error", HttpStatusCode.InternalServerError)]
    public async Task DistinguishesSelectionLimitFromInternalFailure(
        string scenario,
        HttpStatusCode expectedStatus)
    {
        var fixture = new HistoricalProductionHttpTestFixture
        {
            Scenario = scenario
        };

        await using var app = await CreateAppAsync(fixture);
        using var client = app.GetTestClient();

        using var response = await client.PostAsJsonAsync(
            Route,
            HistoricalProductionHttpTestFixture.CreateRequest());

        Assert.Equal(expectedStatus, response.StatusCode);
        Assert.Equal(1, fixture.Calls);

        if (scenario == "selection-limit")
        {
            var body = await response.Content.ReadAsStringAsync();

            Assert.Contains("900 shift occurrences", body);
        }
    }

    [Theory]
    [InlineData(-2, HttpStatusCode.GatewayTimeout)]
    [InlineData(1222, HttpStatusCode.ServiceUnavailable)]
    [InlineData(207, HttpStatusCode.InternalServerError)]
    public async Task ClassifiesSqlReportingFailure(
        int expectedSqlNumber,
        HttpStatusCode expectedStatus)
    {
        await using var database =
            await SqlStartupIsolatedDatabase.CreateAsync();

        await using var connection =
            new Microsoft.Data.SqlClient.SqlConnection(
                database.ConnectionString);

        await connection.OpenAsync();

        await using var command = connection.CreateCommand();

        await using var blocker =
            new Microsoft.Data.SqlClient.SqlConnection(
                database.ConnectionString);

        await blocker.OpenAsync();

        if (expectedSqlNumber == 1222)
        {
            await using var setup = blocker.CreateCommand();

            setup.CommandText = """
                CREATE TABLE dbo.HistoricalProductionLockTest
                (
                    Id int NOT NULL PRIMARY KEY,
                    Quantity int NOT NULL
                );

                INSERT dbo.HistoricalProductionLockTest
                    (Id, Quantity)
                VALUES (1, 100);
                """;

            await setup.ExecuteNonQueryAsync();
        }

        await using var blockingTransaction =
            (Microsoft.Data.SqlClient.SqlTransaction)
                await blocker.BeginTransactionAsync();

        if (expectedSqlNumber == 1222)
        {
            await using var hold = blocker.CreateCommand();

            hold.Transaction = blockingTransaction;

            hold.CommandText = """
                UPDATE dbo.HistoricalProductionLockTest
                    WITH (TABLOCKX)
                SET Quantity = 200
                WHERE Id = 1;
                """;

            await hold.ExecuteNonQueryAsync();
        }

        command.CommandTimeout = 10;

        switch (expectedSqlNumber)
        {
            case -2:
                command.CommandTimeout = 1;
                command.CommandText =
                    "WAITFOR DELAY '00:00:05';";
                break;

            case 1222:
                command.CommandText =
                    """
                    SET LOCK_TIMEOUT 1000;

                    SELECT Quantity
                    FROM dbo.HistoricalProductionLockTest
                        WITH (READCOMMITTEDLOCK)
                    WHERE Id = 1;
                    """;;
                break;

            case 207:
                command.CommandText =
                    "SELECT NonexistentColumn FROM sys.objects;";
                break;

            default:
                throw new InvalidOperationException(
                    "Unsupported SQL failure scenario.");
        }

        var fixture = new HistoricalProductionHttpTestFixture
        {
            BeforeReadAsync = async token =>
            {
                try
                {
                    await command.ExecuteNonQueryAsync(token);
                }
                catch (Microsoft.Data.SqlClient.SqlException exception)
                {
                    Assert.Equal(
                        expectedSqlNumber, exception.Number);

                    throw;
                }

                throw new InvalidOperationException(
                    "Expected SQL failure did not occur.");
            }
        };

        await using var app = await CreateAppAsync(fixture);
        using var client = app.GetTestClient();

        using var response = await client.PostAsJsonAsync(
            Route,
            HistoricalProductionHttpTestFixture.CreateRequest());

        Assert.Equal(expectedStatus, response.StatusCode);
        Assert.Equal(1, fixture.Calls);

        var body = await response.Content.ReadAsStringAsync();

        Assert.DoesNotContain("NonexistentColumn", body);
        Assert.DoesNotContain("WAITFOR", body);
        Assert.DoesNotContain("RAISERROR", body);
        Assert.DoesNotContain(database.ConnectionString, body);

        using var problem = System.Text.Json.JsonDocument.Parse(body);

        Assert.Equal(
            (int)expectedStatus,
            problem.RootElement.GetProperty("status").GetInt32());
    }

    private static void AssertCalculated(
        HistoricalProductionResultResponse result,
        long accepted,
        int percent)
    {
        Assert.Equal("calculated", result.Status);
        Assert.Null(result.Reason);
        Assert.Equal("pieces", result.QuantityUnit);
        Assert.Equal(100m, result.PlannedQuantity);
        Assert.Equal(accepted, result.AcceptedQuantity);
        Assert.Equal((decimal)percent, result.AttainmentPercent);
        Assert.Equal(100m - accepted, result.Shortfall);
        Assert.Equal(1, result.ScheduledOccurrences);
        Assert.Equal(1, result.QualifiedOccurrences);
    }

    private static void AssertNullQuantities(
        HistoricalProductionResultResponse result)
    {
        Assert.Null(result.QuantityUnit);
        Assert.Null(result.PlannedQuantity);
        Assert.Null(result.AcceptedQuantity);
        Assert.Null(result.Shortfall);
        Assert.Null(result.AttainmentPercent);
    }

    private static async Task<WebApplication> CreateAppAsync(
        HistoricalProductionHttpTestFixture? fixture,
        string? provider = "SqlServer")
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();

        builder.Services.AddFactoryConnectOperationalMetricReporting();

        if (provider is not null)
        {
            builder.Services.AddSingleton(
                new PersistenceOptions(provider));
        }

        if (fixture is not null)
        {
            builder.Services.AddSingleton<IHistoricalProductionEvidenceReader>(
                fixture);

            builder.Services.AddSingleton<
                HistoricalProductionReportingService>();
        }
        else
        {
            builder.Services.AddSingleton<HistoricalProductionReportingService>(
                _ => throw new InvalidOperationException(
                    "Reporting service must not be resolved."));
        }

        var app = builder.Build();

        app.UseExceptionHandler();
        app.MapOperationalMetricReportingEndpoints();

        await app.StartAsync();

        return app;
    }
}
