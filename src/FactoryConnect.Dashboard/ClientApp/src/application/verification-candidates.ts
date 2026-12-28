import type { DashboardRuntimeSource } from "./runtime-configuration.ts";
import type { AuthoritativeProductionDayResult } from "./production-day-reporting.ts";

type Item = AuthoritativeProductionDayResult["items"][number];

export function candidates(items: Item[], source: DashboardRuntimeSource, day: string) {
  return items.filter(item => item.scope === "production-day" && item.productionDay?.businessDate === day &&
    item.productionDay.siteId.toLowerCase() === source.siteId.toLowerCase() &&
    item.machineId.toLowerCase() === source.machineId.toLowerCase() && item.processorId === source.processorId &&
    item.historicalVerificationContract === "historical/archive-result/1" &&
    (item.historicalVerificationStatus === "Pending" || item.historicalVerificationStatus === "Verified") &&
    typeof item.resultId === "string" && /^[a-f0-9]{64}$/i.test(item.resultId));
}
