import test from "node:test";
import assert from "node:assert/strict";

import {
  presentHistoricalProduction,
  presentHistoricalProductionResult,
  safeAcceptedChartValue,
} from "../src/application/historical-production-presentation.ts";

function calculated(overrides = {}) {
  return {
    status: "calculated",
    reason: null,
    quantityUnit: "pieces",
    plannedQuantity: 100,
    acceptedQuantity: "80",
    shortfall: 20,
    attainmentPercent: 80,
    scheduledOccurrences: 1,
    qualifiedOccurrences: 1,
    ...overrides,
  };
}

test("preserves backend calculated quantities", () => {
  const result =
    presentHistoricalProductionResult(calculated());

  assert.deepEqual(result, {
    state: "calculated",
    quantityUnit: "pieces",
    planned: 100,
    accepted: "80",
    acceptedChartValue: 80,
    shortfall: 20,
    percent: 80,
  });
});

test("preserves genuine zero production", () => {
  const result = presentHistoricalProductionResult(
    calculated({
      acceptedQuantity: "0",
      shortfall: 100,
      attainmentPercent: 0,
    }),
  );

  assert.equal(result.accepted, "0");
  assert.equal(result.acceptedChartValue, 0);
  assert.equal(result.percent, 0);
});

test("preserves exact unsafe integer without chart conversion", () => {
  const result = presentHistoricalProductionResult(
    calculated({
      acceptedQuantity: "9007199254740993",
    }),
  );

  assert.equal(result.accepted, "9007199254740993");
  assert.equal(result.acceptedChartValue, null);
});

test("safe integer boundary is enforced", () => {
  assert.equal(
    safeAcceptedChartValue("9007199254740991"),
    Number.MAX_SAFE_INTEGER,
  );

  assert.equal(
    safeAcceptedChartValue("9007199254740992"),
    null,
  );

  assert.equal(
    safeAcceptedChartValue("9223372036854775807"),
    null,
  );

  for (const value of ["", "-1", "1.5", "01", "1e3"]) {
    assert.equal(safeAcceptedChartValue(value), null);
  }
});

test("preserves over-target attainment without capping", () => {
  const result = presentHistoricalProductionResult(
    calculated({
      acceptedQuantity: "150",
      shortfall: 0,
      attainmentPercent: 150,
    }),
  );

  assert.equal(result.percent, 150);
  assert.equal(result.shortfall, 0);
});

test("missing evidence remains unavailable", () => {
  const result = presentHistoricalProductionResult({
    status: "unavailable",
    reason: "MissingRosterCoverage",
  });

  assert.deepEqual(result, {
    state: "unavailable",
    reason: "MissingRosterCoverage",
  });
});

test("explicit unscheduled production remains distinct", () => {
  const result = presentHistoricalProductionResult({
    status: "unscheduled",
    reason: null,
  });

  assert.deepEqual(result, {
    state: "unscheduled",
    reason: null,
  });
});

test("numeric strings are supported for decimal fields", () => {
  const result = presentHistoricalProductionResult(
    calculated({
      plannedQuantity: "100.25",
      shortfall: "20.25",
      attainmentPercent: "79.80049875",
    }),
  );

  assert.equal(result.planned, 100.25);
  assert.equal(result.shortfall, 20.25);
  assert.equal(result.percent, 79.80049875);
});

test("invalid calculated quantities fail closed", () => {
  for (const overrides of [
    { plannedQuantity: null },
    { plannedQuantity: 0 },
    { plannedQuantity: -1 },
    { plannedQuantity: "" },
    { shortfall: "Infinity" },
    { attainmentPercent: null },
    { acceptedQuantity: 80 },
    { acceptedQuantity: "-1" },
  ]) {
    assert.throws(() =>
      presentHistoricalProductionResult(
        calculated(overrides),
      ),
    );
  }
});

test("presentation preserves authoritative report totals", () => {
  const machineDay = {
    machineId: "MACHINE-A",
    businessDate: "2026-10-25",
    rosterStatus: "scheduled",
    occurrences: [],
    result: calculated(),
  };

  const report = presentHistoricalProduction({
    expectedDays: 1,
    coveredDays: 1,
    qualifiedDays: 1,
    expectedMachineDays: 2,
    coveredMachineDays: 2,
    unscheduledMachineDays: 1,

    daily: [{
      businessDate: "2026-10-25",
      result: calculated(),
    }],

    total: calculated(),

    machineDays: [
      machineDay,
      {
        machineId: "MACHINE-B",
        businessDate: "2026-10-25",
        rosterStatus: "unscheduled",
        occurrences: [],
        result: {
          status: "unscheduled",
          reason: null,
        },
      },
    ],
  });

  assert.equal(report.total.accepted, "80");
  assert.equal(report.daily[0].result.accepted, "80");
  assert.equal(report.coveredMachineDays, 2);
  assert.equal(report.unscheduledMachineDays, 1);

  assert.equal(
    report.machineDays.get("machine-a")[0],
    machineDay,
  );

  assert.equal(
    report.machineDays.get("machine-b")[0].rosterStatus,
    "unscheduled",
  );
});
