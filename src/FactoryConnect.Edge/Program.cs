using FactoryConnect.Edge;

var builder = Host.CreateApplicationBuilder(args);
if (builder.Configuration.GetValue<bool>("AcquisitionDiagnostics:Enabled"))
    builder.Services.AddHostedService<AcquisitionTimingLogListener>();

var sqlInventory = await EdgeAcquisitionInventoryLoader.LoadAsync(builder.Configuration, CancellationToken.None);
var contextMasters = await EdgeProductionContextMasterLoader.LoadAsync(builder.Configuration, sqlInventory, CancellationToken.None);
var planningSnapshots = await EdgePlanningSnapshotLoader.LoadAsync(builder.Configuration, CancellationToken.None, contextMasters);
var signalMasters = await EdgeSignalMasterLoader.LoadAsync(builder.Configuration, sqlInventory, CancellationToken.None);
var quantityMasters = await EdgeQuantityMasterLoader.LoadAsync(builder.Configuration, sqlInventory, CancellationToken.None);
var cncBindings = await EdgeQuantityMasterLoader.LoadCncBindingsAsync(builder.Configuration, quantityMasters, CancellationToken.None);
builder.Services.AddFactoryConnectEdgeApplication(builder.Configuration, planningSnapshots, sqlInventory, signalMasters, quantityMasters, cncBindings, contextMasters);
builder.Services.AddSingleton<IEdgeStartupCancellationRegistrationFactory,
    EdgeStartupCancellationRegistrationFactory>();

var host = builder.Build();

await EdgePersistenceStartup.RunAsync(
    host.Services,
    () => host.RunAsync());
