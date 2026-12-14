using System.Security.Cryptography;
using System.Text.Json;

namespace FactoryConnect.Persistence.SqlServer;

public sealed record PlanningScheduleBootstrapInput(Guid SiteId, DateOnly EffectiveFrom,
    PlanningShiftDefinition[] Shifts);

public sealed record PlanningScheduleBootstrapPreviewResult(string SourceSha256,
    PlanningScheduleBootstrapInput Schedule);

// Accepts an explicitly mapped schedule document, not an arbitrary deployed settings file.
// Mapping of commissioned assignments and break ownership must precede this boundary.
public static class PlanningScheduleBootstrapPreview
{
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow
    };

    public static PlanningScheduleBootstrapPreviewResult Read(byte[] document)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (document.Length is 0 or > 1_048_576)
            throw new ArgumentException("Bootstrap document must be between one byte and one MiB.", nameof(document));
        var schedule = JsonSerializer.Deserialize<PlanningScheduleBootstrapInput>(document, SerializerOptions)
            ?? throw new ArgumentException("Bootstrap schedule is required.", nameof(document));
        if (schedule.SiteId == Guid.Empty || schedule.EffectiveFrom == default || schedule.Shifts is null)
            throw new ArgumentException("Site, effective date and shifts are required.", nameof(document));
        PlanningScheduleValidation.Validate(schedule.Shifts);
        foreach (var shift in schedule.Shifts)
        {
            if (shift.ShiftId is null || shift.AssignmentId is null ||
                string.IsNullOrWhiteSpace(shift.TimeZoneId) || shift.EffectiveFrom is null ||
                shift.Breaks.Any(window => window.StartDayOffset is null))
                throw new ArgumentException("Explicit commissioned identities, dates, time zone and break day offsets are required.", nameof(document));
        }
        return new(Convert.ToHexString(SHA256.HashData(document)), schedule);
    }
}
