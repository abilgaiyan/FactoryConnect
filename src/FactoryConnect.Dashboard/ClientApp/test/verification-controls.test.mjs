import test from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { createRequire } from "node:module";
import ts from "typescript";
import { JSDOM } from "jsdom";
import { act, createElement } from "react";
import { createRoot } from "react-dom/client";
import * as requests from "../src/api/verification-requests.ts";
import * as selection from "../src/application/verification-candidates.ts";

for (const scenario of [
  { state: "Cancelled", outcome: null, refreshed: "Pending", mode: "Reverify" },
  { state: "Completed", outcome: "Verified", refreshed: "Verified", mode: "Reverify" },
  { state: "Completed", outcome: null, refreshed: "Verified", mode: "PendingOnly" },
  { state: "Completed", outcome: "IntegrityDiscrepancy", refreshed: "Invalid", mode: "Reverify" },
  { state: "Completed", outcome: "Verified", refreshed: "replacement", mode: "Reverify" },
  { state: "Failed", outcome: "OperationalFailure", refreshed: "error", mode: "Reverify" }
]) {
  test(`review, idempotent retry, terminal outcome and exact refresh: ${JSON.stringify(scenario)}`, async t => {
    const dom = new JSDOM("<div id='root'></div>");
    Object.assign(globalThis, { window: dom.window, document: dom.window.document, IS_REACT_ACT_ENVIRONMENT: true });
    const host = document.querySelector("#root");
    const root = createRoot(host);
    t.after(async () => {
      await act(async () => root.unmount());
      dom.window.close();
      delete globalThis.window;
      delete globalThis.document;
      delete globalThis.IS_REACT_ACT_ENVIRONMENT;
    });
    const source = { machineId: "677b030b-1ede-4a67-82ae-6a494791357f", siteId: "site", processorId: "p", displayName: "Press" };
    const day = "2026-10-28";
    let reportReads = 0;
    let freshStatus = scenario.refreshed;
    const report = { queryAuthoritativeProductionDay: async (date, sources, client, options) => {
      assert.equal(date, day);
      assert.deepEqual(sources, [source]);
      assert.equal(options.shareInFlight, false);
      const refreshed = ++reportReads > 1;
      if (refreshed && freshStatus === "error") throw new Error("report unavailable");
      return { items: [{ ...source, metricKey: "oee", scope: "production-day",
        resultId: (refreshed && freshStatus === "replacement" ? "B" : "A").repeat(64),
        productionDay: { businessDate: day, siteId: "site" }, historicalVerificationStatus: refreshed ? (freshStatus === "replacement" ? "Verified" : freshStatus) : "Pending",
        historicalVerificationContract: "historical/archive-result/1" }] };
    } };
    const code = readFileSync(new URL("../src/presentation/VerificationControls.tsx", import.meta.url), "utf8");
    const { outputText } = ts.transpileModule(code, { compilerOptions: {
      target: ts.ScriptTarget.ES2022, module: ts.ModuleKind.CommonJS, jsx: ts.JsxEmit.ReactJSX } });
    const exports = {};
    const require = createRequire(import.meta.url);
    new Function("exports", "require", outputText)(exports, name =>
      name.endsWith("verification-requests.ts") ? requests : name.endsWith("verification-candidates.ts") ? selection :
      name.endsWith("production-day-reporting.ts") ? report : require(name));
    const bodies = [];
    let progressReads = 0;
    const calls = t.mock.method(globalThis, "fetch", async (path, options) => {
      if (options.body) {
        bodies.push(options.body);
        if (bodies.length === 1) throw new Error("lost");
        return Response.json({ requestId: JSON.parse(options.body).requestId, created: false });
      }
      const terminal = ++progressReads > 1;
      assert.equal(path.endsWith("/cancel"), terminal && scenario.state === "Cancelled");
      return Response.json({ requestId: JSON.parse(bodies[0]).requestId,
        executionState: terminal ? scenario.state : "Queued", eventNumber: terminal ? 2 : 0,
        attemptRecorded: terminal ? scenario.outcome !== null : null,
        attemptOutcome: terminal ? scenario.outcome : null });
    });
    await act(async () => { root.render(createElement(exports.default, { sources: [source], client: {} })); });
    const set = (el, value) => act(async () => {
      el.value = value;
      el.dispatchEvent(new window.Event(el.tagName === "INPUT" ? "input" : "change", { bubbles: true }));
    });
    const click = text => act(async () => {
      const button = [...host.querySelectorAll("button")].find(b => b.textContent === text);
      assert.ok(button, text);
      button.click();
    });
    await set(host.querySelector("select"), "0");
    await set(host.querySelector("input"), day);
    await click("Load results");
    await set(host.querySelectorAll("select")[1], "0");
    await set(host.querySelectorAll("select")[2], scenario.mode);
    await click("Review request");
    assert.equal(calls.mock.callCount(), 0);
    await click("Confirm verification");
    await click("Retry submission");
    assert.equal(bodies.length, 2);
    assert.equal(bodies[0], bodies[1]);
    assert.equal(JSON.parse(bodies[0]).mode, scenario.mode);
    assert.match(host.textContent, /Execution · Queued/);
    assert.equal(reportReads, 1);
    await click(scenario.state === "Cancelled" ? "Cancel request" : "Check progress");
    assert.ok(host.textContent.includes("Execution · " + scenario.state));
    const outcomeLabel = scenario.outcome === "IntegrityDiscrepancy" ? "Integrity discrepancy" :
      scenario.outcome === "OperationalFailure" ? "Operational failure" : scenario.outcome ?? "No linked attempt recorded";
    assert.ok(host.textContent.includes("Attempt outcome · " + outcomeLabel));
    const refreshLabel = scenario.refreshed === "replacement" ? "Exact result status unavailable in this report" :
      scenario.refreshed === "error" ? "Unable to refresh" : scenario.refreshed;
    assert.ok(host.textContent.includes("Refreshed result status · " + refreshLabel));
    assert.equal(reportReads, 2);
    assert.equal(calls.mock.callCount(), 4);
    assert.equal(host.textContent.includes("Pending-only requests may skip"), scenario.mode === "PendingOnly");
    freshStatus = "Pending";
    await click("Refresh result status");
    assert.match(host.textContent, /Refreshed result status · Pending/);
    assert.equal(reportReads, 3);
    assert.equal(calls.mock.callCount(), 4);
  });
}
