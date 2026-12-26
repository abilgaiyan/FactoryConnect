import { useEffect, useState } from "react";
import type { DashboardRuntimeSource } from "../application/runtime-configuration.ts";
import { isProductionDaySelection } from "../application/production-day-reporting.ts";

type CompletionBlocker = { code: string; machineId: string; siteId: string; businessDate: string; shiftId: string; startsAtUtc: string; endsAtUtc: string };
function blockerLabel(code: string): string {
  switch (code) {
    case "MetricProjectionUnavailable": return "Metric projection unavailable — review shift reporting evidence";
    case "MetricEvidenceUnqualified": return "Metric evidence not qualified — review activity, production and cycle evidence";
    case "CompletionProofUnavailable": return "Completion proof unavailable — review shift completion";
    case "CompletionIdentityMismatch": return "Completion identity mismatch — review the exact shift";
    case "CompletionRevisionMismatch": return "Completion revision mismatch — review current evidence";
    case "CompletionQuantityMismatch": return "Completion quantity mismatch — review production quantities";
    case "CompletionReferenceTimeMismatch": return "Completion reference-time mismatch — review ideal cycle evidence";
    default: return "Unrecognized qualification blocker — review shift evidence";
  }
}
function validBlockers(value: unknown, count: number, matches: (b: CompletionBlocker) => boolean): boolean {
  if (value == null) return true; // Older server: no detailed explanation available.
  return Array.isArray(value) && value.length === count && value.every(b => b &&
    ["code","machineId","siteId","businessDate","shiftId","startsAtUtc","endsAtUtc"].every(k => typeof b[k] === "string" && b[k].length > 0) &&
    matches(b));
}

type QualifiedDay = {
  siteId: string;
  machineId: string;
  from: string;
  through: string;
  scope: string;
  expectedOccurrences: number;
  qualifiedOccurrences: number;
  availability: number | null;
  performance: number | null;
  quality: number | null;
  oee: number | null;
  blockers?: CompletionBlocker[] | null;
};

const identity = (siteId: string, machineId: string) => JSON.stringify([siteId, machineId.toLowerCase()]);
const validRatio = (value: unknown, bounded: boolean) => value === null ||
  (typeof value === "number" && Number.isFinite(value) && value >= 0 && (!bounded || value <= 1));

/** Validate the exact selected day and machine roster; never promote an incomplete response. */
export function validateQualifiedDays(value: unknown, day: string, sources: readonly DashboardRuntimeSource[], scope = "selected-machines"): QualifiedDay[] {
  const expected = new Set(sources.map(s => identity(s.siteId, s.machineId)));
  if (!Array.isArray(value) || expected.size !== sources.length || value.length !== expected.size)
    throw new Error("Shift qualification response does not cover the selected machines.");
  const seen = new Set<string>();
  for (const row of value) {
    if (!row || typeof row.siteId !== "string" || typeof row.machineId !== "string")
      throw new Error("Invalid shift qualification identity.");
    const key = identity(row.siteId, row.machineId);
    if (!expected.has(key) || seen.has(key) || row.from !== day || row.through !== day || row.scope !== scope ||
      !Number.isSafeInteger(row.expectedOccurrences) || row.expectedOccurrences < 0 ||
      !Number.isSafeInteger(row.qualifiedOccurrences) || row.qualifiedOccurrences < 0 ||
      row.qualifiedOccurrences > row.expectedOccurrences ||
      !validRatio(row.availability, true) || !validRatio(row.performance, false) ||
      !validRatio(row.quality, true) || !validRatio(row.oee, true) ||
      ((row.expectedOccurrences === 0 || row.qualifiedOccurrences !== row.expectedOccurrences) &&
        [row.availability, row.performance, row.quality, row.oee].some(v => v !== null)) ||
      (row.oee !== null && [row.availability, row.performance, row.quality].some(v => v === null)) ||
      (scope === "selected-completed-machines" && !validBlockers(row.blockers, row.expectedOccurrences-row.qualifiedOccurrences, b => identity(b.siteId,b.machineId) === key && b.businessDate === day)))
      throw new Error("Shift qualification response does not match the selected day or coverage.");
    seen.add(key);
  }
  return value as QualifiedDay[];
}

/** Uses the existing roster-based machine aggregate, not the raw day projection. */
export function ProductionDayShiftQualification({ productionDay, sources, autoLoad = false, fetchImplementation = globalThis.fetch }: {
  productionDay: string;
  sources: readonly DashboardRuntimeSource[];
  autoLoad?: boolean;
  fetchImplementation?: typeof globalThis.fetch;
}) {
  const selection = sources.map(s => ({ machineId: s.machineId, processorId: s.processorId,
    siteId: s.siteId, businessDate: productionDay }));
  const key = JSON.stringify(selection);
  const eligible = isProductionDaySelection(productionDay) && sources.length > 0 && sources.length <= 100 &&
    sources.every(s => !!s.siteId && !!s.machineId && !!s.processorId) &&
    new Set(sources.map(s => identity(s.siteId, s.machineId))).size === sources.length;
  const [request, setRequest] = useState<{key: string; attempt: number; completion: boolean; automatic?: boolean}>();
  const [result, setResult] = useState<{request: object; rows?: QualifiedDay[]; error?: string}>();
  useEffect(() => { setRequest(undefined); setResult(undefined); }, [key]);
  useEffect(() => {
    if (autoLoad && eligible && request?.key !== key)
      setRequest({key, attempt: 1, completion: false, automatic: true});
  }, [autoLoad, eligible, key, request]);
  const active = eligible && request?.key === key ? request : undefined;
  const current = active && result?.request === active ? result : undefined;
  useEffect(() => {
    if (!active) return;
    const controller = new AbortController();
    void (async () => {
      try {
        const response = await fetchImplementation(active.completion
          ? "/api/reporting/v1/operational-metrics/completion-qualified-machines/query"
          : "/api/reporting/v1/operational-metrics/historical-machines/query", {
          method: "POST", headers: {"Content-Type": "application/json"}, signal: controller.signal,
          body: JSON.stringify({ sources: selection }),
        });
        if (!response.ok) throw new Error(response.status === 409
          ? "Required shift roster coverage is unavailable; the day cannot be qualified."
          : "Shift qualification could not be loaded (HTTP " + response.status + ").");
        const rows = validateQualifiedDays(await response.json(), productionDay, sources,
          active.completion ? "selected-completed-machines" : "selected-machines");
        if (!controller.signal.aborted) setResult({request: active, rows});
      } catch (error) {
        if (!controller.signal.aborted) setResult({request: active,
          error: error instanceof Error ? error.message : "Shift qualification could not be loaded."});
      }
    })();
    return () => controller.abort();
  }, [active, key, fetchImplementation]);
  useEffect(() => {
    if (autoLoad && active?.automatic && !active.completion && current?.rows) {
      // Completion qualification is independently authoritative, including blocker details.
      // Never start it after a failed or mismatched roster response.
      setRequest(previous => previous === active
        ? {key, attempt: active.attempt + 1, completion: true, automatic: true}
        : previous);
    }
  }, [autoLoad, active, current, key]);
  return <section aria-label="Production-day shift qualification">
    <h2>Production-day OEE — required shift evidence</h2>
    <p>Daily projections above are provisional. This check uses weighted, qualified shift evidence for the selected day, not an average of shift percentages. Completion-qualified OEE additionally requires the current supervisor completion and matching canonical quantity and reference-time evidence.</p>
    <button disabled={!eligible || (!!active && !current)} onClick={() =>
      setRequest(previous => ({key, attempt: (previous?.attempt ?? 0) + 1, completion: false, automatic: autoLoad && !!current?.error}))}>
      {current && !active?.completion ? "Refresh shift qualification" : "Check required shift evidence"}
    </button>
    <button disabled={!eligible || (!!active && !current)} onClick={() =>
      setRequest(previous => ({key, attempt: (previous?.attempt ?? 0) + 1, completion: true}))}>
      {current && active?.completion ? "Refresh completion-qualified OEE" : "Check completion-qualified OEE"}
    </button>
    {!eligible && <p>Select 1–100 uniquely identified machines with site configuration.</p>}
    {active && !current && <p role="status">{active.completion ? "Checking completion-qualified OEE…" : "Checking required shift evidence…"}</p>}
    {current?.error && <p role="alert">OEE unavailable: {current.error}</p>}
    {current?.rows && <table>
      <caption>{active?.completion ? "Completion qualification" : "Shift qualification"} for {productionDay}</caption>
      <thead><tr><th scope="col">Machine</th><th scope="col">Qualified shifts</th><th scope="col">{active?.completion ? "Completion-qualified OEE" : "Roster-qualified OEE"}</th></tr></thead>
      <tbody>{current.rows.map(row => {
        const machine = sources.find(s => identity(s.siteId, s.machineId) === identity(row.siteId, row.machineId));
        return <tr key={identity(row.siteId, row.machineId)}>
          <th scope="row">{machine?.displayName} · {row.siteId}</th>
          <td>{row.qualifiedOccurrences} / {row.expectedOccurrences}</td>
          <td>{row.expectedOccurrences === 0 ? "Not scheduled" : row.qualifiedOccurrences !== row.expectedOccurrences ? active?.completion ? "Unavailable — completion or canonical shift evidence incomplete" : "Unavailable — required shift evidence incomplete" :
            row.oee === null ? "Unavailable — qualified shifts have no calculable OEE" :
              (row.oee * 100).toFixed(2) + "%"}
            {active?.completion && !!row.blockers?.length && <ul aria-label="Completion blockers">{row.blockers.map((b,i) => <li key={i}>{b.shiftId} ({b.startsAtUtc} — {b.endsAtUtc}): {blockerLabel(b.code)}</li>)}</ul>}</td>
        </tr>;
      })}</tbody>
    </table>}
  </section>;
}
