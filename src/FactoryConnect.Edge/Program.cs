using FactoryConnect.Edge;

var builder = Host.CreateApplicationBuilder(args);
if (builder.Configuration.GetValue<bool>("AcquisitionDiagnostics:Enabled"))
    builder.Services.AddHostedService<AcquisitionTimingLogListener>();

var planningSnapshots = await EdgePlanningSnapshotLoader.LoadAsync(builder.Configuration, CancellationToken.None);
var sqlInventory = await EdgeAcquisitionInventoryLoader.LoadAsync(builder.Configuration, CancellationToken.None);
builder.Services.AddFactoryConnectEdgeApplication(builder.Configuration, planningSnapshots, sqlInventory);
builder.Services.AddSingleton<IEdgeStartupCancellationRegistrationFactory,
    EdgeStartupCancellationRegistrationFactory>();

var host = builder.Build();

await EdgePersistenceStartup.RunAsync(
    host.Services,
    () => host.RunAsync());
