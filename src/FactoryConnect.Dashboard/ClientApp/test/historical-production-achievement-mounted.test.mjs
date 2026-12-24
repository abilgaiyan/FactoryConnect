import assert from 'node:assert/strict';
import { after, test } from 'node:test';
import { fileURLToPath } from 'node:url';
import React, { act } from 'react';
import { createServer } from 'vite';
import { mountInDom } from './dom-test-harness.mjs';
const vite = await createServer({root:fileURLToPath(new URL('../',import.meta.url)),server:{middlewareMode:true},appType:'custom',logLevel:'silent'});
const { HistoricalProductionAchievementChart, HistoricalOrganizationProduction, HistoricalProductionPanel } = await vite.ssrLoadModule('/src/presentation/HistoricalProductionPanel.tsx');
after(()=>vite.close());

function machineDay(machineId, day, planned, accepted,
    unit = "pieces") {
  return {
    machineId,
    businessDate: day,
    rosterStatus: "scheduled",
    occurrences: [],
    result: {
      status: "calculated",
      reason: null,
      quantityUnit: unit,
      plannedQuantity: planned,
      acceptedQuantity: String(accepted),
      shortfall: Math.max(0, planned - accepted),
      attainmentPercent: accepted / planned * 100,
      scheduledOccurrences: 1,
      qualifiedOccurrences: 1,
    },
  };
}

function missingDay(machineId, day) {
  return {
    machineId,
    businessDate: day,
    rosterStatus: "missing",
    occurrences: [],
    result: {
      status: "unavailable",
      reason: "MissingRosterCoverage",
    },
  };
}

function unavailableReport(request) {
  const result = {
    status: "unavailable",
    reason: "MissingRosterCoverage",
  };

  return {
    fromInclusive: request.fromInclusive,
    throughInclusive: request.throughInclusive,
    expectedDays: 1,
    coveredDays: 0,
    qualifiedDays: 0,
    expectedMachineDays: request.sources.length,
    coveredMachineDays: 0,
    unscheduledMachineDays: 0,
    machineDays: request.sources.map(source =>
      missingDay(source.machineId, request.fromInclusive)),
    daily: [{
      businessDate: request.fromInclusive,
      result,
    }],
    total: result,
  };
}

function organizationReport(entries, total) {
  return {
    machineDays: new Map(entries),
    expectedMachineDays: entries.reduce(
      (count, [, days]) => count + days.length, 0),
    total,
  };
}

test('achievement chart preserves over-target, zero and missing evidence on shared scale',async t=>{
  const daily = [
    {day:'2026-11-01',result:{state:'calculated',percent:150}},
    {day:'2026-11-02',result:{state:'calculated',percent:0}},
    {day:'2026-11-03',result:{state:'unavailable',reason:'MissingRosterCoverage'}}
  ];
  const h = await mountInDom(React.createElement(HistoricalProductionAchievementChart,{daily}));
  t.after(()=>h.dispose());
  const chart=h.document.querySelector('[aria-label="Historical production achievement chart"]');
  assert.match(chart.textContent,/150.00%/);
  assert.match(chart.textContent,/Unavailable: MissingRosterCoverage/);
  const meters=[...chart.querySelectorAll('meter')];
  assert.equal(meters.length,2);
  assert.deepEqual(meters.map(m=>m.getAttribute('value')),['150','0']);
  assert.ok(meters.every(m=>m.getAttribute('max')==='150'));
  assert.equal(chart.querySelectorAll('li')[2].querySelector('meter'),null);
});

test('organization comparison weights quantities and isolates missing roster coverage',async t=>{
  const org={companyId:'company',companyName:'Company',siteId:'plant',siteName:'Plant',
    departmentId:'dept',departmentName:'Department',productionLineId:'line',lineName:'Line'};
  const sources=[
    {machineId:'a',displayName:'Machine A',organization:org},
    {machineId:'b',displayName:'Machine B',organization:org},
    {machineId:'c',displayName:'Machine C',organization:{...org,productionLineId:'line-c',lineName:'Line C'}}
  ];
  const day='2026-11-01';
  const report=organizationReport([
    ['a',[machineDay('a',day,100,100)]],
    ['b',[machineDay('b',day,900,450)]],
    ['c',[missingDay('c',day)]],
  ],{state:'unavailable',reason:'MissingRosterCoverage'});
  const h=await mountInDom(React.createElement(HistoricalOrganizationProduction,{sources,report,from:day,through:day}));
  t.after(()=>h.dispose());
  const panel=h.document.querySelector('[aria-label="Historical organization production comparison"]');
  const select=panel.querySelector('select');
  const choose=async level=>act(async()=>{select.value=level;select.dispatchEvent(new h.window.Event('change',{bubbles:true}));});
  assert.equal(panel.querySelectorAll('tbody tr').length,3);
  assert.equal(panel.querySelectorAll('tbody meter').length,2);
  const shortfall=panel.querySelector('[aria-label="Production shortfall comparison"]');
  const meters=[...shortfall.querySelectorAll('meter')];
  assert.deepEqual(meters.map(m=>m.getAttribute('value')),['0','450']);
  assert.ok(meters.every(m=>m.getAttribute('max')==='450'));
  assert.match(shortfall.querySelectorAll('li')[2].textContent,/Unavailable: MissingRosterCoverage/);
  assert.equal(shortfall.querySelectorAll('li')[2].querySelector('meter'),null);
  await choose('productionLineId');
  assert.equal(shortfall.querySelectorAll('meter').length,1);
  assert.equal(shortfall.querySelector('meter').getAttribute('value'),'450');
  const rows=panel.querySelectorAll('tbody tr');
  assert.equal(rows.length,2);
  assert.match(rows[0].textContent,/1000 pieces/);
  assert.match(rows[0].textContent,/550 pieces/);
  assert.match(rows[0].textContent,/55.00%/);
  assert.match(rows[1].textContent,/MissingRosterCoverage/);
  assert.equal(rows[1].querySelector('meter'),null);
  for(const level of ['departmentId','siteId','companyId']){
    await choose(level);
    assert.equal(panel.querySelectorAll('tbody tr').length,1);
    assert.match(panel.querySelector('tbody').textContent,/MissingRosterCoverage/);
    assert.equal(panel.querySelectorAll('meter').length,0);
  }
});

test('historical panel invalidates previous results when selection becomes empty',async t=>{
  const day='2026-11-01';
  const source={machineId:'a',processorId:'processor',siteId:'legacy-site',displayName:'Machine A'};
  const calls=[];
  const client={queryHistoricalProduction:async(request,options)=>{
    calls.push({request,options});
    return unavailableReport(request);
  }};
  let change;
  function Host(){
    const [rows,setRows]=React.useState([{source,day}]);
    change=setRows;
    return React.createElement(HistoricalProductionPanel,{rows,from:day,through:day,client});
  }
  const h=await mountInDom(React.createElement(Host));
  t.after(()=>h.dispose());
  const panel=h.document.querySelector('[aria-label="Historical production report"]');
  await h.click(panel.querySelector('button'));
  assert.equal(calls.length,1);
  await act(async()=>change([]));
  assert.equal(panel.querySelector('button').disabled,true);
  assert.equal(panel.querySelector('[aria-label="Historical production achievement chart"]'),null);
  assert.doesNotMatch(panel.textContent,/Loading historical production/);
  assert.doesNotMatch(panel.textContent,/Roster coverage:/);
  assert.equal(panel.querySelector('[role=alert]'),null);
});

test('missing organization metadata never hides machine comparison or invents groups',async t=>{
  const day='2026-11-01';
  const sources=[{machineId:'a',displayName:'Machine A'}];
  const report=organizationReport([
    ['a',[machineDay('a',day,100,75)]],
  ],{
    state:'calculated',
    quantityUnit:'pieces',
    planned:100,
    accepted:'75',
    acceptedChartValue:75,
    shortfall:25,
    percent:75,
  });
  const h=await mountInDom(React.createElement(HistoricalOrganizationProduction,{sources,report,from:day,through:day}));
  t.after(()=>h.dispose());
  const panel=h.document.querySelector('[aria-label="Historical organization production comparison"]');
  const select=panel.querySelector('select');
  const choose=async level=>act(async()=>{select.value=level;select.dispatchEvent(new h.window.Event('change',{bubbles:true}));});
  assert.match(panel.querySelector('tbody').textContent,/75.00%/);
  for(const level of ['productionLineId','departmentId','siteId','companyId']){
    await choose(level);
    assert.match(panel.textContent,/Organization metadata is required/);
    assert.equal(panel.querySelectorAll('tbody tr').length,0);
    assert.equal(panel.querySelectorAll('meter').length,0);
  }
  await choose('machine');
  assert.match(panel.querySelector('tbody').textContent,/75.00%/);
});

test('mixed quantity units withhold organization totals while preserving machine results',async t=>{
  const day='2026-11-01';
  const org={companyId:'company',companyName:'Company',siteId:'plant',siteName:'Plant',
    departmentId:'dept',departmentName:'Department',productionLineId:'line',lineName:'Line'};
  const sources=['a','b'].map(machineId=>({machineId,displayName:machineId,organization:org}));
  const report=organizationReport([
    ['a',[machineDay('a',day,100,50,'pieces')]],
    ['b',[machineDay('b',day,100,50,'kg')]],
  ],{state:'unavailable',reason:'QuantityUnitMismatch'});
  const h=await mountInDom(React.createElement(HistoricalOrganizationProduction,{sources,report,from:day,through:day}));
  t.after(()=>h.dispose());
  const panel=h.document.querySelector('[aria-label="Historical organization production comparison"]');
  assert.equal(panel.querySelectorAll('tbody meter').length,2);
  const shortfall=panel.querySelector('[aria-label="Production shortfall comparison"]');
  assert.match(shortfall.textContent,/quantity units differ/);
  assert.equal(shortfall.querySelectorAll('meter').length,0);
  assert.match(shortfall.textContent,/50 pieces/);
  assert.match(shortfall.textContent,/50 kg/);
  assert.match(panel.querySelector('tbody').textContent,/100 pieces/);
  assert.match(panel.querySelector('tbody').textContent,/100 kg/);
  const select=panel.querySelector('select');
  for(const level of ['productionLineId','departmentId','siteId','companyId']){
    await act(async()=>{select.value=level;select.dispatchEvent(new h.window.Event('change',{bubbles:true}));});
    // Mixed quantity units must not be combined.
    assert.match(panel.querySelector('tbody').textContent,/QuantityUnitMismatch/);
    assert.equal(panel.querySelectorAll('meter').length,0);
  }
});

test('date changes abort historical reads and ignore late errors from old selection',async t=>{
  const first='2026-11-01', second='2026-11-02';
  const source={machineId:'a',processorId:'processor',siteId:'legacy-site',displayName:'Machine A'};
  const calls=[];
  const client={queryHistoricalProduction:(request,options)=>new Promise((resolve,reject)=>{
    calls.push({request,options,resolve,reject});
  })};
  let change;
  function Host(){
    const [day,setDay]=React.useState(first);
    change=setDay;
    return React.createElement(HistoricalProductionPanel,{rows:[{source,day}],from:day,through:day,client});
  }
  const h=await mountInDom(React.createElement(Host));
  t.after(()=>h.dispose());
  const panel=h.document.querySelector('[aria-label="Historical production report"]');
  await h.click(panel.querySelector('button'));
  assert.equal(calls.length,1);
  await act(async()=>change(second));
  assert.equal(calls.length,2);
  assert.equal(calls[0].options.signal.aborted,true);
  await act(async()=>calls[1].resolve(unavailableReport(calls[1].request)));
  assert.match(panel.textContent,/Roster coverage:/);
  const current=panel.textContent;
  await act(async()=>calls[0].reject(new Error('Obsolete request')));
  assert.equal(panel.textContent,current);
  assert.equal(panel.querySelector('[role=alert]'),null);
});

test('production CSV preserves exact achievement, units and unavailable reasons',async()=>{
  const {exportProductionCsv}=await vite.ssrLoadModule('/src/presentation/HistoricalProductionPanel.tsx');
  const rows=[
    {id:'a',label:'=unsafe,"quoted"',result:{state:'calculated',quantityUnit:'pieces',planned:3,accepted:4,shortfall:0,percent:4/3*100}},
    {id:'b',label:'Machine B',result:{state:'calculated',quantityUnit:'kg',planned:10,accepted:0,shortfall:10,percent:0}},
    {id:'c',label:'Machine C',result:{state:'unavailable',reason:'MissingRosterCoverage'}}
  ];
  const csv=exportProductionCsv(rows,'machine','2026-11-01','2026-11-03');
  assert.equal(csv.charCodeAt(0),0xfeff);
  const lines=csv.trimEnd().split('\r\n');
  assert.equal(lines.length,4);
  assert.ok(lines[1].includes('"\'=unsafe,""quoted"""'));
  assert.ok(lines[1].endsWith('"calculated","","pieces","3","4","0","'+String(4/3*100)+'"'));
  assert.ok(lines[2].endsWith('"calculated","","kg","10","0","10","0"'));
  assert.ok(lines[3].endsWith('"unavailable","MissingRosterCoverage","","","","",""'));
  assert.ok(lines.slice(1).every(line=>line.includes('"2026-11-01","2026-11-03","selected-machines"')));
});

test('achievement chart distinguishes unscheduled from unavailable',async t=>{
  const daily=[
    {day:'2026-11-01',result:{state:'unscheduled',reason:null}},
    {day:'2026-11-02',result:{
      state:'unavailable',reason:'MissingRosterCoverage'
    }},
    {day:'2026-11-03',result:{
      state:'calculated',percent:0
    }},
  ];

  const h=await mountInDom(
    React.createElement(HistoricalProductionAchievementChart,{daily})
  );

  t.after(()=>h.dispose());

  const chart=h.document.querySelector(
    '[aria-label="Historical production achievement chart"]'
  );

  const rows=chart.querySelectorAll('li');

  assert.match(rows[0].textContent,/Unscheduled/);
  assert.doesNotMatch(rows[0].textContent,/Unavailable/);
  assert.equal(rows[0].querySelector('meter'),null);

  assert.match(rows[1].textContent,/MissingRosterCoverage/);
  assert.equal(rows[1].querySelector('meter'),null);

  assert.match(rows[2].textContent,/0.00%/);
  assert.equal(rows[2].querySelector('meter').getAttribute('value'),'0');
});

test('CSV preserves large accepted integer strings and unscheduled status',async()=>{
  const {exportProductionCsv}=await vite.ssrLoadModule(
    '/src/presentation/HistoricalProductionPanel.tsx'
  );

  const rows=[
    {
      id:'a',label:'Machine A',
      result:{
        state:'calculated',
        quantityUnit:'pieces',
        planned:100,
        accepted:'9007199254740993',
        acceptedChartValue:null,
        shortfall:0,
        percent:9007199254740992,
      },
    },
    {
      id:'b',label:'Machine B',
      result:{state:'unscheduled',reason:null},
    },
  ];

  const csv=exportProductionCsv(
    rows,'machine','2026-11-01','2026-11-01'
  );

  const lines = csv.trimEnd().split('\r\n');
  const headers = lines[0].replace(/^\uFEFF/, '').split(',');
  const acceptedIndex = headers.indexOf('"Accepted"');

  assert.notEqual(acceptedIndex, -1);

  const calculatedRow = lines[1].split(',');

  assert.equal(
    calculatedRow[acceptedIndex],
    '"9007199254740993"',
  );

  assert.notEqual(
    calculatedRow[acceptedIndex],
    '"9007199254740992"',
  );
  assert.ok(csv.includes('"unscheduled","","","","","",""'));
});


test('production dashboard preserves exact totals and does not plot missing or incompatible quantities', async () => {
  const {HistoricalProductionSummary, HistoricalProductionQuantityChart} = await vite.ssrLoadModule('/src/presentation/HistoricalProductionPanel.tsx');
  const result = {state:'calculated',quantityUnit:'pieces',planned:100,accepted:'150',acceptedChartValue:150,shortfall:0,percent:150};
  const daily = [{day:'2026-11-01',result},{day:'2026-11-02',result:{state:'unavailable',reason:'IncompleteEvidence'}}];
  const h = await mountInDom(React.createElement(React.Fragment,null,
    React.createElement(HistoricalProductionSummary,{total:result}),
    React.createElement(HistoricalProductionQuantityChart,{daily})));
  try {
  assert.match(h.document.querySelector('[aria-label="Production period summary"]').textContent,/150.00%/);
  const chart = h.document.querySelector('[aria-label="Daily production quantity chart"]');
  assert.deepEqual([...chart.querySelectorAll('progress')].map(p=>p.getAttribute('value')),['100','150']);
  assert.ok([...chart.querySelectorAll('progress')].every(p=>p.getAttribute('max')==='150'));
  assert.match(chart.textContent,/IncompleteEvidence/);
  } finally {
    await h.dispose();
  }
  const mixed = await mountInDom(React.createElement(HistoricalProductionQuantityChart,{daily:[daily[0],{day:'2026-11-02',result:{...result,quantityUnit:'kg'}}]}));
  try {
  assert.equal(mixed.document.querySelectorAll('progress').length,0);
  assert.match(mixed.document.body.textContent,/quantity units differ/);
  } finally {
    await mixed.dispose();
  }
});
