import assert from "node:assert/strict";
import test from "node:test";
import { metricEvidenceNextAction, supervisorEvidenceReviewTab } from "../src/application/metric-evidence-next-action.ts";

test("canonical missing operand identifies only the reported evidence area", () => {
  assert.match(metricEvidenceNextAction("MissingOperand", "GoodQuantity"), /production quantity evidence/);
  assert.match(metricEvidenceNextAction("MissingOperand", "TotalQuantity"), /approval status/);
  assert.match(metricEvidenceNextAction("MissingOperand", "ActualProductionTime"), /machine activity coverage/);
  assert.match(metricEvidenceNextAction("MissingOperand", "PlannedOperatingTime"), /effective shift schedule/);
  assert.match(metricEvidenceNextAction("MissingOperand", "AvailableDuration"), /power-on evidence/);
  assert.match(metricEvidenceNextAction("MissingOperand", "IdealProductionDuration"), /reference-time evidence/);
  assert.match(metricEvidenceNextAction("MissingOperand", null), /reported operand/);
});

test("reference time, zero denominator, containment, domain and dependency remain distinct", () => {
  assert.match(metricEvidenceNextAction("MissingReferenceTime", null), /ideal cycle or reference-time/);
  assert.match(metricEvidenceNextAction("ZeroDenominator", "TotalQuantity"), /confirmed zero denominator/);
  assert.match(metricEvidenceNextAction("RunningOutsidePlannedProduction", null), /planned production windows/);
  assert.match(metricEvidenceNextAction("ResultOutsideDomain", null), /do not clamp or replace/);
  assert.match(metricEvidenceNextAction("DependencyUnavailable", "Quality"), /reported component/);
  assert.match(metricEvidenceNextAction("DependencyInsufficientEvidence", "Performance"), /reported component/);
  assert.match(metricEvidenceNextAction("UnsupportedScope", null), /supported machine, shift or production-day report/);
});

test("unknown, absent and contradictory reason codes do not invent a diagnosis or navigation", () => {
  for (const reason of [null, "", "MissingGoodQuantity", "missing-reference-time", "toString", "__proto__"]) {
    assert.match(metricEvidenceNextAction(reason, "GoodQuantity"), /does not establish a specific corrective action/);
    assert.equal(supervisorEvidenceReviewTab(reason, "GoodQuantity"), null);
  }
  assert.equal(supervisorEvidenceReviewTab("MissingOperand", "PlannedOperatingTime"), null);
  assert.equal(supervisorEvidenceReviewTab("ZeroDenominator", "GoodQuantity"), null);
  assert.equal(supervisorEvidenceReviewTab("DependencyUnavailable", "Performance"), null);
});

test("review actions only target the existing applicable Supervisor tab", () => {
  assert.equal(supervisorEvidenceReviewTab("MissingReferenceTime", null), "cycle");
  assert.equal(supervisorEvidenceReviewTab("MissingOperand", "GoodQuantity"), "production");
  assert.equal(supervisorEvidenceReviewTab("MissingOperand", "IdealProductionDuration"), "cycle");
  assert.equal(supervisorEvidenceReviewTab("MissingOperand", "ActualProductionTime"), "activity");
  assert.equal(supervisorEvidenceReviewTab("RunningOutsidePlannedProduction", null), "activity");
});
