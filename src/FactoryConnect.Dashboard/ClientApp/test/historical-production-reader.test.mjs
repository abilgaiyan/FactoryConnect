import test from "node:test";
import assert from "node:assert/strict";

import {
  readHistoricalProduction,
} from "../src/application/historical-production-reader.ts";

const from = "2026-10-17";
const through = "2026-10-31";

function sources(count) {
  return Array.from({length:count}, (_,i) => ({
    machineId: `machine-${i+1}`,
    processorId: `processor-${i+1}`,
    siteId: "site-a",
    displayName: `Machine ${i+1}`,
  }));
}

function reportFixture(request) {
  const result = {
    status: "unscheduled",
    reason: null,
  };

  const dates = [];

  for (
    let day = new Date(request.fromInclusive);
    day <= new Date(request.throughInclusive);
    day.setUTCDate(day.getUTCDate()+1)
  ) {
    dates.push(day.toISOString().slice(0,10));
  }

  const machineDays = request.sources.flatMap(source =>
    dates.map(businessDate => ({
      machineId: source.machineId,
      siteId: source.siteId,
      businessDate,
      rosterStatus: "unscheduled",
      occurrences: [],
      result,
    })),
  );

  return {
    fromInclusive: request.fromInclusive,
    throughInclusive: request.throughInclusive,
    expectedDays: dates.length,
    coveredDays: dates.length,
    qualifiedDays: 0,
    expectedMachineDays: machineDays.length,
    coveredMachineDays: machineDays.length,
    unscheduledMachineDays: machineDays.length,
    machineDays,
    daily: dates.map(businessDate => ({
      businessDate,
      result,
    })),
    total: result,
  };
}

function createClient() {
  const calls = [];

  const client = {
    async queryHistoricalProduction(request, options) {
      calls.push({request, options});
      return reportFixture(request);
    },

    async queryProductionDayShiftMetrics() {
      assert.fail("Legacy shift reporting must not be called");
    },

    async queryProductionDayMetrics() {
      assert.fail("Legacy daily reporting must not be called");
    },
  };

  return {client,calls};
}

test("two machines and fifteen days require one request", async()=>{
  const {client,calls} = createClient();
  const signal = new AbortController().signal;
  const selected = sources(2);

  const report = await readHistoricalProduction(
    from,through,selected,client,signal,
  );

  assert.equal(calls.length,1);

  assert.deepEqual(calls[0].request,{
    fromInclusive:from,
    throughInclusive:through,
    sources:selected.map(source=>({
      machineId:source.machineId,
      siteId:source.siteId,
    })),
  });

  assert.equal(calls[0].options.signal,signal);
  assert.equal(report.expectedMachineDays,30);
  assert.equal(report.coveredMachineDays,30);
  assert.equal(report.unscheduledMachineDays,30);
  assert.equal(report.total.state,"unscheduled");
});

test("maximum 300 machine-days require one request", async()=>{
  const {client,calls} = createClient();

  const report = await readHistoricalProduction(
    from,through,sources(20),client,
    new AbortController().signal,
  );

  assert.equal(calls.length,1);
  assert.equal(report.expectedMachineDays,300);
  assert.equal(report.machineDays.size,20);
});

test("100 machines on one day require one request", async()=>{
  const {client,calls} = createClient();

  const report = await readHistoricalProduction(
    from,from,sources(100),client,
    new AbortController().signal,
  );

  assert.equal(calls.length,1);
  assert.equal(report.expectedMachineDays,100);
});

test("empty selection is rejected before HTTP", async()=>{
  const {client,calls} = createClient();

  await assert.rejects(()=>readHistoricalProduction(
    from,through,[],client,
    new AbortController().signal,
  ));

  assert.equal(calls.length,0);
});

test("more than 100 machines is rejected before HTTP", async()=>{
  const {client,calls} = createClient();

  await assert.rejects(()=>readHistoricalProduction(
    from,from,sources(101),client,
    new AbortController().signal,
  ));

  assert.equal(calls.length,0);
});

test("more than 300 machine-days is rejected before HTTP", async()=>{
  const {client,calls} = createClient();

  await assert.rejects(()=>readHistoricalProduction(
    from,through,sources(21),client,
    new AbortController().signal,
  ));

  assert.equal(calls.length,0);
});

test("more than 31 days is rejected before HTTP", async()=>{
  const {client,calls} = createClient();

  await assert.rejects(()=>readHistoricalProduction(
    "2026-10-01","2026-11-01",sources(1),client,
    new AbortController().signal,
  ));

  assert.equal(calls.length,0);
});

test("reversed dates are rejected before HTTP", async()=>{
  const {client,calls} = createClient();

  await assert.rejects(()=>readHistoricalProduction(
    through,from,sources(1),client,
    new AbortController().signal,
  ));

  assert.equal(calls.length,0);
});

test("duplicate machines are rejected case-insensitively", async()=>{
  const {client,calls} = createClient();
  const selected = sources(2);

  selected[1].machineId =
    selected[0].machineId.toUpperCase();

  await assert.rejects(()=>readHistoricalProduction(
    from,through,selected,client,
    new AbortController().signal,
  ),/one reporting source per machine/);

  assert.equal(calls.length,0);
});

test("pre-cancelled request never reaches HTTP", async()=>{
  const {client,calls} = createClient();
  const controller = new AbortController();

  controller.abort();

  await assert.rejects(()=>readHistoricalProduction(
    from,through,sources(2),client,controller.signal,
  ),{name:"AbortError"});

  assert.equal(calls.length,0);
});

test("late response after cancellation is discarded", async()=>{
  const controller = new AbortController();
  let calls = 0;

  const client = {
    async queryHistoricalProduction(request) {
      calls++;
      controller.abort();
      return reportFixture(request);
    },
  };

  await assert.rejects(()=>readHistoricalProduction(
    from,through,sources(2),client,controller.signal,
  ),{name:"AbortError"});

  assert.equal(calls,1);
});

test("API failure propagates without sequential fallback", async()=>{
  const failure = new Error("Reporting service unavailable");
  let calls = 0;

  const client = {
    async queryHistoricalProduction() {
      calls++;
      throw failure;
    },

    async queryProductionDayShiftMetrics() {
      assert.fail("Sequential fallback is prohibited");
    },
  };

  await assert.rejects(()=>readHistoricalProduction(
    from,through,sources(2),client,
    new AbortController().signal,
  ),error=>error===failure);

  assert.equal(calls,1);
});
