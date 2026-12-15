import assert from "node:assert/strict";
import { test } from "node:test";
import { aggregateHistoricalProduction } from "../src/application/historical-production-aggregation.ts";
const from = "2026-11-01", through = "2026-11-02";
const row = (key, target, actual, unit = "pieces") => ({
  occurrenceKey: key, quantityUnit: unit,
  result: {state:"calculated", target, acceptedActual:actual, percent:actual/target*100, publicationId:key}
});
const day = (date, occurrences, rosterCovered = true) => ({day:date, occurrences, rosterCovered});
test("historical achievement uses summed targets rather than daily percentage averages", () => {
  const r = aggregateHistoricalProduction(from, through, [day(from,[row("a",100,100)]),day(through,[row("b",900,450)])]);
  assert.equal(r.qualifiedDays,2);
  assert.equal(r.total.state,"calculated");
  assert.equal(r.total.planned,1000);
  assert.equal(r.total.accepted,550);
  assert.equal(r.total.shortfall,450);
  assert.ok(Math.abs(r.total.percent-55)<1e-9);
});
test("missing day and uncovered roster withhold totals", () => {
  for (const days of [[day(from,[row("a",100,0)])],[day(from,[row("a",100,0)]),day(through,[],false)]]) {
    const r = aggregateHistoricalProduction(from,through,days);
    assert.equal(r.coveredDays,1);
    assert.equal(r.total.reason,"MissingRosterCoverage");
    assert.equal(r.daily[0].result.accepted,0);
  }
});
test("mixed units and empty covered days withhold totals", () => {
  assert.equal(aggregateHistoricalProduction(from,through,[day(from,[row("a",100,50)]),day(through,[row("b",100,50,"kg")])]).total.reason,"QuantityUnitMismatch");
  assert.equal(aggregateHistoricalProduction(from,through,[day(from,[row("a",100,50)]),day(through,[])]).total.reason,"IncompleteDayEvidence");
});
test("duplicate occurrence across days and duplicate day fail closed", () => {
  assert.throws(()=>aggregateHistoricalProduction(from,through,[day(from,[row("a",100,50)]),day(through,[row("a",100,50)])]),/Duplicate historical/);
  assert.throws(()=>aggregateHistoricalProduction(from,through,[day(from,[]),day(from,[])]),/Duplicate or unexpected/);
});

test("over-target production remains uncapped and zero actual is qualified", () => {
  const r = aggregateHistoricalProduction(from,through,[day(from,[row("a",100,150)]),day(through,[row("b",100,0)])]);
  assert.equal(r.daily[0].result.percent,150);
  assert.equal(r.daily[0].result.shortfall,0);
  assert.equal(r.daily[1].result.percent,0);
  assert.equal(r.total.percent,75);
});
