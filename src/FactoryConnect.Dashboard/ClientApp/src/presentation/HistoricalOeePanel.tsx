import { useEffect, useState } from "react";
import { selectedDays, type RangeRow } from "../application/date-range-reporting.ts";

type Report = { siteId: string; from: string; through: string; expectedOccurrences: number;
  qualifiedOccurrences: number; availability: number | null; performance: number | null;
  quality: number | null; oee: number | null; scope: string };
export function HistoricalOeePanel({ rows, from, through }: { rows: readonly RangeRow[]; from: string; through: string }) {
  const [attempt, setAttempt] = useState(0);
  const [state, setState] = useState<{ attempt: number; key: string; reports?: Report[]; error?: string }>();
  const key = JSON.stringify([from, through, rows.map(r => ({machineId:r.source.machineId,
    processorId:r.source.processorId, siteId:r.source.siteId, businessDate:r.day}))]);
  const eligible = selectedDays(from, through).length <= 31 && rows.length > 0 &&
    rows.length <= 3100 && new Set(rows.map(r => r.source.machineId.toLowerCase())).size <= 100;
  useEffect(() => {
    if (!attempt || !eligible) return;
    const controller = new AbortController();
    void (async () => {
      try {
        const response = await fetch("/api/reporting/v1/operational-metrics/historical-factories/query", {
          method: "POST", headers: {"Content-Type":"application/json"}, signal: controller.signal,
          body: JSON.stringify({sources: rows.map(r => ({machineId:r.source.machineId,
            processorId:r.source.processorId, siteId:r.source.siteId, businessDate:r.day}))})
        });
        if (!response.ok) throw new Error(response.status === 409 ? "Required shift roster coverage unavailable" : "Request failed (" + response.status + ")");
        const reports: Report[] = await response.json();
        const sites = new Set(rows.map(r => r.source.siteId));
        if (!Array.isArray(reports) || reports.length !== sites.size ||
            new Set(reports.map(r => r.siteId)).size !== sites.size ||
            reports.some(r => !sites.has(r.siteId) || r.from !== from || r.through !== through ||
              r.scope !== "selected-machines" || !Number.isSafeInteger(r.expectedOccurrences) ||
              !Number.isSafeInteger(r.qualifiedOccurrences) || r.expectedOccurrences <= 0 ||
              r.qualifiedOccurrences < 0 || r.qualifiedOccurrences > r.expectedOccurrences ||
              [r.availability,r.performance,r.quality,r.oee].some(v => v !== null && (typeof v !== "number" || !Number.isFinite(v) || v < 0)) ||
              [r.availability,r.quality,r.oee].some(v => v !== null && v > 1) ||
              (r.qualifiedOccurrences !== r.expectedOccurrences && [r.availability,r.performance,r.quality,r.oee].some(v => v !== null))))
          throw new Error("Historical response does not match selection or coverage");
        if (!controller.signal.aborted) setState({attempt,key,reports});
      } catch (error) {
        if (!controller.signal.aborted) setState({attempt,key,error:error instanceof Error ? error.message : "Request failed"});
      }
    })();
    return () => controller.abort();
  }, [attempt, eligible, key]);
  const current = eligible && state?.attempt === attempt && state.key === key ? state : undefined;
  return <section aria-label="Historical weighted OEE">
    <h2>Weighted period OEE — selected machines</h2>
    <p>Calculated from qualified shift operands, not averages of daily percentages. Daily trends and period totals are separate reads.</p>
    {!eligible && <p>Weighted totals require at most 31 days and 100 machines.</p>}
    <button type="button" disabled={!eligible || (!!attempt && !current)} onClick={() => setAttempt(n => n + 1)}>
      {attempt ? "Refresh weighted OEE" : "Load weighted OEE"}</button>
    {eligible && !!attempt && !current && <p role="status">Loading weighted OEE…</p>}
    {current?.error && <p role="alert">Weighted OEE unavailable: {current.error}</p>}
    {current?.reports?.map(r => <article key={r.siteId}><h3>Site {r.siteId}</h3>
      <p>{r.from} through {r.through}: {r.qualifiedOccurrences} of {r.expectedOccurrences} qualified shift occurrences.</p>
      <dl>{([["Availability",r.availability],["Performance",r.performance],["Quality",r.quality],["OEE",r.oee]] as const).map(([label,value]) =>
        <div key={label}><dt>{label}</dt><dd>{value === null ? "Unavailable" : (value*100).toFixed(2)+"%"}
          {value !== null && <progress max={100} value={Math.min(100,value*100)} aria-label={label}/>}</dd></div>)}</dl>
    </article>)}
  </section>;
}
