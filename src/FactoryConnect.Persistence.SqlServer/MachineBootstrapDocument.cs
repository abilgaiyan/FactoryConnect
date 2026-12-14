using System.Text.Json;
using System.Text.Json.Serialization;

namespace FactoryConnect.Persistence.SqlServer;

public sealed record MachineBootstrapEntry(AcquisitionMasterPayload Acquisition,
    MachineSignalMasterPayload Signals, ProductionQuantityMasterPayload Quantity,
    CncQuantityCounterBinding? Counter, ProductionContextMasterPayload Context);

public sealed record MachineBootstrapDocument(int Version, MachineBootstrapEntry[] Machines)
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    public static MachineBootstrapDocument Read(string json)
    {
        var document = JsonSerializer.Deserialize<MachineBootstrapDocument>(json, Options)
            ?? throw new ArgumentException("Machine bootstrap document is required.");
        document.Validate();
        return document;
    }

    public void Validate()
    {
        if (Version != 1 || Machines is null || Machines.Length == 0)
            throw new ArgumentException("Version 1 machine bootstrap entries are required.");
        var ids = new HashSet<Guid>();
        foreach (var entry in Machines)
        {
            if (entry is null || entry.Acquisition is null || entry.Signals is null ||
                entry.Quantity is null || entry.Context is null)
                throw new ArgumentException("Complete machine masters are required.");
            entry.Acquisition.Validate();
            entry.Signals.Validate();
            entry.Quantity.Validate();
            entry.Context.Validate();
            var id = entry.Acquisition.MachineId;
            var stream = $"mtconnect:{entry.Acquisition.DeviceKey.Trim().ToUpperInvariant()}";
            if (!ids.Add(id) || entry.Signals.MachineId != id || entry.Quantity.MachineId != id ||
                entry.Context.MachineId != id || entry.Signals.StreamKey != stream ||
                entry.Context.ActivityStreamKey != stream)
                throw new ArgumentException("Duplicate or inconsistent machine and stream identities.");
            if (entry.Quantity.Source == ProductionQuantitySource.CncCounter)
            {
                if (entry.Counter is null)
                    throw new ArgumentException("CNC quantity requires a counter binding.");
                entry.Counter.ValidateAgainst(entry.Quantity, entry.Acquisition, entry.Signals);
            }
            else if (entry.Counter is not null)
                throw new ArgumentException("Supervisor quantity cannot commission a CNC counter binding.");
        }
    }
}

public sealed record MachineBootstrapReceipt(Guid MachineId, string Master, bool Created);

public sealed class SqlServerMachineBootstrapStore(string connectionString)
{
    // Each master owns its transaction. A failed step stops the run; previously
    // committed steps remain durable and exact retries are safe. No activation.
    public async Task ImportAsync(MachineBootstrapDocument document, Guid actorId,
        Action<MachineBootstrapReceipt> report, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(report);
        document.Validate();
        if (actorId == Guid.Empty) throw new ArgumentException("Actor is required.", nameof(actorId));
        var acquisition = new SqlServerAcquisitionMasterStore(connectionString);
        var signals = new SqlServerMachineSignalMasterStore(connectionString);
        var quantity = new SqlServerProductionQuantityMasterStore(connectionString);
        var counter = new SqlServerCncCounterBindingStore(connectionString);
        var context = new SqlServerProductionContextMasterStore(connectionString);
        foreach (var entry in document.Machines.OrderBy(item => item.Acquisition.MachineId))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var id = entry.Acquisition.MachineId;
            report(new(id, "Acquisition", await acquisition.ImportInitialAsync(entry.Acquisition, actorId, cancellationToken)));
            report(new(id, "Signals", await signals.ImportInitialAsync(entry.Signals, actorId, cancellationToken)));
            report(new(id, "Quantity", await quantity.ImportInitialAsync(entry.Quantity, actorId, cancellationToken)));
            if (entry.Counter is not null)
                report(new(id, "Counter", await counter.ImportInitialAsync(entry.Counter, actorId, cancellationToken)));
            report(new(id, "Context", await context.ImportInitialAsync(entry.Context, actorId, cancellationToken)));
        }
    }
}
