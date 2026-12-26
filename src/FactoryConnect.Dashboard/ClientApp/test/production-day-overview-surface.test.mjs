import assert from "node:assert/strict";
import test from "node:test";

import React from "react";
import { renderToStaticMarkup } from "react-dom/server";

import { ProductionDayOverviewSurface } from "../src/application/ProductionDayOverviewSurface.ts";

const productionDay = "2026-09-01";

function binding(state, overrides = {}) {
  return {
    state,
    lastSuccessfulRetrieval: null,
    async refresh() {},
    ...overrides,
  };
}

function successModel() {
  const missing = (metricKey) => ({ kind: "missing", metricKey, definitionVersion: "1.0" });
  return {
    productionDay,
    groups: [{
      groupName: "Line 1",
      machines: [{
        machineId: "11111111-1111-1111-1111-111111111111",
        processorId: "operational-metrics",
        displayName: "Machine 1",
        groupName: "Line 1",
        displayOrder: 10,
        metrics: {
          availability: missing("availability"),
          utilization: missing("utilization.elr"),
          performance: missing("performance"),
          quality: missing("quality"),
          oee: missing("oee"),
        },
      }],
    }],
  };
}

function surface(overview) {
  return ProductionDayOverviewSurface({ overview });
}

function childrenOf(element) {
  const children = element?.props?.children;
  if (children === undefined || children === null) return [];
  return Array.isArray(children) ? children.flat(Infinity).filter(Boolean) : [children];
}

function findElement(element, predicate) {
  if (React.isValidElement(element) && predicate(element)) return element;
  for (const child of childrenOf(element)) {
    if (React.isValidElement(child)) {
      const found = findElement(child, predicate);
      if (found !== null) return found;
    }
  }
  return null;
}

function render(overview) {
  return renderToStaticMarkup(React.createElement(ProductionDayOverviewSurface, {
    overview,
  }));
}

test("surface refresh control invokes binding and is disabled with aria-busy while loading", () => {
  let refreshCalls = 0;
  const overview = binding(
    { kind: "loading" },
    { async refresh() { refreshCalls++; } },
  );
  const element = surface(overview);
  const button = findElement(element, (candidate) => candidate.type === "button");

  assert.ok(button);
  assert.equal(childrenOf(button).join(""), "Refresh");
  assert.equal(button.props.disabled, true);
  assert.equal(element.props["aria-busy"], "true");
  button.props.onClick();
  assert.equal(refreshCalls, 0);
  const ready = findElement(surface(binding({ kind: "success", model: successModel() }, { async refresh() { refreshCalls++; } })), candidate => candidate.type === "button");
  assert.equal(ready.props.disabled, false);
  ready.props.onClick();
  assert.equal(refreshCalls, 1);

  const html = render(overview);
  assert.match(html, /aria-busy="true"/);
  assert.match(html, /role="status"[^>]*>Loading production-day reporting…<\/p>/);
});

test("request reporting and presentation failures are visible alerts", () => {
  for (const state of [
    { kind: "request-invalid", message: "Invalid production day." },
    { kind: "reporting-failed", message: "Reporting request failed." },
    { kind: "presentation-failed", message: "Reporting data violated the overview contract." },
  ]) {
    const html = render(binding(state));
    assert.match(html, /role="alert"/);
    assert.match(html, new RegExp(state.message.replace(/[.*+?^${}()|[\]\\]/g, "\\$&")));
  }
});

test("successful surface renders the matrix without repeating a single group heading", () => {
  const html = render(binding({ kind: "success", model: successModel() }));

  assert.doesNotMatch(html, /<h2>Line 1<\/h2>/);
  assert.match(html, /class="production-day-overview-controls"/);
  assert.match(html, /Machine 1/);
  assert.match(html, />Availability<\/th>/);
  assert.match(html, />OEE<\/th>/);
  assert.match(html, /— Missing/);
});

test("last successful production day and retrieval timestamp are visible", () => {
  const retrievedAt = new Date("2026-09-01T08:05:00Z");
  const html = render(binding(
    { kind: "success", model: successModel() },
    { lastSuccessfulRetrieval: { productionDay, retrievedAt } },
  ));

  assert.match(html, /Last loaded for 01\/09\/2026:/);
  assert.ok(html.includes("01/09/2026 13:35:00 IST"));
});

test("multiple report groups retain distinct labels", () => {
  const model = successModel();
  model.groups.push({ ...model.groups[0], groupName: "Line 2" });
  const html = render(binding({ kind: "success", model }));
  assert.match(html, /<h2>Line 1<\/h2>/);
  assert.match(html, /<h2>Line 2<\/h2>/);
});


test("production day sections retain qualification state and separate evidence from overview", async () => {
  const { mountInDom } = await import("./dom-test-harness.mjs");
  let refreshes = 0;
  function Qualification() {
    const [count, setCount] = React.useState(0);
    return React.createElement("button", { onClick: () => setCount(count + 1) }, `Qualification result ${count}`);
  }
  const h = await mountInDom(React.createElement(ProductionDayOverviewSurface, {
    overview: binding({ kind: "success", model: successModel() }, { refresh: async () => { refreshes++; } }),
    qualification: React.createElement(Qualification),
  }));
  try {
    const panel = name => h.container.querySelector(`[aria-label="Production day ${name}"]`);
    const button = name => [...h.container.querySelectorAll("button")].find(b => b.textContent === name);
    assert.equal(panel("overview").hidden, false);
    assert.equal(panel("qualification").hidden, true);
    assert.equal(panel("evidence").hidden, true);
    assert.doesNotMatch(panel("overview").textContent, /OEE Calculation Details/);
    assert.match(panel("evidence").textContent, /OEE Calculation Details/);
    await h.click(button("Qualification"));
    await h.click(button("Qualification result 0"));
    await h.click(button("Evidence"));
    assert.equal(panel("evidence").hidden, false);
    await h.click(button("Qualification"));
    assert.equal(panel("qualification").hidden, false);
    assert.ok(button("Qualification result 1"));
    assert.equal(refreshes, 0);
  } finally { await h.dispose(); }
});

test("refresh is disabled during an in-flight production-day refresh", () => {
  const element = surface(binding({ kind: "refreshing", model: successModel() }));
  const button = findElement(element, candidate => candidate.type === "button");
  assert.equal(button.props.disabled, true);
});

test("production day print is guarded by primary report readiness", () => {
  for (const state of [
    { kind: "idle" }, { kind: "loading" }, { kind: "refreshing", model: successModel() },
    { kind: "empty-factory" }, { kind: "request-invalid", message: "Invalid" },
    { kind: "reporting-failed", message: "Failed" }, { kind: "presentation-failed", message: "Failed" },
    { kind: "success", model: successModel() },
  ]) {
    const element = surface(binding(state));
    const print = findElement(element, candidate => candidate.type === "button" && candidate.props.children === "Print");
    assert.ok(print);
    assert.equal(print.props.disabled, state.kind !== "success");
    if (print.props.disabled) print.props.onClick();
  }
});

test("production day prints its loaded scope and evidence without touching qualification or refreshing", async () => {
  const { mountInDom } = await import("./dom-test-harness.mjs");
  let refreshes = 0;
  const h = await mountInDom(React.createElement(ProductionDayOverviewSurface, {
    overview: binding({ kind: "success", model: successModel() }, { refresh: async () => { refreshes++; } }),
    printScope: "Production line: Line 1 · Machine: Machine 1",
    qualification: React.createElement("details", null, React.createElement("summary", null, "Independent qualification")),
  }));
  try {
    const print = [...h.container.querySelectorAll("button")].find(button => button.textContent === "Print with evidence");
    const evidence = h.container.querySelector('[aria-label="Production day evidence"] details');
    const qualification = h.container.querySelector('[data-production-report-print-exclude] details');
    const scope = h.container.querySelector(".production-report-print-only");
    assert.match(scope.textContent, /01\/09\/2026/);
    assert.match(scope.textContent, /Production line: Line 1 · Machine: Machine 1/);
    const management = [...h.container.querySelectorAll("button")].find(button => button.textContent === "Print");
    const report = h.container.querySelector('[data-production-report-print-ready="true"]');
    h.window.print = () => {
      assert.equal(report.getAttribute("data-production-report-print-mode"), "management");
      assert.equal(evidence.open, false);
      h.window.dispatchEvent(new h.window.Event("afterprint"));
    };
    await h.click(management);
    assert.equal(report.hasAttribute("data-production-report-print-mode"), false);
    let calls = 0;
    h.window.print = () => {
      calls++;
      assert.equal(report.getAttribute("data-production-report-print-mode"), "detailed");
      assert.equal(evidence.open, true);
      assert.equal(qualification.open, false);
      h.window.dispatchEvent(new h.window.Event("afterprint"));
    };
    await h.click(print);
    assert.equal(calls, 1);
    assert.equal(report.hasAttribute("data-production-report-print-mode"), false);
    assert.equal(evidence.open, false);
    assert.equal(refreshes, 0);
    assert.equal(h.container.querySelector('[aria-label="Production day evidence"]').hidden, true);
  } finally { await h.dispose(); }
});

test("first Evidence visit expands calculation explanations without opening technical provenance or refreshing", async () => {
  const { mountInDom } = await import("./dom-test-harness.mjs");
  let refreshes = 0;
  const h = await mountInDom(React.createElement(ProductionDayOverviewSurface, {
    overview: binding({ kind: "success", model: successModel() }, { refresh: async () => { refreshes++; } }),
    qualification: React.createElement("p", null, "Qualification"),
  }));
  try {
    const panel = h.container.querySelector('[aria-label="Production day evidence"]');
    const outer = panel.querySelector("details");
    const technical = outer.querySelector("details");
    const button = name => [...h.container.querySelectorAll("button")].find(b => b.textContent === name);
    assert.equal(outer.open, false);
    await h.click(button("Evidence"));
    assert.equal(panel.hidden, false);
    assert.equal(outer.open, true);
    assert.equal(technical.open, false);
    outer.open = false;
    await h.click(button("Overview"));
    await h.click(button("Evidence"));
    assert.equal(outer.open, false);
    assert.equal(refreshes, 0);
  } finally { await h.dispose(); }
});
