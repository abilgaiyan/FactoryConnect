import type { DashboardRuntimeSource } from "./runtime-configuration.ts";
import type { AuthoritativeProductionDayResult } from "./production-day-reporting.ts";

type Item = AuthoritativeProductionDayResult["items"][number];

function matchesScope(item: Item, source: DashboardRuntimeSource, day: string) {
  return item.scope === "production-day" && item.productionDay?.businessDate === day &&
    item.productionDay.siteId.toLowerCase() === source.siteId.toLowerCase() &&
    item.machineId.toLowerCase() === source.machineId.toLowerCase() && item.processorId === source.processorId;
}

export function candidates(items: Item[], source: DashboardRuntimeSource, day: string) {
  return items.filter(item => matchesScope(item, source, day) &&
    item.historicalVerificationContract === "historical/archive-result/1" &&
    (item.historicalVerificationStatus === "Pending" || item.historicalVerificationStatus === "Verified") &&
    typeof item.resultId === "string" && /^[a-f0-9]{64}$/i.test(item.resultId));
}

// The fresh report can contain a replacement publication or no supported result.
// Neither can establish the status of the immutable result submitted earlier.
export function exactVerificationStatus(items: Item[], source: DashboardRuntimeSource, day: string, selected: Item) {
  if (!matchesScope(selected, source, day) || typeof selected.resultId !== "string" ||
      selected.historicalVerificationContract !== "historical/archive-result/1") return null;
  const matches = items.filter(item => matchesScope(item, source, day) &&
    item.metricKey === selected.metricKey && item.definitionVersion === selected.definitionVersion &&
    item.resultId?.toUpperCase() === selected.resultId?.toUpperCase() &&
    item.historicalVerificationContract === selected.historicalVerificationContract);
  if (matches.length !== 1) return null;
  const status = matches[0]?.historicalVerificationStatus;
  return status === "Pending" || status === "Verified" || status === "Invalid" ? status : null;
}
