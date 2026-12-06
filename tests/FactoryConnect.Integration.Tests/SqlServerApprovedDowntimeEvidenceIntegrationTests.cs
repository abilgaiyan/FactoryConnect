using FactoryConnect.Persistence.SqlServer;

namespace FactoryConnect.Integration.Tests;

[Trait("Category", "SqlServerIntegration")]
public sealed class SqlServerApprovedDowntimeEvidenceIntegrationTests(SqlServerTestDatabaseFixture fixture)
    : IClassFixture<SqlServerTestDatabaseFixture>
{
    [Fact]
    public async Task ReadsOnlyApprovedOverlappingEvidenceForSelectedMachine()
    {
        var machine = Guid.NewGuid();
        var other = Guid.NewGuid();
        var start = new DateTimeOffset(2026,12,1,0,0,0,TimeSpan.Zero);
        var code = "TEST-" + Guid.NewGuid().ToString("N");
        var reasons = new SqlServerSupervisorDowntimeReasonStore(fixture.ConnectionString);
        await reasons.UpsertAsync(new SupervisorDowntimeReasonRecord(code,"Setup",null,true),start);
        var explanations = new SqlServerSupervisorDowntimeExplanationStore(fixture.ConnectionString);
        var reviews = new SqlServerSupervisorDowntimeExplanationReviewStore(fixture.ConnectionString);
        async Task<(Guid Id,Guid Decision)> Add(Guid owner,long position,int minute,string? decision)
        {
            var id = Guid.NewGuid();
            var decisionId = Guid.NewGuid();
            Assert.True(await explanations.AppendAsync(new(id,owner,"machine-state-activity",position,
                start.AddMinutes(minute),start.AddMinutes(minute+10),code,"Test stop","operator",start.AddHours(2))));
            if (decision is not null)
                Assert.True(await reviews.DecideAsync(owner,id,decisionId,decision,"Reviewed","reviewer",start.AddHours(3)));
            return (id,decisionId);
        }
        var approved = await Add(machine,1,0,"Approved");
        await Add(machine,2,10,"Rejected");
        await Add(machine,3,20,null);
        await Add(machine,4,30,"Approved");
        await Add(other,1,0,"Approved");
        var reader = new SqlServerApprovedDowntimeEvidenceReader(fixture.ConnectionString);
        var row = Assert.Single(await reader.ReadAsync(machine,start.AddMinutes(5),start.AddMinutes(30)));
        Assert.Equal(approved.Id,row.ExplanationId);
        Assert.Equal(approved.Decision,row.DecisionId);
        Assert.Equal(machine,row.MachineId);
        Assert.Equal("machine-state-activity",row.StateProcessorId);
        Assert.Equal(1L,row.ObservationPosition);
        Assert.Equal(start,row.StartsAtUtc);
        Assert.Equal(start.AddMinutes(10),row.EndsAtUtc);
        Assert.Equal(code,row.ReasonCode);
        Assert.Empty(await reader.ReadAsync(machine,start.AddMinutes(40),start.AddMinutes(50)));
    }
}
