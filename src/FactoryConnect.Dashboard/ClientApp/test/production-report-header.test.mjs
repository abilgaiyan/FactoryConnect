import assert from "node:assert/strict";
import test from "node:test";
import { createElement } from "react";
import { renderToStaticMarkup } from "react-dom/server";
import { ProductionReportFilters, ProductionReportActions, ProductionReportDate, productionReportAction } from "../src/presentation/ProductionReportHeader.ts";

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

test("shared date selector accepts only changed valid dates and recovers invalid route dates", () => {
  const changes = [];
  const isValid = day => ["2026-09-01", "2026-09-02"].includes(day);
  const props = { productionDay: "2026-09-01", isValid, onChange: day => changes.push(day) };
  const element = ProductionReportDate(props);
  const [label, input] = element.props.children;
  assert.equal(label.props.htmlFor, input.props.id);
  assert.equal(input.props.value, props.productionDay);
  for (const value of ["", "invalid", props.productionDay, "2026-09-02"]) input.props.onChange({ currentTarget: { value } });
  assert.deepEqual(changes, ["2026-09-02"]);
  assert.equal(ProductionReportDate({ ...props, productionDay: "invalid" }).props.children[1].props.value, "");
});

test("shared actions guard disabled callbacks and preserve button semantics", () => {
  const calls = [];
  for (const label of ["Refresh", "Print", "Print with evidence", "Export CSV"]) {
    const disabled = productionReportAction(label, true, () => calls.push(label));
    assert.equal(disabled.props.type, "button");
    assert.equal(disabled.props.disabled, true);
    disabled.props.onClick();
    const enabled = productionReportAction(label, false, () => calls.push(label));
    assert.equal(enabled.props.disabled, false);
    enabled.props.onClick();
  }
  assert.deepEqual(calls, ["Refresh", "Print", "Print with evidence", "Export CSV"]);
});
