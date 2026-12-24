import React, { useEffect, useRef } from 'react';
import { brandRgb } from './vinaEffectsStore.js';

const VERT_SRC = `
attribute vec2 a_pos;
varying vec2 v_uv;
void main() {
  v_uv = a_pos * 0.5 + 0.5;
  gl_Position = vec4(a_pos, 0.0, 1.0);
}
`;

// Vanta-style GLSL Fragment Shaders (3D volumetric fog/halo & specular wave field)
const FRAG_WAVES_SRC = `
precision mediump float;
varying vec2 v_uv;
uniform float u_time;
uniform vec2 u_res;
uniform vec2 u_mouse;
uniform float u_contained;

void main() {
  vec2 uv = (gl_FragCoord.xy / max(u_res, vec2(1.0)));
  vec2 p = (uv - 0.5) * vec2(u_res.x / max(u_res.y, 1.0), 1.0);
  vec2 m = (u_mouse - 0.5) * 0.35;
  float t = u_time * 0.42;

  float w1 = sin(p.x * 4.5 + t + m.x * 4.0) * cos(p.y * 3.8 - t * 0.8 + m.y * 3.0);
  float w2 = sin(p.x * 8.0 - t * 1.1 + p.y * 4.0) * 0.5;
  float h = (w1 + w2) * 0.35 + (1.0 - uv.y) * 0.65;

  float ridge = smoothstep(0.45, 0.92, h);
  float spec = pow(max(0.0, 1.0 - abs(sin((p.x + p.y * 0.6) * 6.0 + w1 * 2.2 - t))), 8.0);

  if (u_contained > 0.5) {
    vec3 darkBase = vec3(0.015, 0.24, 0.14);
    vec3 brightEmerald = vec3(0.07, 0.62, 0.42);
    vec3 col = mix(darkBase, brightEmerald, ridge * 0.6 + spec * 0.32);
    gl_FragColor = vec4(col, 0.58);
  } else {
    vec3 bg = vec3(0.953, 0.965, 0.961);
    vec3 waveTint = vec3(0.06, 0.65, 0.45);
    float alpha = clamp(ridge * 0.14 + spec * 0.12, 0.02, 0.22);
    gl_FragColor = vec4(mix(bg, waveTint, 0.72), alpha);
  }
}
`;

const FRAG_HALO_SRC = `
precision mediump float;
varying vec2 v_uv;
uniform float u_time;
uniform vec2 u_res;
uniform vec2 u_mouse;
uniform float u_contained;

void main() {
  vec2 uv = gl_FragCoord.xy / max(u_res, vec2(1.0));
  vec2 p = (uv - 0.5) * vec2(u_res.x / max(u_res.y, 1.0), 1.0);
  vec2 center = (u_mouse - 0.5) * 0.35;
  float d = length(p - center);
  float a = atan(p.y - center.y, p.x - center.x);
  float t = u_time * 0.55;

  float ring1 = smoothstep(0.14, 0.0, abs(d - (0.34 + 0.04 * sin(a * 3.0 + t))));
  float ring2 = smoothstep(0.24, 0.0, abs(d - (0.52 + 0.05 * cos(a * 2.0 - t * 0.7))));
  float glow = exp(-d * 3.2) * (0.55 + 0.25 * sin(t + a * 2.0));

  vec3 c1 = vec3(0.0, 0.44, 0.24);
  vec3 c2 = vec3(0.06, 0.72, 0.51);
  vec3 c3 = vec3(0.22, 0.74, 0.97);
  vec3 mixCol = mix(c1, mix(c2, c3, 0.5 + 0.5 * sin(a + t)), clamp(ring2 + glow, 0.0, 1.0));

  if (u_contained > 0.5) {
    gl_FragColor = vec4(mixCol, clamp(ring1 * 0.55 + ring2 * 0.4 + glow * 0.45, 0.1, 0.68));
  } else {
    gl_FragColor = vec4(mixCol, clamp(ring1 * 0.16 + ring2 * 0.13 + glow * 0.12, 0.02, 0.24));
  }
}
`;

function compileShader(gl, type, source) {
  const s = gl.createShader(type);
  if (!s) return null;
  gl.shaderSource(s, source);
  gl.compileShader(s);
  if (!gl.getShaderParameter(s, gl.COMPILE_STATUS)) {
    gl.deleteShader(s);
    return null;
  }
  return s;
}

function createProgram(gl, fragSrc) {
  const vs = compileShader(gl, gl.VERTEX_SHADER, VERT_SRC);
  const fs = compileShader(gl, gl.FRAGMENT_SHADER, fragSrc);
  if (!vs || !fs) return null;
  const prog = gl.createProgram();
  if (!prog) return null;
  gl.attachShader(prog, vs);
  gl.attachShader(prog, fs);
  gl.linkProgram(prog);
  if (!gl.getProgramParameter(prog, gl.LINK_STATUS)) {
    gl.deleteProgram(prog);
    return null;
  }
  return prog;
}

/**
 * Tầng 3 Lazy-Loaded WebGL 3D Engine (Vanta Waves / Vanta Net 3D / Vanta Halo)
 * Tự tách thành chunk Vite riêng (~10KB), 0 external three.js breakage trên 40 app,
 * tự fallback về 3D projection Canvas 2D nếu GPU/WebGL bị tắt.
 */
export default function VinaVantaWebGL({ preset = 'vanta-waves', contained = false }) {
  const canvasRef = useRef(null);

  useEffect(() => {
    const canvas = canvasRef.current;
    if (!canvas) return undefined;

    let rafId = 0;
    let alive = true;
    const mouse = { x: 0.5, y: 0.5, tx: 0.5, ty: 0.5 };
    const startTs = performance.now();

    const resize = () => {
      const parent = canvas.parentElement;
      const w = Math.max(1, contained && parent ? parent.clientWidth : window.innerWidth);
      const h = Math.max(1, contained && parent ? parent.clientHeight : window.innerHeight);
      const dpr = Math.min(window.devicePixelRatio || 1, 1.5);
      canvas.width = Math.floor(w * dpr);
      canvas.height = Math.floor(h * dpr);
      return { w, h, dpr };
    };

    const onPointerMove = (e) => {
      const rect = canvas.getBoundingClientRect();
      if (rect.width <= 0 || rect.height <= 0) return;
      mouse.tx = Math.max(0, Math.min(1, (e.clientX - rect.left) / rect.width));
      mouse.ty = Math.max(0, Math.min(1, 1 - (e.clientY - rect.top) / rect.height));
    };
    window.addEventListener('pointermove', onPointerMove, { passive: true });
    window.addEventListener('resize', resize, { passive: true });

    // vanta-net uses true 3D perspective point cloud + rotating depth lattice (smooth on all hardware)
    const isNet3D = preset === 'vanta-net';
    const gl = isNet3D ? null : (canvas.getContext('webgl', { alpha: true, antialias: false, powerPreference: 'low-power' }) || canvas.getContext('experimental-webgl'));

    if (gl) {
      const prog = createProgram(gl, preset === 'vanta-halo' ? FRAG_HALO_SRC : FRAG_WAVES_SRC);
      if (prog) {
        const buf = gl.createBuffer();
        gl.bindBuffer(gl.ARRAY_BUFFER, buf);
        gl.bufferData(gl.ARRAY_BUFFER, new Float32Array([-1, -1, 1, -1, -1, 1, 1, 1]), gl.STATIC_DRAW);
        const posLoc = gl.getAttribLocation(prog, 'a_pos');
        gl.enableVertexAttribArray(posLoc);
        gl.vertexAttribPointer(posLoc, 2, gl.FLOAT, false, 0, 0);

        const uTime = gl.getUniformLocation(prog, 'u_time');
        const uRes = gl.getUniformLocation(prog, 'u_res');
        const uMouse = gl.getUniformLocation(prog, 'u_mouse');
        const uCont = gl.getUniformLocation(prog, 'u_contained');

        resize();
        let lastFrame = 0;
        const loopGl = (now) => {
          if (!alive) return;
          rafId = window.requestAnimationFrame(loopGl);
          if (document.hidden || now - lastFrame < 33) return;
          lastFrame = now;

          mouse.x += (mouse.tx - mouse.x) * 0.08;
          mouse.y += (mouse.ty - mouse.y) * 0.08;
          gl.viewport(0, 0, canvas.width, canvas.height);
          gl.useProgram(prog);
          gl.uniform1f(uTime, (now - startTs) * 0.001);
          gl.uniform2f(uRes, canvas.width, canvas.height);
          gl.uniform2f(uMouse, mouse.x, mouse.y);
          gl.uniform1f(uCont, contained ? 1.0 : 0.0);
          gl.drawArrays(gl.TRIANGLE_STRIP, 0, 4);
        };
        rafId = window.requestAnimationFrame(loopGl);

        return () => {
          alive = false;
          if (rafId) window.cancelAnimationFrame(rafId);
          window.removeEventListener('pointermove', onPointerMove);
          window.removeEventListener('resize', resize);
          try {
            gl.deleteBuffer(buf);
            gl.deleteProgram(prog);
          } catch {}
        };
      }
    }

    // True 3D perspective net / WebGL fallback renderer on Canvas 2D
    const ctx = canvas.getContext('2d');
    if (!ctx) {
      return () => {
        alive = false;
        window.removeEventListener('pointermove', onPointerMove);
        window.removeEventListener('resize', resize);
      };
    }

    const { w: initW } = resize();
    const ptCount = initW <= 640 ? 28 : (contained ? 34 : 46);
    const pts = Array.from({ length: ptCount }, (_, i) => ({
      x: (Math.sin(i * 12.9898) * 0.5 + 0.5 - 0.5) * 2.1,
      y: (Math.cos(i * 78.233) * 0.5 + 0.5 - 0.5) * 1.4,
      z: ((i / ptCount) - 0.5) * 1.8,
      phase: i * 0.7,
    }));

    let last = 0;
    const loop3D = (now) => {
      if (!alive) return;
      rafId = window.requestAnimationFrame(loop3D);
      if (document.hidden || now - last < 33) return;
      last = now;

      const { w, h, dpr } = {
        w: canvas.width / Math.min(window.devicePixelRatio || 1, 1.5),
        h: canvas.height / Math.min(window.devicePixelRatio || 1, 1.5),
        dpr: Math.min(window.devicePixelRatio || 1, 1.5),
      };
      ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
      ctx.clearRect(0, 0, w, h);

      mouse.x += (mouse.tx - mouse.x) * 0.06;
      mouse.y += (mouse.ty - mouse.y) * 0.06;
      const t = (now - startTs) * 0.0005;
      const rotY = t + (mouse.x - 0.5) * 0.7;
      const rotX = (mouse.y - 0.5) * 0.4;
      const cy = Math.cos(rotY);
      const sy = Math.sin(rotY);
      const cx = Math.cos(rotX);
      const sx = Math.sin(rotX);

      const proj = [];
      for (const p of pts) {
        const py = p.y + Math.sin(t * 2 + p.phase) * 0.08;
        const x1 = p.x * cy - p.z * sy;
        const z1 = p.x * sy + p.z * cy;
        const y2 = py * cx - z1 * sx;
        const z2 = py * sx + z1 * cx + 2.6;
        const scale = (contained ? 260 : 420) / Math.max(0.6, z2);
        proj.push({ sx: w * 0.5 + x1 * scale, sy: h * 0.5 + y2 * scale, z: z2 });
      }

      const lineColor = contained ? '52, 211, 153' : brandRgb();
      const maxDist = contained ? 115 : 175;
      for (let i = 0; i < proj.length; i++) {
        const a = proj[i];
        for (let j = i + 1; j < proj.length; j++) {
          const b = proj[j];
          const dx = a.sx - b.sx;
          const dy = a.sy - b.sy;
          const d = Math.hypot(dx, dy);
          if (d < maxDist) {
            const alpha = (1 - d / maxDist) * (contained ? 0.45 : 0.24);
            ctx.strokeStyle = `rgba(${lineColor}, ${alpha.toFixed(3)})`;
            ctx.lineWidth = 1;
            ctx.beginPath();
            ctx.moveTo(a.sx, a.sy);
            ctx.lineTo(b.sx, b.sy);
            ctx.stroke();
          }
        }
      }
      for (const p of proj) {
        const r = Math.max(1.4, Math.min(3.5, 6.0 / p.z));
        ctx.fillStyle = `rgba(${lineColor}, ${contained ? 0.72 : 0.36})`;
        ctx.beginPath();
        ctx.arc(p.sx, p.sy, r, 0, Math.PI * 2);
        ctx.fill();
      }
    };
    rafId = window.requestAnimationFrame(loop3D);

    return () => {
      alive = false;
      if (rafId) window.cancelAnimationFrame(rafId);
      window.removeEventListener('pointermove', onPointerMove);
      window.removeEventListener('resize', resize);
    };
  }, [preset, contained]);

  return <canvas ref={canvasRef} className="vefx-backdrop-canvas" aria-hidden="true" />;
}
