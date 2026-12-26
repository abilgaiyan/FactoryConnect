import assert from "node:assert/strict";
import { after, test } from "node:test";
import { readFile } from "node:fs/promises";
import { fileURLToPath } from "node:url";
import React, { act } from "react";
import { createServer } from "vite";

import { mountInDom } from "./dom-test-harness.mjs";

const clientRootUrl = new URL("../", import.meta.url);
const clientRoot = fileURLToPath(clientRootUrl);
const vite = await createServer({ root: clientRoot, server: { middlewareMode: true }, appType: "custom", logLevel: "silent" });
const { App } = await vite.ssrLoadModule("/src/App.tsx");
after(async () => vite.close());

const source = {
  machineId: "11111111-1111-1111-1111-111111111111",
  processorId: "operational-metrics",
  siteId: "factory-1",
  productionLineId: "line-1",
  displayName: "Machine 1",
  groupName: "Line 1",
  displayOrder: 10,
};
const day = "2026-09-02";
const opaqueToken = "opaque::token/that+must=remain%unchanged";
const exactRevision = {
  processorId: source.processorId,
  machineId: source.machineId,
  streamKey: "operational-metrics:machine-1",
  position: "18446744073709551615",
};
const expectedMetrics = [
  { metricKey: "availability", version: "1.0" },
  { metricKey: "utilization.elr", version: "1.0" },
  { metricKey: "performance", version: "1.0" },
  { metricKey: "quality", version: "1.0" },
  { metricKey: "oee", version: "1.0" },
];

function deferred() {
  let resolve;
  let reject;
  const promise = new Promise((res, rej) => { resolve = res; reject = rej; });
  return { promise, resolve, reject };
}

async function settle(action) {
  await act(async () => {
    action();
    await Promise.resolve();
  });
}

function metric(metricKey, value) {
  return {
    metricKey,
    definitionVersion: "1.0",
    status: "calculated",
    value,
    unit: "Ratio",
    reasonCode: null,
    reasonOperandName: null,
  };
}

function shiftReport({ shiftId, startsAtUtc, endsAtUtc, sourceRevision, metrics }) {
  return {
    processorId: source.processorId,
    machineId: source.machineId,
    productionDay: { siteId: source.siteId, businessDate: day },
    productionLineId: source.productionLineId,
    shift: {
      siteId: source.siteId,
      shiftScheduleAssignmentId: "assignment-a",
      shiftId,
      startsAtUtc,
      endsAtUtc,
    },
    context: { productionOrderId: null, operationId: null, partId: null, operatorId: null },
    sourceRevision,
    metrics,
  };
}

function assertBaseRequest(call) {
  assert.deepEqual(call.request.sources, [{
    machineId: source.machineId,
    processorId: source.processorId,
    siteId: source.siteId,
    businessDate: day,
  }]);
  assert.deepEqual(call.request.metrics, expectedMetrics);
  assert.deepEqual(call.request.context, {
    productionOrderId: null,
    operationId: null,
    partId: null,
    operatorId: null,
    unpartitionedOnly: true,
  });
  assert.equal(call.request.pageSize, 200);
  assert.ok(call.options.signal instanceof AbortSignal);
  assert.equal("order" in call.request, false);
  assert.equal("startsAtOrAfterUtc" in call.request, false);
  assert.equal("startsBeforeUtc" in call.request, false);
}

function importsOf(sourceText) {
  return [...sourceText.matchAll(/(?:import|export)\s+(?:type\s+)?(?:[\s\S]*?\s+from\s+)?["']([^"']+)["'];/g)]
    .map(match => match[1]);
}

async function sourceImports(relativePath) {
  const content = await readFile(new URL(relativePath, clientRootUrl), "utf8");
  return importsOf(content);
}

test("production Shift Performance composition keeps the frozen dependency direction", async () => {
  assert.deepEqual(
    await sourceImports("src/application/use-shift-performance-overview.ts"),
    [
      "react",
      "./application-runtime.ts",
      "./shift-performance-page-state.ts",
      "./use-production-day-shift-reporting.ts",
    ],
  );
  assert.deepEqual(
    await sourceImports("src/application/shift-performance-page-state.ts"),
    [
      "../query/query-state.ts",
      "../presentation/shift-performance-projector.ts",
      "../presentation/shift-performance-model.ts",
      "./production-day-shift-reporting.ts",
      "./runtime-configuration.ts",
    ],
  );
  assert.deepEqual(
    await sourceImports("src/presentation/ShiftPerformanceOverviewView.tsx"),
    ["react", "./ProductionReportHeader.ts", "./ManagementProductionReport.tsx", "./ProductionLineOeePanel.tsx", "./SupervisorDemoOee.tsx", "./date-formatting.ts", "./shift-performance-model.ts", "../application/metric-evidence-next-action.ts", "./shift-performance-view-formatting.ts"],
  );
  assert.deepEqual(
    await sourceImports("src/application/metric-evidence-next-action.ts"),
    [],
  );
  assert.deepEqual(
    await sourceImports("src/presentation/ShiftPerformancePageStateView.tsx"),
    ["react", "./ProductionReportHeader.ts", "../application/production-report-csv.ts", "../application/shift-performance-page-state.ts", "./ShiftPerformanceOverviewView.tsx"],
  );
  assert.deepEqual(
    await sourceImports("src/presentation/ShiftPerformancePage.tsx"),
    ["./ProductionReportHeader.ts", "../application/shift-performance-page-state.ts", "./ShiftPerformancePageStateView.tsx"],
  );
});

test("two-page production route publishes no partial overview and atomically renders authoritative occurrences", async (t) => {
  const pageTwo = deferred();
  const calls = { productionDayShift: [], productionDay: [], shift: [] };
  const shiftA = shiftReport({
    shiftId: "Shift A",
    startsAtUtc: `${day}T00:00:00Z`,
    endsAtUtc: `${day}T08:00:00Z`,
    sourceRevision: null,
    metrics: [],
  });
  const shiftB = shiftReport({
    shiftId: "Shift B",
    startsAtUtc: `${day}T08:00:00Z`,
    endsAtUtc: `${day}T16:00:00Z`,
    sourceRevision: exactRevision,
    metrics: [
      metric("availability", "0.80"),
      metric("utilization.elr", "0.70"),
      metric("performance", "0.50"),
      metric("quality", "0.90"),
      metric("oee", "0.37"),
    ],
  });
  const runtime = {
    configuration: { reportingBasePath: "/", requestTimeoutMilliseconds: 30_000, sources: [source] },
    reportingClient: {
      async queryProductionDayShiftMetrics(request, options) {
        calls.productionDayShift.push({ request, options });
        if (calls.productionDayShift.length === 1) {
          return { items: [shiftA], continuationToken: opaqueToken };
        }
        if (calls.productionDayShift.length === 2) {
          return pageTwo.promise;
        }
        throw new Error("Unexpected automatic reporting retry.");
      },
      async queryProductionDayMetrics(request) {
        calls.productionDay.push(request);
        return { items: [], continuationToken: null };
      },
      async queryShiftMetrics(request) {
        calls.shift.push(request);
        return { items: [], continuationToken: null };
      },
    },
    now: () => new Date("2026-09-03T00:00:00.000Z"),
  };

  const harness = await mountInDom(
    React.createElement(App, { runtime }),
    `http://factory-dashboard/production-days/${day}/shifts`,
  );
  t.after(() => harness.dispose());

  assert.equal(harness.window.location.pathname, `/production-days/${day}/shifts`);
  assert.equal(calls.productionDayShift.length, 2);
  assertBaseRequest(calls.productionDayShift[0]);
  assert.equal(calls.productionDayShift[0].request.continuationToken, null);
  assertBaseRequest(calls.productionDayShift[1]);
  assert.equal(calls.productionDayShift[1].request.continuationToken, opaqueToken);
  assert.equal(calls.productionDayShift[0].options.signal, calls.productionDayShift[1].options.signal);
  assert.equal(calls.productionDay.length, 0);
  assert.equal(calls.shift.length, 0);

  const pendingText = harness.document.body.textContent ?? "";
  assert.match(pendingText, /Loading shift performance/i);
  const filtersRegion = harness.document.querySelector('[data-production-report-region="filters"]');
  const actionsRegion = harness.document.querySelector('[data-production-report-region="actions"]');
  assert.ok(filtersRegion && actionsRegion);
  assert.ok(filtersRegion.compareDocumentPosition(actionsRegion) & 4);
  assert.equal(actionsRegion.querySelector("button").disabled, true);
  // The persistent filter label and placeholder concatenate to "Shift All shifts".
  assert.doesNotMatch(pendingText, /Shift A\b/);
  assert.doesNotMatch(pendingText, /Shift B\b/);
  const pendingFilters = [...harness.document.querySelectorAll("select")];
  assert.equal(pendingFilters.length, 3);
  for (const filter of pendingFilters) {
    assert.equal(filter.disabled, true);
    assert.deepEqual([...filter.options].map(option => option.value), [""]);
  }
  assert.doesNotMatch(pendingText, /Machine 1/);
  assert.equal([...harness.document.querySelectorAll("table")].length, 0);

  await settle(() => pageTwo.resolve({ items: [shiftB], continuationToken: null }));

  assert.equal(calls.productionDayShift.length, 2);
  assert.equal(calls.productionDay.length, 0);
  assert.equal(calls.shift.length, 0);
  const finalText = harness.document.body.textContent ?? "";
  assert.match(finalText, /Machine 1/);
  assert.ok(finalText.indexOf("Shift A") < finalText.indexOf("Shift B"));
  assert.match(finalText, /Shift A/);
  assert.match(finalText, /Shift B/);
  assert.match(finalText, /80%/);
  assert.match(finalText, /70%/);
  assert.match(finalText, /50%/);
  assert.match(finalText, /90%/);
  assert.match(finalText, /37%/);
  assert.doesNotMatch(finalText, /36%/);

  const overviewRows = [...harness.document.querySelectorAll('[data-report-section="overview"] tbody tr')];
  assert.equal(overviewRows.length, 2);
  const evidenceRows = [...harness.document.querySelectorAll('[data-report-section="evidence"] .machine-evidence-card tbody tr')];
  assert.equal(evidenceRows.length, 2);
  assert.deepEqual(evidenceRows.map(row => row.querySelector("th")?.textContent), ["Shift A", "Shift B"]);
  const shiftARow = overviewRows.find(row => row.querySelector("th")?.textContent === "Shift A");
  assert.ok(shiftARow);
  assert.equal(shiftARow.querySelectorAll('td[aria-label$=" missing"]').length, 5);
  assert.equal(calls.productionDayShift.length, 2);

  assert.doesNotMatch(finalText, /current machine|current state|running now|idle now|active now/i);
});

test("management demonstration charts preserve missing and out-of-range evidence with automatic reads", async () => {
  const { SupervisorDemoOee } = await vite.ssrLoadModule("/src/presentation/SupervisorDemoOee.tsx");
  const occurrence = {
    shift: { shiftScheduleAssignmentId: "assignment-a", shiftId: "Shift A", startsAtUtc: day+"T00:00:00Z", endsAtUtc: day+"T08:00:00Z" },
    sourceRevision: { ...exactRevision, streamKey: "metric-inputs" },
    availability: { state: "calculated", unit: "Ratio", value: "0.5" },
  };
  const originalFetch = globalThis.fetch;
  let calls = 0;
  let ideal = 40;
  let harness;
  try {
    globalThis.fetch = async (url, options) => {
      calls++;
      assert.match(url, /approved-demo-evidence\?/);
      assert.equal(new URL(url, "http://factory-dashboard").searchParams.get("position"), exactRevision.position);
      assert.equal(options.cache, "no-store");
      return { ok: true, json: async () => ({ status: "supervisor-approved-demo-evidence", actualProductionSeconds: 50, plannedOperatingSeconds: 100, evidence: { goodQuantity: 9, rejectedQuantity: 1, idealProductionSeconds: ideal, idealCycleSeconds: ideal === null ? null : ideal / 10 } }) };
    };
    harness = await mountInDom(React.createElement(SupervisorDemoOee, { machine: source, occurrence }));
    assert.equal(calls, 1);
    const button = harness.document.querySelector("button");
    const chart = () => harness.document.querySelector('[aria-label="Demonstration OEE component chart"]');
    assert.deepEqual([...chart().querySelectorAll("progress")].map(p => Number(p.value.toFixed(6))), [0.5, 0.8, 0.9, 0.36]);
    ideal = 75;
    await harness.click(button);
    assert.equal(calls, 2);
    assert.equal(chart().querySelector('[aria-label="Performance demonstration ratio"]'), null);
    assert.match(chart().textContent, /150\.00%/);
    assert.match(chart().textContent, /Outside chart range/);
    ideal = null;
    await harness.click(button);
    assert.equal(calls, 3);
    assert.equal(chart().querySelector('[aria-label="Performance demonstration ratio"]'), null);
    assert.equal(chart().querySelector('[aria-label="OEE demonstration ratio"]'), null);
    assert.match(chart().textContent, /Unavailable/);
  } finally {
    if (harness) await harness.dispose();
    globalThis.fetch = originalFetch;
  }
});


test("canonical shift metrics suppress preview requests, including genuine zero OEE", async () => {
  const { SupervisorDemoOee } = await vite.ssrLoadModule("/src/presentation/SupervisorDemoOee.tsx");
  const calculated = value => ({ state: "calculated", unit: "Ratio", value });
  const occurrence = {
    shift: { shiftScheduleAssignmentId: "assignment-a", shiftId: "Shift A", startsAtUtc: day+"T00:00:00Z", endsAtUtc: day+"T08:00:00Z" },
    sourceRevision: { ...exactRevision, streamKey: "metric-inputs" },
    availability: calculated("0.5"),
    performance: calculated("0.8"),
    quality: calculated("0"),
    oee: calculated("0"),
  };
  const originalFetch = globalThis.fetch;
  let calls = 0;
  let harness;
  try {
    globalThis.fetch = async () => { calls++; throw new Error("Unexpected preview request"); };
    harness = await mountInDom(React.createElement(SupervisorDemoOee, { machine: source, occurrence }));
    assert.equal(calls, 0);
    assert.doesNotMatch(harness.document.body.textContent ?? "", /Shift OEE preview/);
    assert.equal(harness.document.querySelector("button"), null);
  } finally {
    if (harness) await harness.dispose();
    globalThis.fetch = originalFetch;
  }
});


test("production line filter isolates site-qualified lines and resets dependent selections", async (t) => {
  const { ShiftPerformanceOverviewView } = await vite.ssrLoadModule("/src/presentation/ShiftPerformanceOverviewView.tsx");
  const missing = metricKey => ({ metricKey, version: "1.0", state: "missing" });
  const occurrence = {
    shift: { siteId: "factory-1", shiftScheduleAssignmentId: "assignment-a", shiftId: "Shift A", startsAtUtc: day+"T00:00:00Z", endsAtUtc: day+"T08:00:00Z" },
    sourceRevision: null, availability: missing("availability"), utilization: missing("utilization.elr"),
    performance: missing("performance"), quality: missing("quality"), oee: missing("oee"),
  };
  const machine = (machineId, siteId, productionLineId, displayName) => ({
    ...source, machineId, siteId, productionLineId, displayName,
    shifts: [{ ...occurrence, productionLineId, shift: { ...occurrence.shift, siteId } }],
  });
  const overview = { productionDay: day, groups: [{ groupName: null, machines: [
    machine("a", "factory-1", "line-1", "Machine Alpha"),
    machine("b", "factory-2", "line-1", "Machine Beta"),
    machine("c", "factory-1", "line-2", "Machine Gamma"),
  ] }] };
  const harness = await mountInDom(React.createElement(ShiftPerformanceOverviewView, { overview }));
  t.after(() => harness.dispose());
  const [line, machineSelect, shift] = harness.document.querySelectorAll("select");
  assert.equal(line.options.length, 4);
  await act(async () => {
    machineSelect.value = JSON.stringify(["b", source.processorId]);
    machineSelect.dispatchEvent(new harness.window.Event("change", { bubbles: true }));
    shift.value = "Shift A";
    shift.dispatchEvent(new harness.window.Event("change", { bubbles: true }));
  });
  await act(async () => {
    line.value = JSON.stringify(["factory-1", "line-1"]);
    line.dispatchEvent(new harness.window.Event("change", { bubbles: true }));
  });
  assert.equal(machineSelect.value, "");
  assert.equal(shift.value, "");
  assert.equal(machineSelect.options.length, 2);
  const visibleMachineNames = () => [...harness.document.querySelectorAll('[data-report-section="overview"] .unified-shift-results tbody tr td:first-child strong')].map(cell => cell.textContent);
  assert.deepEqual(visibleMachineNames(), ["Machine Alpha"]);
  const printScope = harness.document.querySelector(".production-report-print-only");
  assert.match(printScope.textContent, /line-1 · factory-1/);
  assert.doesNotMatch(printScope.textContent, /factory-2/);
  assert.ok(harness.document.querySelector('[data-report-section="production"][data-production-report-print-exclude]'));
  assert.ok(harness.document.querySelector('[data-report-section="oee"][data-production-report-print-exclude]'));
  const { printProductionReport } = await vite.ssrLoadModule("/src/presentation/ProductionReportHeader.ts");
  const disclosure = harness.document.querySelector('[data-report-section="evidence"] details');
  let printCalls = 0;
  harness.window.print = () => {
    printCalls++;
    assert.equal(disclosure.open, true);
    assert.deepEqual(visibleMachineNames(), ["Machine Alpha"]);
    harness.window.dispatchEvent(new harness.window.Event("afterprint"));
  };
  printProductionReport(true);
  assert.equal(printCalls, 1);
  assert.equal(disclosure.open, false);

  await harness.click([...harness.document.querySelectorAll("button")].find(button => button.textContent === "Reset filters"));
  assert.equal(line.value, "");
  assert.equal(machineSelect.options.length, 4);
  assert.deepEqual(visibleMachineNames().sort(), ["Machine Alpha", "Machine Beta", "Machine Gamma"]);
});
