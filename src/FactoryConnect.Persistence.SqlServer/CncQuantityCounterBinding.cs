using FactoryConnect.Abstractions;

namespace FactoryConnect.Persistence.SqlServer;

// Configuration binding only. This does not establish observation continuity,
// counter delta semantics, good/rejected classification or production admission.
public sealed record CncQuantityCounterBinding(
    Guid MachineId, string AcquisitionStreamKey, string Source, string Address, string SignalKey)
{
    public void ValidateAgainst(ProductionQuantityMasterPayload quantity,
        AcquisitionMasterPayload acquisition, MachineSignalMasterPayload signals)
    {
        ArgumentNullException.ThrowIfNull(quantity);
        ArgumentNullException.ThrowIfNull(acquisition);
        ArgumentNullException.ThrowIfNull(signals);
        quantity.Validate();
        acquisition.Validate();
        signals.Validate();
        if (MachineId == Guid.Empty || quantity.MachineId != MachineId ||
            acquisition.MachineId != MachineId || signals.MachineId != MachineId ||
            quantity.Source != ProductionQuantitySource.CncCounter ||
            string.IsNullOrWhiteSpace(Source) || string.IsNullOrWhiteSpace(Address) ||
            string.IsNullOrWhiteSpace(SignalKey))
            throw new ArgumentException("CNC counter binding requires the same commissioned machine and CNC quantity authority.");
        var expectedStream = $"mtconnect:{acquisition.DeviceKey.Trim().ToUpperInvariant()}";
        if (!string.Equals(AcquisitionStreamKey, expectedStream, StringComparison.Ordinal) ||
            !string.Equals(signals.StreamKey, expectedStream, StringComparison.Ordinal))
            throw new ArgumentException("CNC counter binding differs from commissioned acquisition identity.");
        var matches = signals.Mappings.Where(mapping =>
            string.Equals(mapping.Source, Source, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(mapping.Address, Address, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (matches.Length != 1 || matches[0].Type != SignalType.Counter || matches[0].Invert ||
            !string.Equals(matches[0].Source, Source, StringComparison.Ordinal) ||
            !string.Equals(matches[0].Address, Address, StringComparison.Ordinal) ||
            !string.Equals(matches[0].SignalKey, SignalKey, StringComparison.Ordinal) ||
            signals.Mappings.Count(mapping => string.Equals(mapping.SignalKey, SignalKey,
                StringComparison.OrdinalIgnoreCase)) != 1)
            throw new ArgumentException("CNC counter binding requires one exact non-inverted counter mapping and unique signal key.");
    }
}
