import test from 'node:test';
import assert from 'node:assert/strict';
import { productionReason, productionPages } from '../src/presentation/production-report-formatting.ts';
test('production reasons preserve unknown evidence and explain known gaps', () => {
  assert.equal(productionReason('TargetMissing'), 'Production target not set');
  assert.equal(productionReason('QuantityUnitMismatch'), 'Quantity units are missing or incompatible');
  assert.equal(productionReason('FutureReason'), 'FutureReason');
});
test('pagination windows stay bounded and include the current page', () => {
  assert.deepEqual(productionPages(0, 1), [0]);
  assert.deepEqual(productionPages(0, 10), [0,1,2,3,4]);
  assert.deepEqual(productionPages(5, 10), [3,4,5,6,7]);
  assert.deepEqual(productionPages(9, 10), [5,6,7,8,9]);
});
