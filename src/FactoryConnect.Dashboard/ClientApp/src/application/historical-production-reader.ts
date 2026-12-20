import { validateRangeSelection } from "./date-range-reporting.ts";
import type { DashboardRuntimeSource } from "./runtime-configuration.ts";
import type { ReportingClient } from "../api/reporting/index.ts";
import {
  presentHistoricalProduction,
} from "./historical-production-presentation.ts";

export async function readHistoricalProduction(
  from: string,
  through: string,
  sources: readonly DashboardRuntimeSource[],
  client: Pick<ReportingClient, "queryHistoricalProduction">,
  signal: AbortSignal,
) {
  signal.throwIfAborted();

  const count = validateRangeSelection(
    from,
    through,
    sources.length,
  );

  if (sources.length === 0
    || sources.length > 100
    || count < 1
    || count > 31
    || sources.length * count > 300) {
    throw new Error(
      "Select at most 100 machines, 31 days and 300 machine/day combinations",
    );
  }

  const machines = new Set(
    sources.map(source => source.machineId.toLowerCase()),
  );

  if (machines.size !== sources.length) {
    throw new Error("Select one reporting source per machine");
  }

  const report = await client.queryHistoricalProduction({
    fromInclusive: from,
    throughInclusive: through,
    sources: sources.map(source => ({
      machineId: source.machineId,
      siteId: source.siteId,
    })),
  }, { signal });

  signal.throwIfAborted();

  return presentHistoricalProduction(report);
}
