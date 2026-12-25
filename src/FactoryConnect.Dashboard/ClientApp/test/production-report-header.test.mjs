import assert from "node:assert/strict";
import test from "node:test";
import { createElement } from "react";
import { renderToStaticMarkup } from "react-dom/server";
import { ProductionReportFilters, ProductionReportActions } from "../src/presentation/ProductionReportHeader.ts";

test("shared report regions preserve labels, children and existing class hooks", () => {
  const filters = renderToStaticMarkup(createElement(ProductionReportFilters,
    { className: "report-filters", label: "Equipment performance filters", role: "group" },
    createElement("select", { "aria-label": "Machine" }, createElement("option", null, "All machines"))));
  assert.match(filters, /class="report-filters"/);
  assert.match(filters, /data-production-report-region="filters"/);
  assert.match(filters, /role="group"/);
  assert.match(filters, /All machines/);
  const actions = renderToStaticMarkup(createElement(ProductionReportActions,
    { className: "daily-report-controls", label: "Daily report actions" },
    createElement("button", { disabled: true }, "Refresh")));
  assert.match(actions, /data-production-report-region="actions"/);
  assert.match(actions, /aria-label="Daily report actions"/);
  assert.match(actions, /<button disabled="">Refresh<\/button>/);
});
