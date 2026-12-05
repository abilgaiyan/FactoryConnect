import test from "node:test";
import assert from "node:assert/strict";
import { aggregateDailyProduction } from "../src/application/daily-production-aggregation.ts";

const row = (occurrenceKey, target, acceptedActual, quantityUnit = "parts") => ({
  occurrenceKey, quantityUnit, result: { state: "calculated", target, acceptedActual,
    percent: acceptedActual / target * 100, publicationId: occurrenceKey }
});
test("daily achievement weights quantities rather than shift percentages", () => {
  assert.deepEqual(aggregateDailyProduction([row("a", 100, 100), row("b", 900, 450)]),
    { state: "calculated", quantityUnit: "parts", planned: 1000, accepted: 550,
      shortfall: 450, percent: 55.00000000000001, occurrences: 2 });
});
test("daily totals withhold missing evidence, duplicates and mixed units", () => {
  assert.equal(aggregateDailyProduction([]).state, "unavailable");
  assert.equal(aggregateDailyProduction([row("a", 100, 0), row("a", 100, 0)]).state, "unavailable");
  assert.equal(aggregateDailyProduction([row("a", 100, 0), row("b", 100, 0, "kg")]).state, "unavailable");
  assert.equal(aggregateDailyProduction([row("a", 100, 0), { ...row("b", 100, 0), result: {state:"unavailable", reason:"Missing"} }]).state, "unavailable");
  assert.equal(aggregateDailyProduction([row("a", 100, 0)]).accepted, 0);
});
