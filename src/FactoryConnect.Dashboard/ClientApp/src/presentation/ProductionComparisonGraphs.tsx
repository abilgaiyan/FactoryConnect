import { productionReason } from "./production-report-formatting.ts";
import { useState } from "react";
import { aggregateDailyProduction, type DailyProductionOccurrence } from "../application/daily-production-aggregation.ts";

export type ComparisonRow = DailyProductionOccurrence & {
  machineKey: string; machineLabel: string; shiftKey: string; shiftLabel: string;
};
export function ProductionComparisonGraphs({ rows }: { readonly rows: readonly ComparisonRow[] }) {
  const [groupBy, setGroupBy] = useState<"machine" | "shift">("machine");
  const groups = new Map<string, { label: string; rows: ComparisonRow[] }>();
  for (const row of rows) {
    const key = groupBy === "machine" ? row.machineKey : row.shiftKey;
    const label = groupBy === "machine" ? row.machineLabel : row.shiftLabel;
    const group = groups.get(key) ?? { label, rows: [] };
    group.rows.push(row);
    groups.set(key, group);
  }
  const results = [...groups.entries()].map(([key, group]) => ({
    key, label: group.label, result: aggregateDailyProduction(group.rows)
  }));
  const units = new Set(results.flatMap(({result}) => result.state === "calculated" ? [result.quantityUnit] : []));
  const max = Math.max(1, ...results.flatMap(({result}) => result.state === "calculated" ? [result.planned, result.accepted] : []));
  return <section aria-label="Production comparison graphs">
    <h4>Production comparison graphs</h4>
    <label>Group production by <select value={groupBy} onChange={event => setGroupBy(event.target.value === "shift" ? "shift" : "machine")}>
      <option value="machine">Machine</option><option value="shift">Shift</option>
    </select></label>
    <p>Selected occurrences only. Bars compare planned and accepted quantities on a common scale when units match.</p>
    {units.size > 1 && <p role="status">Mixed quantity units: common-scale bars unavailable.</p>}
    {results.map(({key, label, result}) => <article className="production-comparison-card" key={key}>
      <h5>{label}</h5>
      {result.state === "unavailable" ? <p title={result.reason}>Unavailable: {productionReason(result.reason)}</p> : <dl>
        <dt>Planned</dt><dd>{result.planned} {result.quantityUnit}
          {units.size === 1 && <meter min={0} max={max} value={result.planned} aria-label={label + " planned production"} />}</dd>
        <dt>Accepted</dt><dd>{result.accepted} {result.quantityUnit}
          {units.size === 1 && <meter min={0} max={max} value={result.accepted} aria-label={label + " accepted production"} />}</dd>
        <dt>Shortfall</dt><dd>{result.shortfall} {result.quantityUnit}</dd>
        <dt>Achievement</dt><dd>{result.percent.toFixed(2)}%</dd>
      </dl>}
    </article>)}
  </section>;
}
