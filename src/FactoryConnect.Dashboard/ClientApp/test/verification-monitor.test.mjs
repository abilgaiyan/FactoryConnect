import test from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { createRequire } from "node:module";
import ts from "typescript";
import { JSDOM } from "jsdom";
import { act, createElement } from "react";
import { createRoot } from "react-dom/client";

const source = readFileSync(new URL("../src/presentation/VerificationMonitor.tsx", import.meta.url), "utf8");
const exports = {};
const { outputText } = ts.transpileModule(source, {
  compilerOptions: { target: ts.ScriptTarget.ES2022, module: ts.ModuleKind.CommonJS, jsx: ts.JsxEmit.ReactJSX },
});
new Function("exports", "require", outputText)(exports, createRequire(import.meta.url));
const { decodeAttempts, default: Monitor } = exports;
const row = { outcome: "Verified", attemptCount: 12, latestCompletionUtc: "2026-12-27T12:00:00.1234566Z" };
const data = { fromInclusiveUtc: "2026-12-26T12:00:00.1234567+00:00",
  toExclusiveUtc: "2026-12-27T12:00:00.1234567+00:00", outcomes: [row] };

test("counts all six outcomes and accepts the exact lower boundary", () => {
  const outcomes = ["Verified", "IntegrityDiscrepancy", "MissingHistoricalAuthority",
    "UnsupportedCodec", "OperationalFailure", "Cancelled"].map(outcome =>
    ({ ...row, outcome, latestCompletionUtc: data.fromInclusiveUtc }));
  assert.equal(decodeAttempts({ ...data, outcomes }).total, 72);
});

test("rejects ambiguous counts, unknown outcomes and out-of-window completions", () => {
  for (const outcomes of [[row, row], [null], ...[
    { outcome: "Pending" }, { outcome: "constructor" }, { attemptCount: -1 }, { attemptCount: 1.5 },
    { attemptCount: 2 ** 53 }, { latestCompletionUtc: data.toExclusiveUtc },
    { latestCompletionUtc: "2026-12-26T12:00:00.1234566Z" }, { latestCompletionUtc: "bad" },
  ].map(change => [{ ...row, ...change }])]) assert.throws(() => decodeAttempts({ ...data, outcomes }));
  assert.throws(() => decodeAttempts({ ...data, fromInclusiveUtc: data.toExclusiveUtc }));
});

test("mount, manual refresh, empty, access denial, recovery and disposal", async t => {
  const dom = new JSDOM("<div id='root'></div>");
  const previous = globalThis.fetch;
  Object.assign(globalThis, { window: dom.window, document: dom.window.document, IS_REACT_ACT_ENVIRONMENT: true });
  const host = document.querySelector("#root");
  const root = createRoot(host);
  t.after(() => {
    globalThis.fetch = previous;
    dom.window.close();
    delete globalThis.window;
    delete globalThis.document;
    delete globalThis.IS_REACT_ACT_ENVIRONMENT;
  });
  const calls = [];
  globalThis.fetch = (url, options) => new Promise(resolve => calls.push({ url, options, resolve }));
  const reply = (body, status = 200) => act(async () => {
    calls.at(-1).resolve(Response.json(body, { status }));
  });
  const refresh = () => act(async () => { host.querySelector("button").click(); });
  await act(async () => { root.render(createElement(Monitor)); });
  assert.equal(calls.length, 1);
  assert.equal(host.querySelector("button").disabled, true);
  await reply(data);
  assert.equal(host.querySelectorAll("tbody tr").length, 6);
  assert.match(host.textContent, /12 completed attempts/);
  await refresh();
  assert.equal(host.querySelector("table"), null);
  await reply({ ...data, outcomes: [] });
  assert.match(host.textContent, /No completed attempts/);
  for (const [code, message] of [[401, /Sign in/], [403, /permission/], [503, /Unable/], [200, /Unable/]]) {
    await refresh();
    await reply({ private: "sensitive" }, code);
    assert.match(host.querySelector('[role="alert"]').textContent, message);
    assert.doesNotMatch(host.textContent, /sensitive/);
  }
  await refresh();
  await reply(data);
  assert.ok(host.querySelector("table"));
  await refresh();
  await act(async () => { root.unmount(); });
  assert.equal(calls.length, 8);
  for (const { url, options } of calls) {
    assert.equal(url, "/api/admin/v1/verification/attempts");
    assert.equal(options.method ?? "GET", "GET");
    assert.equal(options.cache, "no-store");
    assert.ok(options.signal.aborted);
  }
  await reply(data);
  assert.equal(host.textContent, "");
});
