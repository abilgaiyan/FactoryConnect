import { selectedDays, validateRangeSelection } from "./date-range-reporting.ts";
import { queryAuthoritativeProductionDayShifts } from "./production-day-shift-reporting.ts";
import { aggregateHistoricalProduction, type HistoricalProductionDay } from "./historical-production-aggregation.ts";
import type { DashboardRuntimeSource } from "./runtime-configuration.ts";
import type { ReportingClient, ProductionDayShiftPage } from "../api/reporting/index.ts";
import type { TargetAttainment } from "./accepted-shift-target-attainment.ts";

type Shift = ProductionDayShiftPage["items"][number]["shift"];
type ReadTarget = (machine: {machineId:string}, shift: {shift:Shift}, signal:AbortSignal) =>
  Promise<{result:TargetAttainment; quantityUnit:string}>;

export async function readHistoricalProduction(from:string, through:string,
  sources:readonly DashboardRuntimeSource[], client:Pick<ReportingClient,"queryProductionDayShiftMetrics">,
  readTarget:ReadTarget, signal:AbortSignal) {
  const count = validateRangeSelection(from,through,sources.length);
  if (!sources.length || count > 31 || sources.length * count > 300)
    throw new Error("Select at most 31 days and 300 source/day combinations");
  const identity = (machineId:string, processorId:string, siteId:string) =>
    JSON.stringify([machineId.toLowerCase(),processorId,siteId]);
  const expected = new Set(sources.map(s=>identity(s.machineId,s.processorId,s.siteId)));
  if (expected.size !== sources.length || new Set(sources.map(s=>s.machineId.toLowerCase())).size !== sources.length)
    throw new Error("Select one reporting source per machine");
  const days: HistoricalProductionDay[] = [];
  const machineDays = new Map(sources.map(s=>[s.machineId.toLowerCase(), [] as HistoricalProductionDay[]]));
  let occurrences = 0;
  const seen = new Set<string>();
  for (const day of selectedDays(from,through)) {
    signal.throwIfAborted();
    const {items} = await queryAuthoritativeProductionDayShifts(day,sources,client,{signal});
    const covered = new Set<string>();
    const rows: HistoricalProductionDay["occurrences"][number][] = [];
    const byMachine = new Map<string, HistoricalProductionDay["occurrences"][number][]>();
    for (const item of items) {
      const key = identity(item.machineId,item.processorId,item.productionDay.siteId);
      if (!expected.has(key) || item.productionDay.businessDate !== day ||
          item.shift.siteId !== item.productionDay.siteId ||
          Object.values(item.context).some(v=>v!==null))
        throw new Error("Unexpected historical shift identity");
      const occurrenceKey = JSON.stringify([item.machineId.toLowerCase(),item.shift.siteId,
        item.shift.shiftScheduleAssignmentId,item.shift.shiftId,item.shift.startsAtUtc,item.shift.endsAtUtc]);
      if (seen.has(occurrenceKey)) throw new Error("Duplicate historical shift occurrence");
      seen.add(occurrenceKey); covered.add(key);
      if (++occurrences > 900) throw new Error("Select at most 900 shift occurrences");
      signal.throwIfAborted();
      const machineRows = byMachine.get(item.machineId.toLowerCase()) ?? [];
      byMachine.set(item.machineId.toLowerCase(),machineRows);
      try {
        const result = await readTarget({machineId:item.machineId},{shift:item.shift},signal);
        const row = {occurrenceKey,...result};
        rows.push(row); machineRows.push(row);
      } catch {
        signal.throwIfAborted();
        const row = {occurrenceKey,quantityUnit:"",result:{state:"unavailable" as const,reason:"ReadFailed"}};
        rows.push(row); machineRows.push(row);
      }
    }
    days.push({day,rosterCovered:covered.size===expected.size,occurrences:rows});
    for(const [machineId,entries] of machineDays) {
      const occurrences = byMachine.get(machineId) ?? [];
      entries.push({day,rosterCovered:occurrences.length>0,occurrences});
    }
  }
  return {...aggregateHistoricalProduction(from,through,days),machineDays};
}
