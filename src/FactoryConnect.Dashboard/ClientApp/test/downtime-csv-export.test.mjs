import assert from "node:assert/strict";
import { register } from "node:module";
import test from "node:test";
register("./tsx-test-loader.mjs", import.meta.url);
const { exportDowntimeCsv } = await import("../src/application/downtime-csv-export.ts");
const row={siteId:"site",machineId:"machine",productionLineId:null,from:"2026-12-01",through:"2026-12-01",expectedOccurrences:1,qualifiedOccurrences:1,classified:[{reasonCode:' =SUM(1,2)',seconds:5}],unclassifiedSeconds:2,totalSeconds:7,unit:"machine-seconds",scope:"selected-machines"};
test("exports complete reason detail and unavailable totals without inventing zeros",()=>{
  const csv=exportDowntimeCsv([row,{...row,qualifiedOccurrences:0,classified:null,unclassifiedSeconds:null,totalSeconds:null},{...row,classified:[],unclassifiedSeconds:0,totalSeconds:0}],"machines","daily");
  assert.ok(csv.startsWith("\uFEFF"));
  assert.ok(csv.includes('"reason","\' =SUM(1,2)","5"'));
  assert.ok(csv.includes('"unavailable","total","",""'));
  assert.ok(csv.includes('"qualified","total","","0"'));
  assert.equal(csv.trimEnd().split("\r\n").length,9);
});
