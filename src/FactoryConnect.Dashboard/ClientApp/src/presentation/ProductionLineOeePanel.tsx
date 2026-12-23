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
  productionLineId?: string;
  expectedOccurrences: number;
  qualifiedOccurrences: number;
  availability: number | null;
  performance: number | null;
  quality: number | null;
  oee: number | null;
  scope: string;
}
const metrics = ["availability", "performance", "quality", "oee"] as const;

export function ProductionLineOeePanel({ sources, level = "line" }: { readonly sources: readonly Source[]; readonly level?: "line" | "factory" }) {
  const heading = level === "factory" ? "Factory aggregate OEE" : "Production line aggregate OEE";
  const [attempt, setAttempt] = useState(0);
  const [result, setResult] = useState<{ attempt: number; key: string; level: "line" | "factory"; rows?: Line[]; error?: string }>();
  const key = JSON.stringify(sources);
  const eligible = sources.length > 0 && sources.length <= 100;
  useEffect(() => {
    if (!attempt || !eligible) return;
    const controller = new AbortController();
    void (async () => {
      try {
        const response = await fetch("/api/reporting/v1/operational-metrics/" + (level === "factory" ? "factories" : "production-lines") + "/query", {
          method: "POST", headers: { "Content-Type": "application/json" },
          body: JSON.stringify({ sources: JSON.parse(key) }), signal: controller.signal,
        });
        if (!response.ok) throw new Error("Aggregate OEE request failed (" + response.status + ").");
        const rows: unknown = await response.json();
        if (!Array.isArray(rows) || !rows.every(row => row && row.scope === "selected-machines" &&
          typeof row.siteId === "string" && (level === "factory" || typeof row.productionLineId === "string") &&
          sources.some(source => source.siteId === row.siteId && source.businessDate === row.businessDate) &&
          typeof row.businessDate === "string" && Number.isInteger(row.expectedOccurrences) &&
          Number.isInteger(row.qualifiedOccurrences) && row.expectedOccurrences >= 0 &&
          row.qualifiedOccurrences >= 0 && row.qualifiedOccurrences <= row.expectedOccurrences &&
          metrics.every(metric => row[metric] === null || (typeof row[metric] === "number" &&
            Number.isFinite(row[metric]) && row[metric] >= 0 && (metric === "performance" || row[metric] <= 1))) &&
          ((row.expectedOccurrences > 0 && row.qualifiedOccurrences === row.expectedOccurrences) || metrics.every(metric => row[metric] === null))))
          throw new Error("Invalid aggregate OEE response.");
        if (new Set(rows.map(row => JSON.stringify([row.siteId, row.businessDate, level === "line" ? row.productionLineId : null]))).size !== rows.length) throw new Error("Duplicate aggregate results.");
        if (!controller.signal.aborted) setResult({ attempt, key, level, rows });
      } catch (error) {
        if (!controller.signal.aborted) setResult({ attempt, key, level, error: error instanceof Error ? error.message : "Aggregate OEE request failed." });
      }
    })();
    return () => controller.abort();
  }, [attempt, key, level, eligible]);
  const current = eligible && result?.attempt === attempt && result.key === key && result.level === level ? result : undefined;
  return <section aria-label={heading}>
    <h3>{heading}</h3>
    <p className="report-scope-note">Selected machines, all shifts for the production day. Not a verified complete {level === "factory" ? "factory" : "line"} inventory.</p>
    <button type="button" disabled={!eligible || (!!attempt && !current)}
      onClick={() => setAttempt(value => value + 1)}>{(attempt ? "Refresh " : "Load ") + level + " OEE"}</button>
    {sources.length > 100 && <p>Select at most 100 machines.</p>}
    {eligible && !!attempt && !current && <p role="status">Loading {level} OEE…</p>}
    {current?.error && <p role="alert">{current.error}</p>}
    {current?.rows?.length === 0 && <p>No aggregate results available.</p>}
    {current?.rows?.map(row => <article className="aggregate-oee-card" key={JSON.stringify([row.siteId, row.businessDate, row.productionLineId])}>
      <h4>{level === "line" ? row.productionLineId + " · " : ""}{row.siteId} · {row.businessDate}</h4>
      <p>{row.qualifiedOccurrences} of {row.expectedOccurrences} shift occurrences qualified</p>
      <dl>{metrics.map(metric => <div key={metric}>
        <dt>{metric === "oee" ? "OEE" : metric[0]!.toUpperCase() + metric.slice(1)}</dt>
        <dd>{row[metric] === null ? (row.expectedOccurrences === 0 ? "Not scheduled" : "Unavailable") : (row[metric] * 100).toFixed(2) + "%"}
          {row[metric] !== null && row[metric] <= 1 && <progress max={1} value={row[metric]} aria-label={metric + " for " + (row.productionLineId ?? row.siteId)} />}
        </dd>
      </div>)}</dl>
    </article>)}
  </section>;
}
