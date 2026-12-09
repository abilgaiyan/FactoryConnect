import assert from "node:assert/strict";
import { after, test } from "node:test";
import { fileURLToPath } from "node:url";
import React, { act } from "react";
import { createServer } from "vite";
import { mountInDom } from "./dom-test-harness.mjs";

const vite = await createServer({ root: fileURLToPath(new URL("../", import.meta.url)), server: { middlewareMode: true }, appType: "custom", logLevel: "silent" });
const { SupervisorLocalReviewPanel } = await vite.ssrLoadModule("/src/presentation/SupervisorLocalReviewPanel.tsx");
after(() => vite.close());

test("closed correction panels do not fetch; first expansion loads only its history", async t => {
  const original = globalThis.fetch;
  const calls = [];
  globalThis.fetch = async url => {
    calls.push(String(url));
    return { ok: true, json: async () => [] };
  };
  t.after(() => { globalThis.fetch = original; });
  const scope = { machineId: "machine", startsAtUtc: "2026-01-01T00:00:00Z", endsAtUtc: "2026-01-01T08:00:00Z" };
  const entries = Array.from({ length: 25 }, (_, i) => ({ entryId: "entry-" + i, productionOrder: "order", partNumber: "part", operation: "op", enteredBy: "user", goodQuantity: 1, rejectedQuantity: 0 }));
  const h = await mountInDom(React.createElement(SupervisorLocalReviewPanel, { scope, entries }));
  t.after(() => h.dispose());
  assert.equal(calls.length, 1);
  const sections = [...h.document.querySelectorAll("details")].filter(el => el.querySelector("summary")?.textContent === "Corrections and revision history");
  assert.equal(sections.length, 25);
  async function toggle(open) {
    await act(async () => {
      sections[0].open = open;
      sections[0].dispatchEvent(new h.window.Event("toggle"));
    });
  }
  await toggle(true);
  assert.equal(calls.length, 3);
  assert.match(calls[1], /entries\/entry-0\/revisions$/);
  assert.match(calls[2], /revision-reviews\?/);
  assert.equal(new URL(calls[2], 'http://localhost').searchParams.get('entryId'), 'entry-0');
  await toggle(false);
  await toggle(true);
  assert.equal(calls.length, 3);
  assert.equal(h.document.querySelectorAll('[aria-label="Declaration correction history"]').length, 1);
});
