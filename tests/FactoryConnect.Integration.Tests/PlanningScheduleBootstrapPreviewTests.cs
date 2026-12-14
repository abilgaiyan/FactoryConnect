using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FactoryConnect.Persistence.SqlServer;

namespace FactoryConnect.Integration.Tests;

public sealed class PlanningScheduleBootstrapPreviewTests
{
    private const string Document = """
        {
          "siteId": "11111111-1111-1111-1111-111111111111",
          "effectiveFrom": "2027-01-01",
          "shifts": [{
            "name": "Night", "start": "22:00:00", "end": "06:00:00",
            "shiftId": "22222222-2222-2222-2222-222222222222",
            "assignmentId": "33333333-3333-3333-3333-333333333333",
            "machineId": "44444444-4444-4444-4444-444444444444",
            "timeZoneId": "UTC", "effectiveFrom": "2027-01-01",
            "effectiveTo": "2027-12-31",
            "breaks": [{"start": "01:00:00", "end": "01:30:00", "startDayOffset": 1}]
          }]
        }
        """;

    [Fact]
    public void PreviewPreservesCommissionedMetadataAndFingerprintsExactBytes()
    {
        var bytes = Encoding.UTF8.GetBytes(Document);
        var result = PlanningScheduleBootstrapPreview.Read(bytes);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(bytes)), result.SourceSha256);
        Assert.Equal(result.SourceSha256, PlanningScheduleBootstrapPreview.Read(bytes).SourceSha256);
        Assert.NotEqual(result.SourceSha256,
            PlanningScheduleBootstrapPreview.Read(Encoding.UTF8.GetBytes(Document + " ")).SourceSha256);
        Assert.Equal(Guid.Parse("11111111-1111-1111-1111-111111111111"), result.Schedule.SiteId);
        Assert.Equal(new DateOnly(2027, 1, 1), result.Schedule.EffectiveFrom);
        var shift = Assert.Single(result.Schedule.Shifts);
        Assert.Equal(Guid.Parse("22222222-2222-2222-2222-222222222222"), shift.ShiftId);
        Assert.Equal(Guid.Parse("33333333-3333-3333-3333-333333333333"), shift.AssignmentId);
        Assert.Equal(Guid.Parse("44444444-4444-4444-4444-444444444444"), shift.MachineId);
        Assert.Equal("UTC", shift.TimeZoneId);
        Assert.Equal(new DateOnly(2027, 12, 31), shift.EffectiveTo);
        Assert.Equal(1, Assert.Single(shift.Breaks).StartDayOffset);
    }

    [Theory]
    [InlineData("shiftId")]
    [InlineData("assignmentId")]
    [InlineData("timeZoneId")]
    [InlineData("startDayOffset")]
    public void UnknownFieldsAreRejected(string property)
    {
        var bytes = Encoding.UTF8.GetBytes(Document.Replace(property, "unsupportedProperty", StringComparison.Ordinal));
        Assert.Throws<JsonException>(() => PlanningScheduleBootstrapPreview.Read(bytes));
    }

    [Theory]
    [InlineData("\"shiftId\": \"22222222-2222-2222-2222-222222222222\",")]
    [InlineData("\"assignmentId\": \"33333333-3333-3333-3333-333333333333\",")]
    [InlineData("\"timeZoneId\": \"UTC\",")]
    [InlineData(", \"startDayOffset\": 1")]
    public void MissingCommissionedMetadataIsRejected(string fragment)
    {
        var bytes = Encoding.UTF8.GetBytes(Document.Replace(fragment, "", StringComparison.Ordinal));
        Assert.Throws<ArgumentException>(() => PlanningScheduleBootstrapPreview.Read(bytes));
    }

    [Fact]
    public void InvalidOvernightOffsetAndOversizedDocumentAreRejected()
    {
        var bytes = Encoding.UTF8.GetBytes(Document.Replace("\"startDayOffset\": 1", "\"startDayOffset\": 0", StringComparison.Ordinal));
        Assert.Throws<ArgumentException>(() => PlanningScheduleBootstrapPreview.Read(bytes));
        Assert.Throws<ArgumentException>(() => PlanningScheduleBootstrapPreview.Read([]));
        Assert.Throws<ArgumentException>(() => PlanningScheduleBootstrapPreview.Read(new byte[1_048_577]));
    }
}
