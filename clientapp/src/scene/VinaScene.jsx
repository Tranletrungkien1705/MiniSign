// Lazy 3D scene for a dashboard. Source: harness/scene-kit. The page works without it: no WebGL = the area stays empty.
import React, { useEffect, useRef, useState } from 'react';
import './vinaScene.css';

const level = () => document.documentElement.getAttribute('data-vm') || 'on';

/** load: () => import('./vault.js') (module with build()); data: passed to setData; items: [{ label, note }] in the order of userData.i */
export function VinaScene({ load, data, items = [], onPick, label, className = '' }) {
  const canvas = useRef(null);
  const stage = useRef(null);
  const latest = useRef({});
  latest.current = { data, onPick };
  const [ready, setReady] = useState(false);
  const [on, setOn] = useState(-1);

  useEffect(() => {
    let gone = false;
    const id = setTimeout(() => Promise.all([import('./stage.js'), load()]).then(([{ createStage }, { build }]) => {
      if (gone) return;
      stage.current = createStage(canvas.current, build, { data: latest.current.data, onHover: setOn, onPick: latest.current.onPick && ((i) => latest.current.onPick(i)), onReady: () => setReady(true), onLost: () => setReady(false) });
      stage.current.setLevel(level());
    }).catch((err) => console.info('3D scene is off:', err.message)), 60); // let the numbers paint first
    const attr = new MutationObserver(() => stage.current?.setLevel(level()));
    attr.observe(document.documentElement, { attributes: true, attributeFilter: ['data-vm'] });
    return () => { gone = true; clearTimeout(id); attr.disconnect(); stage.current?.stop(); stage.current = null; };
  }, []); // eslint-disable-line react-hooks/exhaustive-deps
  useEffect(() => { stage.current?.setData(data); }, [data]);

  const focus = (i) => { setOn(i); stage.current?.focus(i); };
  const now = items[on];
  return (
    <div className={`vs${ready ? ' is-ready' : ''} ${className}`} data-hover={on} role="group" aria-label={label}>
      <canvas ref={canvas} aria-hidden="true" />
      <div className="vs-keys">
        {items.map((it, i) => <button key={it.label} type="button" onFocus={() => focus(i)} onBlur={() => focus(-1)} onClick={() => onPick?.(i)}>{`${it.label}: ${it.note}`}</button>)}
      </div>
      <p className="vs-now" aria-hidden="true">{now && <><span>{now.label}</span> <strong>{now.note}</strong></>}</p>
    </div>
  );
}
