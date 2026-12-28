import test from "node:test";
import assert from "node:assert/strict";
import { prepareVerification, readVerificationProgress, cancelVerification,
  VerificationRequestError } from "../src/api/verification-requests.ts";

const machineId = "677b030b-1ede-4a67-82ae-6a494791357f";
const target = { machineId, resultId: "a".repeat(64), historicalVerificationStatus: "Pending",
  historicalVerificationContract: "historical/archive-result/1" };
const route = "/api/admin/v1/verification/requests";
const signal = new AbortController().signal;

test("rejects unsupported and incomplete identities before sending", async t => {
  const fetch = t.mock.method(globalThis, "fetch", () => assert.fail());
  for (const change of [{ machineId: "" }, { resultId: null }, { resultId: "g".repeat(64) },
    { historicalVerificationStatus: "Invalid" }, { historicalVerificationContract: null },
    { historicalVerificationContract: "historical/archive-result/2" }])
    assert.throws(() => prepareVerification({ ...target, ...change }, "PendingOnly", signal));
  assert.throws(() => prepareVerification(target, "Auto", signal));
  await assert.rejects(readVerificationProgress("../requests", signal));
  assert.equal(fetch.mock.callCount(), 0);
});

test("double click shares submission and retry preserves original bytes", async t => {
  const input = { ...target, actorId: "forged" };
  const action = prepareVerification(input, "PendingOnly", signal);
  input.resultId = "b".repeat(64);
  const bodies = [];
  t.mock.method(globalThis, "fetch", async (url, options) => {
    assert.equal(url, route);
    assert.equal(options.method, "POST");
    assert.equal(options.headers["X-FC-Request"], "request-verification");
    assert.equal(options.headers["Content-Type"], "application/json");
    bodies.push(options.body);
    if (bodies.length === 1) throw new Error("lost response");
    return Response.json({ requestId: action.requestId, created: false });
  });
  const first = action.submit();
  assert.equal(first, action.submit());
  await assert.rejects(first, /lost response/);
  assert.equal(await action.submit(), false);
  assert.equal(await action.submit(), false);
  assert.equal(bodies.length, 2);
  assert.equal(bodies[0], bodies[1]);
  assert.deepEqual(JSON.parse(bodies[0]), { requestId: action.requestId, machineId,
    resultId: target.resultId, historicalVerificationContract: target.historicalVerificationContract, mode: "PendingOnly" });
});

test("explicit reverify accepts only the matching receipt", async t => {
  const action = prepareVerification({ ...target, historicalVerificationStatus: "Verified" }, "Reverify", signal);
  const responses = [{ requestId: machineId, created: true }, { requestId: action.requestId, created: false },
    { requestId: action.requestId, created: true }];
  t.mock.method(globalThis, "fetch", async (_, options) => {
    assert.equal(JSON.parse(options.body).mode, "Reverify");
    return Response.json(responses.shift(), { status: 202 });
  });
  await assert.rejects(action.submit(), /identity/);
  await assert.rejects(action.submit(), /receipt/);
  assert.equal(await action.submit(), true);
});

test("progress and bodyless cancellation preserve execution semantics", async t => {
  let cancel = false;
  t.mock.method(globalThis, "fetch", async (url, options) => {
    assert.equal(url, route + "/" + machineId + (cancel ? "/cancel" : ""));
    assert.equal(options.method, cancel ? "POST" : "GET");
    assert.equal(options.headers["X-FC-Request"], cancel ? "cancel-verification" : undefined);
    assert.equal(options.body, undefined);
    assert.equal(options.credentials, "same-origin");
    assert.equal(options.cache, "no-store");
    assert.equal(options.redirect, "error");
    return Response.json({ requestId: machineId, executionState: cancel ? "Cancelled" : "Queued",
      eventNumber: cancel ? 1 : 0, attemptRecorded: cancel ? false : null, attemptOutcome: null });
  });
  assert.equal((await readVerificationProgress(machineId, signal)).executionState, "Queued");
  cancel = true;
  assert.equal((await cancelVerification(machineId, signal)).executionState, "Cancelled");
});

test("invalid progress and denied requests fail without exposing response details", async t => {
  const base = { requestId: machineId, executionState: "Completed", eventNumber: 2, attemptRecorded: false, attemptOutcome: null };
  const responses = [{ executionState: "Verified" }, { eventNumber: 0 }, { eventNumber: 1.5 },
    { requestId: "other" }, { historicalVerificationStatus: "Verified" }];
  t.mock.method(globalThis, "fetch", async () => responses.length ?
    Response.json({ ...base, ...responses.shift() }) : new Response("private", { status: 403 }));
  for (let i = 0; i < 4; i++) await assert.rejects(readVerificationProgress(machineId, signal));
  assert.deepEqual(await readVerificationProgress(machineId, signal), base);
  await assert.rejects(cancelVerification(machineId, signal), error =>
    error instanceof VerificationRequestError && error.status === 403 && !error.message.includes("private"));
});

test("session termination discards late receipts and blocks retries", async t => {
  const controller = new AbortController();
  const action = prepareVerification(target, "PendingOnly", controller.signal);
  const fetch = t.mock.method(globalThis, "fetch", async () => {
    controller.abort();
    return Response.json({ requestId: action.requestId, created: true }, { status: 202 });
  });
  await assert.rejects(action.submit(), { name: "AbortError" });
  assert.throws(() => action.submit(), { name: "AbortError" });
  assert.equal(fetch.mock.callCount(), 1);
});

test("terminal request outcomes are distinct from result status and fail closed on invalid combinations", async t => {
  const base = { requestId: machineId, executionState: "Completed", eventNumber: 2 };
  let response;
  t.mock.method(globalThis, "fetch", async () => Response.json(response));
  for (const outcome of ["Verified", "IntegrityDiscrepancy", "MissingHistoricalAuthority",
    "UnsupportedCodec", "OperationalFailure", "Cancelled"]) {
    response = { ...base, attemptRecorded: true, attemptOutcome: outcome };
    assert.deepEqual(await readVerificationProgress(machineId, signal), response);
  }
  response = { ...base, executionState: "Cancelled", attemptRecorded: true, attemptOutcome: "Verified" };
  assert.deepEqual(await cancelVerification(machineId, signal), response);
  response = { ...base, attemptRecorded: false, attemptOutcome: null };
  assert.deepEqual(await readVerificationProgress(machineId, signal), response);
  for (const change of [{ attemptRecorded: null, attemptOutcome: null },
    { attemptRecorded: false, attemptOutcome: "Verified" }, { attemptRecorded: true, attemptOutcome: null },
    { attemptRecorded: true, attemptOutcome: "Invalid" }, { attemptRecorded: "true", attemptOutcome: "Verified" },
    { attemptRecorded: false }, { attemptOutcome: null }, {},
    { executionState: "Running", attemptRecorded: true, attemptOutcome: "Verified" },
    { executionState: "CancellationRequested", attemptRecorded: false, attemptOutcome: null }]) {
    response = { ...base, ...change };
    await assert.rejects(readVerificationProgress(machineId, signal));
  }
});
