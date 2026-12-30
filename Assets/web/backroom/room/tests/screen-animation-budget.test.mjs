import test from 'node:test';
import assert from 'node:assert/strict';
import {createScreenAnimationBudget, wallMediaPlan, wallMaxEdge} from '../screen-animation-budget.js';
test('Linux WebKit uses full wall pictures and stays within the visible animation budget', () => {
  const ua = 'Mozilla/5.0 (X11; Linux x86_64) AppleWebKit/605.1.15 Version/17.0 Safari/605.1.15';
  assert.deepEqual(wallMediaPlan(true, ua), { atlas: false, pictures: 8 });
  assert.deepEqual(wallMediaPlan(true, ua + ' Chrome/135.0'), { atlas: true, pictures: 16 });
  assert.deepEqual(wallMediaPlan(true, 'Windows AppleWebKit/537.36 Edg/136.0'), { atlas: true, pictures: 16 });
  assert.equal(wallMediaPlan(false, 'Windows').atlas, false);
});
test('wallMaxEdge raises desktop Full to 512 px and keeps mobile/Performance at 384 px', () => {
  assert.equal(wallMaxEdge(), 512);
  assert.equal(wallMaxEdge({ mobile: false, performance: false }), 512);
  assert.equal(wallMaxEdge({ mobile: true, performance: false }), 384);
  assert.equal(wallMaxEdge({ mobile: false, performance: true }), 384);
  assert.equal(wallMaxEdge({ mobile: true, performance: true }), 384);
});
test('Performance gives four visible pictures six batches per second without starving the others',()=>{
 const counts=Array(8).fill(0),sources=counts.map((_,i)=>({tick(){counts[i]++;return true;}})),tick=createScreenAnimationBudget();
 assert.equal(tick(sources,0,false,true),4);assert.deepEqual(counts,[1,1,1,1,0,0,0,0]);
 assert.equal(tick(sources,100,false,true),0);assert.equal(tick(sources,167,false,true),4);
 assert.deepEqual(counts,Array(8).fill(1));
});
test('Full preserves per-render batching and skips sources not ready',()=>{
 const seen=[],sources=[{tick(){return false;}},...Array.from({length:4},(_,i)=>({tick(){seen.push(i);return true;}}))],tick=createScreenAnimationBudget();
 assert.equal(tick(sources,0,false,false),4);assert.equal(tick(sources,17,false,false),4);assert.equal(seen.length,8);
});
