import test from "node:test";
import assert from "node:assert/strict";

import {
  createReportingClient,
  ReportingHttpFailure,
  ReportingProtocolFailure,
} from "../src/api/reporting/index.ts";

const machineId = "11111111-1111-1111-1111-111111111111";
const siteId = "site-a";
const businessDate = "2026-10-25";

const request = {
  fromInclusive: businessDate,
  throughInclusive: businessDate,
  sources: [{ machineId, siteId }],
};

function calculatedResult() {
  return {
    status: "calculated",
    reason: null,
    quantityUnit: "pieces",
    plannedQuantity: 100,
    acceptedQuantity: "80",
    shortfall: 20,
    attainmentPercent: 80,
    scheduledOccurrences: 1,
    qualifiedOccurrences: 1,
  };
}

function unavailableResult(reason, scheduled = 0) {
  return {
    status: "unavailable",
    reason,
    quantityUnit: null,
    plannedQuantity: null,
    acceptedQuantity: null,
    shortfall: null,
    attainmentPercent: null,
    scheduledOccurrences: scheduled,
    qualifiedOccurrences: 0,
  };
}

function validReport() {
  return {
    fromInclusive: businessDate,
    throughInclusive: businessDate,
    expectedMachineDays: 1,
    coveredMachineDays: 1,
    unscheduledMachineDays: 0,
    expectedDays: 1,
    coveredDays: 1,
    qualifiedDays: 1,
    machineDays: [{
      machineId,
      siteId,
      businessDate,
      productionLineId: "line-a",
      rosterRevision: "1",
      rosterStatus: "scheduled",
      occurrences: [{
        machineId,
        siteId,
        productionLineId: "line-a",
        shiftScheduleAssignmentId: "assignment-a",
        shiftId: "shift-a",
        startsAtUtc: "2026-10-25T06:00:00+00:00",
        endsAtUtc: "2026-10-25T14:00:00+00:00",
        targetRevisionId:
          "22222222-2222-2222-2222-222222222222",
        targetRevisionNumber: 1,
        acceptedPublicationId:
          "33333333-3333-3333-3333-333333333333",
        result: calculatedResult(),
      }],
      result: calculatedResult(),
    }],
    daily: [{
      businessDate,
      expectedMachineDays: 1,
      coveredMachineDays: 1,
      unscheduledMachineDays: 0,
      result: calculatedResult(),
    }],
    total: calculatedResult(),
  };
}

function jsonResponse(body, status = 200) {
  return new Response(JSON.stringify(body), {
    status,
    headers: {
      "Content-Type": "application/json",
    },
  });
}

function clientFor(fetch) {
  return createReportingClient({
    baseAddress: "http://127.0.0.1:5090/",
    timeoutMilliseconds: 5000,
    fetch,
  });
}

function allResults(report) {
  return [
    report.total,
    ...report.daily.map(day => day.result),
    ...report.machineDays.flatMap(day => [
      day.result,
      ...day.occurrences.map(item => item.result),
    ]),
  ];
}

test("historical production uses one POST with exact request", async () => {
  let calls = 0;
  const expected = validReport();

  const client = clientFor(async (input, init) => {
    calls++;

    assert.equal(
      new URL(input).pathname,
      "/api/reporting/v1/operational-metrics/historical-production/query",
    );

    assert.equal(init.method, "POST");
    assert.deepEqual(JSON.parse(init.body), request);

    return jsonResponse(expected);
  });

  const actual = await client.queryHistoricalProduction(request);

  assert.equal(calls, 1);
  assert.deepEqual(actual, expected);
});

test("genuine zero production remains zero", async () => {
  const report = validReport();

  for (const result of allResults(report)) {
    result.acceptedQuantity = "0";
    result.shortfall = 100;
    result.attainmentPercent = 0;
  }

  const client = clientFor(async () => jsonResponse(report));
  const actual = await client.queryHistoricalProduction(request);

  assert.equal(actual.total.acceptedQuantity, "0");
  assert.equal(actual.total.attainmentPercent, 0);
});

test("large integer strings preserve exact precision", async () => {
  const report = validReport();

  report.machineDays[0].rosterRevision =
    "18446744073709551615";

  for (const result of allResults(report)) {
    result.acceptedQuantity = "9007199254740993";
  }

  const client = clientFor(async () => jsonResponse(report));
  const actual = await client.queryHistoricalProduction(request);

  assert.equal(
    actual.total.acceptedQuantity,
    "9007199254740993",
  );

  assert.equal(
    actual.machineDays[0].rosterRevision,
    "18446744073709551615",
  );
});

test("missing roster remains unavailable, not zero", async () => {
  const report = validReport();

  report.coveredMachineDays = 0;
  report.coveredDays = 0;
  report.qualifiedDays = 0;

  const day = report.machineDays[0];

  day.rosterStatus = "missing";
  day.rosterRevision = null;
  day.productionLineId = null;
  day.occurrences = [];
  day.result = unavailableResult("MissingRosterCoverage");

  report.daily[0].coveredMachineDays = 0;
  report.daily[0].result =
    unavailableResult("MissingRosterCoverage");

  report.total = unavailableResult("MissingRosterCoverage");

  const client = clientFor(async () => jsonResponse(report));
  const actual = await client.queryHistoricalProduction(request);

  assert.equal(actual.total.status, "unavailable");
  assert.equal(actual.total.acceptedQuantity, null);
  assert.equal(actual.machineDays[0].rosterRevision, null);
});

test("explicit empty roster remains unscheduled", async () => {
  const report = validReport();

  const result = {
    ...unavailableResult(null),
    status: "unscheduled",
  };

  report.unscheduledMachineDays = 1;
  report.qualifiedDays = 0;

  report.machineDays[0].rosterStatus = "unscheduled";
  report.machineDays[0].occurrences = [];
  report.machineDays[0].result = result;

  report.daily[0].unscheduledMachineDays = 1;
  report.daily[0].result = result;
  report.total = result;

  const client = clientFor(async () => jsonResponse(report));
  const actual = await client.queryHistoricalProduction(request);

  assert.equal(actual.coveredMachineDays, 1);
  assert.equal(actual.unscheduledMachineDays, 1);
  assert.equal(actual.total.status, "unscheduled");
  assert.equal(actual.total.acceptedQuantity, null);
});

const invalidCases = [
  ["numeric accepted quantity", report => {
    report.total.acceptedQuantity = 80;
  }],
  ["accepted quantity overflow", report => {
    report.total.acceptedQuantity = "9223372036854775808";
  }],
  ["negative accepted quantity", report => {
    report.total.acceptedQuantity = "-1";
  }],
  ["fractional accepted quantity", report => {
    report.total.acceptedQuantity = "1.5";
  }],
  ["numeric roster revision", report => {
    report.machineDays[0].rosterRevision = 1;
  }],
  ["roster revision overflow", report => {
    report.machineDays[0].rosterRevision =
      "18446744073709551616";
  }],
  ["unknown result status", report => {
    report.total.status = "unknown";
  }],
  ["unknown roster status", report => {
    report.machineDays[0].rosterStatus = "unknown";
  }],
  ["missing machine-day result", report => {
    delete report.machineDays[0].result;
  }],
  ["invalid business date", report => {
    report.daily[0].businessDate = "2026-02-30";
  }],
  ["contradictory coverage counts", report => {
    report.coveredMachineDays = 2;
  }],
  ["qualified occurrences exceed scheduled", report => {
    report.total.qualifiedOccurrences = 2;
  }],
  ["missing machine-day evidence", report => {
    report.machineDays = [];
  }],
  ["unavailable result containing quantity", report => {
    report.total.status = "unavailable";
    report.total.reason = "IncompleteEvidence";
  }],
];

for (const [name, mutate] of invalidCases) {
  test(`rejects ${name}`, async () => {
    const report = validReport();
    mutate(report);

    const client = clientFor(async () => jsonResponse(report));

    await assert.rejects(
      client.queryHistoricalProduction(request),
      ReportingProtocolFailure,
    );
  });
}

for (const status of [401, 403, 500, 503, 504]) {
  test(`preserves HTTP failure ${status}`, async () => {
    const client = clientFor(async () =>
      jsonResponse({ title: "Request failed" }, status));

    await assert.rejects(
      client.queryHistoricalProduction(request),
      ReportingHttpFailure,
    );
  });
}

test("rejects malformed JSON", async () => {
  const client = clientFor(async () =>
    new Response("{invalid", {
      status: 200,
      headers: {
        "Content-Type": "application/json",
      },
    }));

  await assert.rejects(
    client.queryHistoricalProduction(request),
    ReportingProtocolFailure,
  );
});

test("rejects unexpected successful HTTP status", async () => {
  const client = clientFor(async () =>
    new Response(null, { status: 204 }));

  await assert.rejects(
    client.queryHistoricalProduction(request),
    ReportingProtocolFailure,
  );
});

test("rejects unexpected response media type", async () => {
  const client = clientFor(async () =>
    new Response(JSON.stringify(validReport()), {
      status: 200,
      headers: {
        "Content-Type": "text/plain",
      },
    }));

  await assert.rejects(
    client.queryHistoricalProduction(request),
    ReportingProtocolFailure,
  );
});

const invalidSelectionCases = [
  ["different machine", report => {
    report.machineDays[0].machineId =
      "44444444-4444-4444-4444-444444444444";
  }],
  ["different site", report => {
    report.machineDays[0].siteId = "site-b";
  }],
  ["different requested date range", report => {
    report.fromInclusive = "2026-10-24";
  }],
  ["machine-day outside requested range", report => {
    report.machineDays[0].businessDate = "2026-10-26";
  }],
  ["daily result outside requested range", report => {
    report.daily[0].businessDate = "2026-10-26";
  }],
  ["foreign occurrence machine", report => {
    report.machineDays[0].occurrences[0].machineId =
      "44444444-4444-4444-4444-444444444444";
  }],
  ["foreign occurrence line", report => {
    report.machineDays[0].occurrences[0].productionLineId =
      "line-b";
  }],
  ["foreign occurrence site", report => {
    report.machineDays[0].occurrences[0].siteId =
      "site-b";
  }],
  ["duplicate occurrence", report => {
    const day = report.machineDays[0];
    day.occurrences.push(structuredClone(day.occurrences[0]));
  }],
  ["missing calculated target identity", report => {
    report.machineDays[0].occurrences[0].targetRevisionId =
      null;
  }],
  ["missing calculated publication identity", report => {
    report.machineDays[0].occurrences[0].acceptedPublicationId =
      null;
  }],
  ["incorrect daily coverage", report => {
    report.daily[0].coveredMachineDays = 0;
  }],
  ["incorrect report coverage", report => {
    report.coveredMachineDays = 0;
  }],
  ["incorrect qualified day count", report => {
    report.qualifiedDays = 0;
  }],
  ["incorrect covered day count", report => {
    report.coveredDays = 0;
    report.qualifiedDays = 0;
  }],
  ["incorrect total occurrence count", report => {
    report.total.scheduledOccurrences = 2;
    report.total.qualifiedOccurrences = 2;
  }],
  ["incorrect machine-day occurrence count", report => {
    report.machineDays[0].result.scheduledOccurrences = 2;
    report.machineDays[0].result.qualifiedOccurrences = 2;
  }],
];

for (const [name, mutate] of invalidSelectionCases) {
  test(`selection validation rejects ${name}`, async () => {
    const report = validReport();
    mutate(report);

    const client = clientFor(async () => jsonResponse(report));

    await assert.rejects(
      client.queryHistoricalProduction(request),
      ReportingProtocolFailure,
    );
  });
}

test("multiple machines preserve explicit unscheduled coverage", async () => {
  const report = validReport();
  const secondMachine =
    "44444444-4444-4444-4444-444444444444";

  const selection = {
    ...request,
    sources: [
      ...request.sources,
      { machineId: secondMachine, siteId },
    ],
  };

  const unscheduled = {
    ...unavailableResult(null),
    status: "unscheduled",
  };

  report.machineDays.push({
    machineId: secondMachine,
    siteId,
    businessDate,
    productionLineId: "line-b",
    rosterRevision: "2",
    rosterStatus: "unscheduled",
    occurrences: [],
    result: unscheduled,
  });

  report.expectedMachineDays = 2;
  report.coveredMachineDays = 2;
  report.unscheduledMachineDays = 1;

  report.daily[0].expectedMachineDays = 2;
  report.daily[0].coveredMachineDays = 2;
  report.daily[0].unscheduledMachineDays = 1;

  const client = clientFor(async () => jsonResponse(report));
  const actual =
    await client.queryHistoricalProduction(selection);

  assert.equal(actual.machineDays.length, 2);
  assert.equal(actual.coveredMachineDays, 2);
  assert.equal(actual.unscheduledMachineDays, 1);
  assert.equal(actual.total.status, "calculated");
  assert.equal(actual.total.acceptedQuantity, "80");
});

test("multiple dates preserve complete requested coverage", async () => {
  const report = validReport();
  const nextDate = "2026-10-26";

  const selection = {
    ...request,
    throughInclusive: nextDate,
  };

  const nextDay = structuredClone(report.machineDays[0]);
  nextDay.businessDate = nextDate;

  nextDay.occurrences[0].startsAtUtc =
    "2026-10-26T06:00:00+00:00";

  nextDay.occurrences[0].endsAtUtc =
    "2026-10-26T14:00:00+00:00";

  nextDay.occurrences[0].targetRevisionId =
    "55555555-5555-5555-5555-555555555555";

  nextDay.occurrences[0].acceptedPublicationId =
    "66666666-6666-6666-6666-666666666666";

  report.machineDays.push(nextDay);

  report.daily.push({
    ...structuredClone(report.daily[0]),
    businessDate: nextDate,
  });

  report.throughInclusive = nextDate;
  report.expectedMachineDays = 2;
  report.coveredMachineDays = 2;
  report.expectedDays = 2;
  report.coveredDays = 2;
  report.qualifiedDays = 2;

  report.total = {
    ...calculatedResult(),
    plannedQuantity: 200,
    acceptedQuantity: "160",
    shortfall: 40,
    scheduledOccurrences: 2,
    qualifiedOccurrences: 2,
  };

  const client = clientFor(async () => jsonResponse(report));
  const actual =
    await client.queryHistoricalProduction(selection);

  assert.equal(actual.expectedDays, 2);
  assert.equal(actual.coveredDays, 2);
  assert.equal(actual.qualifiedDays, 2);
  assert.equal(actual.total.acceptedQuantity, "160");
});

test("duplicate machine-day cannot replace another requested machine", async () => {
  const report = validReport();

  const selection = {
    ...request,
    sources: [
      ...request.sources,
      {
        machineId: "44444444-4444-4444-4444-444444444444",
        siteId,
      },
    ],
  };

  report.machineDays.push(
    structuredClone(report.machineDays[0]),
  );

  report.expectedMachineDays = 2;
  report.coveredMachineDays = 2;
  report.daily[0].expectedMachineDays = 2;
  report.daily[0].coveredMachineDays = 2;

  const client = clientFor(async () => jsonResponse(report));

  await assert.rejects(
    client.queryHistoricalProduction(selection),
    ReportingProtocolFailure,
  );
});

test("pre-cancelled request does not execute HTTP", async () => {
  const { ReportingCancellationFailure } =
    await import("../src/api/reporting/index.ts");

  const controller = new AbortController();
  controller.abort();

  let calls = 0;

  const client = clientFor(async () => {
    calls++;
    return jsonResponse(validReport());
  });

  await assert.rejects(
    client.queryHistoricalProduction(request, {
      signal: controller.signal,
    }),
    ReportingCancellationFailure,
  );

  assert.equal(calls, 0);
});

test("in-flight cancellation aborts historical production HTTP", async () => {
  const { ReportingCancellationFailure } =
    await import("../src/api/reporting/index.ts");

  const controller = new AbortController();

  let notifyStarted;

  const started = new Promise(resolve => {
    notifyStarted = resolve;
  });

  const client = clientFor(async (_input, init) => {
    return new Promise((_resolve, reject) => {
      init.signal.addEventListener("abort", () => {
        reject(new DOMException("Aborted", "AbortError"));
      }, { once: true });

      notifyStarted();
    });
  });

  const pending = client.queryHistoricalProduction(request, {
    signal: controller.signal,
  });

  const rejected = assert.rejects(
    pending,
    ReportingCancellationFailure,
  );

  await started;
  controller.abort();

  await rejected;
});
