import React, { Suspense, lazy, useEffect, useMemo, useRef, useState } from 'react';
import { createPortal } from 'react-dom';
import VinaAmbientCanvas from './VinaAmbientCanvas.jsx';
import {
  VINA_EFFECT_PRESETS,
  getEffectsConfig,
  installVinaEffectsRuntime,
  setEffectsConfig,
  subscribeEffectsConfig,
} from './vinaEffectsStore.js';
import './vinaEffects.css';

// Tầng 3 WebGL 3D tự tách chunk Vite riêng — không tải cho tới khi dùng Tầng 3 / Login / Portal
const LazyVantaWebGL = lazy(() => import('./VinaVantaWebGL.jsx'));

if (typeof window !== 'undefined' && typeof document !== 'undefined') {
  try { installVinaEffectsRuntime(); } catch {}
}

export function useVinaEffects() {
  const [cfg, setCfg] = useState(() => getEffectsConfig());
  useEffect(() => {
    setCfg(getEffectsConfig());
    return subscribeEffectsConfig(setCfg);
  }, []);
  return {
    ...cfg,
    presets: VINA_EFFECT_PRESETS,
    setPreset: (preset) => setEffectsConfig({ preset }),
    setMicroEnabled: (microEnabled) => setEffectsConfig({ microEnabled }),
  };
}

/**
 * Tầng 1 — VinaCountUp: Hiệu ứng đếm số mượt cho KPI (hỗ trợ số nguyên, thập phân, dấu phân cách & hậu tố)
 */
export function VinaCountUp({ value, duration = 520, className = '' }) {
  const cfg = useVinaEffects();
  const parsed = useMemo(() => {
    if (typeof value === 'number' && Number.isFinite(value)) {
      return { prefix: '', target: value, decimals: Number.isInteger(value) ? 0 : 1, suffix: '', useGrouping: true };
    }
    const raw = String(value ?? '').trim();
    // Chỉ animates chuỗi dạng số đơn (vd: "28", "1,250", "98.5%", "120 triệu"); bỏ qua ngày/tỷ lệ "3 / 10"
    const m = raw.match(/^([+-]?)([\d.,]+)(\s*(?:%|đ|VNĐ|tr|triệu|tỷ|xe|đơn|khách|phiếu)?)$/i);
    if (!m || raw.includes('/') || raw.includes(':')) return null;
    const numStr = m[2];
    const cleanNum = Number(numStr.replace(/,/g, ''));
    if (!Number.isFinite(cleanNum)) return null;
    const dotIdx = numStr.indexOf('.');
    const decimals = dotIdx >= 0 ? Math.min(2, numStr.length - dotIdx - 1) : 0;
    return {
      prefix: m[1] || '',
      target: cleanNum,
      decimals,
      suffix: m[3] || '',
      useGrouping: numStr.includes(',') || Math.abs(cleanNum) >= 1000,
    };
  }, [value]);

  const [display, setDisplay] = useState(value);

  useEffect(() => {
    if (!parsed || !cfg.microEnabled || cfg.reducedMotion || parsed.target === 0) {
      setDisplay(value);
      return undefined;
    }
    let rafId = 0;
    const start = performance.now();
    const tick = (now) => {
      const p = Math.min(1, (now - start) / duration);
      const eased = 1 - Math.pow(1 - p, 3);
      const cur = parsed.target * eased;
      const formatted = parsed.decimals > 0
        ? cur.toLocaleString('en-US', { minimumFractionDigits: parsed.decimals, maximumFractionDigits: parsed.decimals })
        : Math.round(cur).toLocaleString(parsed.useGrouping ? 'en-US' : 'en-US', { useGrouping: parsed.useGrouping });
      setDisplay(`${parsed.prefix}${formatted}${parsed.suffix}`);
      if (p < 1) {
        rafId = window.requestAnimationFrame(tick);
      } else {
        setDisplay(value);
      }
    };
    rafId = window.requestAnimationFrame(tick);
    return () => { if (rafId) window.cancelAnimationFrame(rafId); };
  }, [value, parsed, duration, cfg.microEnabled, cfg.reducedMotion]);

  return <span className={`tabular-nums ${className}`.trim()}>{display}</span>;
}

/**
 * Tầng 1 — VinaSpotlightCard: Thẻ nổi bật với quầng sáng bám chuột + tùy chọn BorderBeam
 */
export function VinaSpotlightCard({ children, borderBeam = false, className = '', style = {}, ...rest }) {
  return (
    <div
      className={`vc-card vefx-spotlight ${borderBeam ? 'vefx-border-beam' : ''} ${className}`.trim()}
      style={style}
      {...rest}
    >
      {children}
    </div>
  );
}

// 5x7 dot-matrix bitmap font (LED Matrix Ticker, 0 dependency)
const FONT_5X7 = {
  ' ': [0, 0, 0, 0, 0],
  A: [0x7e, 0x11, 0x11, 0x11, 0x7e], B: [0x7f, 0x49, 0x49, 0x49, 0x36],
  C: [0x3e, 0x41, 0x41, 0x41, 0x22], D: [0x7f, 0x41, 0x41, 0x22, 0x1c],
  E: [0x7f, 0x49, 0x49, 0x49, 0x41], F: [0x7f, 0x09, 0x09, 0x09, 0x01],
  G: [0x3e, 0x41, 0x49, 0x49, 0x7a], H: [0x7f, 0x08, 0x08, 0x08, 0x7f],
  I: [0x00, 0x41, 0x7f, 0x41, 0x00], J: [0x20, 0x40, 0x41, 0x3f, 0x01],
  K: [0x7f, 0x08, 0x14, 0x22, 0x41], L: [0x7f, 0x40, 0x40, 0x40, 0x40],
  M: [0x7f, 0x02, 0x0c, 0x02, 0x7f], N: [0x7f, 0x04, 0x08, 0x10, 0x7f],
  O: [0x3e, 0x41, 0x41, 0x41, 0x3e], P: [0x7f, 0x09, 0x09, 0x09, 0x06],
  Q: [0x3e, 0x41, 0x51, 0x21, 0x5e], R: [0x7f, 0x09, 0x19, 0x29, 0x46],
  S: [0x46, 0x49, 0x49, 0x49, 0x31], T: [0x01, 0x01, 0x7f, 0x01, 0x01],
  U: [0x3f, 0x40, 0x40, 0x40, 0x3f], V: [0x1f, 0x20, 0x40, 0x20, 0x1f],
  W: [0x3f, 0x40, 0x38, 0x40, 0x3f], X: [0x63, 0x14, 0x08, 0x14, 0x63],
  Y: [0x07, 0x08, 0x70, 0x08, 0x07], Z: [0x61, 0x51, 0x49, 0x45, 0x43],
  '0': [0x3e, 0x51, 0x49, 0x45, 0x3e], '1': [0x00, 0x42, 0x7f, 0x40, 0x00],
  '2': [0x42, 0x61, 0x51, 0x49, 0x46], '3': [0x21, 0x41, 0x45, 0x4b, 0x31],
  '4': [0x18, 0x14, 0x12, 0x7f, 0x10], '5': [0x27, 0x45, 0x45, 0x45, 0x39],
  '6': [0x3c, 0x4a, 0x49, 0x49, 0x30], '7': [0x01, 0x71, 0x09, 0x05, 0x03],
  '8': [0x36, 0x49, 0x49, 0x49, 0x36], '9': [0x06, 0x49, 0x49, 0x29, 0x1e],
  '-': [0x08, 0x08, 0x08, 0x08, 0x08], ':': [0x00, 0x36, 0x36, 0x00, 0x00],
  '.': [0x00, 0x60, 0x60, 0x00, 0x00], '/': [0x20, 0x10, 0x08, 0x04, 0x02],
  '+': [0x08, 0x08, 0x3e, 0x08, 0x08], '%': [0x23, 0x13, 0x08, 0x64, 0x62],
  '*': [0x14, 0x08, 0x3e, 0x08, 0x14], '|': [0x00, 0x00, 0x7f, 0x00, 0x00],
  '!': [0x00, 0x00, 0x5f, 0x00, 0x00],
};

function toLedGlyphCols(str) {
  const clean = String(str || 'VINACORE LIVE')
    .normalize('NFD')
    .replace(/[\u0300-\u036f]/g, '')
    .replace(/đ/g, 'd')
    .replace(/Đ/g, 'D')
    .toUpperCase();
  const cols = [];
  for (const ch of clean) {
    const bmp = FONT_5X7[ch] || FONT_5X7[' '];
    cols.push(...bmp, 0);
  }
  return cols;
}

/**
 * Tầng 1 — VinaLedMatrixTicker: Bảng LED ma trận 5×7 chạy chữ thực tế (canvas chấm sáng)
 */
export function VinaLedMatrixTicker({
  text = 'VINACORE 40 APPS LIVE  |  SSO RS256  |  ZERO OVERFLOW 390X844  |  SAN SANG VAN HANH',
  badge = 'LED',
  tone = 'emerald',
  speed = 18,
  className = '',
}) {
  const canvasRef = useRef(null);
  const cfg = useVinaEffects();

  useEffect(() => {
    const canvas = canvasRef.current;
    if (!canvas) return undefined;
    const ctx = canvas.getContext('2d');
    if (!ctx) return undefined;

    const palette =
      tone === 'amber' ? { on: '#fbbf24', glow: 'rgba(251, 191, 36, 0.55)', off: 'rgba(251, 191, 36, 0.10)' }
      : tone === 'sky' ? { on: '#38bdf8', glow: 'rgba(56, 189, 248, 0.55)', off: 'rgba(56, 189, 248, 0.10)' }
      : { on: 'var(--vc-brand-lt)', glow: 'color-mix(in srgb, var(--vc-brand-lt) 55%, transparent)', off: 'color-mix(in srgb, var(--vc-brand-lt) 11%, transparent)' };

    const cols = toLedGlyphCols(`${text}   *   `);
    if (cols.length === 0) return undefined;

    let alive = true;
    let rafId = 0;
    let offsetCols = 0;
    let lastTs = performance.now();

    const syncSize = () => {
      const w = Math.max(120, canvas.parentElement ? canvas.parentElement.clientWidth - 52 : 280);
      canvas.width = w;
      canvas.height = 22;
    };
    syncSize();
    window.addEventListener('resize', syncSize, { passive: true });

    const renderLed = (now) => {
      if (!alive) return;
      rafId = window.requestAnimationFrame(renderLed);
      const dt = Math.min(0.1, (now - lastTs) * 0.001);
      if (now - lastTs < 42) return;
      lastTs = now;

      if (!document.hidden && !cfg.reducedMotion && cfg.microEnabled) {
        offsetCols = (offsetCols + speed * dt) % cols.length;
      }

      const pitch = 3;
      const numCols = Math.floor(canvas.width / pitch);
      ctx.clearRect(0, 0, canvas.width, canvas.height);

      for (let x = 0; x < numCols; x++) {
        const colIdx = Math.floor(x + offsetCols) % cols.length;
        const mask = cols[colIdx] || 0;
        for (let y = 0; y < 7; y++) {
          const lit = (mask & (1 << y)) !== 0;
          ctx.fillStyle = lit ? palette.on : palette.off;
          ctx.beginPath();
          ctx.arc(x * pitch + 1.5, y * pitch + 2, lit ? 1.15 : 0.9, 0, Math.PI * 2);
          ctx.fill();
        }
      }
    };
    rafId = window.requestAnimationFrame(renderLed);
    return () => {
      alive = false;
      if (rafId) window.cancelAnimationFrame(rafId);
      window.removeEventListener('resize', syncSize);
    };
  }, [text, tone, speed, cfg.reducedMotion, cfg.microEnabled]);

  return (
    <div className={`vefx-led-wrap ${className}`.trim()} role="status" aria-label={text}>
      {badge ? <span className="vefx-led-badge">{badge}</span> : null}
      <canvas ref={canvasRef} className="vefx-led-canvas" />
    </div>
  );
}

/**
 * Hiển thị Nền động Tầng 2 (Canvas 2D) hoặc Tầng 3 (Vanta WebGL 3D Lazy).
 * Dùng mode="global" (portal ra document.body) hoặc mode="contained" (bên trong Hero / Login card).
 */
export function VinaEffectsBackdrop({ preset: overridePreset = null, mode = 'global' }) {
  const cfg = useVinaEffects();
  const activePreset = overridePreset || ((cfg.reducedMotion && !cfg.userOverride) ? 'clean' : cfg.preset);
  if (!activePreset || activePreset === 'clean') return null;

  const contained = mode === 'contained';
  const isVanta = activePreset.startsWith('vanta-');
  const layer = (
    <div className={contained ? 'vefx-backdrop-contained' : 'vefx-backdrop-portal'} aria-hidden="true">
      {isVanta ? (
        <Suspense fallback={null}>
          <LazyVantaWebGL preset={activePreset} contained={contained} />
        </Suspense>
      ) : (
        <VinaAmbientCanvas preset={activePreset} contained={contained} />
      )}
    </div>
  );

  if (!contained && typeof document !== 'undefined' && document.body) {
    return createPortal(layer, document.body);
  }
  return layer;
}

const SparklesIcon = () => (
  <svg width="15" height="15" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="2.1" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true">
    <path d="m12 3-1.9 5.8a2 2 0 0 1-1.3 1.3L3 12l5.8 1.9a2 2 0 0 1 1.3 1.3L12 21l1.9-5.8a2 2 0 0 1 1.3-1.3L21 12l-5.8-1.9a2 2 0 0 1-1.3-1.3L12 3Z" />
  </svg>
);

/**
 * VinaEffectsButton — Nút điều khiển 3 tầng hiệu ứng đặt trên Topbar 40/40 app
 * Popover mở qua createPortal(..., document.body) nên tuyệt đối không bị cắt chiều cao topbar.
 */
export function VinaEffectsButton({ brandName = 'VinaCore' }) {
  const cfg = useVinaEffects();
  const [open, setOpen] = useState(false);

  useEffect(() => {
    if (!open) return undefined;
    const onKey = (e) => { if (e.key === 'Escape') setOpen(false); };
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, [open]);

  const currentObj = VINA_EFFECT_PRESETS.find((p) => p.id === cfg.preset) || VINA_EFFECT_PRESETS[0];
  const hasBackdrop = cfg.preset !== 'clean' && (!cfg.reducedMotion || cfg.userOverride);

  return (
    <>
      <button
        type="button"
        data-testid="vina-effects-btn"
        className={`vefx-trigger-btn${hasBackdrop ? ' is-active' : ''}`}
        title={`Hiệu ứng giao diện: ${currentObj.label}`}
        aria-expanded={open}
        onClick={() => setOpen((v) => !v)}
      >
        <SparklesIcon />
        {hasBackdrop ? <span className="vefx-dot-live" /> : null}
        <span className="vefx-trigger-label">Hiệu ứng</span>
      </button>

      {open && typeof document !== 'undefined' && document.body && createPortal(
        <div
          className="vefx-popover-backdrop"
          onClick={(e) => { if (e.target === e.currentTarget) setOpen(false); }}
        >
          <div className="vefx-popover" role="dialog" aria-label="Tùy chỉnh hiệu ứng giao diện 3 tầng">
            <div className="vefx-pop-head">
              <div>
                <h3 className="vefx-pop-title">Studio Hiệu ứng · {brandName}</h3>
                <div className="vefx-pop-sub">
                  Đồng bộ 3 tầng (React Micro-UX · Canvas 4 Mùa/Nơ-ron · Vanta WebGL 3D)
                </div>
              </div>
              <button type="button" className="vefx-close-btn" aria-label="Đóng" onClick={() => setOpen(false)}>✕</button>
            </div>

            <div className="vefx-tier-sec" style={{ marginTop: 4 }}>
              <div className="vefx-tier-label">Tầng 1 — LED Matrix & Tương tác KPI</div>
              <VinaLedMatrixTicker
                text={`${String(brandName || 'VINACORE').toUpperCase()}  |  HE THONG SAN SANG  |  CHUAN 1440X900 & 390X844`}
                badge="LIVE"
              />
              <div className="vefx-toggle-row" style={{ marginTop: 8 }}>
                <div>
                  <div className="vefx-preset-name">Đếm số KPI, Quầng sáng chuột & Viền</div>
                  <div className="vefx-preset-desc">Tác vụ nhẹ 60fps trên mọi thẻ chỉ số</div>
                </div>
                <button
                  type="button"
                  data-testid="vina-effects-micro-toggle"
                  className="vefx-trigger-btn is-active"
                  style={{ height: 28, fontSize: 11.5 }}
                  onClick={() => cfg.setMicroEnabled(!cfg.microEnabled)}
                >
                  {cfg.microEnabled ? 'Đang BẬT' : 'Đang TẮT'}
                </button>
              </div>
            </div>

            <div className="vefx-tier-sec">
              <div className="vefx-tier-label">Tầng 2 & Tầng 3 — Nền động không gian (Canvas & WebGL)</div>
              <div className="vefx-preset-grid">
                {VINA_EFFECT_PRESETS.map((p) => {
                  const selected = cfg.preset === p.id;
                  return (
                    <button
                      key={p.id}
                      type="button"
                      data-testid={`vina-effect-preset-${p.id}`}
                      className={`vefx-preset-item${selected ? ' is-selected' : ''}`}
                      onClick={() => cfg.setPreset(p.id)}
                    >
                      <div>
                        <div className="vefx-preset-name">{p.label}</div>
                        <div className="vefx-preset-desc">{p.desc}</div>
                      </div>
                      <span className="vefx-preset-badge">{p.badge}</span>
                    </button>
                  );
                })}
              </div>
            </div>
          </div>
        </div>,
        document.body
      )}
    </>
  );
}
