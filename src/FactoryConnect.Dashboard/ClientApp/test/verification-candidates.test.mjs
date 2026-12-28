import test from "node:test";
import assert from "node:assert/strict";
import { candidates, exactVerificationStatus } from "../src/application/verification-candidates.ts";

test("only exact production day identities for the selected source are offered", () => {
  const source = { machineId: "abcd", processorId: "processor", siteId: "site" };
  const day = "2026-10-28";
  const item = { ...source, machineId: "ABCD", scope: "production-day",
    productionDay: { businessDate: day, siteId: "site" }, resultId: "A".repeat(64),
    historicalVerificationContract: "historical/archive-result/1", historicalVerificationStatus: "Pending" };
  const verified = { ...item, resultId: "B".repeat(64), historicalVerificationStatus: "Verified" };
  const invalid = [{ scope: "shift" }, { machineId: "other" }, { processorId: "other" },
    { productionDay: null }, { productionDay: { businessDate: day, siteId: "other" } },
    { productionDay: { businessDate: "2026-10-29", siteId: "site" } },
    { historicalVerificationContract: null }, { historicalVerificationContract: "historical/archive-result/2" },
    { historicalVerificationStatus: "Invalid" }, { resultId: null }, { resultId: "0".repeat(63) }];
  assert.deepEqual(candidates([item, ...invalid.map(change => ({ ...item, ...change })), verified], source, day),
    [item, verified]);
});

test("refresh only accepts the exact result, including invalid status, and rejects ambiguity", () => {
  const source = { machineId: "abcd", processorId: "processor", siteId: "site" };
  const day = "2026-10-28";
  const selected = { ...source, scope: "production-day", productionDay: { businessDate: day, siteId: "site" },
    metricKey: "oee", definitionVersion: "1.0", resultId: "A".repeat(64),
    historicalVerificationContract: "historical/archive-result/1", historicalVerificationStatus: "Pending" };
  for (const status of ["Pending", "Verified", "Invalid"]) {
    const fresh = { ...selected, resultId: selected.resultId.toLowerCase(), historicalVerificationStatus: status };
    assert.equal(exactVerificationStatus([fresh], source, day, selected), status);
    assert.equal(exactVerificationStatus([fresh, fresh], source, day, selected), null);
  }
  for (const change of [{ resultId: "B".repeat(64) }, { historicalVerificationContract: null },
    { historicalVerificationStatus: null }, { machineId: "other" }, { processorId: "other" },
    { metricKey: "quality" }, { definitionVersion: "2.0" },
    { productionDay: { businessDate: "2026-10-29", siteId: "site" } }])
    assert.equal(exactVerificationStatus([{ ...selected, ...change }], source, day, selected), null);
  assert.equal(exactVerificationStatus([], source, day, selected), null);
});
