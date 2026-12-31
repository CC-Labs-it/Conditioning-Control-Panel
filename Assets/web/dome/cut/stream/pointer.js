/* ============================================================================
 * dome/cut/stream/pointer.js - the flat page's mouse on the stream lane's
 * panels. In the headset the kit's session already sends each controller's
 * ray to a panel (panel.bindRays(xr)); on the flat page nothing does, so this
 * casts the mouse from the flat camera onto the panels it is given and calls
 * the same panel.onRay with the same phases (hover, down, up, leave), so the
 * trigger and the mouse press the very same buttons. A press that lands on
 * no button is not taken (the event goes on to the game). Inactive while a
 * session presents.
 * ==========================================================================*/

export function createFlatPointer({ THREE, canvas, camera, xr, panels }) {
  const ray = new THREE.Raycaster();
  const ndc = new THREE.Vector2();
  let over = null;          // the panel the mouse is over
  let captured = null;      // the panel that took a press
  const hits = [];
  const live = () => !(xr && xr.presenting);

  function pick(e) {
    const r = canvas.getBoundingClientRect();
    ndc.set(((e.clientX - r.left) / Math.max(1, r.width)) * 2 - 1, -((e.clientY - r.top) / Math.max(1, r.height)) * 2 + 1);
    const cam = camera();
    cam.updateMatrixWorld(true);
    ray.setFromCamera(ndc, cam);
    let best = null;
    for (const p of panels()) {
      if (!p || !p.mesh || !p.mesh.visible || !p.mesh.parent) continue;
      hits.length = 0;
      p.mesh.raycast(ray, hits);
      for (const h of hits) if (h.uv && (!best || h.distance < best.distance)) best = { panel: p, uv: h.uv.clone(), distance: h.distance };
    }
    return best;
  }
  const id = (e) => 9000 + (e.pointerId | 0);

  function move(e) {
    if (!live()) return;
    const hit = pick(e);
    if (over && (!hit || hit.panel !== over)) { over.onRay({ phase: 'leave', pointerId: id(e) }); over = null; }
    if (hit) { over = hit.panel; hit.panel.onRay({ phase: 'hover', uv: hit.uv, pointerId: id(e) }); }
    canvas.style.cursor = hit && hit.panel.widgetAt(hit.uv) && hit.panel.widgetAt(hit.uv).widget.interactive ? 'pointer' : '';
  }
  function down(e) {
    if (!live() || e.button !== 0) return;
    const hit = pick(e);
    if (hit && hit.panel.onRay({ phase: 'down', uv: hit.uv, pointerId: id(e) })) captured = hit.panel;
  }
  function up(e) {
    if (!captured) return;
    const hit = pick(e);
    const p = captured;
    captured = null;
    p.onRay({ phase: 'up', uv: hit && hit.panel === p ? hit.uv : null, pointerId: id(e) });
  }
  canvas.addEventListener('pointermove', move);
  canvas.addEventListener('pointerdown', down, true);
  window.addEventListener('pointerup', up, true);
  return {
    dispose() {
      canvas.removeEventListener('pointermove', move);
      canvas.removeEventListener('pointerdown', down, true);
      window.removeEventListener('pointerup', up, true);
    },
  };
}
