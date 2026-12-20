import type {
  HistoricalProductionReport,
} from "./reporting-client-types.ts";

const maximumUInt64 = 18_446_744_073_709_551_615n;
const maximumInt64 = 9_223_372_036_854_775_807n;

const integerPattern = /^(0|[1-9]\d*)$/;
const decimalPattern =
  /^-?(?:0|[1-9]\d*)(?:\.\d+)?(?:[eE][+-]?\d+)?$/;

const uuidPattern =
  /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

function isRecord(
  value: unknown,
): value is Record<string, unknown> {
  return typeof value === "object"
    && value !== null
    && !Array.isArray(value);
}

function isNonEmptyString(value: unknown): value is string {
  return typeof value === "string"
    && value.trim().length > 0;
}

function isNullableString(value: unknown): boolean {
  return value === null || isNonEmptyString(value);
}

function isUuid(value: unknown): boolean {
  return typeof value === "string"
    && uuidPattern.test(value)
    && value !== "00000000-0000-0000-0000-000000000000";
}

function isBusinessDate(value: unknown): value is string {
  if (typeof value !== "string"
    || !/^\d{4}-\d{2}-\d{2}$/.test(value)
    || value.startsWith("0000-")) {
    return false;
  }

  const parsed = new Date(`${value}T00:00:00Z`);

  return Number.isFinite(parsed.getTime())
    && parsed.toISOString().slice(0, 10) === value;
}

function isUtcTimestamp(value: unknown): value is string {
  return typeof value === "string"
    && /^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(?:\.\d{1,7})?(?:Z|\+00:00)$/.test(value)
    && isBusinessDate(value.slice(0, 10))
    && Number.isFinite(Date.parse(value));
}

function isCount(value: unknown, maximum: number): boolean {
  if (typeof value === "string") {
    if (value.length > 10 || !integerPattern.test(value)) {
      return false;
    }

    value = Number(value);
  }

  return typeof value === "number"
    && Number.isSafeInteger(value)
    && value >= 0
    && value <= maximum;
}

function isExactInteger(
  value: unknown,
  maximum: bigint,
): boolean {
  return typeof value === "string"
    && value.length <= 20
    && integerPattern.test(value)
    && BigInt(value) <= maximum;
}

function isNonNegativeDecimal(value: unknown): boolean {
  if (typeof value === "string") {
    if (!decimalPattern.test(value)) {
      return false;
    }

    value = Number(value);
  }

  return typeof value === "number"
    && Number.isFinite(value)
    && value >= 0;
}

function isResult(value: unknown): boolean {
  if (!isRecord(value)
    || !isCount(value.scheduledOccurrences, 900)
    || !isCount(value.qualifiedOccurrences, 900)) {
    return false;
  }

  const scheduled = Number(value.scheduledOccurrences);
  const qualified = Number(value.qualifiedOccurrences);

  if (qualified > scheduled) {
    return false;
  }

  if (value.status === "calculated") {
    return value.reason === null
      && isNonEmptyString(value.quantityUnit)
      && isNonNegativeDecimal(value.plannedQuantity)
      && Number(value.plannedQuantity) > 0
      && isExactInteger(value.acceptedQuantity, maximumInt64)
      && isNonNegativeDecimal(value.shortfall)
      && isNonNegativeDecimal(value.attainmentPercent)
      && scheduled > 0
      && scheduled === qualified;
  }

  if (value.status !== "unavailable"
    && value.status !== "unscheduled") {
    return false;
  }

  return (
    value.status === "unscheduled"
      ? value.reason === null
        && scheduled === 0
        && qualified === 0
      : isNonEmptyString(value.reason)
  )
    && value.quantityUnit === null
    && value.plannedQuantity === null
    && value.acceptedQuantity === null
    && value.shortfall === null
    && value.attainmentPercent === null;
}

function isOccurrence(value: unknown): boolean {
  return isRecord(value)
    && isUuid(value.machineId)
    && isNonEmptyString(value.siteId)
    && isNonEmptyString(value.productionLineId)
    && isNonEmptyString(value.shiftScheduleAssignmentId)
    && isNonEmptyString(value.shiftId)
    && isUtcTimestamp(value.startsAtUtc)
    && isUtcTimestamp(value.endsAtUtc)
    && Date.parse(value.endsAtUtc) > Date.parse(value.startsAtUtc)
    && (value.targetRevisionId === null
      || isUuid(value.targetRevisionId))
    && (value.targetRevisionNumber === null
      || (isCount(value.targetRevisionNumber, 2_147_483_647)
        && Number(value.targetRevisionNumber) > 0))
    && (value.acceptedPublicationId === null
      || isUuid(value.acceptedPublicationId))
    && isResult(value.result);
}

function isMachineDay(value: unknown): boolean {
  if (!isRecord(value)
    || !isUuid(value.machineId)
    || !isNonEmptyString(value.siteId)
    || !isBusinessDate(value.businessDate)
    || !isNullableString(value.productionLineId)
    || !Array.isArray(value.occurrences)
    || value.occurrences.length > 900
    || !value.occurrences.every(isOccurrence)
    || !isResult(value.result)) {
    return false;
  }

  if (value.rosterStatus === "missing") {
    return value.rosterRevision === null
      && value.productionLineId === null
      && value.occurrences.length === 0;
  }

  if (!isExactInteger(value.rosterRevision, maximumUInt64)
    || value.rosterRevision === "0"
    || !isNonEmptyString(value.productionLineId)) {
    return false;
  }

  return value.rosterStatus === "scheduled"
    ? value.occurrences.length > 0
    : value.rosterStatus === "unscheduled"
      && value.occurrences.length === 0;
}

function hasValidMachineDayCounts(
  value: Record<string, unknown>,
): boolean {
  return isCount(value.expectedMachineDays, 300)
    && isCount(value.coveredMachineDays, 300)
    && isCount(value.unscheduledMachineDays, 300)
    && Number(value.unscheduledMachineDays)
      <= Number(value.coveredMachineDays)
    && Number(value.coveredMachineDays)
      <= Number(value.expectedMachineDays);
}

function isDay(value: unknown): boolean {
  return isRecord(value)
    && isBusinessDate(value.businessDate)
    && hasValidMachineDayCounts(value)
    && isResult(value.result);
}

export function isHistoricalProductionReport(
  value: unknown,
): value is HistoricalProductionReport {
  if (!isRecord(value)
    || !isBusinessDate(value.fromInclusive)
    || !isBusinessDate(value.throughInclusive)
    || value.fromInclusive > value.throughInclusive
    || !hasValidMachineDayCounts(value)
    || !isCount(value.expectedDays, 31)
    || !isCount(value.coveredDays, 31)
    || !isCount(value.qualifiedDays, 31)
    || Number(value.expectedDays) === 0
    || Number(value.expectedMachineDays) === 0
    || Number(value.qualifiedDays) > Number(value.coveredDays)
    || Number(value.coveredDays) > Number(value.expectedDays)
    || !Array.isArray(value.machineDays)
    || value.machineDays.length !== Number(value.expectedMachineDays)
    || !Array.isArray(value.daily)
    || value.daily.length !== Number(value.expectedDays)
    || !value.machineDays.every(isMachineDay)
    || !value.daily.every(isDay)
    || !isResult(value.total)) {
    return false;
  }

  return true;
}
