import { useEffect, useState } from "react";
import { selectedDays, type RangeRow } from "../application/date-range-reporting.ts";

type Report = { siteId: string; from: string; through: string; expectedOccurrences: number;
  qualifiedOccurrences: number; availability: number | null; performance: number | null;
  quality: number | null; oee: number | null; scope: string };
export function HistoricalOeePanel({ rows, from, through }: { rows: readonly RangeRow[]; from: string; through: string }) {
  return <><SelectedWeightedOee rows={rows} from={from} through={through}/><HistoricalSiteOee rows={rows} from={from} through={through}/></>;
}

function HistoricalSiteOee({ rows, from, through }: { rows: readonly RangeRow[]; from: string; through: string }) {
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
              !Number.isSafeInteger(r.qualifiedOccurrences) || r.expectedOccurrences < 0 ||
              r.qualifiedOccurrences < 0 || r.qualifiedOccurrences > r.expectedOccurrences ||
              [r.availability,r.performance,r.quality,r.oee].some(v => v !== null && (typeof v !== "number" || !Number.isFinite(v) || v < 0)) ||
              [r.availability,r.quality,r.oee].some(v => v !== null && v > 1) ||
              ((r.expectedOccurrences === 0 || r.qualifiedOccurrences !== r.expectedOccurrences) && [r.availability,r.performance,r.quality,r.oee].some(v => v !== null))))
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
        <div key={label}><dt>{label}</dt><dd>{value === null ? (r.expectedOccurrences === 0 ? "Not scheduled" : "Unavailable") : (value*100).toFixed(2)+"%"}
          {value !== null && <progress max={100} value={Math.min(100,value*100)} aria-label={label}/>}</dd></div>)}</dl>
    </article>)}
  </section>;
}

function SelectedWeightedOee({ rows, from, through }: { rows: readonly RangeRow[]; from: string; through: string }) {
  const [attempt, setAttempt] = useState(0);
  const [completion, setCompletion] = useState(false);
  const [state, setState] = useState<{ attempt: number; key: string; report?: Omit<Report,"siteId">; error?: string }>();
  const sources = rows.map(r => ({machineId:r.source.machineId, processorId:r.source.processorId,
    siteId:r.source.siteId, businessDate:r.day}));
  const key = JSON.stringify([from, through, sources]);
  const eligible = selectedDays(from, through).length <= 31 && rows.length > 0 &&
    rows.length <= 3100 && new Set(rows.map(r => r.source.machineId.toLowerCase())).size <= 100;
  const completionEligible = eligible && rows.length <= 100;
  const activeEligible = completion ? completionEligible : eligible;
  useEffect(() => {
    if (!attempt || !activeEligible) return;
    const controller = new AbortController();
    void (async () => {
      try {
        const response = await fetch(completion
          ? "/api/reporting/v1/operational-metrics/completion-qualified-selected/query"
          : "/api/reporting/v1/operational-metrics/historical-selected/query", {
          method:"POST", headers:{"Content-Type":"application/json"}, signal:controller.signal,
          body:JSON.stringify({sources})
        });
        if (!response.ok) throw new Error(response.status === 409 ? "Required shift roster coverage unavailable" : "Request failed (" + response.status + ")");
        const r: Omit<Report,"siteId"> = await response.json();
        if (!r || r.from !== from || r.through !== through || r.scope !== (completion ? "selected-completed-machines" : "selected-machines") ||
            !Number.isSafeInteger(r.expectedOccurrences) || !Number.isSafeInteger(r.qualifiedOccurrences) ||
            r.expectedOccurrences < 0 || r.qualifiedOccurrences < 0 || r.qualifiedOccurrences > r.expectedOccurrences ||
            [r.availability,r.performance,r.quality,r.oee].some(v => v !== null && (typeof v !== "number" || !Number.isFinite(v) || v < 0)) ||
            [r.availability,r.quality,r.oee].some(v => v !== null && v > 1) ||
            ((r.expectedOccurrences === 0 || r.qualifiedOccurrences !== r.expectedOccurrences) && [r.availability,r.performance,r.quality,r.oee].some(v => v !== null)) ||
            (r.oee !== null && [r.availability,r.performance,r.quality].some(v => v === null)))
          throw new Error("Historical response does not match selection or coverage");
        if (!controller.signal.aborted) setState({attempt,key,report:r});
      } catch (error) {
        if (!controller.signal.aborted) setState({attempt,key,error:error instanceof Error ? error.message : "Request failed"});
      }
    })();
    return () => controller.abort();
  }, [attempt,activeEligible,key,completion]);
  const current = activeEligible && state?.attempt === attempt && state.key === key ? state : undefined;
  const r = current?.report;
  return <section aria-label="Combined weighted OEE">
    <h2>Combined weighted OEE — selected machines</h2>
    <p>Across the current organization and machine selection, using qualified shift operands. Not a complete organization inventory unless all its machines are selected. Completion-qualified totals additionally require the matching supervisor completion and canonical evidence for every scheduled shift.</p>
    {!eligible && <p>Weighted totals require at most 31 days and 100 machines.</p>}
    <button type="button" disabled={!eligible || (activeEligible && !!attempt && !current)} onClick={() => {
      setCompletion(false); setAttempt(n => n + 1);
    }}>{attempt && !completion ? "Refresh combined OEE" : "Load combined OEE"}</button>
    <button type="button" disabled={!completionEligible || (activeEligible && !!attempt && !current)} onClick={() => {
      setCompletion(true); setAttempt(n => n + 1);
    }}>{attempt && completion ? "Refresh completion-qualified total" : "Load completion-qualified total"}</button>
    {eligible && !completionEligible && <p>Completion qualification is limited to 100 selected machine-days per request; narrow the dates or machines.</p>}
    {activeEligible && !!attempt && !current && <p role="status">Loading {completion ? "completion-qualified" : "combined"} OEE…</p>}
    {current?.error && <p role="alert">{completion ? "Completion-qualified" : "Combined"} OEE unavailable: {current.error}</p>}
    {r && <article><h3>{completion ? "Completion-qualified selected machine total" : "Selected machine total"}</h3>
      <p>{r.from} through {r.through}: {r.qualifiedOccurrences} of {r.expectedOccurrences} qualified shift occurrences.</p>
      <dl>{([["Availability",r.availability],["Performance",r.performance],["Quality",r.quality],["OEE",r.oee]] as const).map(([label,value]) =>
        <div key={label}><dt>{label}</dt><dd>{value === null ? (r.expectedOccurrences === 0 ? "Not scheduled" : "Unavailable") : (value*100).toFixed(2)+"%"}</dd></div>)}</dl>
    </article>}
  </section>;
}
