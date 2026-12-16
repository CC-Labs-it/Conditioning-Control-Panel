/* ui/mood-pick.js - the Mood Ring's start card (owner 2026-12-01). With the Renewal star Mood Ring (pay_3) owned, a new
 * run opens on "Today you feel like this": two different moods (sim/moods.js rollMoods), each with its emoji, name and
 * what line, plus "No mood". It is a plain ui/cards.js card, the same on every layout. Pure: it returns the card spec. */

import { MOOD_CARD } from '../data/content/combos.js';
import { BY_ID } from '../data/items.js';

/** The short name a mood goes by on the card and the badge: the tile name without its "Mood: " prefix. */
export const moodName = (id) => (BY_ID[id]?.name || id).replace(/^Mood:\s*/, '');

/** The card spec for cards.open. ids: the two offered moods. onPick(id | null): null is "No mood". doc builds the lines. */
export function moodPickSpec({ ids, onPick, doc = null, brand = (s) => s }) {
  const choice = (id) => ({ label: `${BY_ID[id].emoji} ${moodName(id)}`, onPress: () => onPick(id) });
  let node = null;
  if (doc) {
    node = doc.createElement('div');
    node.className = 'mood-pick';
    for (const id of ids) {
      const p = doc.createElement('p');
      p.textContent = brand(`${BY_ID[id].emoji} ${moodName(id)}: ${BY_ID[id].what}`);
      node.appendChild(p);
    }
  }
  return {
    title: MOOD_CARD.title,
    node,
    guard: true,
    buttons: [...ids.map(choice), { label: MOOD_CARD.none, onPress: () => onPick(null) }],
  };
}
