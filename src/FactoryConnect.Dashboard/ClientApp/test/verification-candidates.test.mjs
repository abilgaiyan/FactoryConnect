import test from "node:test";
import assert from "node:assert/strict";
import { candidates } from "../src/application/verification-candidates.ts";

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
