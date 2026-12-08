import React, { useEffect, useRef, useState } from 'react';
import { createPortal } from 'react-dom';
import responsiveCss from '../styles/vinacore-responsive.css?inline';

// Module-private WeakMap keeps closed ShadowRoot references unreachable from outer DOM scraping
const CLOSED_SHADOW_REGISTRY = new WeakMap();
let cachedSharedSheet = null;

function buildScopedCssText(extraCss = '') {
  const hostAwareCss = String(responsiveCss || '').replace(/:root\b/g, ':host, :root');
  return extraCss ? `${hostAwareCss}\n${extraCss}` : hostAwareCss;
}

function getSharedStyleSheet(extraCss = '') {
  if (typeof CSSStyleSheet === 'undefined' || !CSSStyleSheet.prototype?.replaceSync) {
    return null;
  }
  if (!extraCss && cachedSharedSheet) {
    return cachedSharedSheet;
  }
  try {
    const sheet = new CSSStyleSheet();
    sheet.replaceSync(buildScopedCssText(extraCss));
    if (!extraCss) {
      cachedSharedSheet = sheet;
    }
    return sheet;
  } catch {
    return null;
  }
}

/**
 * Isolates sensitive VinaCore UI subtrees inside a Closed Shadow DOM (`mode: 'closed'`)
 * so external DOM scrapers (`document.querySelector`, `el.shadowRoot`) cannot read or tamper
 * with protected widgets while preserving 60fps native rendering and zero layout flash.
 */
export function VinaSecureShadowHost({
  enabled = true,
  extraCss = '',
  className = '',
  style = undefined,
  children
}) {
  const hostRef = useRef(null);
  const [mountNode, setMountNode] = useState(null);

  useEffect(() => {
    if (!enabled) {
      setMountNode(null);
      return undefined;
    }

    const hostEl = hostRef.current;
    if (!hostEl || typeof hostEl.attachShadow !== 'function') {
      return undefined;
    }

    let record = CLOSED_SHADOW_REGISTRY.get(hostEl);
    if (!record) {
      const shadow = hostEl.attachShadow({ mode: 'closed' });
      const sheet = getSharedStyleSheet(extraCss);

      if (sheet && 'adoptedStyleSheets' in shadow) {
        shadow.adoptedStyleSheets = [sheet];
      } else {
        const styleEl = document.createElement('style');
        styleEl.textContent = buildScopedCssText(extraCss);
        shadow.appendChild(styleEl);
      }

      const container = document.createElement('div');
      container.className = 'vc-shadow-container';
      shadow.appendChild(container);
      record = { shadow, container };
      CLOSED_SHADOW_REGISTRY.set(hostEl, record);
    }

    setMountNode(record.container);
    return undefined;
  }, [enabled, extraCss]);

  if (!enabled) {
    return <>{children}</>;
  }

  return (
    <div ref={hostRef} className={className || undefined} style={style}>
      {mountNode ? createPortal(children, mountNode) : null}
    </div>
  );
}
