import { useEffect, useState } from "react";
import { ProductionComparisonGraphs, type ComparisonRow } from "./ProductionComparisonGraphs.tsx";
import { aggregateDailyProduction } from "../application/daily-production-aggregation.ts";
import { readShiftTargetAchievement } from "./SupervisorTargetAchievement.tsx";
import type { ShiftPerformanceMachine, ShiftPerformanceShift } from "./shift-performance-model.ts";

type Occurrence = { machine: ShiftPerformanceMachine; shift: ShiftPerformanceShift };
type Result = Awaited<ReturnType<typeof readShiftTargetAchievement>>["result"];
const pageSize = 10;
export function ManagementProductionReport({ occurrences }: { readonly occurrences: readonly Occurrence[] }) {
  const [dailyAttempt, setDailyAttempt] = useState(0);
  const [daily, setDaily] = useState<{ key: string; result: ReturnType<typeof aggregateDailyProduction>; rows: ComparisonRow[] }>();
  const dailyKey = JSON.stringify([dailyAttempt, occurrences.map(({machine, shift}) => [machine.machineId, shift.shift])]);
  useEffect(() => {
    if (!dailyAttempt || occurrences.length > 300) return;
    const controller = new AbortController();
    void (async () => {
      const rows: ComparisonRow[] = [];
      for (const {machine, shift} of occurrences) {
        if (controller.signal.aborted) return;
        const occurrenceKey = JSON.stringify([machine.machineId, shift.shift]);
        const group = { machineKey: machine.machineId, machineLabel: machine.displayName,
          shiftKey: JSON.stringify([machine.siteId, shift.shift.shiftId]), shiftLabel: shift.shift.shiftId + " · " + machine.siteId };
        try {
          const {result, quantityUnit} = await readShiftTargetAchievement(machine, shift, controller.signal);
          rows.push({...group, occurrenceKey, result, quantityUnit});
        } catch {
          rows.push({...group, occurrenceKey, quantityUnit: "", result: {state:"unavailable", reason:"ReadFailed"}});
        }
      }
      if (!controller.signal.aborted) setDaily({key: dailyKey, result: aggregateDailyProduction(rows), rows});
    })();
    return () => controller.abort();
  }, [dailyKey]);
  const dailyResult = daily?.key === dailyKey ? daily.result : undefined;
  const [page, setPage] = useState(0);
  const [attempt, setAttempt] = useState(0);
  const [loaded, setLoaded] = useState<{ key: string; rows: Result[] }>();
  const key = JSON.stringify([page, attempt, occurrences.map(({machine, shift}) => [machine.machineId, shift.shift])]);
  useEffect(() => {
    if (!attempt) return;
    const controller = new AbortController();
    const visible = occurrences.slice(page * pageSize, (page + 1) * pageSize);
    void (async () => {
      const rows: Result[] = [];
      for (const {machine, shift} of visible) {
        if (controller.signal.aborted) return;
        try {
          rows.push((await readShiftTargetAchievement(machine, shift, controller.signal)).result);
        } catch {
          rows.push({state: "unavailable", reason: "ReadFailed"});
        }
      }
      if (!controller.signal.aborted) setLoaded({key, rows});
    })();
    return () => controller.abort();
  }, [key]);
  const visible = occurrences.slice(page * pageSize, (page + 1) * pageSize);
  const rows = loaded?.key === key ? loaded.rows : undefined;
  return <section aria-label="Management production report">
    <h3>Production day totals — selected occurrences</h3>
    <p>Totals cover all selected occurrences, not just the visible page. Filters may exclude shifts or machines; this is not a verified complete factory day.</p>
    <button type="button" disabled={!occurrences.length || occurrences.length > 300 || (!!dailyAttempt && !dailyResult)}
      onClick={() => setDailyAttempt(n => n + 1)}>{dailyAttempt ? "Refresh production totals" : "Load production totals"}</button>
    {occurrences.length > 300 && <p>Select at most 300 shift occurrences for totals.</p>}
    {!!dailyAttempt && !dailyResult && <p role="status">Loading production totals…</p>}
    {dailyResult?.state === "unavailable" && <p role="status">Totals unavailable: {dailyResult.reason}. Missing evidence is not zero.</p>}
    {dailyResult?.state === "calculated" && <dl>
      <dt>Planned</dt><dd>{dailyResult.planned} {dailyResult.quantityUnit}</dd>
      <dt>Accepted</dt><dd>{dailyResult.accepted} {dailyResult.quantityUnit}</dd>
      <dt>Shortfall</dt><dd>{dailyResult.shortfall} {dailyResult.quantityUnit}</dd>
      <dt>Achievement</dt><dd>{dailyResult.percent.toFixed(2)}%
        <progress max={100} value={Math.min(100, dailyResult.percent)} aria-label="Production target achievement" /></dd>
      <dt>Compared occurrences</dt><dd>{dailyResult.occurrences}</dd>
    </dl>}
    {daily?.key === dailyKey && <ProductionComparisonGraphs rows={daily.rows} />}
    <h3>Shift production report</h3>
    <p>Selected machine and shift occurrences. Accepted production is not necessarily good quantity. Missing evidence is not zero.</p>
    <button type="button" onClick={() => setAttempt(n => n + 1)}>{attempt ? "Refresh production report" : "Load production report"}</button>
    {attempt > 0 && !rows && <p role="status">Loading production report…</p>}
    {rows && <table><thead><tr><th>Machine</th><th>Shift</th><th>Planned</th><th>Accepted</th><th>Achievement</th></tr></thead>
      <tbody>{visible.map(({machine, shift}, i) => {
        const row = rows[i];
        return <tr key={JSON.stringify([machine.machineId, shift.shift])}><td>{machine.displayName}</td><td>{shift.shift.shiftId} · {shift.shift.startsAtUtc}</td>
          {row?.state === "calculated" ? <><td>{row.target}</td><td>{row.acceptedActual}</td><td>{row.percent.toFixed(1)}%</td></> :
            <td colSpan={3}>Unavailable: {row?.state === "unavailable" ? row.reason : "Missing evidence"}</td>}</tr>;
      })}</tbody></table>}
    <p>Page {page + 1} of {Math.max(1, Math.ceil(occurrences.length / pageSize))}</p>
    <button type="button" disabled={page === 0} onClick={() => setPage(n => n - 1)}>Previous production page</button>
    <button type="button" disabled={(page + 1) * pageSize >= occurrences.length} onClick={() => setPage(n => n + 1)}>Next production page</button>
  </section>;
}
