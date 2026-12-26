import assert from 'node:assert/strict';
import { after, test } from 'node:test';
import { fileURLToPath } from 'node:url';
import React, { act } from 'react';
import { createServer } from 'vite';
import { mountInDom } from './dom-test-harness.mjs';

const vite = await createServer({root:fileURLToPath(new URL('../',import.meta.url)),server:{middlewareMode:true},appType:'custom',logLevel:'silent'});
const { ProductionDayShiftQualification, validateQualifiedDays } = await vite.ssrLoadModule('/src/presentation/ProductionDayShiftQualification.tsx');
after(()=>vite.close());

const day = '2026-11-17';
const source = {machineId:'moxa-001',siteId:'gajra',processorId:'projection',displayName:'MOXA-001'};
const complete = {machineId:source.machineId,siteId:source.siteId,from:day,through:day,scope:'selected-machines',
  expectedOccurrences:3,qualifiedOccurrences:3,availability:0.8,performance:0.5,quality:0.9,oee:0.36};
const partial = {...complete,qualifiedOccurrences:1,availability:null,performance:null,quality:null,oee:null};

test('rejects incomplete numeric OEE, foreign or duplicate identities, and wrong day',()=>{
  for(const value of [[{...partial,oee:0.0339}],[{...complete,from:'2026-11-16'}],
    [{...complete,machineId:'foreign'}],[complete,complete],[],[{...complete,expectedOccurrences:0}],
    [{...complete,quality:null}]]) {
    assert.throws(()=>validateQualifiedDays(value,day,[source]),/qualification/i);
  }
  assert.deepEqual(validateQualifiedDays([partial],day,[source]),[partial]);
  assert.deepEqual(validateQualifiedDays([complete],day,[source]),[complete]);
});

test('mounted daily qualification withholds a partial shift day, then displays a complete weighted result',async t=>{
  let rows=[partial];
  const calls=[];
  const fetchImplementation=async(url,options)=>{
    calls.push({url,body:JSON.parse(options.body),signal:options.signal});
    return {ok:true,json:async()=>rows};
  };
  let selectDay;
  function Host(){
    const [productionDay,setDay]=React.useState(day);
    selectDay=setDay;
    return React.createElement(ProductionDayShiftQualification,{productionDay,sources:[source],fetchImplementation});
  }
  const h=await mountInDom(React.createElement(Host));
  t.after(()=>h.dispose());
  const panel=h.container.querySelector('[aria-label="Production-day shift qualification"]');
  assert.equal(calls.length,0);
  await h.click(panel.querySelector('button'));
  assert.equal(calls.length,1);
  assert.equal(calls[0].url,'/api/reporting/v1/operational-metrics/historical-machines/query');
  assert.deepEqual(calls[0].body,{sources:[{machineId:source.machineId,processorId:source.processorId,siteId:source.siteId,businessDate:day}]});
  assert.match(panel.querySelector('tbody').textContent,/1 \/ 3.*Unavailable/);
  assert.doesNotMatch(panel.querySelector('tbody').textContent,/%/);
  rows=[complete];
  await h.click(panel.querySelector('button'));
  assert.match(panel.querySelector('tbody').textContent,/3 \/ 3.*36\.00%/);
  await act(async()=>selectDay('2026-11-18'));
  assert.equal(panel.querySelector('tbody'),null);
  assert.equal(calls[1].signal.aborted,true);
  await act(async()=>selectDay(day));
  assert.equal(panel.querySelector('tbody'),null);
});

test('missing roster is visible as unavailable, not zero or a complete day',async t=>{
  const h=await mountInDom(React.createElement(ProductionDayShiftQualification,{
    productionDay:day,sources:[source],fetchImplementation:async()=>({ok:false,status:409})
  }));
  t.after(()=>h.dispose());
  await h.click(h.container.querySelector('button'));
  assert.match(h.container.querySelector('[role=alert]').textContent,/OEE unavailable.*roster coverage/i);
  assert.equal(h.container.querySelector('tbody'),null);
});

test('authoritative empty roster is not scheduled, with no numeric OEE',async t=>{
  const empty={...partial,expectedOccurrences:0,qualifiedOccurrences:0};
  assert.deepEqual(validateQualifiedDays([empty],day,[source]),[empty]);
  assert.throws(()=>validateQualifiedDays([{...empty,oee:0}],day,[source]),/qualification/i);
  const h=await mountInDom(React.createElement(ProductionDayShiftQualification,{
    productionDay:day,sources:[source],fetchImplementation:async()=>({ok:true,json:async()=>[empty]})
  }));
  t.after(()=>h.dispose());
  await h.click(h.container.querySelector('button'));
  assert.match(h.container.querySelector('tbody').textContent,/0 \/ 0.*Not scheduled/);
  assert.doesNotMatch(h.container.querySelector('tbody').textContent,/%/);
});


test('completion-qualified action is separate and rejects roster-only responses',async t=>{
  let rows=[complete];
  const calls=[];
  const h=await mountInDom(React.createElement(ProductionDayShiftQualification,{
    productionDay:day,sources:[source],fetchImplementation:async(url,options)=>{
      calls.push({url,body:JSON.parse(options.body)});
      return {ok:true,json:async()=>rows};
    }
  }));
  t.after(()=>h.dispose());
  const panel=h.container.querySelector('[aria-label="Production-day shift qualification"]');
  const completionButton=()=>[...panel.querySelectorAll('button')].find(b=>b.textContent.includes('completion-qualified OEE'));
  await h.click(completionButton());
  assert.equal(calls[0].url,'/api/reporting/v1/operational-metrics/completion-qualified-machines/query');
  assert.equal(panel.querySelector('tbody'),null);
  assert.match(panel.querySelector('[role=alert]').textContent,/qualification/i);
  rows=[{...partial,scope:'selected-completed-machines'}];
  await h.click(completionButton());
  assert.match(panel.querySelector('tbody').textContent,/1 \/ 3.*completion or canonical shift evidence incomplete/);
  rows=[{...complete,scope:'selected-completed-machines'}];
  await h.click(completionButton());
  assert.match(panel.querySelector('thead').textContent,/Completion-qualified OEE/);
  assert.match(panel.querySelector('tbody').textContent,/3 \/ 3.*36\.00%/);
  rows=[complete];
  await h.click(panel.querySelector('button'));
  assert.match(panel.querySelector('thead').textContent,/Roster-qualified OEE/);
});

test('automatic qualification is lazy, sequential and reused on tab revisit',async t=>{
  const calls=[];
  let resolveRoster;
  let setVisible;
  const fetchImplementation=(url,options)=>{
    calls.push({url,body:JSON.parse(options.body)});
    if(url.includes('historical-machines')) return new Promise(resolve=>{resolveRoster=resolve;});
    return Promise.resolve({ok:true,json:async()=>[{...partial,scope:'selected-completed-machines'}]});
  };
  function Host(){
    const [visible,set]=React.useState(false);
    setVisible=set;
    return React.createElement(ProductionDayShiftQualification,{productionDay:day,sources:[source],autoLoad:visible,fetchImplementation});
  }
  const h=await mountInDom(React.createElement(Host));
  t.after(()=>h.dispose());
  assert.equal(calls.length,0);
  await act(async()=>setVisible(true));
  assert.equal(calls.length,1);
  assert.match(calls[0].url,/historical-machines/);
  await act(async()=>resolveRoster({ok:true,json:async()=>[partial]}));
  assert.equal(calls.length,2);
  assert.match(calls[1].url,/completion-qualified-machines/);
  assert.deepEqual(calls[0].body,calls[1].body);
  assert.match(h.container.querySelector('tbody').textContent,/1 \/ 3.*Unavailable/);
  await act(async()=>setVisible(false));
  await act(async()=>setVisible(true));
  assert.equal(calls.length,2);
});

test('automatic qualification stops on roster failure and retries only on user action',async t=>{
  const calls=[];
  let fail=true;
  const fetchImplementation=async url=>{
    calls.push(url);
    if(fail) return {ok:false,status:409};
    return {ok:true,json:async()=>[url.includes('historical-machines')?complete:{...complete,scope:'selected-completed-machines'}]};
  };
  const h=await mountInDom(React.createElement(ProductionDayShiftQualification,{productionDay:day,sources:[source],autoLoad:true,fetchImplementation}));
  t.after(()=>h.dispose());
  assert.equal(calls.length,1);
  assert.match(h.container.querySelector('[role=alert]').textContent,/roster coverage/);
  fail=false;
  await h.click(h.container.querySelector('button'));
  assert.equal(calls.length,3);
  assert.match(h.container.querySelector('tbody').textContent,/36\.00%/);
});

test('automatic qualification rejects a late response after scope changes',async t=>{
  const calls=[];
  let selectDay;
  const fetchImplementation=(url,options)=>new Promise(resolve=>calls.push({url,signal:options.signal,resolve}));
  function Host(){
    const [productionDay,setDay]=React.useState(day);
    selectDay=setDay;
    return React.createElement(ProductionDayShiftQualification,{productionDay,sources:[source],autoLoad:true,fetchImplementation});
  }
  const h=await mountInDom(React.createElement(Host));
  t.after(()=>h.dispose());
  assert.equal(calls.length,1);
  await act(async()=>selectDay('2026-11-18'));
  assert.equal(calls.length,2);
  assert.equal(calls[0].signal.aborted,true);
  await act(async()=>calls[0].resolve({ok:true,json:async()=>[complete]}));
  assert.equal(calls.length,2);
  assert.equal(h.container.querySelector('tbody'),null);
});
