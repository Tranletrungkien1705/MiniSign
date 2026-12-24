// Shared 3D stage for dashboard scenes. Source: harness/scene-kit (copied into each app by harness/apply-scene.sh; edit it there).
// A scene file exports build(ctx) -> { eye, look, fov, hot, update(t, dt, state), setData(data) }. See vault.js for a small complete one.
import {
  ACESFilmicToneMapping, AdditiveBlending, BoxGeometry, BufferAttribute, CanvasTexture, Color, DirectionalLight, HemisphereLight, Mesh, PCFShadowMap,
  PerspectiveCamera, PlaneGeometry, PMREMGenerator, Raycaster, RepeatWrapping, Scene, ShadowMaterial, Sprite, SpriteMaterial, SRGBColorSpace, Vector2, Vector3, WebGLRenderer,
} from 'three';
import { RoomEnvironment } from 'three/examples/jsm/environments/RoomEnvironment.js';

/* ---------- helpers ---------- */
let seed = 7;
export const reseed = () => { seed = 7; };
export const rnd = () => { seed = (seed * 16807) % 2147483647; return seed / 2147483647; };
export const pick = (list) => list[Math.floor(rnd() * list.length)];
export const clamp = (v, a, b) => Math.min(b, Math.max(a, v));

/** Tileable fractal noise, 0..1. */
export function noise(size, cells, octaves) {
  const out = new Float32Array(size * size);
  let amp = 1; let sum = 0;
  for (let o = 0; o < octaves; o++) {
    const n = cells << o; const grid = Float32Array.from({ length: n * n }, rnd);
    for (let y = 0; y < size; y++) for (let x = 0; x < size; x++) {
      const fx = (x / size) * n; const fy = (y / size) * n; const x0 = fx | 0; const y0 = fy | 0;
      let tx = fx - x0; let ty = fy - y0; tx = tx * tx * (3 - 2 * tx); ty = ty * ty * (3 - 2 * ty);
      const x1 = (x0 + 1) % n; const y1 = (y0 + 1) % n;
      const a = grid[y0 * n + x0]; const b = grid[y0 * n + x1]; const c = grid[y1 * n + x0]; const d = grid[y1 * n + x1];
      out[y * size + x] += amp * (a + (b - a) * tx + (c - a) * ty + (a - b - c + d) * tx * ty);
    }
    sum += amp; amp *= 0.5;
  }
  for (let i = 0; i < out.length; i++) out[i] /= sum;
  return out;
}

export function paint(w, h, draw, { color = true, repeat } = {}) {
  const c = document.createElement('canvas'); c.width = w; c.height = h;
  draw(c.getContext('2d', { willReadFrequently: true }), w, h);
  const t = new CanvasTexture(c);
  if (color) t.colorSpace = SRGBColorSpace;
  t.anisotropy = 8;
  if (repeat) { t.wrapS = t.wrapT = RepeatWrapping; t.repeat.set(repeat[0], repeat[1]); }
  return t;
}
export function pixels(size, fn, opt) {
  return paint(size, size, (g) => {
    const im = g.createImageData(size, size);
    for (let i = 0; i < size * size; i++) { const p = fn(i, i % size, (i / size) | 0); im.data[i * 4] = p[0]; im.data[i * 4 + 1] = p[1]; im.data[i * 4 + 2] = p[2]; im.data[i * 4 + 3] = 255; }
    g.putImageData(im, 0, 0);
  }, opt);
}
export function normalsOf(h, size, power, opt) {
  return pixels(size, (i, x, y) => {
    const at = (a, b) => h[((b + size) % size) * size + ((a + size) % size)];
    const dx = (at(x - 1, y) - at(x + 1, y)) * power; const dy = (at(x, y - 1) - at(x, y + 1)) * power; const l = 1 / Math.hypot(dx, dy, 1);
    return [(dx * l * 0.5 + 0.5) * 255, (dy * l * 0.5 + 0.5) * 255, (l * 0.5 + 0.5) * 255];
  }, { color: false, ...opt });
}
export const box = (w, h, d, x, y, z, rz = 0, rx = 0) => {
  const g = new BoxGeometry(w, h, d); if (rx) g.rotateX(rx); if (rz) g.rotateZ(rz); return g.translate(x, y, z);
};
export const tint = (g, hex) => {
  const c = new Color(hex); const n = g.attributes.position.count; const a = new Float32Array(n * 3);
  for (let i = 0; i < n; i++) c.toArray(a, i * 3);
  g.setAttribute('color', new BufferAttribute(a, 3)); return g;
};

export function dirt(g, w, h, strength = 1) { // streaks from the roof edge, rust at the seams
  for (let i = 0; i < 150 * strength; i++) {
    const x = rnd() * w; const len = h * (0.12 + rnd() * rnd() * 0.75); const gr = g.createLinearGradient(0, 0, 0, len); const rust = rnd() > 0.72;
    gr.addColorStop(0, rust ? `rgba(104,52,22,${0.12 + rnd() * 0.24})` : `rgba(22,20,16,${0.05 + rnd() * 0.13})`); gr.addColorStop(1, 'rgba(30,24,18,0)');
    g.fillStyle = gr; g.fillRect(x, 0, 1 + rnd() * 7, len);
  }
  for (let i = 0; i < 90 * strength; i++) {
    const x = rnd() * w; const y = rnd() > 0.5 ? h - rnd() * h * 0.12 : rnd() * h; const r = 1 + rnd() * rnd() * 11;
    g.fillStyle = `rgba(${92 + rnd() * 40},${44 + rnd() * 18},18,${0.12 + rnd() * 0.35})`; g.beginPath(); g.ellipse(x, y, r * 1.5, r, rnd() * 3, 0, 7); g.fill();
  }
  const gr = g.createLinearGradient(0, h * 0.72, 0, h); gr.addColorStop(0, 'rgba(40,32,24,0)'); gr.addColorStop(1, 'rgba(40,32,24,.38)'); g.fillStyle = gr; g.fillRect(0, 0, w, h);
}

/* ---------- stage ---------- */
/**
 * Transparent canvas, so the page shows through and the scene has no box around it.
 * hot: objects with userData.i; hovering one calls onHover(i), clicking calls onPick(i).
 */
export function createStage(canvas, build, { data, onHover, onPick, onReady, onLost } = {}) {
  reseed();
  const gl = new WebGLRenderer({ canvas, antialias: true, alpha: true, powerPreference: 'high-performance' });
  gl.toneMapping = ACESFilmicToneMapping; gl.toneMappingExposure = 1.12;
  gl.shadowMap.enabled = true; gl.shadowMap.type = PCFShadowMap; gl.shadowMap.autoUpdate = false;
  const scene = new Scene(); const camera = new PerspectiveCamera(30, 1.6, 0.1, 400);
  const pm = new PMREMGenerator(gl); const room = new RoomEnvironment(); const env = pm.fromScene(room, 0.03); pm.dispose(); room.dispose();
  scene.environment = env.texture; scene.environmentIntensity = 0.9;
  const key = new DirectionalLight('#fff1dc', 2.6); key.position.set(-7, 13, 9); key.castShadow = true; key.shadow.mapSize.set(1024, 1024); key.shadow.bias = -0.0005; key.shadow.normalBias = 0.03; key.shadow.radius = 5;
  Object.assign(key.shadow.camera, { left: -13, right: 13, top: 13, bottom: -13, near: 1, far: 50 }); scene.add(key, new HemisphereLight('#dff5ff', '#cfe8dc', 0.7));
  const floor = new Mesh(new PlaneGeometry(80, 80).rotateX(-Math.PI / 2), new ShadowMaterial({ color: '#0b3b25', opacity: 0.2 })); floor.receiveShadow = true; scene.add(floor);
  const glow = paint(64, 64, (g) => { const r = g.createRadialGradient(32, 32, 0, 32, 32, 32); r.addColorStop(0, '#fff'); r.addColorStop(0.2, 'rgba(255,255,255,.55)'); r.addColorStop(1, 'rgba(255,255,255,0)'); g.fillStyle = r; g.fillRect(0, 0, 64, 64); });
  /** Small light you can see; adds glow, costs one sprite. */
  const lamp = (x, y, z, size, color, parent = scene) => { const s = new Sprite(new SpriteMaterial({ map: glow, color, blending: AdditiveBlending, depthWrite: false })); s.position.set(x, y, z); s.scale.setScalar(size); parent.add(s); return s; };

  const cur = { x: 0, y: 0 }; const ndc = new Vector2(); const ray = new Raycaster(); const ground = new Vector3();
  let level = 'on'; let mouseAt = -1e9; let hover = -1; let forced = -1; let raf = 0; let last = 0; let start = 0; let ratio = 1; let slow = 0; let frozen = false; let compiled = false; let ready = false; let onScreen = true; let dead = false;
  const redraw = () => { gl.shadowMap.needsUpdate = true; };
  const world = build({ scene, camera, gl, key, lamp, redraw });
  const eye = new Vector3(...world.eye); const look = new Vector3(...world.look); const side = new Vector3().subVectors(look, eye).cross(new Vector3(0, 1, 0)).normalize();
  world.setData?.(data);

  const size = () => {
    const w = canvas.clientWidth; const h = canvas.clientHeight; if (!w || !h) return;
    gl.setPixelRatio(Math.min(window.devicePixelRatio || 1, 1.5) * ratio); gl.setSize(w, h, false); camera.aspect = w / h;
    // keep the whole width of the scene in view on narrow screens
    const want = world.aspect || 1.6; const half = Math.tan((world.fov * Math.PI) / 360); camera.fov = (Math.atan(half * Math.max(1, want / camera.aspect)) * 360) / Math.PI;
    camera.updateProjectionMatrix(); kick();
  };
  const at = () => { ray.setFromCamera(ndc, camera); let o = ray.intersectObjects((world.hot || []).filter((o) => o.visible), true)[0]?.object; while (o && o.userData.i === undefined) o = o.parent; return o ? o.userData.i : -1; };
  const setHover = (i) => { if (i === hover) return; hover = i; canvas.style.cursor = i >= 0 && onPick ? 'pointer' : ''; onHover?.(i); };
  function frame(now) {
    raf = 0; const gap = now - last; last = now; start ||= now; const t = (now - start) / 1000; const dt = clamp(gap / 16.7, 0.2, 4); const live = now - mouseAt < 4000; const e = 1 - Math.pow(0.94, dt);
    cur.x += ((live ? ndc.x : Math.sin(t * 0.35) * 0.6) - cur.x) * e; cur.y += ((live ? ndc.y : Math.cos(t * 0.27) * 0.3) - cur.y) * e;
    const s = world.sway ?? 1.6; camera.position.copy(eye).addScaledVector(side, cur.x * s); camera.position.y += cur.y * s * 0.45; camera.lookAt(look); camera.updateMatrixWorld();
    setHover(live ? at() : -1);
    ray.setFromCamera(ndc, camera); const d = ray.ray.direction; if (d.y < -0.01) ground.copy(ray.ray.origin).addScaledVector(d, -ray.ray.origin.y / d.y);
    world.update?.(t, dt, { open: forced >= 0 ? forced : hover, live, mouse: cur, ground }); gl.render(scene, camera);
    if (!ready) { ready = true; onReady?.(); }
    if (gap < 200) slow = clamp(slow + (gap > 42 ? 1 : -0.6), 0, 60); // weak GPU: fewer pixels first, then hold the picture until the mouse moves
    if (slow > 40) { slow = 0; if (ratio > 0.6) { ratio *= 0.8; size(); } else frozen = true; }
    if (running() && level !== 'off' && (!frozen || now - mouseAt < 1500)) raf = requestAnimationFrame(frame);
  }
  const running = () => !dead && onScreen && !document.hidden;
  function kick() { if (!raf && compiled && running()) { last = performance.now(); raf = requestAnimationFrame(frame); } }
  const onMove = (ev) => { const r = canvas.getBoundingClientRect(); const x = (ev.clientX - r.left) / r.width; const y = (ev.clientY - r.top) / r.height; if (x < 0 || y < 0 || x > 1 || y > 1) { mouseAt = -1e9; return; } ndc.set(x * 2 - 1, 1 - y * 2); mouseAt = performance.now(); if (level !== 'off') kick(); };
  const onClick = (ev) => { onMove(ev); const i = at(); if (i >= 0) onPick?.(i); };
  const io = new IntersectionObserver(([en]) => { onScreen = en.isIntersecting; kick(); }); io.observe(canvas); const ro = new ResizeObserver(size); ro.observe(canvas);
  window.addEventListener('pointermove', onMove, { passive: true }); canvas.addEventListener('click', onClick); canvas.addEventListener('webglcontextlost', onLost); document.addEventListener('visibilitychange', kick);
  redraw(); size(); gl.compileAsync(scene, camera).then(() => { compiled = true; kick(); }); // the page stays responsive while shaders build

  return {
    info: () => ({ calls: gl.info.render.calls, triangles: gl.info.render.triangles, ratio, frozen, hover }),
    setLevel(v) { level = v; kick(); },
    setData(v) { world.setData?.(v); redraw(); kick(); },
    focus(i) { forced = i; kick(); },
    stop() {
      dead = true; cancelAnimationFrame(raf); io.disconnect(); ro.disconnect(); window.removeEventListener('pointermove', onMove); canvas.removeEventListener('click', onClick); canvas.removeEventListener('webglcontextlost', onLost); document.removeEventListener('visibilitychange', kick);
      scene.traverse((o) => { o.geometry?.dispose(); for (const m of [o.material].flat().filter(Boolean)) { for (const v of Object.values(m)) if (v?.isTexture) v.dispose(); m.dispose(); } o.dispose?.(); }); env.dispose(); gl.dispose();
    },
  };
}
