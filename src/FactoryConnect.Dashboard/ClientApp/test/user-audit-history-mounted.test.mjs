import assert from "node:assert/strict";
import { after, test } from "node:test";
import { fileURLToPath } from "node:url";
import React, { act } from "react";
import { createServer } from "vite";
import { mountInDom } from "./dom-test-harness.mjs";

const vite = await createServer({ root: fileURLToPath(new URL("../", import.meta.url)), server: { middlewareMode: true }, appType: "custom", logLevel: "silent" });
const { default: UserAuditHistory } = await vite.ssrLoadModule("/src/presentation/UserAuditHistory.tsx");
after(() => vite.close());

test("audit history navigates by cursor, resets on filtering and reports failed reads", async t => {
  const original = globalThis.fetch;
  const calls = [];
  let fail = false;
  const row = { auditId: 42, occurredAtUtc: "2026-12-17T10:00:00Z", actorUserId: "admin-id", targetUserId: "user-id", actionCode: "AccessChanged", previousRole: "Supervisor", newRole: "Manager", previousIsActive: true, newIsActive: false };
  globalThis.fetch = async (url, options) => {
    const query = new URL(String(url), "http://localhost").searchParams;
    calls.push(query);
    assert.equal(options.cache, "no-store");
    if (fail) return { ok: false, status: 503 };
    return { ok: true, json: async () => query.has("beforeAuditId") || query.has("targetUserId") ? { items: [], nextBeforeAuditId: null } : { items: [row], nextBeforeAuditId: 42 } };
  };
  t.after(() => { globalThis.fetch = original; });
  const h = await mountInDom(React.createElement(UserAuditHistory, { users: [{ userId: "admin-id", username: "admin" }, { userId: "user-id", username: "operator" }] }));
  t.after(() => h.dispose());
  const button = label => [...h.document.querySelectorAll("button")].find(b => b.textContent === label);
  assert.match(h.document.body.textContent, /Supervisor \/ Active/);
  assert.match(h.document.body.textContent, /Manager \/ Inactive/);
  assert.match(h.document.body.textContent, /operator/);
  assert.equal(calls[0].get("pageSize"), "25");
  await act(async () => button("Next").click());
  assert.equal(calls.at(-1).get("beforeAuditId"), "42");
  assert.match(h.document.body.textContent, /No audit records/);
  assert.equal(button("Next").disabled, true);
  await act(async () => button("Previous").click());
  assert.equal(calls.at(-1).has("beforeAuditId"), false);
  await act(async () => button("Next").click());
  await act(async () => {
    const select = h.document.querySelector("select");
    select.value = "user-id";
    select.dispatchEvent(new h.window.Event("change", { bubbles: true }));
  });
  assert.equal(calls.at(-1).get("targetUserId"), "user-id");
  assert.equal(calls.at(-1).has("beforeAuditId"), false);
  fail = true;
  await act(async () => button("Refresh audit").click());
  assert.match(h.document.querySelector('[role="alert"]').textContent, /503/);
  assert.equal(h.document.querySelector("table"), null);
});
