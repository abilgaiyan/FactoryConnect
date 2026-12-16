import { useEffect, useState } from "react";
import type { DashboardRuntimeSource } from "../application/runtime-configuration.ts";
import { isProductionDaySelection } from "../application/production-day-reporting.ts";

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
};

const identity = (siteId: string, machineId: string) => JSON.stringify([siteId, machineId.toLowerCase()]);
const validRatio = (value: unknown, bounded: boolean) => value === null ||
  (typeof value === "number" && Number.isFinite(value) && value >= 0 && (!bounded || value <= 1));

/** Validate the exact selected day and machine roster; never promote an incomplete response. */
export function validateQualifiedDays(value: unknown, day: string, sources: readonly DashboardRuntimeSource[]): QualifiedDay[] {
  const expected = new Set(sources.map(s => identity(s.siteId, s.machineId)));
  if (!Array.isArray(value) || expected.size !== sources.length || value.length !== expected.size)
    throw new Error("Shift qualification response does not cover the selected machines.");
  const seen = new Set<string>();
  for (const row of value) {
    if (!row || typeof row.siteId !== "string" || typeof row.machineId !== "string")
      throw new Error("Invalid shift qualification identity.");
    const key = identity(row.siteId, row.machineId);
    if (!expected.has(key) || seen.has(key) || row.from !== day || row.through !== day || row.scope !== "selected-machines" ||
      !Number.isSafeInteger(row.expectedOccurrences) || row.expectedOccurrences < 0 ||
      !Number.isSafeInteger(row.qualifiedOccurrences) || row.qualifiedOccurrences < 0 ||
      row.qualifiedOccurrences > row.expectedOccurrences ||
      !validRatio(row.availability, true) || !validRatio(row.performance, false) ||
      !validRatio(row.quality, true) || !validRatio(row.oee, true) ||
      ((row.expectedOccurrences === 0 || row.qualifiedOccurrences !== row.expectedOccurrences) &&
        [row.availability, row.performance, row.quality, row.oee].some(v => v !== null)) ||
      (row.oee !== null && [row.availability, row.performance, row.quality].some(v => v === null)))
      throw new Error("Shift qualification response does not match the selected day or coverage.");
    seen.add(key);
  }
  return value as QualifiedDay[];
}

/** Uses the existing roster-based machine aggregate, not the raw day projection. */
export function ProductionDayShiftQualification({ productionDay, sources, fetchImplementation = globalThis.fetch }: {
  productionDay: string;
  sources: readonly DashboardRuntimeSource[];
  fetchImplementation?: typeof globalThis.fetch;
}) {
  const selection = sources.map(s => ({ machineId: s.machineId, processorId: s.processorId,
    siteId: s.siteId, businessDate: productionDay }));
  const key = JSON.stringify(selection);
  const eligible = isProductionDaySelection(productionDay) && sources.length > 0 && sources.length <= 100 &&
    sources.every(s => !!s.siteId && !!s.machineId && !!s.processorId) &&
    new Set(sources.map(s => identity(s.siteId, s.machineId))).size === sources.length;
  const [request, setRequest] = useState<{key: string; attempt: number}>();
  const [result, setResult] = useState<{request: object; rows?: QualifiedDay[]; error?: string}>();
  useEffect(() => { setRequest(undefined); setResult(undefined); }, [key]);
  const active = eligible && request?.key === key ? request : undefined;
  const current = active && result?.request === active ? result : undefined;
  useEffect(() => {
    if (!active) return;
    const controller = new AbortController();
    void (async () => {
      try {
        const response = await fetchImplementation("/api/reporting/v1/operational-metrics/historical-machines/query", {
          method: "POST", headers: {"Content-Type": "application/json"}, signal: controller.signal,
          body: JSON.stringify({ sources: selection }),
        });
        if (!response.ok) throw new Error(response.status === 409
          ? "Required shift roster coverage is unavailable; the day cannot be qualified."
          : "Shift qualification could not be loaded (HTTP " + response.status + ").");
        const rows = validateQualifiedDays(await response.json(), productionDay, sources);
        if (!controller.signal.aborted) setResult({request: active, rows});
      } catch (error) {
        if (!controller.signal.aborted) setResult({request: active,
          error: error instanceof Error ? error.message : "Shift qualification could not be loaded."});
      }
    })();
    return () => controller.abort();
  }, [active, key, fetchImplementation]);
  return <section aria-label="Production-day shift qualification">
    <h2>Production-day OEE — required shift evidence</h2>
    <p>Daily projections above are provisional. This check uses weighted, qualified shift evidence for the selected day, not an average of shift percentages. It does not independently certify the supervisor completion workflow.</p>
    <button disabled={!eligible || (!!active && !current)} onClick={() =>
      setRequest(previous => ({key, attempt: (previous?.attempt ?? 0) + 1}))}>
      {current ? "Refresh shift qualification" : "Check required shift evidence"}
    </button>
    {!eligible && <p>Select 1–100 uniquely identified machines with site configuration.</p>}
    {active && !current && <p role="status">Checking required shift evidence…</p>}
    {current?.error && <p role="alert">OEE unavailable: {current.error}</p>}
    {current?.rows && <table>
      <caption>Shift qualification for {productionDay}</caption>
      <thead><tr><th scope="col">Machine</th><th scope="col">Qualified shifts</th><th scope="col">Roster-qualified OEE</th></tr></thead>
      <tbody>{current.rows.map(row => {
        const machine = sources.find(s => identity(s.siteId, s.machineId) === identity(row.siteId, row.machineId));
        return <tr key={identity(row.siteId, row.machineId)}>
          <th scope="row">{machine?.displayName} · {row.siteId}</th>
          <td>{row.qualifiedOccurrences} / {row.expectedOccurrences}</td>
          <td>{row.expectedOccurrences === 0 ? "Not scheduled" : row.qualifiedOccurrences !== row.expectedOccurrences ? "Unavailable — required shift evidence incomplete" :
            row.oee === null ? "Unavailable — qualified shifts have no calculable OEE" :
              (row.oee * 100).toFixed(2) + "%"}</td>
        </tr>;
      })}</tbody>
    </table>}
  </section>;
}
