import assert from "node:assert/strict";
import { after, test } from "node:test";
import { createElement } from "react";
import { renderToStaticMarkup } from "react-dom/server";
import { createServer } from "vite";
const vite = await createServer({ appType: "custom", logLevel: "silent", server: { middlewareMode: true } });
const { AggregateOeeCard } = await vite.ssrLoadModule("/src/presentation/ProductionLineOeePanel.tsx");
after(() => vite.close());
const row = { siteId: "site-a", productionLineId: "line-a", businessDate: "2026-10-28", expectedOccurrences: 6, qualifiedOccurrences: 1, availability: null, performance: null, quality: null, oee: null, scope: "selected-machines" };
const render = overrides => renderToStaticMarkup(createElement(AggregateOeeCard, { row: { ...row, ...overrides }, level: "line", index: 0 }));
test("partial qualification is distinct from OEE and retains identifiers", () => {
  const html = render({});
  assert.match(html, /<h4>Production line scope 1<\/h4>/);
  assert.match(html, /<progress max="6" value="1"/);
  assert.match(html, /5 not qualified/);
  assert.match(html, /Qualification coverage is not OEE/);
  assert.equal((html.match(/<dd>Unavailable<\/dd>/g) ?? []).length, 4);
  assert.match(html, /Scope identifiers/);
  assert.match(html, /Production line: line-a/);
});
test("zero scheduled occurrences do not produce a qualification bar", () => {
  const html = render({ expectedOccurrences: 0, qualifiedOccurrences: 0 });
  assert.doesNotMatch(html, /<progress/);
  assert.match(html, /No scheduled occurrences/);
  assert.match(html, /Not scheduled/);
});
test("fully qualified values preserve zero and performance above 100 percent", () => {
  const html = render({ qualifiedOccurrences: 6, availability: 0, performance: 1.25, quality: 1, oee: 0 });
  assert.match(html, /125\.00%/);
  assert.match(html, /0\.00%/);
  assert.doesNotMatch(html, /Aggregate metrics remain unavailable/);
});
