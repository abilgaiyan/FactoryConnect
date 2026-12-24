import assert from 'node:assert/strict';
import { after, test } from 'node:test';
import { fileURLToPath } from 'node:url';
import React, { act } from 'react';
import { createServer } from 'vite';
import { mountInDom } from './dom-test-harness.mjs';
const vite = await createServer({ root: fileURLToPath(new URL('../', import.meta.url)), server: { middlewareMode: true }, appType: 'custom', logLevel: 'silent' });
const { App } = await vite.ssrLoadModule('/src/App.tsx');
after(() => vite.close());
const source = { machineId: '11111111-1111-1111-1111-111111111111', processorId: 'p1', siteId: 'site', productionLineId: 'line', displayName: 'Machine A', groupName: null, displayOrder: 0 };
const evidence = { machineId: source.machineId, outcome: 'evidence', coverage: 'complete', evidence: { machineState: 'idle', freshness: 'current', usability: 'current', readAsOf: '2026-10-09T00:00:00Z' } };
const item = { scope: 'production-day', processorId: 'p1', machineId: source.machineId, shift: null, productionDay: { siteId: 'site', businessDate: '2026-10-09' }, context: { partId: null, operatorId: null, productionOrderId: null, operationId: null }, metricKey: 'availability', definitionVersion: '1.0', status: 'calculated', value: '0.50', unit: 'ratio', reasonCode: null, reasonOperandName: null, sourceRevision: { processorId: 'aggregation', machineId: source.machineId, streamKey: 'stream', position: '18446744073709551615' } };
const runtime = (sources = [source]) => ({ configuration: { sources }, currentStateClient: { read: async () => evidence }, reportingClient: { queryProductionDayMetrics: async (req) => ({ items: req.fromInclusive === '2026-10-09' ? [item] : [], continuationToken: null }) } });
test('fleet route exposes metadata conflict and keeps read-as-of evidence after failed refresh', async (t) => {
    const r = runtime([source, { ...source, processorId: 'p2', displayName: 'Conflicting name' }]);
    let failed = false;
    r.currentStateClient.read = async () => { if (failed)
        throw new Error('offline'); return evidence; };
    const h = await mountInDom(React.createElement(App, { runtime: r }), 'http://factory-dashboard/fleet');
    t.after(() => h.dispose());
    assert.equal(h.document.querySelectorAll('tbody tr').length, 1);
    assert.match(h.document.body.textContent, /Configuration conflict/);
    assert.match(h.document.body.textContent, /Read as of/);
    assert.match(h.document.body.textContent, /idle/);
    failed = true;
    await h.click([...h.document.querySelectorAll('button')].find(x => x.textContent === 'Refresh fleet'));
    assert.match(h.document.body.textContent, /State unavailable/);
    assert.match(h.document.body.textContent, /Retained evidence/);
    assert.match(h.document.body.textContent, /09\/10\/2026 05:30:00 IST/);
    assert.equal(h.document.querySelector("aside time").getAttribute("datetime"), evidence.evidence.readAsOf);
});
test('range route renders separate sources, exact decimal/revision, missing days, gaps and on-demand weighted totals', async (t) => {
    const r = runtime([source, { ...source, processorId: 'p2' }]);
    r.reportingClient.queryProductionDayMetrics = async (req) => ({ items: req.fromInclusive === '2026-10-09' ? [{ ...item, processorId: req.sources[0].processorId }] : [], continuationToken: null });
    const h = await mountInDom(React.createElement(App, { runtime: r }), 'http://factory-dashboard/reports/range');
    t.after(() => h.dispose());
    const inputs = h.document.querySelectorAll('input[type=date]');
    await h.changeInput(inputs[0], '2026-10-09');
    await h.changeInput(inputs[1], '2026-10-11');
    await h.submit(inputs[0].form);
    const text = h.document.body.textContent;
    assert.match(text, /processor p1/);
    assert.match(text, /processor p2/);
    assert.match(text, /0.50/);
    assert.match(text, /18446744073709551615/);
    assert.match(text, /No reporting result/);
    assert.match(text, /Undetermined/);
    assert.match(text, /Weighted period totals are available separately for qualified shift evidence/);
    const weighted = h.document.querySelector('[aria-label="Historical weighted OEE"]');
    assert.ok(weighted);
    assert.match(weighted.textContent, /Load weighted OEE/);
    assert.equal(weighted.querySelector('dl'), null);
    assert.equal(weighted.querySelector('progress'), null);
    assert.equal(weighted.querySelector('[role="status"]'), null);
    assert.equal(h.document.querySelectorAll('circle').length, 0); // OEE-only default; fixture has Availability.
    const focus = h.document.querySelector('select[aria-label="Trend chart focus"]');
    assert.equal(focus.value, 'oee');
    await act(async () => {
        focus.value = 'all';
        focus.dispatchEvent(new h.window.Event('change', { bubbles: true }));
    });
    assert.equal(h.document.querySelectorAll('circle').length, 2);
    assert.ok([...h.document.querySelectorAll('polyline')].every(x => x.getAttribute('points').split(' ').length === 1));
    const nav = h.document.querySelector('[aria-label="Date-range report sections"]');
    const evidencePanel = h.document.querySelector('[aria-label="Range evidence"]');
    assert.equal(evidencePanel.hidden, true);
    await h.click([...nav.querySelectorAll('button')].find(b => b.textContent === 'Evidence'));
    assert.equal(evidencePanel.hidden, false);
    assert.match(evidencePanel.textContent, /18446744073709551615/);
    assert.equal(weighted.closest('.report-section-panel').hidden, true);
    const originalFetch = globalThis.fetch;
    globalThis.fetch = async () => ({ok:false,status:409});
    try { await h.click([...nav.querySelectorAll('button')].find(b => b.textContent === 'OEE')); }
    finally { globalThis.fetch = originalFetch; }
    assert.equal(weighted.closest('.report-section-panel').hidden, false);
    assert.equal(h.document.querySelector('[aria-label="Historical weighted OEE"]'), weighted);
    await h.click([...nav.querySelectorAll('button')].find(b => b.textContent === 'Overview'));
    assert.equal(focus.value, 'all');

});
test('failed range renders request failure and no absence rows or graph', async (t) => {
    const r = runtime();
    r.reportingClient.queryProductionDayMetrics = async () => { throw new Error('offline'); };
    const h = await mountInDom(React.createElement(App, { runtime: r }), 'http://factory-dashboard/reports/range');
    t.after(() => h.dispose());
    const inputs = h.document.querySelectorAll('input[type=date]');
    await h.changeInput(inputs[0], '2026-10-09');
    await h.changeInput(inputs[1], '2026-10-09');
    await h.submit(inputs[0].form);
    assert.match(h.document.querySelector('[role=alert]').textContent, /Request failed/);
    assert.equal(h.document.querySelector('table'), null);
    assert.equal(h.document.querySelector('svg'), null);
});

test('mixed daily checkpoints produce an explicit error with no table or trend', async t => {
    const r = runtime();
    r.reportingClient.queryProductionDayMetrics = async () => ({items: [item, {...item, metricKey: 'utilization.elr', sourceRevision: {...item.sourceRevision, position: '2'}}], continuationToken: null});
    const h = await mountInDom(React.createElement(App, {runtime: r}), 'http://factory-dashboard/reports/range');
    t.after(() => h.dispose());
    const inputs = h.document.querySelectorAll('input[type=date]');
    await h.changeInput(inputs[0], '2026-10-09'); await h.changeInput(inputs[1], '2026-10-09'); await h.submit(inputs[0].form);
    assert.match(h.document.querySelector('[role=alert]').textContent, /Mixed aggregation checkpoints/);
    assert.equal(h.document.querySelector('table'), null); assert.equal(h.document.querySelector('svg'), null);
});
test('UI explains selection bounds and rejects oversized range without a request', async t => {
    const r = runtime(); let calls = 0;
    r.reportingClient.queryProductionDayMetrics = async () => { ++calls; return {items: [], continuationToken: null}; };
    const h = await mountInDom(React.createElement(App, {runtime: r}), 'http://factory-dashboard/reports/range');
    t.after(() => h.dispose());
    assert.match(h.document.body.textContent, /366 inclusive days and 1000 reporting-source\/day combinations/);
    const inputs = h.document.querySelectorAll('input[type=date]');
    await h.changeInput(inputs[0], '0001-01-01'); await h.changeInput(inputs[1], '9999-12-30'); await h.submit(inputs[0].form);
    assert.match(h.document.querySelector('[role=alert]').textContent, /at most 366/);
    assert.equal(calls, 0);
});

test('range formatting shows percentages with exact API values and keeps missing metrics in date order', async t => {
    const h = await mountInDom(React.createElement(App, {runtime: runtime()}), 'http://factory-dashboard/reports/range');
    t.after(() => h.dispose());
    const inputs = h.document.querySelectorAll('input[type=date]');
    await h.changeInput(inputs[0], '2026-10-09'); await h.changeInput(inputs[1], '2026-10-10'); await h.submit(inputs[0].form);
    assert.match(h.document.body.textContent, /calculated: 50%/);
    assert.match(h.document.body.textContent, /API value: 0.50 ratio/);
    const dates = [...h.document.querySelectorAll('tbody tr')].map(row => row.cells[0].textContent);
    assert.deepEqual(dates, [...dates].sort());
    assert.equal(h.document.querySelector('[aria-label="Daily reporting results"]').tabIndex, 0);
    assert.ok(h.document.querySelector('.range-trend-empty'));
    assert.equal(h.document.querySelector('.range-trend-source svg'), null);
    const focus = h.document.querySelector('select[aria-label="Trend chart focus"]');
    await act(async () => { focus.value = 'all'; focus.dispatchEvent(new h.window.Event('change', { bubbles: true })); });
    const chart = h.document.querySelector('svg[aria-label="availability trend with gaps; exact values in table"]');
    assert.ok(chart);
    assert.equal(chart.getAttribute('viewBox'), '0 0 600 210');
    assert.equal(chart.querySelectorAll('circle').length, 1);
    assert.match(chart.querySelector('circle title').textContent, /09\/10\/2026: 0.50 ratio/);
});

test('organization filters cascade and preserve operational reporting keys', async t => {
    const org = {companyId:'company-a', companyName:'Company A', siteId:'plant-a', siteName:'Plant A',
        departmentId:'dept-a', departmentName:'Department A', productionLineId:'admin-line-a', lineName:'Line A'};
    const a = {...source, organization:org};
    const b = {...source, machineId:'22222222-2222-2222-2222-222222222222', displayName:'Machine B',
        siteId:'legacy-site-b', productionLineId:'legacy-line-b', organization:{...org, siteId:'plant-b', siteName:'Plant B',
        departmentId:'dept-b', departmentName:'Department B', productionLineId:'admin-line-b', lineName:'Line B'}};
    const r = runtime([a,b]); const calls = [];
    r.reportingClient.queryProductionDayMetrics = async req => { calls.push(req); return {items:[{...item, machineId:b.machineId, productionDay:{...item.productionDay, siteId:b.siteId}, sourceRevision:{...item.sourceRevision, machineId:b.machineId}}], continuationToken:null}; };
    const h = await mountInDom(React.createElement(App,{runtime:r}), 'http://factory-dashboard/reports/range?from=2026-10-09&through=2026-10-09');
    t.after(() => h.dispose());
    const selects = [...h.document.querySelectorAll('fieldset select')];
    assert.equal(selects.length,4);
    async function choose(select,value) {
        await act(async () => { select.value=value; select.dispatchEvent(new h.window.Event('change',{bubbles:true})); });
    }
    await choose(selects[0],'company-a');
    await choose(selects[1],'plant-b');
    assert.deepEqual([...selects[2].options].map(o=>o.value),['','dept-b']);
    await choose(selects[2],'dept-b');
    await choose(selects[3],'admin-line-b');
    assert.equal(h.document.querySelectorAll('fieldset input[type=checkbox]').length,1);
    assert.match(h.document.querySelector('fieldset input[type=checkbox]').parentElement.textContent,/Machine B/);
    await h.submit(h.document.querySelector('form'));
    assert.ok(calls.length > 0);
    assert.ok(calls.every(req=>req.sources.length===1 && req.sources[0].machineId===b.machineId && req.sources[0].processorId===b.processorId));
    assert.ok(h.document.querySelector('[aria-label="Historical weighted OEE"]'));
    assert.equal(h.document.querySelector('[role=alert]'),null);
    assert.match(h.document.body.textContent,/legacy-site-b/);
    await choose(selects[1],'plant-a');
    assert.equal(selects[2].value,'');
    assert.equal(selects[3].value,'');
    assert.equal(h.document.querySelector('[aria-label="Historical weighted OEE"]'),null);
    assert.match(h.document.querySelector('fieldset input[type=checkbox]').parentElement.textContent,/Machine A/);
});

test('combined weighted OEE sends selected legacy sources and withholds incomplete evidence', async t => {
    const b = {...source, machineId:'22222222-2222-2222-2222-222222222222', displayName:'Machine B', siteId:'legacy-site-b'};
    const r = runtime([source,b]);
    r.reportingClient.queryProductionDayMetrics = async req => ({items:[], continuationToken:null});
    const h = await mountInDom(React.createElement(App,{runtime:r}), 'http://factory-dashboard/reports/range?from=2026-10-09&through=2026-10-09');
    t.after(() => h.dispose());
    await h.submit(h.document.querySelector('form'));
    const panel = h.document.querySelector('[aria-label="Combined weighted OEE"]');
    assert.ok(panel);
    const originalFetch = globalThis.fetch;
    const calls = [];
    let report = {from:'2026-10-09',through:'2026-10-09',scope:'selected-machines',expectedOccurrences:2,qualifiedOccurrences:2,
        availability:0.95,performance:0.51578947,quality:0.80909091,oee:0.39645454};
    globalThis.fetch = async (url, options) => {
        calls.push({url,body:JSON.parse(options.body)});
        return {ok:true,json:async()=>report};
    };
    try {
        await h.click(panel.querySelector('button'));
        assert.equal(calls.length,1);
        assert.equal(calls[0].url,'/api/reporting/v1/operational-metrics/historical-selected/query');
        assert.deepEqual(calls[0].body.sources.map(x=>x.siteId).sort(),['legacy-site-b','site']);
        assert.match(panel.textContent,/39.65%/);
        assert.match(panel.textContent,/2 of 2 qualified/);
        report = {...report,qualifiedOccurrences:1,availability:null,performance:null,quality:null,oee:null};
        await h.click(panel.querySelector('button'));
        assert.match(panel.textContent,/1 of 2 qualified/);
        assert.equal(panel.querySelectorAll('dd').length,4);
        assert.ok([...panel.querySelectorAll('dd')].every(x=>x.textContent==='Unavailable'));
        report = {...report,oee:0.5};
        await h.click(panel.querySelector('button'));
        assert.match(panel.querySelector('[role=alert]').textContent,/does not match selection or coverage/);
        assert.equal(panel.querySelector('dl'),null);

        const completionButton = () => [...panel.querySelectorAll('button')].find(b=>b.textContent.includes('completion-qualified total'));
        report = {...report,qualifiedOccurrences:2,availability:0.95,performance:0.51578947,quality:0.80909091,oee:0.39645454};
        await h.click(completionButton());
        assert.equal(calls.at(-1).url,'/api/reporting/v1/operational-metrics/completion-qualified-selected/query');
        assert.match(panel.querySelector('[role=alert]').textContent,/does not match selection or coverage/);
        report = {...report,scope:'selected-completed-machines'};
        await h.click(completionButton());
        assert.match(panel.textContent,/Completion-qualified selected machine total/);
        assert.match(panel.textContent,/39.65%/);
        report = {...report,qualifiedOccurrences:1,availability:null,performance:null,quality:null,oee:null};
        await h.click(completionButton());
        assert.match(panel.textContent,/1 of 2 qualified/);
        assert.ok([...panel.querySelectorAll('dd')].every(x=>x.textContent==='Unavailable'));
        report = {...report,scope:'selected-machines'};
        await h.click(panel.querySelector('button'));
        assert.equal(calls.at(-1).url,'/api/reporting/v1/operational-metrics/historical-selected/query');
        assert.doesNotMatch(panel.querySelector('article h3').textContent,/Completion-qualified/);
    } finally {
        globalThis.fetch = originalFetch;
    }
});

test('weighted comparison chart shares scales, switches metrics and preserves missing evidence across pages', async t => {
    const sources = Array.from({length:11}, (_,i)=>({...source,
        machineId: '11111111-1111-1111-1111-'+String(i+1).padStart(12,'0'),
        displayName:'Chart machine '+(i+1)}));
    const r = runtime(sources);
    r.reportingClient.queryProductionDayMetrics = async () => ({items:[], continuationToken:null});
    const h = await mountInDom(React.createElement(App,{runtime:r}), 'http://factory-dashboard/reports/range?from=2026-10-09&through=2026-10-09');
    t.after(()=>h.dispose());
    await h.submit(h.document.querySelector('form'));
    const panel = h.document.querySelector('[aria-label="Historical OEE comparison"]');
    assert.ok(panel);
    const originalFetch = globalThis.fetch;
    const calls = [];
    const reports = sources.map((s,i)=>({siteId:s.siteId,machineId:s.machineId,
        from:'2026-10-09',through:'2026-10-09',scope:'selected-machines',
        expectedOccurrences:1,qualifiedOccurrences:i===2?0:1,
        availability:i===2?null:0.5,performance:i===2?null:i===0?1.5:0.8,
        quality:i===2?null:1,oee:i===2?null:i===0?0.75:0.4}));
    globalThis.fetch = async (url,options)=>{
        calls.push({url,body:JSON.parse(options.body)});
        return {ok:true,json:async()=>reports};
    };
    try {
        await h.click(panel.querySelector('button'));
        assert.equal(calls.length,1);
        assert.equal(calls[0].url,'/api/reporting/v1/operational-metrics/historical-machines/query');
        assert.equal(calls[0].body.sources.length,11);
        const chart = panel.querySelector('[aria-label="Weighted OEE comparison chart"]');
        assert.ok(chart);
        assert.equal(chart.querySelectorAll('li').length,10);
        assert.equal(chart.querySelectorAll('meter').length,9);
        assert.ok([...chart.querySelectorAll('meter')].every(m=>m.getAttribute('max')==='1'));
        assert.match(chart.querySelectorAll('li')[2].textContent,/Unavailable/);
        assert.equal(chart.querySelectorAll('li')[2].querySelector('meter'),null);
        const select = chart.querySelector('select');
        await act(async()=>{select.value='performance';select.dispatchEvent(new h.window.Event('change',{bubbles:true}));});
        assert.match(chart.textContent,/150.00%/);
        assert.ok([...chart.querySelectorAll('meter')].every(m=>m.getAttribute('max')==='1.5'));
        assert.equal(calls.length,1);
        await h.click([...panel.querySelectorAll('button')].find(b=>b.getAttribute('aria-label')==='Next comparison page'));
        assert.equal(chart.querySelectorAll('li').length,1);
        assert.match(chart.textContent,/Chart machine 11/);
        assert.equal(chart.querySelector('meter').getAttribute('max'),'1.5');
        assert.match(panel.textContent,/Page 2 of 2/);
        await h.click([...panel.querySelectorAll('button')].find(b=>b.getAttribute('aria-label')==='Previous comparison page'));
        assert.equal(chart.querySelectorAll('li').length,10);
        const pager=panel.querySelector('[aria-label="comparison pagination"]');
        assert.match(pager.textContent,/Showing 1–10 of 11/);
        await h.click(pager.querySelector('[aria-label="Last comparison page"]'));
        assert.match(pager.textContent,/Showing 11–11 of 11/);
        await h.click(pager.querySelector('[aria-label="First comparison page"]'));
        assert.match(pager.textContent,/Showing 1–10 of 11/);
        assert.equal(calls.length,1);
    } finally {
        globalThis.fetch = originalFetch;
    }
});

test('current organization comparisons preserve legacy source keys and reject incomplete published ratios', async t => {
    const org = {companyId:'company-a',companyName:'Company A',siteId:'plant-a',siteName:'Plant A',
        departmentId:'dept-a',departmentName:'Department A',productionLineId:'line-a',lineName:'Line A'};
    const a = {...source,organization:org};
    const b = {...source,machineId:'22222222-2222-2222-2222-222222222222',siteId:'legacy-site-b',
        displayName:'Machine B',organization:{...org,productionLineId:'line-b',lineName:'Line B'}};
    const r = runtime([a,b]);
    r.reportingClient.queryProductionDayMetrics = async()=>({items:[],continuationToken:null});
    const h = await mountInDom(React.createElement(App,{runtime:r}),'http://factory-dashboard/reports/range?from=2026-10-09&through=2026-10-09');
    t.after(()=>h.dispose());
    await h.submit(h.document.querySelector('form'));
    const panel = h.document.querySelector('[aria-label="Historical OEE comparison"]');
    const select = panel.querySelector('select');
    const originalFetch = globalThis.fetch;
    const calls = [];
    let invalid = false;
    globalThis.fetch = async(url,options)=>{
        const sources = JSON.parse(options.body).sources;
        calls.push({url,sources});
        return {ok:true,json:async()=>({from:'2026-10-09',through:'2026-10-09',scope:'selected-machines',
            expectedOccurrences:sources.length,qualifiedOccurrences:invalid?0:sources.length,
            availability:0.95,performance:0.5,quality:0.8,oee:0.38})};
    };
    try {
        for(const [level,label,count] of [['productionLineId','Line A',2],['departmentId','Department A',1],['siteId','Plant A',1],['companyId','Company A',1]]) {
            calls.length=0;
            await act(async()=>{select.value=level;select.dispatchEvent(new h.window.Event('change',{bubbles:true}));});
            await h.click(panel.querySelector('button'));
            assert.equal(calls.length,count);
            assert.ok(calls.every(c=>c.url==='/api/reporting/v1/operational-metrics/historical-selected/query'));
            assert.deepEqual(calls.flatMap(c=>c.sources.map(s=>s.siteId)).sort(),['legacy-site-b',source.siteId].sort());
            assert.ok(calls.flatMap(c=>c.sources).every(s=>s.processorId===source.processorId && s.businessDate==='2026-10-09'));
            const chart=panel.querySelector('[aria-label="Weighted OEE comparison chart"]');
            assert.ok(chart.textContent.includes(label));
            assert.match(chart.textContent,/38.00%/);
            assert.equal(chart.querySelectorAll('li').length,count);
        }
        invalid=true;
        await h.click(panel.querySelector('button'));
        assert.match(panel.querySelector('[role=alert]').textContent,/does not match selection or coverage/);
        assert.equal(panel.querySelector('[aria-label="Weighted OEE comparison chart"]'),null);
    } finally { globalThis.fetch=originalFetch; }
});

test('daily weighted trend requests each business date and rejects mismatched dates', async t => {
    const r=runtime();
    r.reportingClient.queryProductionDayMetrics=async()=>({items:[],continuationToken:null});
    const h=await mountInDom(React.createElement(App,{runtime:r}),'http://factory-dashboard/reports/range?from=2026-10-09&through=2026-10-10');
    t.after(()=>h.dispose());
    await h.submit(h.document.querySelector('form'));
    const panel=h.document.querySelector('[aria-label="Historical OEE comparison"]');
    const select=panel.querySelector('select');
    await act(async()=>{select.value='days';select.dispatchEvent(new h.window.Event('change',{bubbles:true}));});
    const originalFetch=globalThis.fetch;
    const calls=[];
    let invalid=false;
    globalThis.fetch=async(url,options)=>{
        const sources=JSON.parse(options.body).sources;
        const day=sources[0].businessDate;
        calls.push({url,sources});
        const missing=day==='2026-10-10';
        return {ok:true,json:async()=>({from:invalid?'2026-10-08':day,through:day,scope:'selected-machines',
            expectedOccurrences:1,qualifiedOccurrences:missing?0:1,
            availability:missing?null:0.8,performance:missing?null:0.5,quality:missing?null:1,oee:missing?null:0.4})};
    };
    try {
        await h.click(panel.querySelector('button'));
        assert.equal(calls.length,2);
        assert.ok(calls.every(c=>c.url==='/api/reporting/v1/operational-metrics/historical-selected/query'));
        assert.deepEqual(calls.map(c=>c.sources.map(s=>s.businessDate)),[['2026-10-09'],['2026-10-10']]);
        const chart=panel.querySelector('[aria-label="Weighted OEE comparison chart"]');
        assert.match(chart.querySelectorAll('li')[0].textContent,/2026-10-09: 40.00%/);
        assert.match(chart.querySelectorAll('li')[1].textContent,/2026-10-10: Unavailable/);
        assert.equal(chart.querySelectorAll('li')[1].querySelector('meter'),null);
        invalid=true;
        await h.click(panel.querySelector('button'));
        assert.match(panel.querySelector('[role=alert]').textContent,/Daily comparison does not match selection/);
        assert.equal(panel.querySelector('[aria-label="Weighted OEE comparison chart"]'),null);
    } finally {globalThis.fetch=originalFetch;}
});

test('changing daily trend dates aborts obsolete reads and prevents further old-day requests', async t=>{
    const {HistoricalOeeComparison}=await vite.ssrLoadModule('/src/presentation/HistoricalOeeComparison.tsx');
    let change;
    function Host(){
        const [days,setDays]=React.useState(['2026-10-09','2026-10-10']);
        change=setDays;
        return React.createElement(HistoricalOeeComparison,{rows:days.map(day=>({source,day})),from:days[0],through:days.at(-1)});
    }
    const h=await mountInDom(React.createElement(Host));
    t.after(()=>h.dispose());
    const panel=h.document.querySelector('[aria-label="Historical OEE comparison"]');
    const select=panel.querySelector('select');
    await act(async()=>{select.value='days';select.dispatchEvent(new h.window.Event('change',{bubbles:true}));});
    const originalFetch=globalThis.fetch;
    const calls=[];
    globalThis.fetch=(url,options)=>new Promise(resolve=>calls.push({options,resolve}));
    const response=day=>({ok:true,json:async()=>({from:day,through:day,scope:'selected-machines',
        expectedOccurrences:1,qualifiedOccurrences:1,availability:0.8,performance:0.5,quality:1,oee:0.4})});
    try {
        await h.click(panel.querySelector('button'));
        assert.equal(calls.length,1);
        await act(async()=>change(['2026-10-11']));
        assert.equal(calls[0].options.signal.aborted,true);
        assert.equal(calls.length,2);
        await act(async()=>calls[1].resolve(response('2026-10-11')));
        assert.match(panel.textContent,/2026-10-11: 40.00%/);
        const current=panel.textContent;
        await act(async()=>calls[0].resolve(response('2026-10-09')));
        assert.equal(calls.length,2);
        assert.equal(panel.textContent,current);
        assert.equal(panel.querySelector('[role=alert]'),null);
    } finally {globalThis.fetch=originalFetch;}
});

test('downtime comparison uses shared scale and distinguishes zero from unavailable', async t=>{
    const {HistoricalDowntimePanel}=await vite.ssrLoadModule('/src/presentation/HistoricalDowntimePanel.tsx');
    const day='2026-10-09';
    const sources=Array.from({length:11},(_,i)=>({...source,machineId:'11111111-1111-1111-1111-'+String(i+1).padStart(12,'0'),displayName:'Loss machine '+(i+1)}));
    const h=await mountInDom(React.createElement(HistoricalDowntimePanel,{rows:sources.map(source=>({source,day})),from:day,through:day}));
    t.after(()=>h.dispose());
    const panel=h.document.querySelector('[aria-label="Historical downtime Pareto"]');
    const originalFetch=globalThis.fetch;
    globalThis.fetch=async()=>({ok:true,json:async()=>sources.map((s,i)=>{
        const total=i===1?null:i===10?7200:i===0?0:3600;
        return {siteId:s.siteId,machineId:s.machineId,productionLineId:null,from:day,through:day,
            scope:'selected-machines',unit:'machine-seconds',expectedOccurrences:1,qualifiedOccurrences:total===null?0:1,
            totalSeconds:total,classified:total===null?null:[],unclassifiedSeconds:total};
    })});
    try {
        await h.click(panel.querySelector('button'));
        const chart=panel.querySelector('[aria-label="Downtime loss comparison"]');
        assert.ok(chart);
        const items=chart.querySelectorAll('li');
        assert.equal(items.length,10);
        assert.match(items[0].textContent,/0.00 h/);
        assert.equal(items[0].querySelector('meter').getAttribute('value'),'0');
        assert.match(items[1].textContent,/Unavailable/);
        assert.equal(items[1].querySelector('meter'),null);
        assert.ok([...chart.querySelectorAll('meter')].every(m=>m.getAttribute('max')==='7200'));
        await h.click([...panel.querySelectorAll('button')].find(b=>b.getAttribute('aria-label')==='Next downtime page'));
        assert.equal(chart.querySelectorAll('li').length,1);
        assert.match(chart.textContent,/Loss machine 11/);
        assert.equal(chart.querySelector('meter').getAttribute('max'),'7200');
    } finally {globalThis.fetch=originalFetch;}
});

test('daily downtime cancels obsolete batches and ignores late responses', async t=>{
    const {HistoricalDowntimePanel}=await vite.ssrLoadModule('/src/presentation/HistoricalDowntimePanel.tsx');
    let change;
    function Host(){
        const [days,setDays]=React.useState(['2026-10-09','2026-10-10']);
        change=setDays;
        const rows=React.useMemo(()=>days.map(day=>({source,day})),[days]);
        return React.createElement(HistoricalDowntimePanel,{rows,from:days[0],through:days.at(-1)});
    }
    const h=await mountInDom(React.createElement(Host));
    t.after(()=>h.dispose());
    const panel=h.document.querySelector('[aria-label="Historical downtime Pareto"]');
    const select=panel.querySelectorAll('select')[1];
    await act(async()=>{select.value='daily';select.dispatchEvent(new h.window.Event('change',{bubbles:true}));});
    const originalFetch=globalThis.fetch;
    const calls=[];
    globalThis.fetch=(url,options)=>new Promise(resolve=>calls.push({options,resolve}));
    const response=day=>({ok:true,json:async()=>[{siteId:source.siteId,machineId:source.machineId,productionLineId:null,
        from:day,through:day,scope:'selected-machines',unit:'machine-seconds',expectedOccurrences:1,qualifiedOccurrences:1,
        totalSeconds:3600,classified:[],unclassifiedSeconds:3600}]});
    try {
        await h.click(panel.querySelector('button'));
        assert.equal(calls.length,1);
        await act(async()=>change(['2026-10-11']));
        assert.equal(calls[0].options.signal.aborted,true);
        assert.equal(calls.length,2);
        await act(async()=>calls[1].resolve(response('2026-10-11')));
        assert.match(panel.querySelector('tbody').textContent,/2026-10-11/);
        const current=panel.textContent;
        await act(async()=>calls[0].resolve(response('2026-10-09')));
        assert.equal(calls.length,2);
        assert.equal(panel.textContent,current);
        assert.equal(panel.querySelector('[role=alert]'),null);
    } finally {globalThis.fetch=originalFetch;}
});

test('historical quality hides stale evidence during selection changes and ignores obsolete responses',async t=>{
    const {HistoricalQualityPanel}=await vite.ssrLoadModule('/src/presentation/HistoricalQualityPanel.tsx');
    let change;
    function Host(){
        const [selection,setSelection]=React.useState({day:'2026-10-09',sources:[source]});
        change=setSelection;
        const rows=React.useMemo(()=>selection.sources.map(source=>({source,day:selection.day})),[selection]);
        return React.createElement(HistoricalQualityPanel,{rows,from:selection.day,through:selection.day});
    }
    const h=await mountInDom(React.createElement(Host));
    t.after(()=>h.dispose());
    const panel=h.document.querySelector('[aria-label="Historical machine quality"]');
    const originalFetch=globalThis.fetch;
    const calls=[];
    globalThis.fetch=(url,options)=>new Promise(resolve=>calls.push({options,resolve}));
    const response=(day,s=source)=>({ok:true,json:async()=>[{siteId:s.siteId,machineId:s.machineId,from:day,through:day,
        scope:'machine-operation-counts',quantityUnit:'count',expectedOccurrences:1,qualifiedOccurrences:1,
        totalQuantity:100,goodQuantity:90,rejectedQuantity:10,quality:0.9,rejectionRate:0.1}]});
    try{
        await h.click(panel.querySelector('button'));
        await act(async()=>calls[0].resolve(response('2026-10-09')));
        assert.match(panel.querySelector('tbody').textContent,/90.00%/);
        await act(async()=>change({day:'2026-10-10',sources:[source]}));
        assert.equal(panel.querySelector('tbody'),null);
        assert.match(panel.textContent,/Loading quality report/);
        const other={...source,machineId:'11111111-1111-1111-1111-111111111111',displayName:'Replacement machine'};
        await act(async()=>change({day:'2026-10-10',sources:[other]}));
        assert.equal(calls[1].options.signal.aborted,true);
        assert.equal(calls.length,3);
        await act(async()=>calls[2].resolve(response('2026-10-10',other)));
        assert.match(panel.querySelector('tbody').textContent,/Replacement machine/);
        const current=panel.textContent;
        await act(async()=>calls[1].resolve(response('2026-10-10')));
        assert.equal(panel.textContent,current);
        await act(async()=>change({day:'2026-10-10',sources:[]}));
        assert.equal(panel.querySelector('tbody'),null);
        assert.equal(panel.querySelector('button').disabled,true);
        assert.doesNotMatch(panel.textContent,/Loading quality report/);
        assert.equal(calls.length,3);
    }finally{globalThis.fetch=originalFetch;}
});

test('quality pagination clamps when selected equipment shrinks',async t=>{
    const {HistoricalQualityPanel}=await vite.ssrLoadModule('/src/presentation/HistoricalQualityPanel.tsx');
    const day='2026-10-09';
    const sources=Array.from({length:11},(_,i)=>({...source,machineId:'22222222-2222-2222-2222-'+String(i+1).padStart(12,'0'),displayName:'Quality machine '+(i+1)}));
    let change;
    function Host(){
        const [selected,setSelected]=React.useState(sources);
        change=setSelected;
        const rows=React.useMemo(()=>selected.map(source=>({source,day})),[selected]);
        return React.createElement(HistoricalQualityPanel,{rows,from:day,through:day});
    }
    const h=await mountInDom(React.createElement(Host));
    t.after(()=>h.dispose());
    const panel=h.document.querySelector('[aria-label="Historical machine quality"]');
    const originalFetch=globalThis.fetch;
    globalThis.fetch=async(url,options)=>({ok:true,json:async()=>JSON.parse(options.body).sources.map(s=>({
        siteId:s.siteId,machineId:s.machineId,from:day,through:day,scope:'machine-operation-counts',quantityUnit:'count',
        expectedOccurrences:1,qualifiedOccurrences:1,totalQuantity:100,goodQuantity:90,rejectedQuantity:10,quality:0.9,rejectionRate:0.1
    }))});
    try{
        await h.click(panel.querySelector('button'));
        assert.equal(panel.querySelectorAll('tbody tr').length,10);
        await h.click([...panel.querySelectorAll('button')].find(b=>b.getAttribute('aria-label')==='Next quality page'));
        assert.match(panel.textContent,/Page 2 of 2/);
        assert.match(panel.querySelector('tbody').textContent,/Quality machine 11/);
        await act(async()=>change(sources.slice(0,1)));
        assert.match(panel.textContent,/Page 1 of 1/);
        assert.equal(panel.querySelectorAll('tbody tr').length,1);
        assert.match(panel.querySelector('tbody').textContent,/Quality machine 1/);
        assert.equal(panel.querySelectorAll('[aria-label="quality pagination"] button').length,0);
        assert.match(panel.querySelector('[aria-label="quality pagination"]').textContent,/Showing 1–1 of 1/);
    }finally{globalThis.fetch=originalFetch;}
});

test('quality comparison preserves zero, unavailable and shared scale across pages',async t=>{
    const {HistoricalQualityPanel}=await vite.ssrLoadModule('/src/presentation/HistoricalQualityPanel.tsx');
    const day='2026-10-09';
    const sources=Array.from({length:11},(_,i)=>({...source,machineId:'33333333-3333-3333-3333-'+String(i+1).padStart(12,'0'),displayName:'Quality chart machine '+(i+1)}));
    const h=await mountInDom(React.createElement(HistoricalQualityPanel,{rows:sources.map(source=>({source,day})),from:day,through:day}));
    t.after(()=>h.dispose());
    const panel=h.document.querySelector('[aria-label="Historical machine quality"]');
    const originalFetch=globalThis.fetch;
    globalThis.fetch=async()=>({ok:true,json:async()=>sources.map((s,i)=>{
        const total=i===1?null:i===2?0:100;
        const rejected=total===null?null:i===0||i===2?0:i===10?80:10;
        const good=total===null?null:total-rejected;
        return {siteId:s.siteId,machineId:s.machineId,from:day,through:day,scope:'machine-operation-counts',quantityUnit:'count',
            expectedOccurrences:1,qualifiedOccurrences:total===null?0:1,totalQuantity:total,goodQuantity:good,rejectedQuantity:rejected,
            quality:total?good/total:null,rejectionRate:total?rejected/total:null};
    })});
    try{
        await h.click(panel.querySelector('button'));
        const chart=panel.querySelector('[aria-label="Historical quality comparison chart"]');
        const select=chart.querySelector('select');
        const choose=async metric=>act(async()=>{select.value=metric;select.dispatchEvent(new h.window.Event('change',{bubbles:true}));});
        const items=()=>chart.querySelectorAll('figure.range-single-day');
        assert.equal(items().length,10);
        assert.equal(items()[0].querySelector('meter').getAttribute('value'),'0');
        assert.match(items()[1].textContent,/Unavailable/);
        assert.equal(items()[1].querySelector('meter'),null);
        assert.equal(items()[2].querySelector('meter'),null);
        await choose('quality');
        assert.equal(items()[0].querySelector('meter').getAttribute('value'),'1');
        await choose('rejectedQuantity');
        assert.equal(items()[2].querySelector('meter').getAttribute('value'),'0');
        assert.ok([...chart.querySelectorAll('meter')].every(m=>m.getAttribute('max')==='80'));
        await h.click([...panel.querySelectorAll('button')].find(b=>b.getAttribute('aria-label')==='Next quality page'));
        assert.equal(items().length,1);
        assert.match(items()[0].textContent,/Quality chart machine 11/);
        assert.equal(items()[0].querySelector('meter').getAttribute('max'),'80');
        assert.equal(items()[0].querySelector('meter').getAttribute('value'),'80');
    }finally{globalThis.fetch=originalFetch;}
});

test('quality CSV preserves all rows, exact ratios, missing evidence and safe text',async()=>{
    const {exportQualityCsv}=await vite.ssrLoadModule('/src/presentation/HistoricalQualityPanel.tsx');
    const base={siteId:'=unsafe',machineId:'machine,"quoted"',from:'2026-10-09',through:'2026-10-09',
        scope:'machine-operation-counts',quantityUnit:'count',expectedOccurrences:1,qualifiedOccurrences:1,
        totalQuantity:3,goodQuantity:2,rejectedQuantity:1,quality:2/3,rejectionRate:1/3};
    const reports=Array.from({length:11},(_,i)=>({...base,machineId:i===0?base.machineId:'machine-'+i}));
    reports[1]={...reports[1],totalQuantity:0,goodQuantity:0,rejectedQuantity:0,quality:null,rejectionRate:null};
    reports[2]={...reports[2],qualifiedOccurrences:0,totalQuantity:null,goodQuantity:null,rejectedQuantity:null,quality:null,rejectionRate:null};
    const csv=exportQualityCsv(reports);
    assert.equal(csv.charCodeAt(0),0xfeff);
    const lines=csv.trimEnd().split('\r\n');
    assert.equal(lines.length,12);
    assert.ok(lines[0].includes('"Quality ratio","Rejection ratio"'));
    assert.ok(lines[1].startsWith('"\'=unsafe","machine,""quoted"""'));
    assert.ok(lines[1].endsWith('"qualified","3","2","1","'+String(2/3)+'","'+String(1/3)+'"'));
    assert.ok(lines[2].endsWith('"qualified","0","0","0","",""'));
    assert.ok(lines[3].endsWith('"unavailable","","","","",""'));
    assert.ok(lines[11].includes('"machine-10"'));
});

test('weighted OEE CSV preserves all rows, exact ratios, coverage and grouping identity',async()=>{
    const {exportOeeCsv}=await vite.ssrLoadModule('/src/presentation/HistoricalOeeComparison.tsx');
    const base={siteId:'site',machineId:'machine-0',from:'2026-10-09',through:'2026-10-09',
        scope:'selected-machines',expectedOccurrences:2,qualifiedOccurrences:2,
        availability:2/3,performance:1.25,quality:0,oee:0};
    const reports=Array.from({length:11},(_,i)=>({...base,machineId:'machine-'+i}));
    reports[1]={...reports[1],qualifiedOccurrences:1,availability:null,performance:null,quality:null,oee:null};
    const csv=exportOeeCsv(reports,'machines',()=> '=unsafe,"quoted"');
    assert.equal(csv.charCodeAt(0),0xfeff);
    const lines=csv.trimEnd().split('\r\n');
    assert.equal(lines.length,12);
    assert.ok(lines[1].startsWith('"machines","machine-0","site","\'=unsafe,""quoted"""'));
    assert.ok(lines[1].endsWith('"complete","'+String(2/3)+'","1.25","0","0"'));
    assert.ok(lines[2].endsWith('"incomplete","","","",""'));
    assert.ok(lines[11].includes('"machine-10"'));
    for(const level of ['days','productionLineId','departmentId','siteId','companyId']){
        const grouped={...base,siteId:'synthetic',productionLineId:'group-id',machineId:undefined};
        const row=exportOeeCsv([grouped],level,()=> 'Group').trimEnd().split('\r\n')[1];
        assert.ok(row.startsWith('"'+level+'","group-id","","Group"'));
    }
    const line=exportOeeCsv([{...base,productionLineId:'line-id'}],'lines',()=> 'Line').trimEnd().split('\r\n')[1];
    assert.ok(line.startsWith('"lines","line-id","site","Line"'));
});

test('single-day trends show qualified ratios compactly without plotting missing or out-of-range values', async t => {
    const r = runtime();
    r.reportingClient.queryProductionDayMetrics = async () => ({items: [{...item, metricKey: 'oee'}, {...item, metricKey: 'performance', value: '3.75'}], continuationToken: null});
    const h = await mountInDom(React.createElement(App, {runtime: r}), 'http://factory-dashboard/reports/range');
    t.after(() => h.dispose());
    const inputs = h.document.querySelectorAll('input[type=date]');
    await h.changeInput(inputs[0], '2026-10-09'); await h.changeInput(inputs[1], '2026-10-09'); await h.submit(inputs[0].form);
    const focus = h.document.querySelector('select[aria-label="Trend chart focus"]');
    await act(async () => { focus.value = 'all'; focus.dispatchEvent(new h.window.Event('change', {bubbles: true})); });
    assert.equal(h.document.querySelectorAll('.range-single-day').length, 2);
    assert.equal(h.document.querySelectorAll('.range-single-day progress').length, 1);
    assert.match(h.document.querySelector('[aria-label="Range overview"]').parentElement.textContent, /375%/);
    assert.ok(h.document.querySelector('.range-trend-empty'));
    assert.equal(h.document.querySelectorAll('.range-trend-source svg').length, 0);
});


test('range automatically loads reports sequentially and reuses settled attempts until selection changes', async t => {
    const h = await mountInDom(React.createElement(App, {runtime: runtime()}), 'http://factory-dashboard/reports/range');
    t.after(() => h.dispose());
    const originalFetch = globalThis.fetch;
    const calls = [];
    globalThis.fetch = (url, options) => new Promise(resolve => calls.push({url, options, resolve}));
    try {
        const inputs = h.document.querySelectorAll('input[type=date]');
        await h.changeInput(inputs[0], '2026-10-09');
        await h.changeInput(inputs[1], '2026-10-09');
        await h.submit(inputs[0].form);
        const tab = name => h.click([...h.document.querySelector('[aria-label="Date-range report sections"]').querySelectorAll('button')].find(b => b.textContent === name));
        assert.equal(calls.length, 0);
        await tab('OEE');
        assert.equal(calls.length, 1);
        assert.match(calls[0].url, /historical-selected\/query$/);
        await act(async () => calls[0].resolve({ok:false,status:409}));
        assert.equal(calls.length, 2);
        assert.match(calls[1].url, /historical-factories\/query$/);
        await tab('Quality');
        assert.equal(calls.length, 2);
        await act(async () => calls[1].resolve({ok:false,status:409}));
        assert.equal(calls.length, 3);
        assert.match(calls[2].url, /historical-machine-quality\/query$/);
        await act(async () => calls[2].resolve({ok:false,status:409}));
        await tab('OEE'); await tab('Quality');
        assert.equal(calls.length, 3);
        await tab('Downtime');
        assert.match(calls[3].url, /availability-loss\/query$/);
        await act(async () => calls[3].resolve({ok:false,status:409}));
        assert.match(calls[4].url, /downtime\/query$/);
        await h.changeInput(inputs[1], '2026-10-10');
        assert.equal(calls[4].options.signal.aborted, true);
        await h.submit(inputs[0].form);
        await tab('Quality');
        assert.equal(calls.length, 6);
        await act(async () => calls[5].resolve({ok:false,status:409}));
    } finally { globalThis.fetch = originalFetch; }
});
