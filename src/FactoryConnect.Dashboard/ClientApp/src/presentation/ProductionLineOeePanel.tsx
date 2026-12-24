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

type Level = "factory" | "line";
type Result = { rows?: Line[]; error?: string };

async function loadAggregate(sources: readonly Source[], level: Level, controller: AbortController): Promise<Result> {
  try {
        const response = await fetch("/api/reporting/v1/operational-metrics/" + (level === "factory" ? "factories" : "production-lines") + "/query", {
          method: "POST", headers: { "Content-Type": "application/json" },
          body: JSON.stringify({ sources: sources }), signal: controller.signal,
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
    return { rows };
  } catch (error) {
    return { error: error instanceof Error ? error.message : "Aggregate OEE request failed." };
  }
}

export function ProductionLineOeePanel({ factorySources, lineSources, active, refreshing = false }: {
  readonly factorySources: readonly Source[];
  readonly lineSources: readonly Source[];
  readonly active: boolean;
  readonly refreshing?: boolean;
}) {
  const key = JSON.stringify([factorySources, lineSources]);
  const [result, setResult] = useState<{ key: string; factory?: Result; line?: Result }>();
  const current = !refreshing && result?.key === key ? result : undefined;
  const complete = !!current?.factory && !!current?.line;
  useEffect(() => {
    if (refreshing) { setResult(undefined); return; }
    if (!active || complete) return;
    const controller = new AbortController();
    const [factory, line] = JSON.parse(key) as [Source[], Source[]];
    const eligible = (sources: Source[]) => sources.length > 0 && sources.length <= 100;
    void (async () => {
      const factoryResult = eligible(factory) ? await loadAggregate(factory, "factory", controller) : {};
      if (controller.signal.aborted) return;
      setResult({ key, factory: factoryResult });
      const lineResult = eligible(line) ? await loadAggregate(line, "line", controller) : {};
      if (!controller.signal.aborted) setResult({ key, factory: factoryResult, line: lineResult });
    })();
    return () => controller.abort();
  }, [key, active, refreshing, complete]);
  return <>
    {factorySources.length > 0 && <AggregateResult level="factory" sources={factorySources} current={current?.factory} loading={active && !refreshing} />}
    {lineSources.length > 0 && <AggregateResult level="line" sources={lineSources} current={current?.line} loading={active && !refreshing} />}
  </>;
}

function AggregateResult({ level, sources, current, loading }: { level: Level; sources: readonly Source[]; current?: Result | undefined; loading: boolean }) {
  const heading = level === "factory" ? "Factory aggregate OEE" : "Production line aggregate OEE";
  return <section aria-label={heading}>
    <h3>{heading}</h3>
    <p className="report-scope-note">Selected machines, all shifts for the production day. Not a verified complete {level === "factory" ? "factory" : "line"} inventory.</p>
    {sources.length > 100 && <p>Select at most 100 machines.</p>}
    {sources.length <= 100 && loading && !current && <p role="status">Loading {level} OEE…</p>}
    {current?.error && <p role="alert">{current.error}</p>}
    {current?.rows?.length === 0 && <p>No aggregate results available.</p>}
    {current?.rows?.map((row, index) => <AggregateOeeCard key={JSON.stringify([row.siteId, row.businessDate, row.productionLineId])} row={row} level={level} index={index} />)}
  </section>;
}

export function AggregateOeeCard({ row, level, index }: { row: Line; level: Level; index: number }) {
  const heading = `${level === "factory" ? "Factory" : "Production line"} scope ${index + 1}`;
  const remaining = row.expectedOccurrences - row.qualifiedOccurrences;
  return <article className="aggregate-oee-card">
      <h4>{heading}</h4>
      <p className="report-scope-note">Production day: {row.businessDate}</p>
      <div className="aggregate-qualification">
        <strong>{row.qualifiedOccurrences} of {row.expectedOccurrences} shift occurrences qualified</strong>
        {row.expectedOccurrences > 0 && <>
          <progress max={row.expectedOccurrences} value={row.qualifiedOccurrences} aria-label={`Qualification coverage for ${heading}`} />
          <p>{remaining} not qualified · Qualification coverage is not OEE.</p>
        </>}
        {row.expectedOccurrences === 0 ? <p>No scheduled occurrences.</p> : remaining > 0 ? <p>Aggregate metrics remain unavailable until all expected occurrences qualify.</p> : null}
      </div>
      <dl>{metrics.map(metric => <div key={metric}>
        <dt>{metric === "oee" ? "OEE" : metric[0]!.toUpperCase() + metric.slice(1)}</dt>
        <dd>{row[metric] === null ? (row.expectedOccurrences === 0 ? "Not scheduled" : "Unavailable") : (row[metric] * 100).toFixed(2) + "%"}
          {row[metric] !== null && row[metric] <= 1 && <progress max={1} value={row[metric]} aria-label={metric + " for " + (row.productionLineId ?? row.siteId)} />}
        </dd>
      </div>)}</dl>
      <details className="performance-evidence"><summary>Scope identifiers</summary>
        <p>Site: {row.siteId}</p>
        {level === "line" && <p>Production line: {row.productionLineId}</p>}
      </details>
    </article>;
}
