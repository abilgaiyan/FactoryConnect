import assert from "node:assert/strict";
import test from "node:test";
import { createReportingInFlightRequests } from "../src/api/reporting/reporting-inflight-requests.ts";
import { ReportingCancellationFailure } from "../src/api/reporting/reporting-transport-failures.ts";

function fixture() {
  const pool = createReportingInFlightRequests();
  const calls = [];
  const start = signal => new Promise((resolve, reject) => calls.push({ signal, resolve, reject }));
  return { pool, calls, start };
}

test("identical active requests share work, completed results are not cached", async () => {
  const { pool, calls, start } = fixture();
  const a = pool.run("scope", start);
  const b = pool.run("scope", start);
  await Promise.resolve();
  assert.equal(calls.length, 1);
  calls[0].resolve(42);
  assert.deepEqual(await Promise.all([a, b]), [42, 42]);
  const c = pool.run("scope", start);
  await Promise.resolve();
  assert.equal(calls.length, 2);
  calls[1].resolve(43);
  assert.equal(await c, 43);
});

test("one consumer cancellation leaves other consumer active", async () => {
  const { pool, calls, start } = fixture();
  const controller = new AbortController();
  const a = pool.run("scope", start, controller.signal);
  const b = pool.run("scope", start);
  await Promise.resolve();
  controller.abort("navigation");
  await assert.rejects(a, ReportingCancellationFailure);
  assert.equal(calls[0].signal.aborted, false);
  calls[0].resolve(42);
  assert.equal(await b, 42);
});

test("last cancellation removes entry and late completion cannot remove replacement", async () => {
  const { pool, calls, start } = fixture();
  const controller = new AbortController();
  const a = pool.run("scope", start, controller.signal);
  await Promise.resolve();
  controller.abort();
  await assert.rejects(a, ReportingCancellationFailure);
  assert.equal(calls[0].signal.aborted, true);
  const b = pool.run("scope", start);
  await Promise.resolve();
  calls[0].resolve(1);
  await new Promise(resolve => setImmediate(resolve));
  const c = pool.run("scope", start);
  await Promise.resolve();
  assert.equal(calls.length, 2);
  calls[1].resolve(2);
  assert.deepEqual(await Promise.all([b, c]), [2, 2]);
});

test("different keys and client instances do not share work", async () => {
  const { pool, calls, start } = fixture();
  const a = pool.run("scope:1", start);
  const b = pool.run("scope:2", start);
  const c = createReportingInFlightRequests().run("scope:1", start);
  await Promise.resolve();
  assert.equal(calls.length, 3);
  calls.forEach((call, i) => call.resolve(i));
  assert.deepEqual(await Promise.all([a, b, c]), [0, 1, 2]);
});

test("failure reaches all consumers and permits retry", async () => {
  const { pool, calls, start } = fixture();
  const a = pool.run("scope", start);
  const b = pool.run("scope", start);
  await Promise.resolve();
  const error = new Error("failed");
  calls[0].reject(error);
  await Promise.all([assert.rejects(a, e => e === error), assert.rejects(b, e => e === error)]);
  const c = pool.run("scope", start);
  await Promise.resolve();
  calls[1].resolve(42);
  assert.equal(await c, 42);
});

test("pre-aborted and immediately cancelled consumers do not start work", async () => {
  const { pool, calls, start } = fixture();
  const controller = new AbortController();
  const a = pool.run("scope", start, controller.signal);
  controller.abort();
  await assert.rejects(a, ReportingCancellationFailure);
  await assert.rejects(pool.run("scope", start, controller.signal), ReportingCancellationFailure);
  assert.equal(calls.length, 0);
});

test("synchronous start failure permits retry", async () => {
  const { pool } = fixture();
  await assert.rejects(pool.run("scope", () => { throw new Error("failed"); }), /failed/);
  assert.equal(await pool.run("scope", async () => 42), 42);
});
