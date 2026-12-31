// A head piece with a second placement for some hairstyles (2026-12-15): a hat sits low on hair that lies flat and
// higher, tilted back, over a bun. The file is built for the first placement; each row of the piece's `byHair` list in
// build/wear/index.json names hairstyles and the move from the built placement to theirs, a column-major 4x4 in her
// bind space (three.js Matrix4.fromArray order). The add-ons apply it to the piece's vertices when the hair changes, so
// the dressing room, the viewer and the tube bake all wear the same placement. No three.js here: node tests read it.

export const OWN_HAIR = 'own';

/** The move for `entry` on hairstyle `hairId` (null or 'own' is her own updo), or null for the built placement. */
export function placementFor(entry, hairId) {
  const h = hairId || OWN_HAIR;
  for (const row of entry?.byHair || []) {
    if (Array.isArray(row?.hair) && row.hair.includes(h) && Array.isArray(row.matrix) && row.matrix.length === 16) return row.matrix;
  }
  return null;
}

/** A stable key for a move (null for the built placement), to skip work when the hair changes and the move does not. */
export const placementKey = (m) => (m ? m.join(',') : '');

/** One point through a column-major 4x4: [x, y, z] in, [x, y, z] out. */
export function movePoint(m, [x, y, z]) {
  return [
    m[0] * x + m[4] * y + m[8] * z + m[12],
    m[1] * x + m[5] * y + m[9] * z + m[13],
    m[2] * x + m[6] * y + m[10] * z + m[14],
  ];
}
