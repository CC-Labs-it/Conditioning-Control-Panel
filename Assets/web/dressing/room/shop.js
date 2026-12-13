// The dressing room's shop (owner picks 2026-12-10, ccp-avatar BRIEF-SHOP-LANES.md). Which of her pieces and hairstyles
// are sold comes from ./items.json (anything not listed there is free); prices, what the account owns, its Sparkles and
// whether it is Prime come from the shop's state, read through the host (the Prize Counter's relay, request frames as the
// counter page sends them). Trying a piece on never needs it owned; keeping it does, and the room saves only what the
// account owns. A buy is one request per piece with an idem kept for the page's life, so a second press or a retry
// replays the receipt instead of paying twice.
//
// Host frames: out { type:'request', reqId, op:'shop-state'|'shop-buy'|'shop-goal', body, idem } and { type:'wallet', sp } after a
// receipt; in { type:'reply', reqId, body }.

const TAB = 'av3d';
const PRICE = { S: 120, M: 360, L: 730, XL: 2540 };

export function createShop(host) {
  const sold = new Map();          // room id ('w:zara_top', 'h:lyra') -> { shopId, grant, tier, prime, label }
  const labels = new Map();        // room id -> our own name, for sold and free items
  const setLabels = new Map();     // wear set id -> our own name
  const rows = new Map();          // shopId -> { priceSp, sale, needs, owned }
  const owned = new Set();         // grants
  const idems = new Map();         // shopId -> idem
  const waiting = new Map();       // reqId -> resolve
  const listeners = new Set();
  // goal: the account's ONE "saving for" row, the same list the Prize Counter shows (server /v2/shop/goal). undefined =
  // the host sent none (no saving-for here), null = nothing picked, else a shop id (any row, hers or the counter's).
  let state = { known: false, signedIn: true, prime: false, sp: null, catalogVersion: null, week: null, reason: null, goal: undefined };
  let n = 0;

  const post = (m) => { try { host?.postMessage(m); } catch { /* host gone */ } };
  host?.addEventListener('message', (e) => {
    const m = e.data;
    if (!m || m.type !== 'reply' || !waiting.has(m.reqId)) return;
    const done = waiting.get(m.reqId);
    waiting.delete(m.reqId);
    done(m.body || { ok: false, reason: 'offline' });
  });
  function request(op, body, idem) {
    if (!host) return Promise.resolve({ ok: false, reason: 'offline' });
    const reqId = 'r' + (++n) + '-' + Date.now().toString(36);
    return new Promise((resolve) => {
      waiting.set(reqId, resolve);
      setTimeout(() => { if (waiting.has(reqId)) { waiting.delete(reqId); resolve({ ok: false, reason: 'offline' }); } }, 16000);
      post({ type: 'request', reqId, op, body: body || null, idem: idem || null });
    });
  }
  const changed = () => { for (const f of listeners) { try { f(); } catch (e) { console.warn(e); } } };

  async function loadCatalogue() {
    try {
      const r = await fetch(new URL('./items.json', import.meta.url), { cache: 'no-store' });
      const j = r.ok ? await r.json() : null;
      if (!j || j.rev !== 1) return;
      for (const [kind, pre] of [['wear', 'w:'], ['hair', 'h:']]) {
        for (const it of j[kind] || []) {
          const shopId = `av3d.${kind}.${String(it.id).replace(/_/g, '-')}`;
          sold.set(pre + it.id, { shopId, grant: 'cos.' + shopId, tier: it.tier, prime: !!it.prime, label: it.label });
          if (it.label) labels.set(pre + it.id, it.label);
        }
      }
      for (const [id, l] of Object.entries(j.freeLabels || {})) labels.set(id, l);
      for (const [id, l] of Object.entries(j.setLabels || {})) setLabels.set(id, l);
    } catch (e) { console.warn('[shop] no catalogue', e); }
  }

  function adopt(body) {
    if (!body || typeof body !== 'object') return;
    if (Array.isArray(body.prizes?.grants)) { owned.clear(); for (const g of body.prizes.grants) owned.add(g); }
    if (Number.isInteger(body.sp)) state.sp = body.sp;
    if ('goal' in body) state.goal = typeof body.goal === 'string' ? body.goal : null;
    if (Array.isArray(body.tabs)) {
      state.known = true; state.signedIn = true; state.reason = null;
      if (Number.isInteger(body.tier)) state.prime = body.tier >= 2;
      if (body.catalogVersion != null) state.catalogVersion = body.catalogVersion;
      if (body.week != null) state.week = body.week;
      rows.clear();
      const tab = body.tabs.find((t) => t && t.id === TAB);
      for (const sh of tab?.shelves || []) for (const r of sh.rows || []) {
        if (!r || typeof r.id !== 'string') continue;
        rows.set(r.id, { priceSp: r.priceSp | 0, sale: r.sale || 'on', needs: r.needs || null, owned: !!r.owned });
        if (r.owned) for (const g of r.grants || []) owned.add(g);
      }
    }
  }

  /** Read the shop again (on every open and after a refused buy that says the catalogue moved). */
  async function refresh() {
    const body = await request('shop-state');
    if (body && body.ok !== false) adopt(body);
    else {
      state.reason = body?.reason || 'offline';
      if (state.reason === 'signed_out') state.signedIn = false;
    }
    changed();
    return body;
  }

  const item = (id) => sold.get(id) || null;
  /** True when the account may keep `id` on her: free or owned. While the shop has not answered (slow, or offline) nothing
   * is taken off her, so an outage never strips what she owns; signed out, only the free pieces stay. */
  const mayKeep = (id) => { const it = item(id); return !it || owned.has(it.grant) || (!state.known && state.signedIn); };
  /** True when the card shows a lock and a price: sold, not owned, and the shop has answered. */
  const locked = (id) => { const it = item(id); return !!it && !owned.has(it.grant) && (state.known || !state.signedIn); };
  const isSold = (id) => !!item(id);
  const isOwned = (id) => { const it = item(id); return !it || owned.has(it.grant); };
  const priceOf = (id) => { const it = item(id); if (!it) return 0; return rows.get(it.shopId)?.priceSp || PRICE[it.tier] || 0; };
  const primeOnly = (id) => !!item(id)?.prime;
  const canBuy = (id) => { const it = item(id); if (!it || owned.has(it.grant)) return false; const r = rows.get(it.shopId); return !!r && r.sale === 'on' && (!it.prime || state.prime); };

  /** Buy one piece at the price the player saw. Answers { ok, reason }. */
  async function buy(id, seenPrice) {
    const it = item(id);
    if (!it) return { ok: true };
    if (owned.has(it.grant)) return { ok: true };
    if (!state.known) await refresh();
    if (!state.signedIn) return { ok: false, reason: 'signed_out' };
    if (priceOf(id) !== seenPrice) return { ok: false, reason: 'changed' };
    if (!idems.has(it.shopId)) idems.set(it.shopId, crypto.randomUUID ? crypto.randomUUID() : 'i' + Date.now() + Math.random().toString(36).slice(2));
    const body = await request('shop-buy', { itemId: it.shopId, catalogVersion: state.catalogVersion, week: state.week }, idems.get(it.shopId));
    if (body?.ok) {
      owned.add(it.grant);
      adopt({ prizes: body.prizes, sp: body.sp });
      if (state.goal === it.shopId) state.goal = null;   // the server clears a goal its buy reaches
      if (Number.isInteger(body.sp)) post({ type: 'wallet', sp: body.sp });
      changed();
      return { ok: true };
    }
    const reason = body?.reason || 'offline';
    if (reason === 'owned') { adopt({ prizes: body.prizes }); owned.add(it.grant); changed(); return { ok: true }; }
    if (body?.state) adopt(body.state);
    if (Number.isInteger(body?.sp)) state.sp = body.sp;
    if (reason === 'catalog_changed' || reason === 'stock_changed') await refresh();
    changed();
    return { ok: false, reason };
  }

  /** Put one piece on the account's saving-for list (the Prize Counter's own goal; it replaces whatever was there), or
   * clear it with null. The answer is the whole fresh state. Answers { ok, reason }. */
  async function saveFor(id) {
    const it = id == null ? null : item(id);
    if (id != null && !it) return { ok: false, reason: 'unknown_item' };
    const body = await request('shop-goal', { itemId: it ? it.shopId : null });
    if (body && body.ok !== false) { adopt(body); if (!('goal' in body)) state.goal = it ? it.shopId : null; changed(); return { ok: true }; }
    changed();
    return { ok: false, reason: body?.reason || 'offline' };
  }
  /** The room id the account is saving for, when it is one of her pieces; null otherwise. */
  const goalId = () => { if (typeof state.goal !== 'string') return null; for (const [rid, it] of sold) if (it.shopId === state.goal) return rid; return null; };

  /** Buy several in order; stops at the first refusal. */
  async function buyAll(ids) {
    for (const id of ids) {
      const r = await buy(id, priceOf(id));
      if (!r.ok) return { ...r, id };
    }
    return { ok: true };
  }

  return {
    ready: loadCatalogue(),
    refresh, buy, buyAll, item, isSold, isOwned, mayKeep, locked, priceOf, primeOnly, canBuy, saveFor, goalId,
    /** True when this host carries the saving-for list at all (the state body names a goal, even a null one). */
    get savesFor() { return state.goal !== undefined; },
    /** True when the account's saving-for goal is some other row (the counter's or another of hers). */
    get goalElsewhere() { return typeof state.goal === 'string' && goalId() === null; },
    label: (id) => labels.get(id) || null,
    setLabel: (id) => setLabels.get(id) || null,
    get prime() { return state.prime; },
    get sp() { return state.sp; },
    get signedIn() { return state.signedIn; },
    get known() { return state.known; },
    get reason() { return state.reason; },
    onChange: (f) => { listeners.add(f); return () => listeners.delete(f); },
  };
}

/** What a refusal tells the player, in plain words. */
export function refusalText(reason) {
  switch (reason) {
    case 'insufficient': return 'Not enough Sparkles for that yet.';
    case 'needs_prime': return 'That piece is for Prime members.';
    case 'signed_out': return 'Sign in to buy her clothes.';
    case 'changed': case 'catalog_changed': case 'stock_changed': return 'The price changed. Check it and try again.';
    case 'unavailable': case 'not_in_stock': return 'That piece is not on sale right now.';
    case 'busy': case 'too_fast': return 'One moment, then try again.';
    default: return 'The shop did not answer. Try again in a moment.';
  }
}
