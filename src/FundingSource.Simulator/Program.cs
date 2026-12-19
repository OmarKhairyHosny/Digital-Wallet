// The Funding Source simulator's own host (ADR 0009): its own process, on the port named by
// FUNDING_SOURCE_SIMULATOR_PORT, answering its own health check. Its behaviours come later.
var app = FundingSource.Simulator.SimulatorHost.Build(FundingSource.Simulator.SimulatorHost.CreateBuilder(args));
app.Run();
