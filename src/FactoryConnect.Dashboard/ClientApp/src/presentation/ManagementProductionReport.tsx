import { useEffect, useState } from "react";
import { ProductionComparisonGraphs, type ComparisonRow } from "./ProductionComparisonGraphs.tsx";
import { aggregateDailyProduction } from "../application/daily-production-aggregation.ts";
import { readShiftTargetAchievement } from "./SupervisorTargetAchievement.tsx";
import type { ShiftPerformanceMachine, ShiftPerformanceShift } from "./shift-performance-model.ts";

type Occurrence = { machine: ShiftPerformanceMachine; shift: ShiftPerformanceShift };
const pageSize = 10;
export function ManagementProductionReport({ occurrences, active, refreshing = false }: { readonly occurrences: readonly Occurrence[]; readonly active: boolean; readonly refreshing?: boolean }) {
  const [page, setPage] = useState(0);
  const [loaded, setLoaded] = useState<{ key: string; rows: ComparisonRow[] }>();
  const bounded = occurrences.length <= 300;
  const key = JSON.stringify([bounded ? 0 : page, occurrences.map(({machine, shift}) => [machine.machineId, shift.shift])]);
  const current = !refreshing && loaded?.key === key ? loaded : undefined;
  const complete = current !== undefined;
  useEffect(() => {
    if (refreshing) { setLoaded(undefined); return; }
    if (!active || complete) return;
    const controller = new AbortController();
    const selected = bounded ? occurrences : occurrences.slice(page * pageSize, (page + 1) * pageSize);
    void (async () => {
      const rows: ComparisonRow[] = [];
      for (const {machine, shift} of selected) {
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
      if (!controller.signal.aborted) setLoaded({key, rows});
    })();
    return () => controller.abort();
  }, [key, active, refreshing, complete]);
  const dailyResult = bounded && current ? aggregateDailyProduction(current.rows) : undefined;
  const visible = occurrences.slice(page * pageSize, (page + 1) * pageSize);
  const rows = current && (bounded ? current.rows.slice(page * pageSize, (page + 1) * pageSize) : current.rows);
  return <section aria-label="Management production report">
    <h3>Production day totals — selected occurrences</h3>
    <p>Totals cover all selected occurrences, not just the visible page. Filters may exclude shifts or machines; this is not a verified complete factory day.</p>
    {!bounded && <p>Select at most 300 shift occurrences for totals. Only the current page is loaded.</p>}
    {active && !refreshing && !current && <p role="status">Loading production report…</p>}
    {dailyResult?.state === "unavailable" && <p role="status">Totals unavailable: {dailyResult.reason}. Missing evidence is not zero.</p>}
    {dailyResult?.state === "calculated" && <dl>
      <dt>Planned</dt><dd>{dailyResult.planned} {dailyResult.quantityUnit}</dd>
      <dt>Accepted</dt><dd>{dailyResult.accepted} {dailyResult.quantityUnit}</dd>
      <dt>Shortfall</dt><dd>{dailyResult.shortfall} {dailyResult.quantityUnit}</dd>
      <dt>Achievement</dt><dd>{dailyResult.percent.toFixed(2)}%
        <progress max={100} value={Math.min(100, dailyResult.percent)} aria-label="Production target achievement" /></dd>
      <dt>Compared occurrences</dt><dd>{dailyResult.occurrences}</dd>
    </dl>}
    {bounded && current && <ProductionComparisonGraphs rows={current.rows} />}
    <h3>Shift production report</h3>
    <p>Selected machine and shift occurrences. Accepted production is not necessarily good quantity. Missing evidence is not zero.</p>
    {rows && <table><thead><tr><th>Machine</th><th>Shift</th><th>Planned</th><th>Accepted</th><th>Achievement</th></tr></thead>
      <tbody>{visible.map(({machine, shift}, i) => {
        const row = rows[i]?.result;
        return <tr key={JSON.stringify([machine.machineId, shift.shift])}><td>{machine.displayName}</td><td>{shift.shift.shiftId} · {shift.shift.startsAtUtc}</td>
          {row?.state === "calculated" ? <><td>{row.target}</td><td>{row.acceptedActual}</td><td>{row.percent.toFixed(1)}%</td></> :
            <td colSpan={3}>Unavailable: {row?.state === "unavailable" ? row.reason : "Missing evidence"}</td>}</tr>;
      })}</tbody></table>}
    <p>Page {page + 1} of {Math.max(1, Math.ceil(occurrences.length / pageSize))}</p>
    <button type="button" disabled={page === 0} onClick={() => setPage(n => n - 1)}>Previous production page</button>
    <button type="button" disabled={(page + 1) * pageSize >= occurrences.length} onClick={() => setPage(n => n + 1)}>Next production page</button>
  </section>;
}
