import assert from 'node:assert/strict';
import { after, test } from 'node:test';
import { fileURLToPath } from 'node:url';
import React from 'react';
import { createServer } from 'vite';
import { mountInDom } from './dom-test-harness.mjs';
const vite = await createServer({root:fileURLToPath(new URL('../',import.meta.url)),server:{middlewareMode:true},appType:'custom',logLevel:'silent'});
const { HistoricalProductionAchievementChart } = await vite.ssrLoadModule('/src/presentation/HistoricalProductionPanel.tsx');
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
