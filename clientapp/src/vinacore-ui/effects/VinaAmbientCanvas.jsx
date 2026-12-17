import React, { useEffect, useRef } from 'react';

/**
 * Tầng 2 Ambient Canvas Engine (0 dependency, 30-45fps throttled, DPR<=1.5)
 * Hỗ trợ:
 *  - neural-mesh: Mạng nút kết nối tương tác chuột (VisualTorch / Vanta NET 2D concept)
 *  - starfield: Vũ trụ đa tầng + sao băng (GalaxyJS concept)
 *  - season-tet: Hoa Mai vàng & Hoa Đào hồng rơi nhẹ (vue-seasons-falling port)
 *  - season-snow: Tuyết rơi mùa đông (vue-seasons-falling port)
 *  - season-rain: Mưa rào dịu mắt (vue-seasons-falling port)
 */
export default function VinaAmbientCanvas({ preset = 'neural-mesh', contained = false }) {
  const canvasRef = useRef(null);

  useEffect(() => {
    const canvas = canvasRef.current;
    if (!canvas) return undefined;
    const ctx = canvas.getContext('2d');
    if (!ctx) return undefined;

    let alive = true;
    let rafId = 0;
    let width = 1280;
    let height = 720;
    const dpr = Math.min(window.devicePixelRatio || 1, 1.5);
    const pointer = { x: -9999, y: -9999 };

    const syncSize = () => {
      const parent = canvas.parentElement;
      width = Math.max(1, contained && parent ? parent.clientWidth : window.innerWidth);
      height = Math.max(1, contained && parent ? parent.clientHeight : window.innerHeight);
      canvas.width = Math.floor(width * dpr);
      canvas.height = Math.floor(height * dpr);
    };
    syncSize();

    const onMove = (ev) => {
      const rect = canvas.getBoundingClientRect();
      pointer.x = ev.clientX - rect.left;
      pointer.y = ev.clientY - rect.top;
    };
    const onResize = () => syncSize();
    window.addEventListener('pointermove', onMove, { passive: true });
    window.addEventListener('resize', onResize, { passive: true });

    const isMobile = width <= 640;
    const count =
      preset === 'starfield' ? (isMobile ? 48 : 95)
      : preset === 'neural-mesh' ? (isMobile ? 22 : (contained ? 26 : 38))
      : preset === 'season-rain' ? (isMobile ? 36 : 65)
      : (isMobile ? 20 : 34);

    const particles = Array.from({ length: count }, (_, idx) => ({
      x: Math.random() * width,
      y: Math.random() * height,
      vx: (Math.random() - 0.5) * (preset === 'neural-mesh' ? 0.55 : 0.45),
      vy: preset.startsWith('season-')
        ? (preset === 'season-rain' ? 5.5 + Math.random() * 3.5 : 0.8 + Math.random() * 1.1)
        : (Math.random() - 0.5) * 0.55,
      size: 1.5 + Math.random() * (preset === 'season-tet' ? 4.5 : 2.6),
      z: 0.35 + Math.random() * 0.65,
      rot: Math.random() * Math.PI * 2,
      dRot: (Math.random() - 0.5) * 0.035,
      sway: idx * 0.8,
      kind: idx % 2 === 0 ? 'mai' : 'dao',
    }));

    let lastDraw = 0;
    const frameInterval = 33; // ~30fps tiết kiệm CPU/pin mà vẫn mượt

    const drawFrame = (now) => {
      if (!alive) return;
      rafId = window.requestAnimationFrame(frameInterval > 0 ? drawFrame : drawFrame);
      if (document.hidden || now - lastDraw < frameInterval) return;
      lastDraw = now;

      ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
      ctx.clearRect(0, 0, width, height);

      if (preset === 'neural-mesh') {
        const lineRgb = contained ? '167, 243, 208' : '0, 112, 60';
        const dotRgb = contained ? '52, 211, 153' : '16, 185, 129';
        const linkDist = contained ? 110 : 155;

        for (const p of particles) {
          p.x += p.vx;
          p.y += p.vy;
          if (p.x < 0 || p.x > width) p.vx *= -1;
          if (p.y < 0 || p.y > height) p.vy *= -1;

          const pdx = pointer.x - p.x;
          const pdy = pointer.y - p.y;
          const pdist = Math.hypot(pdx, pdy);
          if (pdist > 0 && pdist < 160) {
            ctx.strokeStyle = `rgba(${dotRgb}, ${((1 - pdist / 160) * 0.36).toFixed(3)})`;
            ctx.lineWidth = 1;
            ctx.beginPath();
            ctx.moveTo(p.x, p.y);
            ctx.lineTo(pointer.x, pointer.y);
            ctx.stroke();
          }
        }

        for (let i = 0; i < particles.length; i++) {
          const a = particles[i];
          for (let j = i + 1; j < particles.length; j++) {
            const b = particles[j];
            const dist = Math.hypot(a.x - b.x, a.y - b.y);
            if (dist < linkDist) {
              const alpha = (1 - dist / linkDist) * (contained ? 0.42 : 0.2);
              ctx.strokeStyle = `rgba(${lineRgb}, ${alpha.toFixed(3)})`;
              ctx.lineWidth = 1;
              ctx.beginPath();
              ctx.moveTo(a.x, a.y);
              ctx.lineTo(b.x, b.y);
              ctx.stroke();
            }
          }
          ctx.fillStyle = `rgba(${dotRgb}, ${contained ? 0.78 : 0.42})`;
          ctx.beginPath();
          ctx.arc(a.x, a.y, a.size * 0.72, 0, Math.PI * 2);
          ctx.fill();
        }
        return;
      }

      if (preset === 'starfield') {
        const starRgb = contained ? '255, 255, 255' : '0, 112, 60';
        for (const s of particles) {
          s.y -= 0.28 * s.z;
          s.x += (pointer.x > 0 ? (pointer.x - width * 0.5) * 0.0004 * s.z : 0.08 * s.z);
          if (s.y < -4) s.y = height + 4;
          if (s.x < -4) s.x = width + 4;
          if (s.x > width + 4) s.x = -4;
          const twinkle = 0.55 + 0.45 * Math.sin(now * 0.003 + s.sway);
          ctx.fillStyle = `rgba(${starRgb}, ${(twinkle * (contained ? 0.85 : 0.42)).toFixed(3)})`;
          ctx.beginPath();
          ctx.arc(s.x, s.y, s.size * 0.58 * s.z, 0, Math.PI * 2);
          ctx.fill();
        }
        return;
      }

      if (preset === 'season-tet') {
        for (const p of particles) {
          p.y += p.vy;
          p.x += Math.sin(now * 0.0014 + p.sway) * 0.55 + 0.2;
          p.rot += p.dRot;
          if (p.y > height + 16) { p.y = -12; p.x = Math.random() * width; }
          if (p.x > width + 16) p.x = -12;

          ctx.save();
          ctx.translate(p.x, p.y);
          ctx.rotate(p.rot);
          ctx.fillStyle = p.kind === 'mai' ? 'rgba(250, 204, 21, 0.72)' : 'rgba(244, 114, 182, 0.68)';
          ctx.beginPath();
          ctx.ellipse(0, 0, p.size * 1.15, p.size * 0.65, 0, 0, Math.PI * 2);
          ctx.fill();
          ctx.restore();
        }
        return;
      }

      if (preset === 'season-snow') {
        for (const p of particles) {
          p.y += p.vy * 0.85;
          p.x += Math.sin(now * 0.0012 + p.sway) * 0.4;
          if (p.y > height + 10) { p.y = -10; p.x = Math.random() * width; }
          ctx.fillStyle = contained ? 'rgba(255, 255, 255, 0.82)' : 'rgba(14, 165, 233, 0.42)';
          ctx.beginPath();
          ctx.arc(p.x, p.y, p.size * 0.85, 0, Math.PI * 2);
          ctx.fill();
        }
        return;
      }

      // season-rain
      ctx.strokeStyle = contained ? 'rgba(186, 230, 253, 0.52)' : 'rgba(14, 165, 233, 0.28)';
      ctx.lineWidth = 1.1;
      for (const p of particles) {
        p.y += p.vy * 1.3;
        p.x -= 1.15;
        if (p.y > height + 18) { p.y = -18; p.x = Math.random() * (width + 80); }
        ctx.beginPath();
        ctx.moveTo(p.x, p.y);
        ctx.lineTo(p.x - 4, p.y + 12 * p.z);
        ctx.stroke();
      }
    };

    rafId = window.requestAnimationFrame(drawFrame);
    return () => {
      alive = false;
      if (rafId) window.cancelAnimationFrame(rafId);
      window.removeEventListener('pointermove', onMove);
      window.removeEventListener('resize', onResize);
    };
  }, [preset, contained]);

  return <canvas ref={canvasRef} className="vefx-backdrop-canvas" aria-hidden="true" />;
}
