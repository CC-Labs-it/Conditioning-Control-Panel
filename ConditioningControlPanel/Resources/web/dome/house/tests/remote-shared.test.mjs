// Lane DESCENT-PANIC (2026-12-11): the house hears the CCP app on the SAME rules as the Descent. dome/house/remote.js
// re-exports them from dtrh/engine/xr/remote.js; the house contract's lists stay the route's lists.
import test from 'node:test';
import assert from 'node:assert/strict';
import * as house from '../remote.js';
import * as kit from '../../../dtrh/engine/xr/remote.js';
import { SESSIONS, DIFFICULTIES } from '../contract.js';

test('one rule set: the house re-exports the headset kit rules, the very same functions', () => {
  for (const k of ['REMOTE', 'INTENT_MODES', 'STOP_REASONS', 'intentUrl', 'backoffMs', 'retryAfterMs', 'readLiveBridge', 'readIntent', 'intentAction', 'createRemote']) {
    assert.equal(house[k], kit[k], k);
  }
});

test("the contract's session shows and difficulties are the route's lists readIntent checks", () => {
  assert.deepEqual([...SESSIONS], [...kit.INTENT_SHOWS]);
  assert.deepEqual([...DIFFICULTIES], [...kit.INTENT_DIFFICULTIES]);
});
