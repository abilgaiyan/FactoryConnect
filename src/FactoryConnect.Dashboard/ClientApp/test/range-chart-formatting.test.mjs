import test from 'node:test';
import assert from 'node:assert/strict';
import { rangeChartAxis, rangeChartLabel, rangeChartValue } from '../src/presentation/range-chart-formatting.ts';

test('ratio trend axes retain zero, full scale and above-target values', () => {
    assert.deepEqual(rangeChartAxis([.5], 'ratio'), [0, 1]);
    assert.deepEqual(rangeChartAxis([.2, .4], 'ratio'), [0, 1]);
    assert.deepEqual(rangeChartAxis([3.74620593], 'ratio'), [0, 3.74620593]);
    assert.deepEqual(rangeChartAxis([-2], 'other'), [-2, 0]);
});
test('chart labels are readable without changing exact evidence', () => {
    assert.equal(rangeChartValue(.73728852, 'ratio'), '73.73%');
    assert.equal(rangeChartValue(1, 'ratio'), '100%');
    assert.equal(rangeChartValue(0, 'ratio'), '0%');
    assert.equal(rangeChartLabel('utilization.elr', '1.0', 'ratio'), 'Utilization · 1.0 (%)');
});
