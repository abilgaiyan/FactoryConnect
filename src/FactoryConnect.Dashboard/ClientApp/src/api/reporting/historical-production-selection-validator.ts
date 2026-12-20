import type {
  HistoricalProductionQueryRequest,
  HistoricalProductionReport,
} from "./reporting-client-types.ts";

function identity(...parts: string[]): string {
  return JSON.stringify(parts);
}

export function matchesHistoricalProductionSelection(
  request: HistoricalProductionQueryRequest,
  report: HistoricalProductionReport,
): boolean {
  if (report.fromInclusive !== request.fromInclusive
    || report.throughInclusive !== request.throughInclusive
    || !Array.isArray(request.sources)
    || request.sources.length === 0
    || request.sources.length > 100) {
    return false;
  }

  const sources = new Map<string, string>();

  for (const source of request.sources) {
    if (!source
      || typeof source.machineId !== "string"
      || typeof source.siteId !== "string"
      || source.siteId.trim().length === 0) {
      return false;
    }

    const machine = source.machineId.toLowerCase();

    if (sources.has(machine)) {
      return false;
    }

    sources.set(machine, source.siteId);
  }

  const first = Date.parse(`${report.fromInclusive}T00:00:00Z`);
  const last = Date.parse(`${report.throughInclusive}T00:00:00Z`);
  const dayMilliseconds = 86_400_000;
  const expectedDays = (last - first) / dayMilliseconds + 1;

  if (!Number.isInteger(expectedDays)
    || expectedDays < 1
    || expectedDays > 31
    || expectedDays * sources.size > 300
    || Number(report.expectedDays) !== expectedDays
    || Number(report.expectedMachineDays)
      !== expectedDays * sources.size) {
    return false;
  }

  const dates = new Set<string>();

  for (let index = 0; index < expectedDays; index++) {
    dates.add(
      new Date(first + index * dayMilliseconds)
        .toISOString().slice(0, 10),
    );
  }

  const seenMachineDays = new Set<string>();
  const seenOccurrences = new Set<string>();

  const coverage = new Map<string, {
    expected: number;
    covered: number;
    unscheduled: number;
    scheduledOccurrences: number;
    qualifiedOccurrences: number;
  }>();

  let coveredMachineDays = 0;
  let unscheduledMachineDays = 0;
  let scheduledOccurrences = 0;
  let qualifiedOccurrences = 0;

  for (const day of report.machineDays) {
    const machine = day.machineId.toLowerCase();

    if (sources.get(machine) !== day.siteId
      || !dates.has(day.businessDate)) {
      return false;
    }

    const key = identity(machine, day.businessDate);

    if (seenMachineDays.has(key)) {
      return false;
    }

    seenMachineDays.add(key);

    const counts = coverage.get(day.businessDate) ?? {
      expected: 0,
      covered: 0,
      unscheduled: 0,
      scheduledOccurrences: 0,
      qualifiedOccurrences: 0,
    };

    counts.expected++;

    if (day.rosterStatus !== "missing") {
      counts.covered++;
      coveredMachineDays++;
    }

    if (day.rosterStatus === "unscheduled") {
      counts.unscheduled++;
      unscheduledMachineDays++;
    }

    if (day.rosterStatus === "missing"
      && day.result.status !== "unavailable") {
      return false;
    }

    if (day.rosterStatus === "unscheduled"
      && day.result.status !== "unscheduled") {
      return false;
    }

    if (day.rosterStatus === "scheduled"
      && day.result.status === "unscheduled") {
      return false;
    }

    let dayQualified = 0;

    for (const occurrence of day.occurrences) {
      if (occurrence.machineId.toLowerCase() !== machine
        || occurrence.siteId !== day.siteId
        || occurrence.productionLineId !== day.productionLineId
        || occurrence.result.status === "unscheduled"
        || Number(occurrence.result.scheduledOccurrences) !== 1
        || Number(occurrence.result.qualifiedOccurrences)
          !== (occurrence.result.status === "calculated" ? 1 : 0)) {
        return false;
      }

      const occurrenceKey = identity(
        machine,
        occurrence.siteId,
        occurrence.shiftScheduleAssignmentId,
        occurrence.shiftId,
        occurrence.startsAtUtc.replace(/(?:Z|\+00:00)$/, "Z")
          .replace(/(?:\.(\d+))?Z$/, (_, fraction = "") =>
            `.${fraction.padEnd(7, "0")}Z`),
        occurrence.endsAtUtc.replace(/(?:Z|\+00:00)$/, "Z")
          .replace(/(?:\.(\d+))?Z$/, (_, fraction = "") =>
            `.${fraction.padEnd(7, "0")}Z`),
      );

      if (seenOccurrences.has(occurrenceKey)) {
        return false;
      }

      seenOccurrences.add(occurrenceKey);

      if (occurrence.result.status === "calculated") {
        if (occurrence.targetRevisionId === null
          || occurrence.targetRevisionNumber === null
          || occurrence.acceptedPublicationId === null) {
          return false;
        }

        dayQualified++;
      }
    }

    if (Number(day.result.scheduledOccurrences)
        !== day.occurrences.length
      || Number(day.result.qualifiedOccurrences)
        !== dayQualified) {
      return false;
    }

    counts.scheduledOccurrences += day.occurrences.length;
    counts.qualifiedOccurrences += dayQualified;

    scheduledOccurrences += day.occurrences.length;
    qualifiedOccurrences += dayQualified;

    coverage.set(day.businessDate, counts);
  }

  if (seenMachineDays.size !== expectedDays * sources.size
    || scheduledOccurrences > 900
    || Number(report.coveredMachineDays) !== coveredMachineDays
    || Number(report.unscheduledMachineDays) !== unscheduledMachineDays
    || Number(report.total.scheduledOccurrences) !== scheduledOccurrences
    || Number(report.total.qualifiedOccurrences) !== qualifiedOccurrences) {
    return false;
  }

  const seenDates = new Set<string>();
  let coveredDays = 0;
  let qualifiedDays = 0;

  for (const day of report.daily) {
    const counts = coverage.get(day.businessDate);

    if (!counts
      || seenDates.has(day.businessDate)
      || counts.expected !== sources.size
      || Number(day.expectedMachineDays) !== counts.expected
      || Number(day.coveredMachineDays) !== counts.covered
      || Number(day.unscheduledMachineDays) !== counts.unscheduled
      || Number(day.result.scheduledOccurrences)
        !== counts.scheduledOccurrences
      || Number(day.result.qualifiedOccurrences)
        !== counts.qualifiedOccurrences) {
      return false;
    }

    seenDates.add(day.businessDate);

    if (counts.covered === counts.expected) {
      coveredDays++;
    } else if (day.result.status !== "unavailable") {
      return false;
    }

    if (day.result.status === "calculated") {
      qualifiedDays++;
    }

    if (counts.unscheduled === counts.expected
      && day.result.status !== "unscheduled") {
      return false;
    }

    if (day.result.status === "unscheduled"
      && counts.unscheduled !== counts.expected) {
      return false;
    }
  }

  if (coveredMachineDays < seenMachineDays.size
    && report.total.status !== "unavailable") {
    return false;
  }

  if ((report.total.status === "unscheduled")
    !== (unscheduledMachineDays === seenMachineDays.size)) {
    return false;
  }

  return seenDates.size === expectedDays
    && Number(report.coveredDays) === coveredDays
    && Number(report.qualifiedDays) === qualifiedDays;
}
