import { aggregateDailyProduction, type DailyProductionOccurrence } from "./daily-production-aggregation.ts";
import { selectedDays } from "./date-range-reporting.ts";

export type HistoricalProductionDay = {
  day: string;
  rosterCovered: boolean;
  occurrences: readonly DailyProductionOccurrence[];
};

export function aggregateHistoricalProduction(from: string, through: string, days: readonly HistoricalProductionDay[]) {
  const expected = selectedDays(from, through);
  const byDay = new Map(days.map(day => [day.day, day]));
  if (byDay.size !== days.length || days.some(day => !expected.includes(day.day)))
    throw new Error("Duplicate or unexpected production day");
  const seen = new Set<string>();
  for (const day of days)
    for (const row of day.occurrences) {
      if (seen.has(row.occurrenceKey)) throw new Error("Duplicate historical shift occurrence");
      seen.add(row.occurrenceKey);
    }
  const daily = expected.map(day => {
    const entry = byDay.get(day);
    return { day, result: entry?.rosterCovered
      ? aggregateDailyProduction(entry.occurrences)
      : { state: "unavailable" as const, reason: "MissingRosterCoverage" } };
  });
  const coveredDays = expected.filter(day => byDay.get(day)?.rosterCovered).length;
  const qualifiedDays = daily.filter(day => day.result.state === "calculated").length;
  const total = coveredDays !== expected.length
    ? { state: "unavailable" as const, reason: "MissingRosterCoverage" }
    : qualifiedDays !== expected.length
      ? { state: "unavailable" as const, reason: "IncompleteDayEvidence" }
      : aggregateDailyProduction(days.flatMap(day => day.occurrences));
  return { expectedDays: expected.length, coveredDays, qualifiedDays, daily, total };
}
