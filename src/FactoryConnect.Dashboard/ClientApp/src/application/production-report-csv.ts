import type { ProductionDayOverviewModel } from "./production-day-presentation.ts";
import type { ShiftPerformanceOverview } from "../presentation/shift-performance-model.ts";

import type { DashboardRuntimeSource } from "./runtime-configuration.ts";

const columns = ["Production day", "Machine", "Machine ID", "Processor ID", "Production line", "Scope", "Shift ID", "Shift start UTC", "Shift end UTC", "Metric", "Status", "Value", "Unit", "Reason code", "Reason operand", "OEE qualification", "Historical verification"];
const keys = ["availability", "utilization", "performance", "quality", "oee"] as const;

function csvCell(value: string): string {
  const safe = /^\s*[=+@-]/.test(value) ? "'" + value : value;
  return '"' + safe.replace(/"/g, '""') + '"';
}

export function serializeProductionReportCsv(rows: string[][]): string {
  return "\uFEFF" + [columns, ...rows].map(row => row.map(csvCell).join(",")).join("\r\n");
}

export function productionDayCsv(model: ProductionDayOverviewModel, sources: readonly DashboardRuntimeSource[] = []): string {
  return serializeProductionReportCsv(model.groups.flatMap(group => group.machines.flatMap(machine => keys.map(key => {
    const metric = machine.metrics[key];
    const item = metric.kind === "missing" ? undefined : metric.reportItem;
    return [model.productionDay, machine.displayName, machine.machineId, machine.processorId, sources.find(source => source.machineId === machine.machineId && source.processorId === machine.processorId)?.productionLineId ?? "", "Production day", "", "", "", metric.metricKey, metric.kind,
      metric.kind === "calculated" ? String(metric.value) : "", metric.kind === "calculated" ? metric.unit : "",
      metric.kind === "unavailable" || metric.kind === "insufficient-evidence" ? metric.reasonCode ?? "" : "",
      metric.kind === "unavailable" || metric.kind === "insufficient-evidence" ? metric.reasonOperandName ?? "" : "",
      key === "oee" && metric.kind === "calculated" ? "Provisional" : "", item?.historicalVerificationStatus ?? ""];
  }))));
}

export function shiftPerformanceCsv(model: ShiftPerformanceOverview): string {
  return serializeProductionReportCsv(model.groups.flatMap(group => group.machines.flatMap(machine => machine.shifts.flatMap(shift => keys.map(key => {
    const metric = shift[key];
    return [model.productionDay, machine.displayName, machine.machineId, machine.processorId, shift.productionLineId, "Shift", shift.shift.shiftId, shift.shift.startsAtUtc, shift.shift.endsAtUtc, metric.metricKey, metric.state,
      metric.state === "calculated" ? String(metric.value) : "", metric.state === "calculated" ? metric.unit : "",
      metric.state === "unavailable" || metric.state === "insufficient-evidence" ? metric.reasonCode ?? "" : "",
      metric.state === "unavailable" || metric.state === "insufficient-evidence" ? metric.reasonOperandName ?? "" : "", "", ""];
  })))));
}
