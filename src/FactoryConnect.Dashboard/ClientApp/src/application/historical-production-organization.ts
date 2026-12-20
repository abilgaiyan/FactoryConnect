import type {
  HistoricalProductionMachineDay,
} from "../api/reporting/index.ts";

import {
  presentHistoricalProductionResult,
  safeAcceptedChartValue,
  type HistoricalProductionDisplayResult,
  type HistoricalProductionPresentation,
} from "./historical-production-presentation.ts";

function unavailable(
  reason: string,
): HistoricalProductionDisplayResult {
  return { state: "unavailable", reason };
}

export function aggregateOrganizationProduction(
  days: readonly HistoricalProductionMachineDay[],
): HistoricalProductionDisplayResult {
  if (days.length === 0
    || days.some(day => day.rosterStatus === "missing")) {
    return unavailable("MissingRosterCoverage");
  }

  const scheduled = days.filter(
    day => day.rosterStatus === "scheduled",
  );

  if (scheduled.length === 0) {
    return { state: "unscheduled", reason: null };
  }

  const results = scheduled.map(
    day => presentHistoricalProductionResult(day.result),
  );

  const calculated = results.filter(
    result => result.state === "calculated",
  );

  const units = new Set(
    calculated.map(result => result.quantityUnit),
  );

  if (units.size > 1) {
    return unavailable("QuantityUnitMismatch");
  }

  if (calculated.length !== results.length) {
    if (results.some(result =>
      result.state === "unavailable"
      && result.reason === "QuantityUnitMismatch")) {
      return unavailable("QuantityUnitMismatch");
    }

    return unavailable("IncompleteEvidence");
  }

  const first = calculated[0];

  if (first === undefined) {
    return unavailable("IncompleteEvidence");
  }

  // Preserve authoritative results when aggregation is unnecessary.
  if (calculated.length === 1) {
    return first;
  }

  let planned = 0;
  let accepted = 0n;

  for (const result of calculated) {
    planned += result.planned;
    accepted += BigInt(result.accepted);
  }

  if (!Number.isFinite(planned)
    || planned <= 0
    || accepted > 9223372036854775807n) {
    return unavailable("QuantityOverflow");
  }

  const acceptedText = accepted.toString();
  const acceptedNumeric =
    safeAcceptedChartValue(acceptedText);

  // Do not silently round large accepted quantities when
  // calculating derived organization-level values.
  if (acceptedNumeric === null
    || planned > Number.MAX_SAFE_INTEGER) {
    return unavailable("OrganizationPrecisionLimit");
  }

  const percent = acceptedNumeric / planned * 100;
  const shortfall = Math.max(0, planned - acceptedNumeric);

  if (!Number.isFinite(percent)
    || !Number.isFinite(shortfall)) {
    return unavailable("QuantityOverflow");
  }

  return {
    state: "calculated",
    quantityUnit: first.quantityUnit,
    planned,
    accepted: acceptedText,
    acceptedChartValue: acceptedNumeric,
    shortfall,
    percent,
  };
}

export function readOrganizationProduction(
  report: HistoricalProductionPresentation,
  machines: readonly string[],
  expectedDates: readonly string[],
): HistoricalProductionDisplayResult {
  const normalized = machines.map(
    machine => machine.toLowerCase(),
  );

  const dates = new Set(expectedDates);

  if (normalized.length === 0
    || dates.size === 0
    || dates.size !== expectedDates.length
    || new Set(normalized).size !== normalized.length) {
    throw new Error("Invalid organization production selection");
  }

  const selected: HistoricalProductionMachineDay[] = [];

  for (const machine of normalized) {
    const entries = report.machineDays.get(machine);

    if (!entries || entries.length !== dates.size) {
      return unavailable("MissingRosterCoverage");
    }

    const seen = new Set<string>();

    for (const day of entries) {
      if (day.machineId.toLowerCase() !== machine
        || !dates.has(day.businessDate)
        || seen.has(day.businessDate)) {
        return unavailable("MissingRosterCoverage");
      }

      seen.add(day.businessDate);
      selected.push(day);
    }
  }

  // When the group covers the entire report, retain the
  // authoritative backend period result.
  if (normalized.length === report.machineDays.size
    && selected.length === report.expectedMachineDays) {
    return report.total;
  }

  return aggregateOrganizationProduction(selected);
}
