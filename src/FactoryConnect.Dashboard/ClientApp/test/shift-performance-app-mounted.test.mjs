import assert from "node:assert/strict";
import { after, test } from "node:test";
import { fileURLToPath } from "node:url";
import React, { act } from "react";
import { createServer } from "vite";

import { mountInDom } from "./dom-test-harness.mjs";

const clientRoot = fileURLToPath(new URL("../", import.meta.url));
const vite = await createServer({ root: clientRoot, server: { middlewareMode: true }, appType: "custom", logLevel: "silent" });
const { App } = await vite.ssrLoadModule("/src/App.tsx");
const { ProductionDayShiftRosterCoverageRequiredFailure, ReportingHttpFailure } = await vite.ssrLoadModule("/src/api/reporting/reporting-response-failures.ts");
after(async () => vite.close());

const source = { machineId: "11111111-1111-1111-1111-111111111111", processorId: "operational-metrics", siteId: "factory-1", productionLineId: "line-1", displayName: "Machine 1", groupName: "Line 1", displayOrder: 10 };
const expectedMetrics = [
  { metricKey: "availability", version: "1.0" }, { metricKey: "utilization.elr", version: "1.0" },
  { metricKey: "performance", version: "1.0" }, { metricKey: "quality", version: "1.0" }, { metricKey: "oee", version: "1.0" },
];

function createRuntime({ sources = [source], queryProductionDayShiftMetrics } = {}) {
  const calls = { productionDayShift: [], productionDay: [], shift: [] };
  return { calls, runtime: { configuration: { reportingBasePath: "/", requestTimeoutMilliseconds: 30_000, sources }, reportingClient: {
    async queryProductionDayShiftMetrics(request, options) { calls.productionDayShift.push({ request, options }); return queryProductionDayShiftMetrics ? queryProductionDayShiftMetrics(request, options) : { items: [], continuationToken: null }; },
    async queryProductionDayMetrics(request) { calls.productionDay.push(request); return { items: [], continuationToken: null }; },
    async queryShiftMetrics(request) { calls.shift.push(request); return { items: [], continuationToken: null }; },
  }, now: () => new Date("2026-09-03T00:00:00.000Z") } };
}

function deferred() { let resolve; let reject; const promise = new Promise((res, rej) => { resolve = res; reject = rej; }); return { promise, resolve, reject }; }
async function settle(action) { await act(async () => { action(); await Promise.resolve(); }); }
function shiftInput(document) { return document.querySelector("#production-report-date"); }
function refreshButton(document) { return [...document.querySelectorAll("button")].find((button) => button.textContent === "Refresh"); }
function text(document) { return document.body.textContent ?? ""; }
function assertExactShiftRequest(call, day) {
  assert.deepEqual(call.request.sources, [{ machineId: source.machineId, processorId: source.processorId, siteId: source.siteId, businessDate: day }]);
  assert.deepEqual(call.request.metrics, expectedMetrics);
  assert.deepEqual(call.request.context, { productionOrderId: null, operationId: null, partId: null, operatorId: null, unpartitionedOnly: true });
  assert.equal(call.request.pageSize, 200); assert.equal(call.request.continuationToken, null); assert.ok(call.options.signal instanceof AbortSignal);
  assert.equal("order" in call.request, false); assert.equal("startsAtOrAfterUtc" in call.request, false); assert.equal("startsBeforeUtc" in call.request, false);
}
function assertOnlyProductionDayShiftReporting(calls) { assert.equal(calls.productionDay.length, 0); assert.equal(calls.shift.length, 0); }
function assertConfiguredMachineWithZeroOccurrences(document) { assert.match(text(document), /Machine 1/); assert.match(text(document), /No authoritative shift occurrences returned\./i); }
function report(day, { line = source.productionLineId, shiftId = "Shift A", metrics = [] } = {}) { return { processorId: source.processorId, machineId: source.machineId, productionDay: { siteId: source.siteId, businessDate: day }, productionLineId: line, shift: { siteId: source.siteId, shiftScheduleAssignmentId: "assignment-a", shiftId, startsAtUtc: `${day}T00:00:00Z`, endsAtUtc: `${day}T08:00:00Z` }, context: { productionOrderId: null, operationId: null, partId: null, operatorId: null }, sourceRevision: null, metrics }; }
function metric(metricKey, value) { return { metricKey, definitionVersion: "1.0", status: "calculated", value, unit: "Ratio", reasonCode: null, reasonOperandName: null }; }
function authoritative(day, shiftId = "Shift A", oee = "0.37") { return { items: [report(day, { shiftId, metrics: [metric("availability", "0.80"), metric("utilization.elr", "0.70"), metric("performance", "0.50"), metric("quality", "0.90"), metric("oee", oee)] })], continuationToken: null }; }
function coverage(day) { const details = { machineId: source.machineId, siteId: source.siteId, businessDate: day }; return new ProductionDayShiftRosterCoverageRequiredFailure({ type: "urn:factoryconnect:problem:reporting:production-day-shift-roster-coverage-required", title: "Production-day shift roster coverage required", status: 409, code: "production-day-shift-roster-coverage-required", ...details }, details); }
async function attemptDisabledClick(button) { assert.equal(button.disabled, true); await act(async () => { button.click(); }); }

test("direct valid shift route queries exact identity and renders authoritative zero occurrences", async (t) => { const { runtime, calls } = createRuntime(); const h = await mountInDom(React.createElement(App, { runtime }), "http://factory-dashboard/production-days/2026-09-02/shifts"); t.after(() => h.dispose()); assert.equal(shiftInput(h.document).value, "2026-09-02"); assert.equal(calls.productionDayShift.length, 1); assertExactShiftRequest(calls.productionDayShift[0], "2026-09-02"); assertOnlyProductionDayShiftReporting(calls); assertConfiguredMachineWithZeroOccurrences(h.document); });

test("automatic day selection replaces route identity, input, and exact day B query", async (t) => { const { runtime, calls } = createRuntime(); const h = await mountInDom(React.createElement(App, { runtime }), "http://factory-dashboard/production-days/2026-09-02/shifts"); t.after(() => h.dispose()); await h.changeInput(shiftInput(h.document), "2026-09-03"); assert.equal(h.window.location.pathname, "/production-days/2026-09-03/shifts"); assert.equal(shiftInput(h.document).value, "2026-09-03"); assert.equal(calls.productionDayShift.length, 2); assertExactShiftRequest(calls.productionDayShift[1], "2026-09-03"); assertConfiguredMachineWithZeroOccurrences(h.document); });

test("popstate replaces the route-owned production day after automatic selection", async (t) => { const { runtime, calls } = createRuntime(); const h = await mountInDom(React.createElement(App, { runtime }), "http://factory-dashboard/production-days/2026-09-02/shifts"); t.after(() => h.dispose()); await h.changeInput(shiftInput(h.document), "2026-09-01"); assert.equal(shiftInput(h.document).value, "2026-09-01"); await h.popstate("/production-days/2026-09-03/shifts"); assert.equal(h.window.location.pathname, "/production-days/2026-09-03/shifts"); assert.equal(shiftInput(h.document).value, "2026-09-03"); assert.equal(calls.productionDayShift.length, 3); assertExactShiftRequest(calls.productionDayShift[2], "2026-09-03"); });

test("malformed shift route day is visible and empty date does not navigate or query", async (t) => { const { runtime, calls } = createRuntime(); const h = await mountInDom(React.createElement(App, { runtime }), "http://factory-dashboard/production-days/not-a-date/shifts"); t.after(() => h.dispose()); assert.match(h.document.querySelector("[role=alert]").textContent, /not a valid calendar date/i); assert.equal(shiftInput(h.document).value, ""); const before = h.window.location.pathname; await h.changeInput(shiftInput(h.document), ""); assert.equal(h.window.location.pathname, before); assert.equal(calls.productionDayShift.length, 0); });

test("production-day detail exposes exact Shift Performance link and activates exact reporting route", async (t) => { const { runtime, calls } = createRuntime(); const h = await mountInDom(React.createElement(App, { runtime }), "http://factory-dashboard/production-days/2026-09-02"); t.after(() => h.dispose()); const link = [...h.document.querySelectorAll("a")].find((anchor) => anchor.textContent === "Shift performance"); assert.ok(link); assert.equal(link.getAttribute("href"), "/production-days/2026-09-02/shifts"); assert.equal(calls.productionDayShift.length, 0); assert.equal(calls.shift.length, 0); await h.click(link); assert.equal(h.window.location.pathname, "/production-days/2026-09-02/shifts"); assert.equal(shiftInput(h.document).value, "2026-09-02"); assert.equal(calls.productionDayShift.length, 1); assertExactShiftRequest(calls.productionDayShift[0], "2026-09-02"); assert.equal(calls.shift.length, 0); assertConfiguredMachineWithZeroOccurrences(h.document); });

test("configured zero-source factory completes authoritatively without any reporting operation", async (t) => { const { runtime, calls } = createRuntime({ sources: [] }); const h = await mountInDom(React.createElement(App, { runtime }), "http://factory-dashboard/production-days/2026-09-02/shifts"); t.after(() => h.dispose()); assert.equal(calls.productionDayShift.length, 0); assert.match(text(h.document), /No configured machines\./i); });

test("success refresh preserves authoritative .37 while pending, guards native disabled interaction, then replaces with B", async (t) => { const pending = deferred(); let call = 0; const { runtime, calls } = createRuntime({ queryProductionDayShiftMetrics: () => ++call === 1 ? authoritative("2026-09-02", "Shift A", "0.37") : pending.promise }); const h = await mountInDom(React.createElement(App, { runtime }), "http://factory-dashboard/production-days/2026-09-02/shifts"); t.after(() => h.dispose()); assert.match(text(h.document), /37%/); assert.doesNotMatch(text(h.document), /36%/); const button = refreshButton(h.document); assert.equal(button.disabled, false); await h.click(button); assert.equal(calls.productionDayShift.length, 2); assert.equal(button.disabled, true); assert.match(text(h.document), /37%/); assert.match(text(h.document), /refresh/i); await attemptDisabledClick(button); assert.equal(calls.productionDayShift.length, 2); await settle(() => pending.resolve(authoritative("2026-09-02", "Shift B", "0.41"))); assert.match(text(h.document), /Shift B/); assert.match(text(h.document), /41%/); assert.equal(button.disabled, false); });

test("authoritative empty with configured source refreshes while preserving zero occurrences and guards native disabled interaction", async (t) => { const pending = deferred(); let call = 0; const { runtime, calls } = createRuntime({ queryProductionDayShiftMetrics: () => ++call === 1 ? { items: [], continuationToken: null } : pending.promise }); const h = await mountInDom(React.createElement(App, { runtime }), "http://factory-dashboard/production-days/2026-09-02/shifts"); t.after(() => h.dispose()); assertConfiguredMachineWithZeroOccurrences(h.document); const button = refreshButton(h.document); await h.click(button); assert.equal(calls.productionDayShift.length, 2); assertConfiguredMachineWithZeroOccurrences(h.document); assert.equal(button.disabled, true); await attemptDisabledClick(button); assert.equal(calls.productionDayShift.length, 2); await settle(() => pending.resolve(authoritative("2026-09-02", "Shift B"))); assert.match(text(h.document), /Shift B/); assert.equal(button.disabled, false); });

test("refresh failure drops stale success and re-enables Refresh", async (t) => { const pending = deferred(); let call = 0; const { runtime, calls } = createRuntime({ queryProductionDayShiftMetrics: () => ++call === 1 ? authoritative("2026-09-02") : pending.promise }); const h = await mountInDom(React.createElement(App, { runtime }), "http://factory-dashboard/production-days/2026-09-02/shifts"); t.after(() => h.dispose()); const button = refreshButton(h.document); await h.click(button); assert.equal(button.disabled, true); assert.match(text(h.document), /37%/); await attemptDisabledClick(button); assert.equal(calls.productionDayShift.length, 2); await settle(() => pending.reject(new ReportingHttpFailure(503))); assert.doesNotMatch(text(h.document), /37%/); assert.match(text(h.document), /reporting is unavailable/i); assert.equal(button.disabled, false); });

test("presentation failure refresh remains controlled and refreshing until valid B replaces it", async (t) => { const pending = deferred(); let call = 0; const malformed = { items: [report("2026-09-02", { line: "wrong-line" })], continuationToken: null }; const { runtime, calls } = createRuntime({ queryProductionDayShiftMetrics: () => ++call === 1 ? malformed : pending.promise }); const h = await mountInDom(React.createElement(App, { runtime }), "http://factory-dashboard/production-days/2026-09-02/shifts"); t.after(() => h.dispose()); const button = refreshButton(h.document); assert.match(h.document.querySelector("[role=alert]").textContent, /violated the Shift Performance contract/i); assert.equal(button.disabled, false); await h.click(button); assert.equal(calls.productionDayShift.length, 2); assert.match(h.document.querySelector("[role=alert]").textContent, /violated the Shift Performance contract/i); assert.match(text(h.document), /refresh/i); assert.equal(button.disabled, true); await attemptDisabledClick(button); assert.equal(calls.productionDayShift.length, 2); await settle(() => pending.resolve(authoritative("2026-09-02", "Recovered Shift"))); assert.equal(h.document.querySelector("[role=alert]"), null); assert.match(text(h.document), /Recovered Shift/); assert.equal(button.disabled, false); });

test("typed coverage Refresh publishes loading, guards native disabled interaction, and retries exact reporting identity", async (t) => { const retry = deferred(); let call = 0; const { runtime, calls } = createRuntime({ queryProductionDayShiftMetrics: () => { if (++call === 1) throw coverage("2026-09-02"); return retry.promise; } }); const h = await mountInDom(React.createElement(App, { runtime }), "http://factory-dashboard/production-days/2026-09-02/shifts"); t.after(() => h.dispose()); const body = text(h.document); assert.match(body, new RegExp(source.machineId)); assert.match(body, new RegExp(source.siteId)); assert.match(body, /2026-09-02/); const button = refreshButton(h.document); assert.equal(button.disabled, false); await h.click(button); assert.equal(calls.productionDayShift.length, 2); assertExactShiftRequest(calls.productionDayShift[1], "2026-09-02"); assert.equal(button.disabled, true); assert.match(text(h.document), /loading shift performance/i); await attemptDisabledClick(button); assert.equal(calls.productionDayShift.length, 2); await settle(() => retry.resolve({ items: [], continuationToken: null })); assertConfiguredMachineWithZeroOccurrences(h.document); assert.equal(button.disabled, false); });

test("day A refresh pending is aborted by day B route identity and late A cannot publish", async (t) => { const refreshA = deferred(); let aCalls = 0; const { runtime, calls } = createRuntime({ queryProductionDayShiftMetrics(request) { const day = request.sources[0].businessDate; if (day === "2026-09-02") return ++aCalls === 1 ? authoritative(day, "Day A Shift") : refreshA.promise; return Promise.resolve(authoritative(day, "Day B Shift", "0.44")); } }); const h = await mountInDom(React.createElement(App, { runtime }), "http://factory-dashboard/production-days/2026-09-02/shifts"); t.after(() => h.dispose()); assert.match(text(h.document), /Day A Shift/); await h.click(refreshButton(h.document)); assert.equal(calls.productionDayShift.length, 2); const refreshSignalA = calls.productionDayShift[1].options.signal; assert.equal(refreshSignalA.aborted, false); await h.popstate("/production-days/2026-09-03/shifts"); assert.equal(refreshSignalA.aborted, true); assert.equal(calls.productionDayShift.length, 3); assertExactShiftRequest(calls.productionDayShift[2], "2026-09-03"); assert.match(text(h.document), /Day B Shift/); assert.doesNotMatch(text(h.document), /Day A Shift/); await settle(() => refreshA.resolve(authoritative("2026-09-02", "Late Day A Shift", "0.99"))); assert.match(text(h.document), /Day B Shift/); assert.doesNotMatch(text(h.document), /Late Day A Shift/); assertOnlyProductionDayShiftReporting(calls); });

for (const suffix of ["", "/report"]) {
  test(`shared date selector changes ${suffix || "production-day"} route once and keeps report navigation in scope`, async (t) => {
    const { runtime, calls } = createRuntime();
    const h = await mountInDom(React.createElement(App, { runtime }), `http://factory-dashboard/production-days/2026-09-02${suffix}`);
    t.after(() => h.dispose());
    assert.equal(h.document.querySelectorAll('input[type="date"]').length, 1);
    assert.equal(shiftInput(h.document).value, "2026-09-02");
    assert.equal(calls.productionDay.length, 1);
    await h.changeInput(shiftInput(h.document), "2026-09-03");
    assert.equal(h.window.location.pathname, `/production-days/2026-09-03${suffix}`);
    assert.equal(shiftInput(h.document).value, "2026-09-03");
    assert.equal(calls.productionDay.length, 2);
    assert.equal(calls.productionDayShift.length, suffix ? 2 : 0);
    const shiftLink = [...h.document.querySelectorAll("a")].find(a => a.textContent === "Shift performance");
    assert.equal(shiftLink.getAttribute("href"), "/production-days/2026-09-03/shifts");
  });
}
