import test from "node:test";
import assert from "node:assert/strict";
import { reportPeriod } from "../src/application/report-period-presets.ts";
test("weeks cross calendar years", () => {
  assert.deepEqual(reportPeriod("2027-01-01","week"), {from:"2026-12-28",through:"2027-01-03"});
});
test("month includes leap day", () => {
  assert.deepEqual(reportPeriod("2028-02-15","month"), {from:"2028-02-01",through:"2028-02-29"});
  assert.throws(() => reportPeriod("2027-02-29","month"));
});
