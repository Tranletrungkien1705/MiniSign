// Materials and small parts used by this app's dashboard scene; everything is drawn here, nothing is downloaded.
import { CanvasTexture, Mesh, MeshStandardMaterial, PlaneGeometry, SRGBColorSpace } from 'three';
import { noise, normalsOf, pixels, rnd } from './stage.js';

const rgb = (hex) => [1, 3, 5].map((i) => parseInt(hex.slice(i, i + 2), 16));

/** Planed wood: grain lines, darker rings and pores. Returns the maps for a MeshStandardMaterial. */
export function wood(light, dark, repeat = [1, 1]) {
  const S = 512; const n = noise(S, 3, 5); const fine = noise(S, 48, 2); const a = rgb(light); const b = rgb(dark); const h = new Float32Array(S * S);
  for (let y = 0; y < S; y++) for (let x = 0; x < S; x++) {
    const wave = n[y * S + ((x >> 2) % S)] * 9 + (y / S) * 14; const ring = Math.abs((wave % 1) * 2 - 1);
    h[y * S + x] = ring * 0.62 + fine[((y * 3) % S) * S + ((x >> 3) % S)] * 0.38;
  }
  return {
    map: pixels(S, (i) => { const k = Math.min(1, Math.max(0, h[i] * 1.25 - 0.1)); return a.map((v, c) => v * k + b[c] * (1 - k)); }, { repeat }),
    normalMap: normalsOf(h, S, 1.1, { repeat }),
  };
}

/** Uncoated paper: fibres and faint stains around a base colour. */
export const paper = (hex, repeat = [1, 1], depth = 16) => {
  const S = 256; const n = noise(S, 4, 5); const c = rgb(hex); return pixels(S, (i) => { const k = (n[i] - 0.5) * depth + (rnd() - 0.5) * 5; return c.map((v) => v + k); }, { repeat });
};

/** Brushed or cast metal scratches, grey, to multiply with the metal colour. */
export const scratched = (repeat = [1, 1]) => { const S = 256; const n = noise(S, 32, 3); return pixels(S, (i, x, y) => { const v = 205 + n[y * S + ((x >> 4) % S)] * 60 - 12 + (rnd() - 0.5) * 10; return [v, v, v]; }, { repeat }); };

/** Card whose text can change. draw(g, w, h) paints it; call .redraw(draw) with new content. */
export function card(w, h, draw, { px = 128, ...skin } = {}) {
  const c = document.createElement('canvas'); c.width = Math.round(w * px); c.height = Math.round(h * px); const t = new CanvasTexture(c); t.colorSpace = SRGBColorSpace; t.anisotropy = 8;
  const m = new Mesh(new PlaneGeometry(w, h), new MeshStandardMaterial({ map: t, roughness: 0.75, ...skin })); m.receiveShadow = true;
  m.redraw = (fn) => { const g = c.getContext('2d'); g.setTransform(1, 0, 0, 1, 0, 0); g.clearRect(0, 0, c.width, c.height); g.scale(px, px); fn(g, w, h); t.needsUpdate = true; };
  if (draw) m.redraw(draw); return m;
}

/** Text that shrinks to fit the given width (units of the card). */
export function fit(g, text, x, y, max, size, font, weight = 600) {
  let s = size; do { g.font = `${weight} ${s}px "${font}", "Be Vietnam Pro", Arial`; s *= 0.94; } while (g.measureText(text).width > max && s > size * 0.35);
  g.fillText(text, x, y);
}
