import { productionReason, productionPages } from "./production-report-formatting.ts";
import { formatReportTimestamp } from "./date-formatting.ts";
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
  const pageCount = Math.max(1, Math.ceil(occurrences.length / pageSize));
  const comparable = current?.rows.filter(row => row.result.state === "calculated") ?? [];
  return <section className="management-production-report" aria-label="Management production report">
    <h3>Production day totals — selected occurrences</h3>
    <p>Totals cover all selected occurrences, not just the visible page. Filters may exclude shifts or machines; this is not a verified complete factory day.</p>
    {!bounded && <p>Select at most 300 shift occurrences for totals. Only the current page is loaded.</p>}
    {active && !refreshing && !current && <p role="status">Loading production report…</p>}
    {dailyResult?.state === "unavailable" && <p role="status">Totals unavailable: <span title={dailyResult.reason}>{productionReason(dailyResult.reason)}</span>. Missing evidence is not zero.</p>}
    {dailyResult?.state === "calculated" && <dl className="production-total-grid">
      <dt>Planned</dt><dd>{dailyResult.planned} {dailyResult.quantityUnit}</dd>
      <dt>Accepted</dt><dd>{dailyResult.accepted} {dailyResult.quantityUnit}</dd>
      <dt>Shortfall</dt><dd>{dailyResult.shortfall} {dailyResult.quantityUnit}</dd>
      <dt>Achievement</dt><dd>{dailyResult.percent.toFixed(2)}%
        <progress max={100} value={Math.min(100, dailyResult.percent)} aria-label="Production target achievement" /></dd>
      <dt>Compared occurrences</dt><dd>{dailyResult.occurrences}</dd>
    </dl>}
    {current && <section className="shift-chart-card" aria-label="Production reporting coverage">
      <h3>Production reporting coverage</h3>
      <p>{bounded ? "Selected occurrences" : "Current page only"}: {comparable.length} of {current.rows.length} comparable results</p>
      <progress max={Math.max(1, current.rows.length)} value={comparable.length} aria-label="Comparable production occurrences" />
      <p>{current.rows.length - comparable.length} unavailable. Missing evidence is not zero.</p>
      {dailyResult?.state !== "calculated" && comparable.length > 0 && <section aria-label="Individual comparable production results">
        <h4>Individual comparable results</h4><p>Current page only. Each pair uses its own scale and quantity unit; these are not aggregate totals.</p>
        {rows?.map((row, i) => {
          if (row.result.state !== "calculated") return null;
          const {target, acceptedActual, percent} = row.result;
          const max = Math.max(target, acceptedActual);
          return <article className="production-comparison-card" key={row.occurrenceKey}>
            <strong>{row.machineLabel} · {visible[i]?.shift.shift.shiftId}</strong>
            <div>Planned: {target} {row.quantityUnit}<progress max={max} value={target} aria-label="Planned production" /></div>
            <div>Accepted: {acceptedActual} {row.quantityUnit}<progress max={max} value={acceptedActual} aria-label="Accepted production" /></div>
            <p>Achievement: {percent.toFixed(1)}%</p>
          </article>;
        })}
      </section>}
    </section>}
    {bounded && current && <ProductionComparisonGraphs rows={current.rows} />}
    <h3>Shift production report</h3>
    <p>Selected machine and shift occurrences. Accepted production is not necessarily good quantity. Missing evidence is not zero.</p>
    {rows && <table><thead><tr><th>Machine</th><th>Shift</th><th>Planned</th><th>Accepted</th><th>Achievement</th></tr></thead>
      <tbody>{visible.map(({machine, shift}, i) => {
        const row = rows[i]?.result;
        return <tr key={JSON.stringify([machine.machineId, shift.shift])}><td>{machine.displayName}</td><td>{shift.shift.shiftId} · <time dateTime={shift.shift.startsAtUtc}>{formatReportTimestamp(shift.shift.startsAtUtc)}</time></td>
          {row?.state === "calculated" ? <><td>{row.target} {rows[i]?.quantityUnit}</td><td>{row.acceptedActual} {rows[i]?.quantityUnit}</td><td>{row.percent.toFixed(1)}%</td></> :
            <td colSpan={3} title={row?.state === "unavailable" ? row.reason : undefined}>Unavailable: {row?.state === "unavailable" ? productionReason(row.reason) : "Missing evidence"}</td>}</tr>;
      })}</tbody></table>}
    <nav className="production-pagination" aria-label="Production report pagination">
      <span>Rows {occurrences.length ? page * pageSize + 1 : 0}–{Math.min((page + 1) * pageSize, occurrences.length)} of {occurrences.length} · Page {page + 1} of {pageCount}</span>
      {pageCount > 1 && <div className="production-page-buttons">
        <button type="button" aria-label="Previous production page" disabled={page === 0} onClick={() => setPage(n => n - 1)}>‹</button>
        {productionPages(page, pageCount).map(n => <button key={n} type="button" aria-label={`Production page ${n + 1}`} aria-current={n === page ? "page" : undefined} onClick={() => setPage(n)}>{n + 1}</button>)}
        <button type="button" aria-label="Next production page" disabled={page + 1 >= pageCount} onClick={() => setPage(n => n + 1)}>›</button>
      </div>}
    </nav>
  </section>;
}
