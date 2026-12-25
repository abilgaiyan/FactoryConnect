import assert from "node:assert/strict";
import test from "node:test";
import { productionDayCsv, shiftPerformanceCsv } from "../src/application/production-report-csv.ts";

const keys = ["availability", "utilization", "performance", "quality", "oee"];
const metrics = (tag) => Object.fromEntries(keys.map(key => [key, { [tag]: "missing", metricKey: key === "utilization" ? "utilization.elr" : key }]));
const machine = { machineId: "M1", processorId: "P1", displayName: '=bad,"name"' };
const day = "2026-10-28";

test("production day CSV retains exact ratios, provisional OEE, verification and missing values", () => {
  const values = metrics("kind");
  values.oee = { kind: "calculated", metricKey: "oee", value: "0.123456789012345678", unit: "ratio", reportItem: { historicalVerificationStatus: "Pending" } };
  const csv = productionDayCsv({ productionDay: day, groups: [{ machines: [{ ...machine, metrics: values }] }] }, [{ machineId: "M1", processorId: "P1", productionLineId: "L1" }]);
  assert.match(csv, /"oee","calculated","0\.123456789012345678","ratio","","","Provisional","Pending"/);
  assert.match(csv, /"availability","missing","",""/);
  assert.match(csv, /"'=bad,""name""","M1","P1","L1"/);
  assert.equal(csv.split("\r\n").length, 6);
});

test("shift CSV preserves exact occurrences and reasons without daily or aggregate rows", () => {
  const values = metrics("state");
  values.performance = { state: "insufficient-evidence", metricKey: "performance", reasonCode: "MissingReferenceTime", reasonOperandName: "IdealProductionDuration" };
  const shift = { ...values, productionLineId: "L1", shift: { shiftId: "S1", startsAtUtc: day + "T00:00:00Z", endsAtUtc: day + "T08:00:00Z" } };
  const csv = shiftPerformanceCsv({ productionDay: day, groups: [{ machines: [{ ...machine, shifts: [shift] }] }] });
  assert.match(csv, /"Shift","S1","2026-10-28T00:00:00Z","2026-10-28T08:00:00Z"/);
  assert.match(csv, /"performance","insufficient-evidence","","","MissingReferenceTime","IdealProductionDuration"/);
  assert.equal(csv.split("\r\n").length, 6);
  assert.equal(shiftPerformanceCsv({ productionDay: day, groups: [] }).split("\r\n").length, 1);
});
