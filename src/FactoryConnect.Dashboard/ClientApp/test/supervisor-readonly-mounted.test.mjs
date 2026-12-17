import assert from 'node:assert/strict';
import { after, test } from 'node:test';
import { fileURLToPath } from 'node:url';
import React, { act } from 'react';
import { createServer } from 'vite';
import { mountInDom } from './dom-test-harness.mjs';
const vite = await createServer({ root: fileURLToPath(new URL('../', import.meta.url)), server: { middlewareMode: true }, appType: 'custom', logLevel: 'silent' });
const { default: Workspace } = await vite.ssrLoadModule('/src/presentation/SupervisorWorkspace.tsx');
const { ReportingNetworkFailure } = await vite.ssrLoadModule('/src/api/reporting/reporting-transport-failures.ts');
const { App } = await vite.ssrLoadModule('/src/App.tsx');
after(() => vite.close());
const source = { machineId: '677b030b-1ede-4a67-82ae-6a494791357f', processorId: 'operational-metrics', siteId: 'SITE', productionLineId: 'LINE', displayName: 'Configured CNC', groupName: null, displayOrder: 0 };
const moxa = { ...source, machineId: 'bfa0dc97-9a68-45ed-b189-1dacb7d863f0', displayName: 'Configured conventional', productionLineId: 'LINE-2' };
const day = '2026-10-28';
const first = { siteId: 'SITE', shiftScheduleAssignmentId: 'original-a', shiftId: 'SHIFT-3', startsAtUtc: '2026-10-28T18:30:00Z', endsAtUtc: '2026-10-29T02:00:00Z' };
const second = { ...first, shiftScheduleAssignmentId: 'original-b', startsAtUtc: '2026-10-29T02:00:00Z', endsAtUtc: '2026-10-29T03:00:00Z' };
const states = ['unknown', 'stopped', 'idle', 'running', 'fault', 'offline'];
function metric(key, status, value, reason = null) { return { metricKey: key, definitionVersion: '1.0', status, value, unit: 'Ratio', reasonCode: reason, reasonOperandName: null }; }
function page(request, shifts = [first, second], availability = '0') {
  const selectedSource = [source, moxa].find(s => s.machineId === request.sources[0].machineId);
  return { items: shifts.map(shift => ({ machineId: selectedSource.machineId, processorId: selectedSource.processorId, productionLineId: selectedSource.productionLineId,
    productionDay: { siteId: 'SITE', businessDate: request.sources[0].businessDate }, shift,
    context: { productionOrderId: null, operationId: null, partId: null, operatorId: null },
    sourceRevision: { machineId: selectedSource.machineId, processorId: 'metric-input', streamKey: 'metric-input', position: '9007199254740993' },
    metrics: [metric('availability','calculated', availability), metric('utilization.elr','calculated','0.25'), metric('performance','insufficient-evidence',null,'MissingReferenceTime'), metric('quality','unavailable',null,'MissingGoodQuantity'), metric('oee','insufficient-evidence',null,'DependencyUnavailable')] })), continuationToken: null };
}
function runtime(query = async r => page(r), sources = [source, moxa]) {
  const calls = [];
  return { calls, value: { configuration: { sources, reportingBasePath: '/', requestTimeoutMilliseconds: 1000 }, reportingClient: {
    async queryProductionDayShiftMetrics(request, options) { calls.push({request,options}); return query(request, options); },
  } } };
}
function activity(range, id = source.machineId) {
  const end = new Date(Date.parse(range.fromInclusive) + 60_000).toISOString();
  return { machineId: id, stateProcessorId: 'machine-state-activity', streamKey: 'mtconnect:factory-source', throughPosition: '9007199254740993', ...range,
    readAsOf: '2026-10-29T05:00:00Z', unrepresentedTicks: (Date.parse(range.toExclusive) - Date.parse(range.fromInclusive)) * 10000 - 600000000,
    intervals: [{ position: '9007199254740992', state: 'stopped', startedAtUtc: range.fromInclusive, endedAtUtc: end,
      sourceStartedAtUtc: new Date(Date.parse(range.fromInclusive) - 60_000).toISOString(), sourceEndedAtUtc: end, durationTicks: 600000000, instanceId: '9', sequence: '9007199254740993' }],
    totals: states.map(state => ({state, durationTicks: state === 'stopped' ? 600000000 : 0})) };
}
function text(h) { return h.document.body.textContent; }
function assertCorrectionStatus(h, decision) {
  const table = h.document.querySelector('table[aria-label="Production correction revisions"]');
  assert.ok(table, "Correction history table is present");
  const headers = [...table.querySelectorAll('thead th')].map(cell => cell.textContent);
  assert.deepEqual(headers, ["Revision","Production order","Part number","Operation","Good","Rejected","Status","Actions / details"]);
  const rows = [...table.querySelectorAll('tbody tr')].filter(row => row.querySelector('td')?.textContent === "Revision 1");
  assert.equal(rows.length, 1, "Exactly one matching correction revision");
  assert.equal(rows[0].querySelectorAll('td')[6].textContent, decision);
}
function button(h, label) { return [...h.document.querySelectorAll('button')].find(b => b.textContent === label); }
function control(h, label, tag = 'select') { return [...h.document.querySelectorAll('label')].find(l => l.textContent.startsWith(label)).querySelector(tag); }
async function choose(h, label, value) { await act(async () => { const el = control(h,label); el.value = value; el.dispatchEvent(new h.window.Event('change',{bubbles:true})); }); }
async function load(h) { await choose(h,'Machine / reporting processor','0'); await h.changeInput(control(h,'Production business date','input'),day); await h.click(button(h,'Load shift occurrences')); }
async function selectOccurrence(h, index = 1) { const select = control(h,'Exact shift occurrence'); await choose(h,'Exact shift occurrence',select.options[index].value); }
function mockFetch(t, fetcher) { const previous = globalThis.fetch; globalThis.fetch = (url, options) => {
  if (String(url).startsWith('/api/supervisor/v1/parts?') || String(url).startsWith('/api/supervisor/v1/operations?'))
    return Promise.resolve(Response.json([]));
  if (String(url).startsWith('/api/supervisor/v1/machines/') && (String(url).includes('/entries?') || String(url).includes('/reviews?') || String(url).includes('/shift-targets?')))
    return Promise.resolve(Response.json([]));
  if (String(url).startsWith('/api/supervisor/v1/machines/') && String(url).includes('/accepted-quality?'))
    return Promise.resolve(Response.json({ status: 'quality-unavailable' }));
  if (String(url).startsWith('/api/supervisor/v1/machines/') && String(url).includes('/accepted-ideal-time?'))
    return Promise.resolve(Response.json({ publicationId: null, cycleRevisionId: null, idealProductionSeconds: null, status: 'publication-unavailable' }));
  if (String(url).startsWith('/api/supervisor/v1/machines/') && String(url).includes('/accepted-shift-production?'))
    return Promise.resolve(Response.json({ classification: 'AcceptedProductionUnavailable', reason: 'NoQualifiedPublicationForShift' }));
  if (String(url).startsWith('/api/supervisor/v1/machines/') && String(url).includes('/quantity-source-cut?'))
    return Promise.resolve(Response.json({
      classification: 'HistoricalMetricInputSourceInventoryNotQualifiedActual',
      sourceCount: 0, sources: []
    }));
  return fetcher(url, options);
}; t.after(() => { globalThis.fetch = previous; }); }
function deferred() { let resolve, reject; const promise = new Promise((r,j) => {resolve=r;reject=j;}); return {promise,resolve,reject}; }

test('real mode reuses canonical reporting and exact overnight activity; inspection retains provenance', async t => {
  const r = runtime(); const requests = [];
  mockFetch(t, async (url, options) => { requests.push({url,options}); return Response.json(activity(JSON.parse(options.body))); });
  const h = await mountInDom(React.createElement(Workspace,{runtime:r.value})); t.after(() => h.dispose());
  assert.match(text(h), /Configured reporting sources/); assert.doesNotMatch(text(h), /Sample operator|sample-event/);
  await load(h); assert.equal(r.calls.length,1);
  assert.deepEqual(r.calls[0].request.sources,[{machineId:source.machineId,processorId:source.processorId,siteId:'SITE',businessDate:day}]);
  assert.equal(r.calls[0].request.metrics.length,5); assert.equal(r.calls[0].request.context.unpartitionedOnly,true);
  assert.equal(requests.length,0);
  assert.equal(control(h,'Exact shift occurrence').options.length,3);
  assert.match(text(h),/2 recorded shift occurrence\(s\)/);
  assert.match(h.document.querySelector('[aria-label="Shift OEE evidence coverage"]').textContent,/0 of 2 shift occurrences have a reported calculated OEE/);
  assert.match(h.document.querySelector('[aria-label="Shift OEE evidence coverage"]').textContent,/2 insufficient evidence · 0 unavailable · 0 not returned/);
  const blockers = h.document.querySelector('[aria-label="OEE evidence blockers"]').textContent;
  assert.match(blockers,/MissingReferenceTime: 2 shift occurrence\(s\)/);
  assert.match(blockers,/MissingGoodQuantity: 2 shift occurrence\(s\)/);
  assert.doesNotMatch(blockers,/DependencyUnavailable/);
  const blockerButton = [...h.document.querySelectorAll('[aria-label="OEE evidence blockers"] button')]
    .find(item => item.textContent.includes("MissingReferenceTime"));
  await h.click(blockerButton);
  assert.match(text(h),/Production business date/);
  assert.match(h.document.querySelector('[aria-label="Selected shift workspace"]').textContent,/MissingReferenceTime/);
  assert.equal(control(h,"Exact shift occurrence").selectedIndex,1);
  assert.equal(h.document.querySelectorAll('.supervisor-shift-choices button').length,2);
  await selectOccurrence(h);
  assert.equal(requests.length,1);
  assert.match(requests[0].url,new RegExp(source.machineId));
  assert.deepEqual(JSON.parse(requests[0].options.body),{fromInclusive:first.startsAtUtc,toExclusive:first.endsAtUtc});
  assert.match(text(h), /MissingReferenceTime/); assert.match(text(h), /MissingGoodQuantity/); assert.match(text(h), /DependencyUnavailable/);
  assert.match(h.document.querySelector('.performance-kpis').textContent,/0%/);
  assert.match(text(h),/9007199254740993/); assert.match(text(h),/mtconnect:factory-source/);
  assert.ok([...h.document.querySelectorAll('time')].some(el=>el.dateTime==='2026-10-29T05:00:00Z')); assert.match(text(h),/Unrepresented coverage/);
  assert.match(text(h),/2026-10-28T18:29:00.000Z/);
  assert.match(text(h),/not a replacement exact-event key/);
  assert.equal(h.document.querySelectorAll('textarea').length,0); // List-first: entry fields are not mounted until New entry.
  assert.equal(button(h,'Save production entry'),undefined);
  assert.equal(button(h,'Production Details'),undefined);
  await selectOccurrence(h,2);
  assert.deepEqual(JSON.parse(requests[1].options.body),{fromInclusive:second.startsAtUtc,toExclusive:second.endsAtUtc});
  assert.match(text(h), /Assignment original-b/);
  const checklist = h.document.querySelector('[aria-label="OEE evidence checklist"]');
  assert.match(checklist.textContent, /MissingReferenceTime/);
  assert.match(checklist.textContent, /Next action: Review qualified production quantities and applicable ideal cycle or reference-time evidence/);
  assert.match(checklist.textContent, /MissingGoodQuantity/);
  assert.match(checklist.textContent, /does not establish a specific corrective action/);
  const cycleReview = [...checklist.querySelectorAll("button")].find(b => b.textContent.trim() === "Review ideal cycle evidence");
  assert.ok(cycleReview);
  assert.ok(![...checklist.querySelectorAll("button")].some(b => b.textContent.trim() === "Review production entries"));
  await h.click(cycleReview);
  assert.equal(button(h, "Ideal cycle time").getAttribute("aria-pressed"), "true");
  assert.equal(control(h, "Exact shift occurrence").selectedIndex, 2);
});

test('above-100 availability stays conflicting and source context mismatch fails closed', async t => {
  let conflict = false;
  const r = runtime(async request => { const p = page(request,[first],'1.2'); if(conflict)p.items[0].productionLineId='WRONG'; return p; });
  mockFetch(t,async (url,options) => Response.json(activity(JSON.parse(options.body))));
  const h=await mountInDom(React.createElement(Workspace,{runtime:r.value}));t.after(()=>h.dispose());
  await load(h);await selectOccurrence(h);
  assert.match(text(h),/Evidence conflict/);assert.match(text(h),/Reported 120%/);
  conflict=true;await h.click(button(h,'Load shift occurrences'));
  assert.match(text(h),/violated the Shift Performance contract/);assert.equal(controlSafe(h,'Exact shift occurrence'),null);
  assert.equal(h.document.querySelector('.performance-kpis'),null);assert.doesNotMatch(text(h),/Sample operator/);
});
function controlSafe(h,label) { return [...h.document.querySelectorAll('label')].find(l=>l.textContent.startsWith(label))??null; }

test('late activity responses cannot cross occurrence, machine, day or mode changes', async t => {
  const r=runtime(); const pending=[];
  mockFetch(t,(url,options)=>{const d=deferred();pending.push({url,options,...d});return d.promise;});
  const h=await mountInDom(React.createElement(Workspace,{runtime:r.value}));t.after(()=>h.dispose());
  await load(h);await selectOccurrence(h);
  await selectOccurrence(h,2);assert.equal(pending[0].options.signal.aborted,true);
  await act(async()=>pending[0].resolve(Response.json(activity(JSON.parse(pending[0].options.body)))));
  assert.doesNotMatch(text(h),/Activity read succeeded|Position 9007199254740992/);
  await choose(h,'Machine / reporting processor','1');assert.equal(pending[1].options.signal.aborted,true);
  assert.equal(h.document.querySelector('.performance-kpis'),null);
  await h.click(button(h,'Load shift occurrences'));await selectOccurrence(h);
  assert.match(pending[2].url,new RegExp(moxa.machineId));
  await h.changeInput(control(h,'Production business date','input'),'2026-10-29');assert.equal(pending[2].options.signal.aborted,true);
  await h.click(button(h,'Load shift occurrences'));await selectOccurrence(h);
  assert.equal(pending[3].options.signal.aborted,false);
  assert.doesNotMatch(text(h),/Sample operator|sample-event/);
});

test('late reporting response is cancelled on source change and never restores old selectors', async t=>{
  const old=deferred();const r=runtime((request)=>request.sources[0].machineId===source.machineId?old.promise:Promise.resolve(page(request,[])));
  mockFetch(t,async()=>{throw Error('No activity expected');});
  const h=await mountInDom(React.createElement(Workspace,{runtime:r.value}));t.after(()=>h.dispose());
  await load(h);await choose(h,'Machine / reporting processor','1');assert.equal(r.calls[0].options.signal.aborted,true);
  await h.click(button(h,'Load shift occurrences'));
  await act(async()=>old.resolve(page(r.calls[0].request)));
  assert.match(text(h),/No authoritative shift occurrences/);assert.equal(control(h,'Exact shift occurrence').options.length,1);
});

test('reporting failure remains visible without synthetic fallback',async t=>{
  const r=runtime(async()=>{throw new ReportingNetworkFailure(Error('unavailable'));});
  mockFetch(t,async()=>{throw Error('No activity expected');});
  const h=await mountInDom(React.createElement(Workspace,{runtime:r.value}));t.after(()=>h.dispose());
  await load(h);
  assert.match(text(h),/reporting is unavailable/);
  assert.doesNotMatch(text(h),/Sample operator|sample-event/);
  assert.equal(button(h,'Sample preview'),undefined);
});
test('activity failure clears old evidence and retry never fabricates samples',async t=>{
  let calls=0;const r=runtime();
  mockFetch(t,async (url,options)=>{calls++;return calls===1?Response.json(activity(JSON.parse(options.body))):new Response('',{status:503});});
  const h=await mountInDom(React.createElement(Workspace,{runtime:r.value}));t.after(()=>h.dispose());
  await load(h);await selectOccurrence(h);assert.match(text(h),/Position 9007199254740992/);
  await selectOccurrence(h,2);assert.match(text(h),/Activity read unavailable/);assert.doesNotMatch(text(h),/Position 9007199254740992/);
  await h.click(button(h,'Retry activity'));assert.match(text(h),/No sample fallback/);assert.doesNotMatch(text(h),/Sample operator/);
});

test('missing configuration fails closed without synthetic fallback',async t=>{
  mockFetch(t,async()=>new Response('',{status:503}));
  const h=await mountInDom(React.createElement(Workspace));t.after(()=>h.dispose());
  assert.match(text(h),/Reporting configuration is unavailable/);
  assert.doesNotMatch(text(h),/Sample operator|sample-event/);
  assert.equal(button(h,'Sample preview'),undefined);
  assert.ok(button(h,'Retry configuration'));
});
test('dashboard route passes runtime to workspace without starting sample-mode requests',async t=>{
  const r=runtime();mockFetch(t,async()=>{throw Error('Unexpected request');});
  const h=await mountInDom(React.createElement(App,{runtime:r.value}),'http://factory-dashboard/supervisor');t.after(()=>h.dispose());
  // React.lazy may need a turn to resolve the development module.
  await act(async()=>{await new Promise(resolve=>setImmediate(resolve));});
  assert.match(text(h),/Configured reporting sources/);assert.match(text(h),/Configured CNC/);
  assert.equal(r.calls.length,0);
});

test('missing metrics and empty activity retain unavailable coverage without invented zero or achievement',async t=>{
  const r=runtime(async request=>{const p=page(request,[first]);p.items[0].metrics=[];return p;});
  mockFetch(t,async (url,options)=>{const data=activity(JSON.parse(options.body));data.intervals=[];data.totals=states.map(state=>({state,durationTicks:0}));data.unrepresentedTicks=270000000000;return Response.json(data);});
  const h=await mountInDom(React.createElement(Workspace,{runtime:r.value}));t.after(()=>h.dispose());
  await load(h);await selectOccurrence(h);
  const kpis=h.document.querySelector('.performance-kpis');assert.equal(kpis.querySelectorAll('article').length,5);
  assert.doesNotMatch(kpis.textContent, /0%|100%/);assert.equal((kpis.textContent.match(/—/g)??[]).length,5);
  assert.match(text(h),/No closed stored intervals returned/);assert.match(text(h),/Unrepresented coverage/);
  assert.equal(h.document.querySelectorAll('textarea').length,0); // List-first: entry fields are not mounted until New entry.
  assert.equal(button(h,'Save production entry'),undefined);
});

test('mismatched activity machine never discloses its returned evidence in the selected scope',async t=>{
  const r=runtime();mockFetch(t,async(url,options)=>Response.json(activity(JSON.parse(options.body),moxa.machineId)));
  const h=await mountInDom(React.createElement(Workspace,{runtime:r.value}));t.after(()=>h.dispose());
  await load(h);await selectOccurrence(h);
  assert.match(text(h),/Activity read unavailable or invalid/);assert.doesNotMatch(text(h),/mtconnect:factory-source|Position 9007199254740992/);
});

test('no configured sources does not create synthetic machines or reporting requests',async t=>{
  const r=runtime(undefined,[]);mockFetch(t,async()=>{throw Error('No request expected');});
  const h=await mountInDom(React.createElement(Workspace,{runtime:r.value}));t.after(()=>h.dispose());
  assert.match(text(h),/No configured reporting sources/);assert.doesNotMatch(text(h),/Configured CNC|Sample operator/);
  await h.click(button(h,'Load shift occurrences'));assert.equal(r.calls.length,0);
});

test('quick-select shift preserves exact occurrence and OEE evidence status', async t => {
  const r=runtime(); const requests=[];
  mockFetch(t,async (url,options)=>{requests.push(JSON.parse(options.body));return Response.json(activity(JSON.parse(options.body)));});
  const h=await mountInDom(React.createElement(Workspace,{runtime:r.value}));t.after(()=>h.dispose());
  await load(h);
  const buttons=[...h.document.querySelectorAll('.supervisor-shift-choices button')];
  assert.equal(buttons.length,2);
  assert.match(buttons[0].textContent,/Insufficient evidence/);
  await h.click(buttons[1]);
  assert.equal(buttons[1].getAttribute('aria-pressed'),'true');
  assert.deepEqual(requests[0],{fromInclusive:second.startsAtUtc,toExclusive:second.endsAtUtc});
});


test('supervisor declaration read rejects a different exact shift and withholds declared totals', async t => {
  const { SupervisorLocalEntryForm } = await vite.ssrLoadModule('/src/presentation/SupervisorLocalEntryForm.tsx');
  const previousFetch = globalThis.fetch;
  globalThis.fetch = async () => Response.json([{
    entryId: 'entry-1', machineId: source.machineId, shiftScheduleAssignmentId: second.shiftScheduleAssignmentId,
    shiftId: first.shiftId, shiftStartsAtUtc: first.startsAtUtc, shiftEndsAtUtc: first.endsAtUtc,
    productionOrder: 'ORDER-1', partNumber: 'PART-1', operation: 'OP-1', note: null,
    enteredBy: 'supervisor', recordedAtUtc: '2026-10-29T03:00:00Z',
    goodQuantity: 10, rejectedQuantity: 2
  }]);
  t.after(() => { globalThis.fetch = previousFetch; });
  const h = await mountInDom(React.createElement(SupervisorLocalEntryForm, {
    scope: { machineId: source.machineId, shiftScheduleAssignmentId: first.shiftScheduleAssignmentId,
      shiftId: first.shiftId, startsAtUtc: first.startsAtUtc, endsAtUtc: first.endsAtUtc }
  }));
  t.after(() => h.dispose());
  await act(async () => { await new Promise(resolve => setImmediate(resolve)); });
  assert.match(text(h), /different shift; review totals withheld/);
  assert.match(text(h), /Saved-entry history is unavailable/);
  assert.equal(h.document.querySelector('[aria-label="Filtered supervisor declaration totals"]'), null);
  assert.equal(h.document.querySelector('[aria-label="Declared quantities by production order"]'), null);
});


test('historical quantity inventory rejects malformed and negative source rows before display or export', async () => {
  const { validQuantitySourceInventory } = await vite.ssrLoadModule('/src/presentation/SupervisorQuantitySourceInspection.tsx');
  const sourceRow = {
    evidenceId: 'evidence-1', occurredAtUtc: '2026-10-28T20:00:00Z',
    partCountIncrement: 3, goodQuantity: 2, rejectedQuantity: 1,
    productionOrderId: 'ORDER', partId: 'PART', operationId: 'OP',
    contributingPositions: ['9007199254740993']
  };
  const inventory = { classification: 'HistoricalMetricInputSourceInventoryNotQualifiedActual', sourceCount: 1, sources: [sourceRow] };
  assert.equal(validQuantitySourceInventory(inventory), true);
  assert.equal(validQuantitySourceInventory({ ...inventory, sources: [{ ...sourceRow, goodQuantity: -1 }] }), false);
  assert.equal(validQuantitySourceInventory({ ...inventory, sources: [{ ...sourceRow, contributingPositions: null }] }), false);
  assert.equal(validQuantitySourceInventory({ ...inventory, sources: [{ ...sourceRow, partCountIncrement: '3' }] }), false);
  assert.equal(validQuantitySourceInventory({ ...inventory, sourceCount: 2 }), false);
});


test('accepted production publication requires valid context and publication time', async () => {
  const { validPublication } = await vite.ssrLoadModule('/src/presentation/SupervisorAcceptedProductionReadout.tsx');
  const shift = { shift: first };
  const publication = {
    classification: 'AcceptedShiftProduction', publicationId: '12345678-1234-1234-1234-123456789abc',
    machineId: source.machineId, shiftScheduleAssignmentId: first.shiftScheduleAssignmentId,
    shiftId: first.shiftId, shiftStartsAtUtc: first.startsAtUtc, shiftEndsAtUtc: first.endsAtUtc,
    productionOrder: null, partNumber: 'PART', operation: 'OP', quantityUnit: 'pieces',
    acceptedProducedQuantity: 12, coverage: 'Complete', authorityReference: 'qualified-source',
    publishedAtUtc: '2026-10-29T04:00:00Z'
  };
  assert.equal(validPublication(publication, source, shift), true);
  assert.equal(validPublication({ ...publication, operation: { value: 'OP' } }, source, shift), false);
  assert.equal(validPublication({ ...publication, publishedAtUtc: 'not-a-date' }, source, shift), false);
  assert.equal(validPublication({ ...publication, acceptedProducedQuantity: -1 }, source, shift), false);
  assert.equal(validPublication({ ...publication, shiftId: 'other-shift' }, source, shift), false);
});


test('technical details exposes CNC preview for the selected occurrence without technical inputs', async t => {
  const r = runtime();
  const previews = [];
  mockFetch(t, async (url, options) => {
    if (String(url).includes('/cnc-shift-evidence-preview')) {
      previews.push(JSON.parse(options.body));
      return new Response('', {status:422});
    }
    return Response.json(activity(JSON.parse(options.body)));
  });
  const h = await mountInDom(React.createElement(Workspace,{runtime:r.value}));
  t.after(() => h.dispose());
  await load(h); await selectOccurrence(h);
  assert.equal(button(h,'Inspect CNC evidence'),undefined);
  await h.click(button(h,'Production entry'));
  assert.equal(button(h,'Inspect CNC evidence'),undefined);
  await h.click(button(h,'Technical details'));
  assert.ok(button(h,'Inspect CNC evidence'));
  await h.click(button(h,'Inspect CNC evidence'));
  assert.equal(previews.length,1);
  assert.equal(previews[0].machineId,source.machineId);
  assert.equal(previews[0].assignmentId,first.shiftScheduleAssignmentId);
  assert.equal(previews[0].shiftId,first.shiftId);
  assert.equal(previews[0].startsAtUtc,first.startsAtUtc);
  assert.equal(previews[0].endsAtUtc,first.endsAtUtc);
  assert.equal('counterAddress' in previews[0],false);
  assert.equal('streamKeyHex' in previews[0],false);
  await h.click(button(h,'Production entry'));
  assert.equal(button(h,'Inspect CNC evidence'),undefined);
});

test('accepted Quality displays verified quantities and clears them on unavailable refresh', async t => {
  const { SupervisorAcceptedIdealTime } = await vite.ssrLoadModule('/src/presentation/SupervisorAcceptedIdealTime.tsx');
  const previous = globalThis.fetch;
  let available = true;
  globalThis.fetch = async url => String(url).includes('/accepted-quality?')
    ? Response.json(available ? { publicationId: source.machineId, receiptId: moxa.machineId,
        verificationId: '11111111-1111-1111-1111-111111111111',
        producedQuantity: 120, goodQuantity: 114, rejectedQuantity: 6, qualityRatio: 0.95 }
      : { status: 'quality-unavailable' })
    : Response.json({ publicationId: null, cycleRevisionId: null, idealProductionSeconds: null, status: 'publication-unavailable' });
  t.after(() => { globalThis.fetch = previous; });
  const h = await mountInDom(React.createElement(SupervisorAcceptedIdealTime, {
    scope: { machineId: source.machineId, shiftScheduleAssignmentId: first.shiftScheduleAssignmentId,
      shiftId: first.shiftId, startsAtUtc: first.startsAtUtc, endsAtUtc: first.endsAtUtc }
  }));
  t.after(() => h.dispose());
  const quality = () => h.document.querySelector('[aria-label="Accepted shift Quality"]').textContent;
  assert.match(quality(), /95\.00%/);
  assert.match(quality(), /Produced 120 · Good 114 · Rejected 6/);
  available = false;
  await h.click(button(h, 'Refresh accepted Quality'));
  assert.match(quality(), /No verified Quality evidence/);
  assert.doesNotMatch(quality(), /95\.00%/);
});

test('production authority restores persisted receipt across sessions and hides controls for supervisor', async t => {
  const { SupervisorProductionAuthority } = await vite.ssrLoadModule('/src/presentation/SupervisorProductionAuthority.tsx');
  const entryId = '11111111-1111-4111-8111-111111111111';
  const receiptId = '22222222-2222-4222-8222-222222222222';
  const verificationId = '33333333-3333-4333-8333-333333333333';
  let role = 'Supervisor';
  let readinessStatus = 'IndependentVerificationMissing';
  let machineId = source.machineId;
  const requests = [];
  mockFetch(t, async (url, options) => {
    requests.push({url, options});
    if (url === '/api/auth/v1/me') return Response.json({role});
    assert.equal(url, '/api/supervisor/v1/machines/' + source.machineId + '/production-entries/' + entryId + '/qualification-readiness');
    return Response.json({classification:'SupervisorQualificationReadinessDiagnosticOnly', machineId, entryId,
      sourceKind:'SupervisorRevision', localReviewDecision:'Approved', publicationAuthorized:false,
      readinessStatus, receiptId, verificationId: readinessStatus === 'IndependentVerificationMissing' ? null : verificationId});
  });
  const element = () => React.createElement(SupervisorProductionAuthority,{machineId:source.machineId,entryId});
  const supervisor = await mountInDom(element());
  try {
    assert.doesNotMatch(text(supervisor), /Administrator production evidence actions/);
    assert.equal(requests.length,1);
  } finally { await supervisor.dispose(); }
  role = 'Administrator';
  const verifier = await mountInDom(element());
  try {
    assert.match(text(verifier), new RegExp(receiptId));
    assert.equal(button(verifier,'Publish verified production').disabled,true);
    assert.equal(button(verifier,'Qualify revision').disabled,true);
    assert.equal(button(verifier,'Verify receipt').disabled,true);
  } finally { await verifier.dispose(); }
  readinessStatus = 'CoverageAndPopulationReconciliationNotEstablished';
  const publisher = await mountInDom(element());
  try {
    assert.match(text(publisher),new RegExp(verificationId));
    assert.equal(button(publisher,'Publish verified production').disabled,true);
    const confirmation = [...publisher.document.querySelectorAll('label')].find(label => label.textContent.trim() === 'Confirm publication of this verified production')?.querySelector('input[type="checkbox"]');
    assert.ok(confirmation, 'Publication confirmation checkbox must exist');
    await publisher.click(confirmation);
    assert.equal(button(publisher,'Publish verified production').disabled,false);
    assert.equal(button(publisher,'Verify receipt').disabled,true);
    machineId = moxa.machineId;
    await publisher.click(button(publisher,'Refresh approved revision'));
    assert.equal(button(publisher,'Publish verified production').disabled,true);
    assert.doesNotMatch(text(publisher),new RegExp(receiptId));
  } finally { await publisher.dispose(); }
  assert.ok(requests.every(request => !request.options?.method || request.options.method === 'GET'));
});


test('production list opens a dedicated new entry and cancel returns without writing', async t => {
  const { SupervisorLocalEntryForm } = await vite.ssrLoadModule('/src/presentation/SupervisorLocalEntryForm.tsx');
  const previous = globalThis.fetch;
  let writes = 0;
  globalThis.fetch = async (url, options) => {
    if (options?.method === 'POST') writes++;
    return Response.json([]);
  };
  t.after(() => { globalThis.fetch = previous; });
  const h = await mountInDom(React.createElement(SupervisorLocalEntryForm, {
    scope: { machineId: source.machineId, shiftScheduleAssignmentId: first.shiftScheduleAssignmentId,
      shiftId: first.shiftId, startsAtUtc: first.startsAtUtc, endsAtUtc: first.endsAtUtc }
  }));
  t.after(() => h.dispose());
  await act(async () => { await new Promise(resolve => setImmediate(resolve)); });
  assert.ok(button(h, 'New entry'));
  assert.equal(button(h, 'Save production entry'), undefined);
  await h.click(button(h, 'New entry'));
  assert.ok(button(h, 'Save production entry'));
  assert.equal(h.document.querySelectorAll('textarea').length, 1);
  assert.equal(button(h, 'New entry'), undefined);
  assert.doesNotMatch(text(h), /Saved entries/);
  await h.click(button(h, 'Cancel'));
  assert.ok(button(h, 'New entry'));
  assert.equal(button(h, 'Save production entry'), undefined);
  assert.equal(writes, 0);
});


for (const failure of ['none', 'network', 'refresh', 'rejection']) {
  test('production save returns to list safely: ' + failure, async t => {
    const { SupervisorLocalEntryForm } = await vite.ssrLoadModule('/src/presentation/SupervisorLocalEntryForm.tsx');
    const previous = globalThis.fetch;
    const writes = [];
    let saved = false;
    globalThis.fetch = async (url, options) => {
      if (String(url).endsWith('/entries') && options?.method === 'POST') {
        writes.push(JSON.parse(options.body));
        if (failure === 'network' && writes.length === 1) throw Error('Connection lost');
        if (failure === 'rejection' && writes.length === 1) return new Response('', {status:409});
        saved = true;
        return Response.json({});
      }
      if (saved && failure === 'refresh' && String(url).includes('/entries?'))
        return new Response('', {status:503});
      return Response.json([]);
    };
    t.after(() => { globalThis.fetch = previous; });
    const h = await mountInDom(React.createElement(SupervisorLocalEntryForm, {
      scope: { machineId: source.machineId, shiftScheduleAssignmentId: first.shiftScheduleAssignmentId,
        shiftId: first.shiftId, startsAtUtc: first.startsAtUtc, endsAtUtc: first.endsAtUtc }
    }));
    t.after(() => h.dispose());
    await act(async () => { await new Promise(resolve => setImmediate(resolve)); });
    await h.click(button(h, 'New entry'));
    for (const [label, value] of [['Production order','ORDER-1'], ['Part number','PART-1'],
      ['Operation','OP-1'], ['Good quantity','118'], ['Rejected quantity','2']])
      await h.changeInput(control(h, label, 'input'), value);
    await h.click(button(h, 'Save production entry'));
    assert.equal(writes.length, 1);
    assert.equal(writes[0].goodQuantity, 118);
    assert.equal(writes[0].rejectedQuantity, 2);
    assert.equal(writes[0].shiftScheduleAssignmentId, first.shiftScheduleAssignmentId);
    if (failure === 'network' || failure === 'rejection') {
      if (failure === 'rejection') assert.match(text(h), /Save not confirmed \(HTTP 409\)/);
      assert.equal(button(h, 'Cancel').disabled, true);
      assert.equal(h.document.querySelector('form fieldset').disabled, true);
      assert.equal(button(h, 'New entry'), undefined);
      await h.click(button(h, 'Retry same entry'));
      assert.equal(writes.length, 2);
      assert.deepEqual(writes[1], writes[0]);
    }
    assert.ok(button(h, 'New entry'));
    assert.equal(button(h, 'Retry same entry'), undefined);
    assert.equal(button(h, 'Save production entry'), undefined);
    assert.match(text(h), /Entry saved to SQL/);
    if (failure === 'refresh') {
      assert.equal(button(h, 'New entry').disabled, true);
      assert.match(text(h), /saved-entry list could not be refreshed/);
    }
  });
}


test('unresolved production submission survives leaving and returning to its exact scope', async t => {
  const { SupervisorLocalEntryForm } = await vite.ssrLoadModule('/src/presentation/SupervisorLocalEntryForm.tsx');
  const previous = globalThis.fetch;
  const writes = [];
  globalThis.fetch = async (url, options) => {
    if (String(url).endsWith('/entries') && options?.method === 'POST') {
      writes.push(JSON.parse(options.body));
      if (writes.length === 1) throw Error('Connection lost');
      return Response.json({});
    }
    return Response.json([]);
  };
  t.after(() => { globalThis.fetch = previous; });
  const element = shift => React.createElement(SupervisorLocalEntryForm, {
    scope: { machineId: source.machineId, shiftScheduleAssignmentId: shift.shiftScheduleAssignmentId,
      shiftId: shift.shiftId, startsAtUtc: shift.startsAtUtc, endsAtUtc: shift.endsAtUtc }
  });
  const original = await mountInDom(element(first));
  try {
    await act(async () => { await new Promise(resolve => setImmediate(resolve)); });
    await original.click(button(original, 'New entry'));
    for (const [label, value] of [['Production order','ORDER-RESTORE'], ['Part number','PART-1'],
      ['Operation','OP-1'], ['Good quantity','118'], ['Rejected quantity','2']])
      await original.changeInput(control(original, label, 'input'), value);
    await original.click(button(original, 'Save production entry'));
    assert.equal(writes.length, 1);
    assert.ok(button(original, 'Retry same entry'));
  } finally { await original.dispose(); }
  const other = await mountInDom(element(second));
  try {
    assert.ok(button(other, 'New entry'));
    assert.equal(button(other, 'Retry same entry'), undefined);
  } finally { await other.dispose(); }
  const restored = await mountInDom(element(first));
  try {
    assert.match(text(restored), /An unresolved submission exists/);
    assert.equal(control(restored, 'Production order', 'input').value, 'ORDER-RESTORE');
    assert.equal(button(restored, 'Cancel').disabled, true);
    await restored.click(button(restored, 'Retry same entry'));
    assert.equal(writes.length, 2);
    assert.deepEqual(writes[1], writes[0]);
    assert.ok(button(restored, 'New entry'));
  } finally { await restored.dispose(); }
  const confirmed = await mountInDom(element(first));
  try {
    assert.ok(button(confirmed, 'New entry'));
    assert.equal(button(confirmed, 'Retry same entry'), undefined);
  } finally { await confirmed.dispose(); }
});


test('returning during an active production save cannot send a concurrent POST', async t => {
  const { SupervisorLocalEntryForm } = await vite.ssrLoadModule('/src/presentation/SupervisorLocalEntryForm.tsx');
  const previous = globalThis.fetch;
  const pending = deferred();
  let writes = 0;
  globalThis.fetch = async (url, options) => {
    if (String(url).endsWith('/entries') && options?.method === 'POST') {
      writes++;
      return pending.promise;
    }
    return Response.json([]);
  };
  t.after(() => { globalThis.fetch = previous; });
  const element = () => React.createElement(SupervisorLocalEntryForm, {
    scope: { machineId: source.machineId, shiftScheduleAssignmentId: first.shiftScheduleAssignmentId,
      shiftId: first.shiftId, startsAtUtc: first.startsAtUtc, endsAtUtc: first.endsAtUtc }
  });
  const original = await mountInDom(element());
  try {
    await original.click(button(original, 'New entry'));
    for (const [label, value] of [['Production order','ORDER-ACTIVE'], ['Part number','PART-1'],
      ['Operation','OP-1'], ['Good quantity','118'], ['Rejected quantity','2']])
      await original.changeInput(control(original, label, 'input'), value);
    await original.click(button(original, 'Save production entry'));
    assert.equal(writes, 1);
  } finally { await original.dispose(); }
  const restored = await mountInDom(element());
  try {
    await restored.click(button(restored, 'Retry same entry'));
    assert.equal(writes, 1);
    assert.match(text(restored), /original save is still in progress/);
    await act(async () => { pending.resolve(Response.json({})); await new Promise(resolve => setImmediate(resolve)); });
    await restored.click(button(restored, 'Retry same entry'));
    assert.equal(writes, 1);
    assert.ok(button(restored, 'New entry'));
    assert.match(text(restored), /original save was confirmed/);
  } finally { await restored.dispose(); }
});


test('production review paginates, isolates selected detail and cancels without writing', async t => {
  const { SupervisorLocalReviewPanel } = await vite.ssrLoadModule('/src/presentation/SupervisorLocalReviewPanel.tsx');
  const previous = globalThis.fetch;
  let writes = 0;
  globalThis.fetch = async (url, options) => {
    if (options?.method === 'POST') writes++;
    return Response.json([]);
  };
  t.after(() => { globalThis.fetch = previous; });
  const entries = Array.from({length: 26}, (_, i) => ({
    entryId: 'review-entry-' + i, productionOrder: 'REVIEW-ORDER-' + String(i).padStart(2,'0'),
    partNumber: 'PART', operation: 'OP', enteredBy: 'supervisor', goodQuantity: 10, rejectedQuantity: 1
  }));
  const h = await mountInDom(React.createElement(SupervisorLocalReviewPanel, {
    scope: {machineId: source.machineId, startsAtUtc: first.startsAtUtc, endsAtUtc: first.endsAtUtc}, entries
  }));
  t.after(() => h.dispose());
  await act(async () => { await new Promise(resolve => setImmediate(resolve)); });
  assert.match(text(h), /Page 1 of 2/);
  assert.match(text(h), /REVIEW-ORDER-00/);
  assert.doesNotMatch(text(h), /REVIEW-ORDER-25/);
  await h.click(button(h, 'Next reviews'));
  assert.match(text(h), /Page 2 of 2/);
  assert.doesNotMatch(text(h), /REVIEW-ORDER-00/);
  await h.click(button(h, 'Review entry'));
  assert.match(text(h), /Review production entry/);
  assert.match(text(h), /REVIEW-ORDER-25/);
  assert.equal(button(h, 'Next reviews'), undefined);
  assert.equal(button(h, 'Approve locally').disabled, true);
  await h.click(button(h, 'Cancel'));
  assert.match(text(h), /Page 2 of 2/);
  assert.equal(writes, 0);
});


for (const scenario of ['Approved', 'Rejected', 'Retry', 'LostResponse']) {
  test('production review submits a reason and returns to list: ' + scenario, async t => {
    const { SupervisorLocalReviewPanel } = await vite.ssrLoadModule('/src/presentation/SupervisorLocalReviewPanel.tsx');
    const previous = globalThis.fetch;
    const writes = [];
    let saved = null;
    const entry = {entryId:'review-decision-entry', productionOrder:'REVIEW-ORDER', partNumber:'PART',
      operation:'OP', enteredBy:'supervisor', goodQuantity:118, rejectedQuantity:2};
    globalThis.fetch = async (url, options) => {
      if (String(url).endsWith('/review') && options?.method === 'POST') {
        const body = JSON.parse(options.body);
        writes.push(body);
        if (scenario === 'Retry' && writes.length === 1) throw Error('Connection lost');
        saved = {...body, entryId:entry.entryId, reviewedBy:'reviewer', reviewedAtUtc:first.endsAtUtc};
        if (scenario === 'LostResponse') throw Error('Response lost after commit');
        return Response.json(saved);
      }
      if (String(url).includes('/reviews?')) return Response.json(saved ? [saved] : []);
      return Response.json([]);
    };
    t.after(() => { globalThis.fetch = previous; });
    const h = await mountInDom(React.createElement(SupervisorLocalReviewPanel, {
      scope:{machineId:source.machineId, startsAtUtc:first.startsAtUtc, endsAtUtc:first.endsAtUtc}, entries:[entry]
    }));
    t.after(() => h.dispose());
    await h.click(button(h,'Review entry'));
    await h.changeInput(control(h,'Review reason','textarea'),'Checked shift declaration');
    const decision = scenario === 'Rejected' ? 'Rejected' : 'Approved';
    const action = decision === 'Approved' ? 'Approve locally' : 'Reject locally';
    await h.click(button(h,action));
    assert.equal(writes.length,1);
    assert.equal(writes[0].decision,decision);
    assert.equal(writes[0].reason,'Checked shift declaration');
    if (scenario === 'Retry') {
      assert.equal(control(h,'Review reason','textarea').disabled,true);
      assert.equal(button(h,'Cancel').disabled,true);
      await h.click(button(h,'Refresh reviews'));
      await h.click(button(h,action));
      assert.equal(writes.length,2);
      assert.deepEqual(writes[1],writes[0]);
    }
    if (scenario === 'LostResponse') {
      assert.equal(button(h,'Cancel').disabled,true);
      await h.click(button(h,'Refresh reviews'));
      assert.equal(writes.length,1);
    }
    assert.ok(button(h,'Next reviews'));
    assert.equal(button(h,action),undefined);
    assert.match(text(h), scenario === 'LostResponse' ? /Original review decision confirmed/ : /Local review decision saved/);
    assert.match(text(h),new RegExp('Reviewer: reviewer'));
    assert.match(text(h), /No production quantity or OEE was published/);
  });
}


for (const scenario of ['Save', 'Retry', 'Cancel', 'LostResponse']) {
  test('dedicated correction preserves original declaration: ' + scenario, async t => {
    const { SupervisorLocalRevisionPanel } = await vite.ssrLoadModule('/src/presentation/SupervisorLocalRevisionPanel.tsx');
    const previous = globalThis.fetch;
    const writes = [];
    const entry = {entryId:'correction-entry', productionOrder:'ORDER', partNumber:'PART', operation:'OP', goodQuantity:118, rejectedQuantity:2};
    let history = [];
    globalThis.fetch = async (url, options) => {
      if (String(url).endsWith('/revisions') && options?.method === 'POST') {
        const body = JSON.parse(options.body);
        writes.push(body);
        if (scenario === 'Retry' && writes.length === 1) throw Error('Connection lost');
        history = [{...body, revisedBy:'supervisor', revisedAtUtc:first.endsAtUtc}];
        if (scenario === 'LostResponse') throw Error('Response lost after commit');
        return Response.json(history[0]);
      }
      return Response.json(String(url).endsWith('/revisions') ? history : []);
    };
    t.after(() => { globalThis.fetch = previous; });
    const h = await mountInDom(React.createElement(SupervisorLocalRevisionPanel, {
      machineId:source.machineId, entry, startsAtUtc:first.startsAtUtc, endsAtUtc:first.endsAtUtc
    }));
    t.after(() => h.dispose());
    await h.click(button(h,'Correct declaration'));
    assert.equal(button(h,'Next corrections'),undefined);
    assert.equal(control(h,'Good quantity','input').value,'118');
    assert.equal(button(h,'Save pending correction').disabled,true);
    await h.changeInput(control(h,'Good quantity','input'),'117');
    await h.changeInput(control(h,'Correction reason','textarea'),'Verified count');
    if (scenario === 'Cancel') {
      await h.click(button(h,'Cancel'));
      assert.equal(writes.length,0);
      assert.ok(button(h,'Next corrections'));
      return;
    }
    await h.click(button(h,'Save pending correction'));
    assert.equal(writes.length,1);
    assert.equal(writes[0].goodQuantity,117);
    assert.equal(writes[0].expectedRevisionId,null);
    assert.equal(writes[0].revisionNumber,1);
    assert.equal(writes[0].correctionReason,'Verified count');
    if (scenario === 'Retry') {
      assert.ok(control(h,'Good quantity','input').closest('fieldset').disabled);
      assert.equal(button(h,'Cancel').disabled,true);
      assert.equal(button(h,'Refresh corrections').disabled,false);
      await h.click(button(h,'Refresh corrections'));
      await h.click(button(h,'Retry same correction'));
      assert.equal(writes.length,2);
      assert.deepEqual(writes[1],writes[0]);
    }
    if (scenario === 'LostResponse') {
      await h.click(button(h,'Refresh corrections'));
      assert.equal(writes.length,1);
      assert.match(text(h), /Original correction confirmed/);
    }
    assert.equal(entry.goodQuantity,118);
    assert.ok(button(h,'Next corrections'));
    assertCorrectionStatus(h, "Pending");
    assert.match(text(h), /No OEE evidence published/);
  });
}


for (const scenario of ['Approved', 'Rejected', 'Retry', 'LostResponse']) {
  test('correction review retains exact decision identity: ' + scenario, async t => {
    const { SupervisorLocalRevisionPanel } = await vite.ssrLoadModule('/src/presentation/SupervisorLocalRevisionPanel.tsx');
    const previous = globalThis.fetch;
    const writes = [];
    const entry = {entryId:'review-correction-entry', productionOrder:'ORDER', partNumber:'PART', operation:'OP', goodQuantity:118, rejectedQuantity:2};
    const revision = {...entry, revisionId:'revision-one', revisionNumber:1, goodQuantity:117, note:null, correctionReason:'Count verified', revisedBy:'supervisor', revisedAtUtc:first.endsAtUtc};
    let saved = null;
    globalThis.fetch = async (url, options) => {
      if (String(url).endsWith('/review') && options?.method === 'POST') {
        const body = JSON.parse(options.body);
        writes.push(body);
        if (scenario === 'Retry' && writes.length === 1) throw Error('Connection lost');
        saved = {...body, revisionId:revision.revisionId, reviewedBy:'reviewer', reviewedAtUtc:first.endsAtUtc};
        if (scenario === 'LostResponse') throw Error('Response lost after commit');
        return Response.json(saved);
      }
      if (String(url).includes('/revision-reviews?')) return Response.json(saved ? [saved] : []);
      return Response.json(String(url).endsWith('/revisions') ? [revision] : []);
    };
    t.after(() => { globalThis.fetch = previous; });
    const h = await mountInDom(React.createElement(SupervisorLocalRevisionPanel, {
      machineId:source.machineId, entry, startsAtUtc:first.startsAtUtc, endsAtUtc:first.endsAtUtc
    }));
    t.after(() => h.dispose());
    await h.click(button(h,'Review correction'));
    await h.changeInput(control(h,'Review reason','textarea'),'Verified corrected count');
    const decision = scenario === 'Rejected' ? 'Rejected' : 'Approved';
    const action = decision === 'Approved' ? 'Approve correction' : 'Reject correction';
    await h.click(button(h,action));
    assert.equal(writes.length,1);
    assert.equal(writes[0].decision,decision);
    assert.equal(writes[0].reason,'Verified corrected count');
    if (scenario === 'Retry' || scenario === 'LostResponse') {
      assert.equal(control(h,'Review reason','textarea').disabled,true);
      assert.equal(button(h,'Reject correction').disabled,true);
      assert.equal(button(h,'Correct declaration').disabled,true);
      await h.click(button(h,'Refresh corrections'));
      if (scenario === 'Retry') {
        await h.click(button(h,action));
        assert.equal(writes.length,2);
        assert.deepEqual(writes[1],writes[0]);
      } else assert.equal(writes.length,1);
    }
    assert.equal(button(h,action),undefined);
    assert.equal(button(h,'Correct declaration').disabled,false);
    assertCorrectionStatus(h, decision);
    assert.match(text(h), /Reviewer: reviewer/);
    assert.match(text(h), /No OEE evidence published/);
    assert.equal(entry.goodQuantity,118);
  });
}


test('saved production row opens its exact declaration review without writing', async t => {
  const { SupervisorLocalEntryForm } = await vite.ssrLoadModule('/src/presentation/SupervisorLocalEntryForm.tsx');
  const previous = globalThis.fetch;
  let writes = 0;
  const entries = ['A','B'].map(id => ({
    entryId:'row-review-'+id, machineId:source.machineId, shiftScheduleAssignmentId:first.shiftScheduleAssignmentId,
    shiftId:first.shiftId, shiftStartsAtUtc:first.startsAtUtc, shiftEndsAtUtc:first.endsAtUtc,
    productionOrder:'ROW-ORDER-'+id, partNumber:'PART', operation:'OP', enteredBy:'supervisor',
    recordedAtUtc:first.endsAtUtc, note:null, goodQuantity:10, rejectedQuantity:1
  }));
  globalThis.fetch = async (url, options) => {
    if (options?.method === 'POST') writes++;
    return Response.json(String(url).includes('/entries?') ? entries : []);
  };
  t.after(() => { globalThis.fetch = previous; });
  const h = await mountInDom(React.createElement(SupervisorLocalEntryForm, {
    scope:{machineId:source.machineId, shiftScheduleAssignmentId:first.shiftScheduleAssignmentId,
      shiftId:first.shiftId, startsAtUtc:first.startsAtUtc, endsAtUtc:first.endsAtUtc}
  }));
  t.after(() => h.dispose());
  await act(async () => { await new Promise(resolve => setImmediate(resolve)); });
  const row = Array.from(h.document.querySelectorAll('tr')).find(row => row.textContent.includes('ROW-ORDER-B') && Array.from(row.querySelectorAll('button')).some(b => b.textContent === 'Open review'));
  assert.ok(row);
  const open = Array.from(row.querySelectorAll('button')).find(b => b.textContent === 'Open review');
  assert.ok(open);
  const listWrapper = row.closest('table').parentElement.parentElement;
  assert.equal(listWrapper.hidden,false);
  await h.click(open);
  assert.equal(listWrapper.hidden,true);
  const panel = h.document.getElementById('local-declaration-review');
  assert.match(panel.textContent, /Review production entry/);
  assert.match(panel.textContent, /ROW-ORDER-B/);
  assert.doesNotMatch(panel.textContent, /ROW-ORDER-A/);
  assert.equal(button(h,'Approve locally').disabled,true);
  await h.click(button(h,'Cancel'));
  assert.match(panel.textContent, /ROW-ORDER-A/);
  assert.equal(listWrapper.hidden,false);
  assert.ok(row.isConnected);
  assert.equal(writes,0);
});
