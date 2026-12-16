import assert from 'node:assert/strict';
import { after, test } from 'node:test';
import { fileURLToPath } from 'node:url';
import React, { act } from 'react';
import { createServer } from 'vite';
import { mountInDom } from './dom-test-harness.mjs';
const vite = await createServer({root:fileURLToPath(new URL('../',import.meta.url)),server:{middlewareMode:true},appType:'custom',logLevel:'silent'});
const { HistoricalProductionAchievementChart, HistoricalOrganizationProduction, HistoricalProductionPanel } = await vite.ssrLoadModule('/src/presentation/HistoricalProductionPanel.tsx');
after(()=>vite.close());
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
  const entry=(key,target,actual)=>[{day,rosterCovered:true,occurrences:[{occurrenceKey:key,quantityUnit:'pieces',
    result:{state:'calculated',target,acceptedActual:actual,percent:actual/target*100}}]}];
  const report={machineDays:new Map([['a',entry('a',100,100)],['b',entry('b',900,450)],['c',[{day,rosterCovered:false,occurrences:[]}]]])};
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
  const client={queryProductionDayShiftMetrics:async(request,options)=>{
    calls.push({request,options});
    return {items:[],continuationToken:null};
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
  assert.ok(calls.length>0);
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
  const report={machineDays:new Map([['a',[{day,rosterCovered:true,occurrences:[
    {occurrenceKey:'a',quantityUnit:'pieces',result:{state:'calculated',target:100,acceptedActual:75,percent:75}}
  ]}]]])};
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
  const entry=(key,quantityUnit)=>[{day,rosterCovered:true,occurrences:[
    {occurrenceKey:key,quantityUnit,result:{state:'calculated',target:100,acceptedActual:50,percent:50}}
  ]}];
  const report={machineDays:new Map([['a',entry('a','pieces')],['b',entry('b','kg')]])};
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
    // Mixed units within a day invalidate daily evidence before period aggregation.
    assert.match(panel.querySelector('tbody').textContent,/IncompleteDayEvidence/);
    assert.equal(panel.querySelectorAll('meter').length,0);
  }
});

test('date changes abort historical reads and ignore late errors from old selection',async t=>{
  const first='2026-11-01', second='2026-11-02';
  const source={machineId:'a',processorId:'processor',siteId:'legacy-site',displayName:'Machine A'};
  const calls=[];
  const client={queryProductionDayShiftMetrics:(request,options)=>new Promise((resolve,reject)=>{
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
  await act(async()=>calls[1].resolve({items:[],continuationToken:null}));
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
