import assert from "node:assert/strict";
import test from "node:test";

import { formatRatioAsPercentage, formatCompactMetric, operationalEvidenceMessage } from "../src/application/production-day-metric-formatting.ts";

test("ordinary positive exponent formats as a percentage without numeric conversion", () => {
  assert.equal(formatRatioAsPercentage("1e2"), "10000");
});

test("ordinary negative exponent expands within the bounded threshold", () => {
  assert.equal(formatRatioAsPercentage("1e-3"), "0.1");
});

test("extremely negative exponent remains bounded scientific notation", () => {
  assert.equal(formatRatioAsPercentage("1e-999999999"), "1e-999999997");
});

test("exponent beyond safe JavaScript integer range is adjusted exactly", () => {
  assert.equal(
    formatRatioAsPercentage("1e-9007199254740993123456789"),
    "1e-9007199254740993123456787",
  );
});

test("zero with an extreme exponent short-circuits without expansion", () => {
  assert.equal(formatRatioAsPercentage("0e-999999999"), "0");
});

test("formatter output size is independent of extreme exponent magnitude", () => {
  const formatted = formatRatioAsPercentage("1e-999999999999999999999999999999999999");
  assert.equal(formatted, "1e-999999999999999999999999999999999997");
  assert.ok(formatted.length < 64);
});

test("shared compact formatting preserves report-specific tiny-value policy", () => {
  assert.equal(formatCompactMetric("0.000001", "Ratio", true), "0.0001%");
  assert.equal(formatCompactMetric("0.000001", "Ratio"), "0%");
  assert.equal(formatCompactMetric("17.06540706", "ratio", true), "1706.54%");
  assert.equal(formatCompactMetric("12.3400", "Seconds"), "12.3400 Seconds");
  assert.equal(formatCompactMetric("-0.12345", "ratio"), "-12.35%");
  assert.equal(formatCompactMetric("1e-999999999", "ratio"), "1e-999999997%");
});

test("shared reason descriptions do not invent missing evidence", () => {
  assert.equal(operationalEvidenceMessage("MissingOperand", "GoodQuantity"), "Good quantity unavailable");
  assert.equal(operationalEvidenceMessage("MissingOperand", "Unknown"), null);
});
