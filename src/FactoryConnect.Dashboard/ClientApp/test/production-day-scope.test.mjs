import assert from "node:assert/strict";
import test from "node:test";
import { productionDayScope } from "../src/application/production-day-scope.ts";
const sources = [
  { siteId: "a", productionLineId: "line", machineId: "m", processorId: "p1", displayName: "CNC", groupName: "Line A" },
  { siteId: "a", productionLineId: "line", machineId: "m", processorId: "p2", displayName: "CNC", groupName: "Line A" },
  { siteId: "b", productionLineId: "line", machineId: "m", processorId: "p3", displayName: "Other", groupName: "Line B" },
];
test("production day scope retains every processor and isolates sites", () => {
  const all = productionDayScope(sources, "", "");
  assert.equal(all.lines.length, 2);
  assert.equal(all.machines.length, 2);
  assert.deepEqual(all.sources, sources);
  const selected = productionDayScope(sources, all.lines[0].id, all.machines[0].id);
  assert.deepEqual(selected.sources, sources.slice(0, 2));
  const changed = productionDayScope(sources, all.lines[1].id, all.machines[0].id);
  assert.equal(changed.machine, "");
  assert.deepEqual(changed.sources, sources.slice(2));
  assert.deepEqual(productionDayScope([], "", "").sources, []);
});
