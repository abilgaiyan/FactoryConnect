import test from "node:test";
import assert from "node:assert/strict";

import {
  aggregateOrganizationProduction,
  readOrganizationProduction,
} from "../src/application/historical-production-organization.ts";

const date = "2026-10-25";

function scheduled(machine, planned, accepted, unit = "pieces") {
  return {
    machineId: machine,
    businessDate: date,
    rosterStatus: "scheduled",
    result: {
      status: "calculated",
      reason: null,
      quantityUnit: unit,
      plannedQuantity: planned,
      acceptedQuantity: String(accepted),
      shortfall: Math.max(0, planned - Number(accepted)),
      attainmentPercent: Number(accepted) / planned * 100,
    },
  };
}

function empty(machine, status = "unscheduled") {
  return {
    machineId: machine,
    businessDate: date,
    rosterStatus: status,
    result: {
      status: status === "missing"
        ? "unavailable"
        : "unscheduled",
      reason: status === "missing"
        ? "MissingRosterCoverage"
        : null,
    },
  };
}

test("organization achievement uses weighted quantities", () => {
  const result = aggregateOrganizationProduction([
    scheduled("a", 100, 100),
    scheduled("b", 900, 450),
  ]);

  assert.equal(result.state, "calculated");
  assert.equal(result.planned, 1000);
  assert.equal(result.accepted, "550");
  assert.equal(result.shortfall, 450);
  assert.ok(Math.abs(result.percent - 55) < 1e-9);
});

test("unscheduled machine-days are neutral", () => {
  const result = aggregateOrganizationProduction([
    scheduled("a", 100, 80),
    empty("b"),
  ]);

  assert.equal(result.state, "calculated");
  assert.equal(result.accepted, "80");
  assert.equal(result.planned, 100);
});

test("all unscheduled remains unscheduled", () => {
  assert.deepEqual(
    aggregateOrganizationProduction([
      empty("a"),
      empty("b"),
    ]),
    { state: "unscheduled", reason: null },
  );
});

test("missing roster withholds organization totals", () => {
  assert.deepEqual(
    aggregateOrganizationProduction([
      scheduled("a", 100, 80),
      empty("b", "missing"),
    ]),
    {
      state: "unavailable",
      reason: "MissingRosterCoverage",
    },
  );
});

test("mixed quantity units are not combined", () => {
  assert.equal(
    aggregateOrganizationProduction([
      scheduled("a", 100, 80),
      scheduled("b", 100, 50, "kg"),
    ]).reason,
    "QuantityUnitMismatch",
  );
});

test("incomplete scheduled evidence withholds totals", () => {
  const incomplete = scheduled("b", 100, 50);

  incomplete.result = {
    status: "unavailable",
    reason: "TargetMissing",
  };

  assert.equal(
    aggregateOrganizationProduction([
      scheduled("a", 100, 80),
      incomplete,
    ]).reason,
    "IncompleteEvidence",
  );
});

test("genuine zero remains calculated", () => {
  const result = aggregateOrganizationProduction([
    scheduled("a", 100, 0),
    scheduled("b", 200, 0),
  ]);

  assert.equal(result.state, "calculated");
  assert.equal(result.accepted, "0");
  assert.equal(result.percent, 0);
  assert.equal(result.shortfall, 300);
});

test("over-target production remains uncapped", () => {
  const result = aggregateOrganizationProduction([
    scheduled("a", 100, 150),
    scheduled("b", 100, 120),
  ]);

  assert.equal(result.accepted, "270");
  assert.equal(result.percent, 135);
  assert.equal(result.shortfall, 0);
});

test("shortfall is calculated from net group quantities", () => {
  const result = aggregateOrganizationProduction([
    scheduled("a", 100, 150),
    scheduled("b", 100, 25),
  ]);

  assert.equal(result.accepted, "175");
  assert.equal(result.shortfall, 25);
  assert.equal(result.percent, 87.5);
});

test("unsafe combined integer precision fails closed", () => {
  const result = aggregateOrganizationProduction([
    scheduled("a", 100, "9007199254740991"),
    scheduled("b", 100, "2"),
  ]);

  assert.equal(result.state, "unavailable");
  assert.equal(result.reason, "OrganizationPrecisionLimit");
});

test("single authoritative result preserves exact large integer", () => {
  const result = aggregateOrganizationProduction([
    scheduled("a", 100, "9007199254740993"),
  ]);

  assert.equal(result.state, "calculated");
  assert.equal(result.accepted, "9007199254740993");
  assert.equal(result.acceptedChartValue, null);
});

test("combined accepted quantity cannot exceed Int64", () => {
  const result = aggregateOrganizationProduction([
    scheduled("a", 100, "9223372036854775807"),
    scheduled("b", 100, "1"),
  ]);

  assert.equal(result.reason, "QuantityOverflow");
});

function reportFixture() {
  return {
    expectedMachineDays: 2,
    machineDays: new Map([
      ["a", [scheduled("a", 100, 80)]],
      ["b", [scheduled("b", 200, 100)]],
    ]),
    total: {
      state: "calculated",
      quantityUnit: "pieces",
      planned: 300,
      accepted: "180",
      acceptedChartValue: 180,
      shortfall: 120,
      percent: 60,
    },
  };
}

test("full selection preserves authoritative backend total", () => {
  const report = reportFixture();

  assert.strictEqual(
    readOrganizationProduction(report, ["A", "B"], [date]),
    report.total,
  );
});

test("machine subgroup uses only selected evidence", () => {
  const result = readOrganizationProduction(
    reportFixture(), ["a"], [date],
  );

  assert.equal(result.accepted, "80");
  assert.equal(result.planned, 100);
});

test("unknown machine withholds subgroup result", () => {
  const result = readOrganizationProduction(
    reportFixture(), ["c"], [date],
  );

  assert.equal(result.reason, "MissingRosterCoverage");
});

test("missing requested day withholds subgroup result", () => {
  const result = readOrganizationProduction(
    reportFixture(), ["a"], [date, "2026-10-26"],
  );

  assert.equal(result.reason, "MissingRosterCoverage");
});

test("duplicate machine selection is rejected", () => {
  assert.throws(() => readOrganizationProduction(
    reportFixture(), ["a", "A"], [date],
  ), /Invalid organization/);
});

test("duplicate machine-day evidence is rejected", () => {
  const report = reportFixture();

  report.machineDays.get("a").push(
    scheduled("a", 100, 80),
  );

  const result = readOrganizationProduction(
    report, ["a"], [date, "2026-10-26"],
  );

  assert.equal(result.reason, "MissingRosterCoverage");
});
