import { useEffect, useState } from "react";

interface Source {
  machineId: string;
  processorId: string;
  siteId: string;
  businessDate: string;
}
interface Line {
  siteId: string;
  businessDate: string;
  productionLineId: string;
  expectedOccurrences: number;
  qualifiedOccurrences: number;
  availability: number | null;
  performance: number | null;
  quality: number | null;
  oee: number | null;
  scope: string;
}
const metrics = ["availability", "performance", "quality", "oee"] as const;

export function ProductionLineOeePanel({ sources }: { readonly sources: readonly Source[] }) {
  const [attempt, setAttempt] = useState(0);
  const [result, setResult] = useState<{ attempt: number; rows?: Line[]; error?: string }>();
  const key = JSON.stringify(sources);
  useEffect(() => {
    if (!attempt) return;
    const controller = new AbortController();
    void (async () => {
      try {
        const response = await fetch("/api/reporting/v1/operational-metrics/production-lines/query", {
          method: "POST", headers: { "Content-Type": "application/json" },
          body: JSON.stringify({ sources: JSON.parse(key) }), signal: controller.signal,
        });
        if (!response.ok) throw new Error("Line OEE request failed (" + response.status + ").");
        const rows: unknown = await response.json();
        if (!Array.isArray(rows) || !rows.every(row => row && row.scope === "selected-machines" &&
          typeof row.siteId === "string" && typeof row.productionLineId === "string" &&
          typeof row.businessDate === "string" && Number.isInteger(row.expectedOccurrences) &&
          Number.isInteger(row.qualifiedOccurrences) && row.expectedOccurrences > 0 &&
          row.qualifiedOccurrences >= 0 && row.qualifiedOccurrences <= row.expectedOccurrences &&
          metrics.every(metric => row[metric] === null || (typeof row[metric] === "number" &&
            Number.isFinite(row[metric]) && row[metric] >= 0 && (metric === "performance" || row[metric] <= 1))) &&
          (row.qualifiedOccurrences === row.expectedOccurrences || metrics.every(metric => row[metric] === null))))
          throw new Error("Invalid line OEE response.");
        if (!controller.signal.aborted) setResult({ attempt, rows });
      } catch (error) {
        if (!controller.signal.aborted) setResult({ attempt, error: error instanceof Error ? error.message : "Line OEE request failed." });
      }
    })();
    return () => controller.abort();
  }, [attempt, key]);
  const current = result?.attempt === attempt ? result : undefined;
  return <section aria-label="Production line aggregate OEE">
    <h3>Production line aggregate OEE</h3>
    <p className="report-scope-note">Selected machines, all shifts for the production day. Not a verified full-line inventory.</p>
    <button type="button" disabled={sources.length === 0 || sources.length > 100 || (!!attempt && !current)}
      onClick={() => setAttempt(value => value + 1)}>{attempt ? "Refresh line OEE" : "Load line OEE"}</button>
    {sources.length > 100 && <p>Select at most 100 machines.</p>}
    {!!attempt && !current && <p role="status">Loading line OEE…</p>}
    {current?.error && <p role="alert">{current.error}</p>}
    {current?.rows?.length === 0 && <p>No aggregate results available.</p>}
    {current?.rows?.map(row => <article key={JSON.stringify([row.siteId, row.businessDate, row.productionLineId])}>
      <h4>{row.productionLineId} · {row.siteId}</h4>
      <p>{row.qualifiedOccurrences} of {row.expectedOccurrences} shift occurrences qualified</p>
      <dl>{metrics.map(metric => <div key={metric}>
        <dt>{metric === "oee" ? "OEE" : metric[0]!.toUpperCase() + metric.slice(1)}</dt>
        <dd>{row[metric] === null ? "Unavailable" : (row[metric] * 100).toFixed(2) + "%"}
          {row[metric] !== null && row[metric] <= 1 && <progress max={1} value={row[metric]} aria-label={metric + " for " + row.productionLineId} />}
        </dd>
      </div>)}</dl>
    </article>)}
  </section>;
}
