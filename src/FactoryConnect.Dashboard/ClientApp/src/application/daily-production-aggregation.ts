import type { TargetAttainment } from "./accepted-shift-target-attainment.ts";

export type DailyProductionOccurrence = {
  occurrenceKey: string;
  quantityUnit: string;
  result: TargetAttainment;
};

export function aggregateDailyProduction(rows: readonly DailyProductionOccurrence[]) {
  const unavailable = (reason: string) => ({ state: "unavailable" as const, reason });
  if (!rows.length) return unavailable("NoOccurrences");
  if (new Set(rows.map(row => row.occurrenceKey)).size !== rows.length ||
      rows.some(row => !row.occurrenceKey.trim())) return unavailable("DuplicateOrMissingOccurrence");
  const unit = rows[0]!.quantityUnit.trim().toLowerCase();
  if (!unit || rows.some(row => row.quantityUnit.trim().toLowerCase() !== unit))
    return unavailable("QuantityUnitMismatch");
  let planned = 0, accepted = 0;
  for (const row of rows) {
    if (row.result.state !== "calculated") return unavailable("IncompleteEvidence");
    if (!Number.isFinite(row.result.target) || row.result.target <= 0 ||
        !Number.isSafeInteger(row.result.acceptedActual) || row.result.acceptedActual < 0)
      return unavailable("InvalidQuantity");
    planned += row.result.target;
    accepted += row.result.acceptedActual;
  }
  const percent = accepted / planned * 100;
  if (!Number.isFinite(planned) || !Number.isSafeInteger(accepted) || !Number.isFinite(percent))
    return unavailable("QuantityOverflow");
  return { state: "calculated" as const, quantityUnit: unit, planned, accepted,
    shortfall: Math.max(0, planned - accepted), percent, occurrences: rows.length };
}
