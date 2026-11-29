import test from "node:test";
import assert from "node:assert/strict";
import { calculateDemoPerformance } from "../src/presentation/supervisor-demo-calculation.ts";

test("demo OEE uses exact production time and approved ideal time", () => {
  const result = calculateDemoPerformance(0.8, 0.95, 21600, 27000, 18000);
  assert.ok(Math.abs(result.performance - 5 / 6) < 1e-10);
  assert.ok(Math.abs(result.oee - 0.6333333333333333) < 1e-10);
});
test("missing, conflicting or zero production time cannot produce OEE", () => {
  for (const [apt, pot, ideal] of [[null,27000,18000],[21600,26000,18000],[0,27000,18000],[21600,27000,null],[28000,27000,18000]]) {
    assert.deepEqual(calculateDemoPerformance(0.8,0.95,apt,pot,ideal), {performance:null,oee:null});
  }
});
test("OEE outside its domain remains unavailable without clamping performance", () => {
  assert.deepEqual(calculateDemoPerformance(0.8,1,80,100,120), {performance:1.5,oee:null});
});
