/**
 * VinaEffects Store & Tier-1 Micro-Interaction Runtime
 * Quản lý cấu hình 3 tầng hiệu ứng dùng chung cho toàn hệ 40 App VinaCore:
 *   - Tầng 1 (Micro-UX): CountUp, Spotlight hover, BorderBeam, LED Matrix (ReactBits / ledding style)
 *   - Tầng 2 (Canvas 2D): neural-mesh, starfield, season-tet, season-snow, season-rain (0 dependency)
 *   - Tầng 3 (WebGL 3D - Lazy): vanta-waves, vanta-net, vanta-halo (tách chunk riêng)
 */

const PRESET_STORAGE_KEY = 'vc_effects_preset';
const MICRO_STORAGE_KEY = 'vc_effects_micro';
const GLOBAL_STORE_KEY = '__VINACORE_EFFECTS_STORE__';

export const VINA_EFFECT_PRESETS = Object.freeze([
  { id: 'clean', tier: 0, label: 'Gọn nhẹ (Mặc định)', desc: 'Nền sạch chuyên dụng nhập liệu & báo cáo', badge: 'Chuẩn ERP' },
  { id: 'neural-mesh', tier: 2, label: 'Mạng Nơ-ron Mesh', desc: 'Lưới điểm kết nối tương tác chuột nhẹ nhàng', badge: 'Tầng 2 · Canvas' },
  { id: 'starfield', tier: 2, label: 'Vũ trụ Starfield', desc: 'Nền sao đa tầng chuyển động mượt 60fps', badge: 'Tầng 2 · Canvas' },
  { id: 'season-tet', tier: 2, label: 'Hoa Mai & Đào Tết', desc: 'Cánh hoa mùa xuân rơi nhẹ ngoài vùng bảng', badge: 'Tầng 2 · 4 Mùa' },
  { id: 'season-snow', tier: 2, label: 'Tuyết rơi mùa Đông', desc: 'Bông tuyết rơi êm theo chiều sâu', badge: 'Tầng 2 · 4 Mùa' },
  { id: 'season-rain', tier: 2, label: 'Mưa rào dịu mắt', desc: 'Hạt mưa chéo nhẹ nhàng, tự giới hạn GPU', badge: 'Tầng 2 · 4 Mùa' },
  { id: 'vanta-waves', tier: 3, label: 'Sóng 3D Vanta', desc: 'Mặt sóng 3D ánh kim phản chiếu (WebGL Lazy)', badge: 'Tầng 3 · WebGL' },
  { id: 'vanta-net', tier: 3, label: 'Lưới 3D Vanta', desc: 'Không gian điểm nối 3D chiều sâu tương tác', badge: 'Tầng 3 · WebGL' },
  { id: 'vanta-halo', tier: 3, label: 'Hào quang 3D Halo', desc: 'Quầng sáng lập thể chuyển sắc mượt', badge: 'Tầng 3 · WebGL' },
]);

const VALID_PRESET_IDS = new Set(VINA_EFFECT_PRESETS.map((p) => p.id));

function readInitialState() {
  if (typeof window === 'undefined') {
    return { preset: 'clean', microEnabled: true, reducedMotion: false };
  }
  let preset = 'clean';
  let microEnabled = true;
  try {
    const savedPreset = window.localStorage?.getItem(PRESET_STORAGE_KEY);
    if (savedPreset && VALID_PRESET_IDS.has(savedPreset)) {
      preset = savedPreset;
    }
    const savedMicro = window.localStorage?.getItem(MICRO_STORAGE_KEY);
    if (savedMicro === 'off' || savedMicro === 'false') {
      microEnabled = false;
    }
  } catch {
    // Ignore storage restriction
  }
  const reducedMotion = Boolean(
    typeof window.matchMedia === 'function' &&
    window.matchMedia('(prefers-reduced-motion: reduce)')?.matches
  );
  return { preset, microEnabled, reducedMotion };
}

function getSingletonStore() {
  if (typeof window === 'undefined') {
    return {
      state: { preset: 'clean', microEnabled: true, reducedMotion: false },
      listeners: new Set(),
      installed: false,
    };
  }
  if (!window[GLOBAL_STORE_KEY]) {
    window[GLOBAL_STORE_KEY] = {
      state: readInitialState(),
      listeners: new Set(),
      installed: false,
    };
  }
  return window[GLOBAL_STORE_KEY];
}

function syncDomAttributes(state) {
  if (typeof document === 'undefined') return;
  const root = document.documentElement;
  if (!root) return;
  const activePreset = state.reducedMotion ? 'clean' : state.preset;
  root.setAttribute('data-vc-effect', activePreset);
  root.setAttribute('data-vc-micro', state.microEnabled && !state.reducedMotion ? 'on' : 'off');
}

export function getEffectsConfig() {
  const store = getSingletonStore();
  syncDomAttributes(store.state);
  return store.state;
}

export function setEffectsConfig(patch = {}) {
  const store = getSingletonStore();
  const next = { ...store.state };
  if (typeof patch.preset === 'string' && VALID_PRESET_IDS.has(patch.preset)) {
    next.preset = patch.preset;
    try { window.localStorage?.setItem(PRESET_STORAGE_KEY, next.preset); } catch {}
  }
  if (typeof patch.microEnabled === 'boolean') {
    next.microEnabled = patch.microEnabled;
    try { window.localStorage?.setItem(MICRO_STORAGE_KEY, next.microEnabled ? 'on' : 'off'); } catch {}
  }
  if (typeof patch.reducedMotion === 'boolean') {
    next.reducedMotion = patch.reducedMotion;
  }
  store.state = next;
  syncDomAttributes(next);
  for (const fn of store.listeners) {
    try { fn(next); } catch {}
  }
  return next;
}

export function subscribeEffectsConfig(listener) {
  if (typeof listener !== 'function') return () => {};
  const store = getSingletonStore();
  store.listeners.add(listener);
  return () => store.listeners.delete(listener);
}

/**
 * Installs throttled Tier-1 Spotlight pointer tracker for KPI & action cards
 * and listens to OS prefers-reduced-motion changes. Idempotent across apps.
 */
export function installVinaEffectsRuntime() {
  if (typeof window === 'undefined' || typeof document === 'undefined') return;
  const store = getSingletonStore();
  syncDomAttributes(store.state);
  if (store.installed) return;
  store.installed = true;

  try {
    const mq = window.matchMedia('(prefers-reduced-motion: reduce)');
    const onMqChange = (ev) => setEffectsConfig({ reducedMotion: Boolean(ev.matches) });
    if (typeof mq.addEventListener === 'function') mq.addEventListener('change', onMqChange);
    else if (typeof mq.addListener === 'function') mq.addListener(onMqChange);
  } catch {}

  let activeCard = null;
  let rafId = 0;
  let pendingEvt = null;

  const flushSpotlight = () => {
    rafId = 0;
    const ev = pendingEvt;
    pendingEvt = null;
    if (!ev || !store.state.microEnabled || store.state.reducedMotion) return;
    const card = ev.target?.closest?.('.vc-kpi-card, .kpi-card, .vp-kpi, .vefx-spotlight');
    if (activeCard && activeCard !== card) {
      activeCard.classList.remove('vefx-lit');
      activeCard = null;
    }
    if (!card) return;
    const rect = card.getBoundingClientRect();
    if (rect.width <= 0 || rect.height <= 0) return;
    activeCard = card;
    card.style.setProperty('--vc-mx', `${Math.round(ev.clientX - rect.left)}px`);
    card.style.setProperty('--vc-my', `${Math.round(ev.clientY - rect.top)}px`);
    card.classList.add('vefx-lit');
  };

  window.addEventListener('pointermove', (ev) => {
    if (ev.pointerType && ev.pointerType !== 'mouse') return;
    pendingEvt = ev;
    if (!rafId) rafId = window.requestAnimationFrame(flushSpotlight);
  }, { passive: true });
}
