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

test("local supervisor acceptance fixture reproduces all four displayed KPIs", () => {
  const apt = 7295.947783, pot = 30600, good = 118, rejected = 2, cycle = 50;
  const availability = apt / pot, quality = good / (good + rejected);
  const { performance, oee } = calculateDemoPerformance(availability, quality, apt, pot, cycle * (good + rejected));
  assert.deepEqual([availability, performance, quality, oee].map(value => (value * 100).toFixed(2)),
    ["23.84", "82.24", "98.33", "19.28"]);
});

test("missing cycle or conflicting revision time cannot publish demonstration performance", () => {
  const apt = 7295.947783, pot = 30600, availability = apt / pot, quality = 118 / 120;
  for (const [actual, planned, ideal] of [[apt,pot,null],[apt,pot,NaN],[apt,pot,-1],[apt+1,pot,6000],[apt,pot-1,6000]]) {
    assert.deepEqual(calculateDemoPerformance(availability, quality, actual, planned, ideal), {performance:null,oee:null});
  }
});

test("missing quality preserves performance but withholds OEE", () => {
  assert.deepEqual(calculateDemoPerformance(0.8, null, 80, 100, 40), {performance:0.5,oee:null});
});

test("zero approved good quantity is distinct from missing quality", () => {
  assert.deepEqual(calculateDemoPerformance(0.8, 0, 80, 100, 40), {performance:0.5,oee:0});
});
