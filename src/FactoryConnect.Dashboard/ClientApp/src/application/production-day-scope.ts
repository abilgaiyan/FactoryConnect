import type { DashboardRuntimeSource } from "./runtime-configuration.ts";

export function productionDayScope(sources: readonly DashboardRuntimeSource[], line: string, machine: string) {
  const lineKey = (source: DashboardRuntimeSource) => JSON.stringify([source.siteId, source.productionLineId]);
  const machineKey = (source: DashboardRuntimeSource) => JSON.stringify([source.siteId, source.machineId]);
  const options = (rows: readonly DashboardRuntimeSource[], key: (source: DashboardRuntimeSource) => string,
    label: (source: DashboardRuntimeSource) => string) => [...new Map(rows.map(source => [key(source), { id: key(source), label: label(source) }])).values()];
  const lines = options(sources, lineKey, source => source.organization?.lineName ?? source.groupName ?? source.productionLineId);
  const selectedLine = lines.some(option => option.id === line) ? line : "";
  const lineSources = sources.filter(source => !selectedLine || lineKey(source) === selectedLine);
  const machines = options(lineSources, machineKey, source => source.displayName);
  const selectedMachine = machines.some(option => option.id === machine) ? machine : "";
  return { lines, machines, line: selectedLine, machine: selectedMachine,
    sources: lineSources.filter(source => !selectedMachine || machineKey(source) === selectedMachine) };
}
