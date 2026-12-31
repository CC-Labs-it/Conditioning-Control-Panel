/* Source preferences live separately from playback. Restoring a save does not reveal locked sounds. */
export function createMixer() {
  const hidden = new Set(), labels = new Map(), prefs = new Map(), listeners = new Set();
  const valid = (id) => typeof id === 'string' && id.length > 0 && id.length <= 128;
  const read = (id) => prefs.get(id) || { volume: 1, muted: false };
  const levels = () => [...labels].map(([id, label]) => ({ id, label, ...read(id) }));
  const sources = () => levels().filter(({ id }) => !hidden.has(id));
  const emit = () => { for (const fn of [...listeners]) fn(sources()); };
  function change(id, patch) {
    if (!valid(id)) return;
    const before = read(id), next = { ...before, ...patch };
    if (before.volume === next.volume && before.muted === next.muted) return;
    prefs.set(id, next);
    emit();
  }
  return {
    sources, levels,
    // A menu preview can use a saved level without revealing a locked sound in Options.
    setListed(id, listed) {
      if (!valid(id) || hidden.has(id) === !listed) return;
      if (listed) hidden.delete(id); else hidden.add(id);
      if (labels.has(id)) emit();
    },
    register(id, label) {
      if (!valid(id)) return;
      const next = typeof label === 'string' && label.trim() ? label.trim().slice(0, 120) : labels.get(id) || id;
      if (labels.get(id) === next) return;
      labels.set(id, next);
      emit();
    },
    /** A source offered no longer (the opening menu's radio when the menu goes): its row leaves the list before a run can
     *  show it, its saved level stays for the day the run plays it. */
    unregister(id) { hidden.delete(id); if (labels.delete(id)) emit(); },
    setVolume(id, volume) { if (Number.isFinite(volume)) change(id, { volume: Math.max(0, Math.min(1, volume)) }); },
    setMuted(id, muted) { change(id, { muted: !!muted }); },
    subscribe(fn) { listeners.add(fn); return () => listeners.delete(fn); },
    snapshot() { return Object.fromEntries([...prefs].map(([id, pref]) => [id, { ...pref }])); },
    restore(saved) {
      prefs.clear();
      if (saved && typeof saved === 'object' && !Array.isArray(saved)) {
        for (const [id, pref] of Object.entries(saved)) {
          if (!valid(id) || !pref || typeof pref !== 'object') continue;
          prefs.set(id, { volume: Number.isFinite(pref.volume) ? Math.max(0, Math.min(1, pref.volume)) : 1, muted: pref.muted === true });
        }
      }
      emit();
    },
  };
}
