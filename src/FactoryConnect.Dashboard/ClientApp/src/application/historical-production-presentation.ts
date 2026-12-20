import type {
  HistoricalProductionReport,
  HistoricalProductionResult,
  HistoricalProductionMachineDay,
} from "../api/reporting/index.ts";

export type HistoricalProductionDisplayResult =
  | {
      state: "calculated";
      quantityUnit: string;
      planned: number;
      accepted: string;
      acceptedChartValue: number | null;
      shortfall: number;
      percent: number;
    }
  | {
      state: "unavailable";
      reason: string;
    }
  | {
      state: "unscheduled";
      reason: null;
    };

export function safeAcceptedChartValue(
  value: string,
): number | null {
  if (!/^(0|[1-9]\d*)$/.test(value)) {
    return null;
  }

  const numeric = Number(value);

  return Number.isSafeInteger(numeric)
    && numeric >= 0
    && String(numeric) === value
      ? numeric
      : null;
}

function finiteNonNegative(
  value: number | string | null,
): number {
  if (value === null
    || (typeof value === "string"
      && !/^-?(?:0|[1-9]\d*)(?:\.\d+)?(?:[eE][+-]?\d+)?$/.test(value))) {
    throw new Error("Missing or invalid production quantity");
  }

  const numeric = Number(value);

  if (!Number.isFinite(numeric) || numeric < 0) {
    throw new Error("Invalid production quantity");
  }

  return numeric;
}

export function presentHistoricalProductionResult(
  result: HistoricalProductionResult,
): HistoricalProductionDisplayResult {
  if (result.status === "unscheduled") {
    return {
      state: "unscheduled",
      reason: null,
    };
  }

  if (result.status === "unavailable") {
    if (!result.reason) {
      throw new Error("Missing production availability reason");
    }

    return {
      state: "unavailable",
      reason: result.reason,
    };
  }

  if (result.status !== "calculated"
    || !result.quantityUnit
    || typeof result.acceptedQuantity !== "string"
    || !/^(0|[1-9]\d*)$/.test(result.acceptedQuantity)) {
    throw new Error("Invalid calculated production result");
  }

  const planned = finiteNonNegative(result.plannedQuantity);

  if (planned <= 0) {
    throw new Error("Invalid planned production quantity");
  }

  return {
    state: "calculated",
    quantityUnit: result.quantityUnit,
    planned,
    accepted: result.acceptedQuantity,
    acceptedChartValue:
      safeAcceptedChartValue(result.acceptedQuantity),
    shortfall: finiteNonNegative(result.shortfall),
    percent: finiteNonNegative(result.attainmentPercent),
  };
}

export function presentHistoricalProduction(
  report: HistoricalProductionReport,
) {
  const machineDays =
    new Map<string, HistoricalProductionMachineDay[]>();

  for (const day of report.machineDays) {
    const machine = day.machineId.toLowerCase();
    const entries = machineDays.get(machine) ?? [];

    entries.push(day);
    machineDays.set(machine, entries);
  }

  return {
    expectedDays: Number(report.expectedDays),
    coveredDays: Number(report.coveredDays),
    qualifiedDays: Number(report.qualifiedDays),
    expectedMachineDays: Number(report.expectedMachineDays),
    coveredMachineDays: Number(report.coveredMachineDays),
    unscheduledMachineDays:
      Number(report.unscheduledMachineDays),

    daily: report.daily.map(day => ({
      day: day.businessDate,
      result: presentHistoricalProductionResult(day.result),
    })),

    total: presentHistoricalProductionResult(report.total),
    machineDays,
  };
}

export type HistoricalProductionPresentation =
  ReturnType<typeof presentHistoricalProduction>;
