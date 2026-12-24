import React, { createContext, useCallback, useContext, useEffect, useMemo, useRef, useState } from 'react';
import { getSsoAuthority } from '../config/ssoAuthority.js';

const STORAGE_LANG_KEY = 'vc_lang';
const CACHE_PREFIX = 'vc_i18n_cache_v2_';
const CONFIG_CACHE_KEY = 'vc_sys_config_cache_v2';
const LANGS_CACHE_KEY = 'vc_i18n_langs_cache_v2';
const DOM_TR_CACHE_PREFIX = 'vc_dom_tr_v1_';
const CACHE_TTL_MS = 5 * 60 * 1000;
const DOM_DEBOUNCE_MS = 140;
const DOM_BATCH_SIZE = 40;
const MAX_DOM_CACHE_ENTRIES = 1500;
const DEFAULT_SSO_ORIGIN =
  (typeof import.meta !== 'undefined' && import.meta.env?.VITE_SSO_ORIGIN) ||
  'https://vinacore-minisso.vercel.app';

const SKIP_TAGS = new Set([
  'SCRIPT',
  'STYLE',
  'NOSCRIPT',
  'CODE',
  'PRE',
  'INPUT',
  'TEXTAREA',
  'SVG',
  'MATH',
  'KBD',
  'SAMP',
]);

const VI_DIACRITICS_RE =
  /[àáạảãâầấậẩẫăằắặẳẵèéẹẻẽêềếệểễìíịỉĩòóọỏõôồốộổỗơờớợởỡùúụủũưừứựửữỳýỵỷỹđ]/i;
const PURE_NUMERIC_SYMBOL_RE = /^[\d\s.,:;+\-*/%()[\]{}<>=!?@#&|~^$_•·—–/\\€£¥₫$°]+$/;
const URL_RE = /^(?:https?:\/\/|www\.|\/[a-z0-9._\-/]+$)/i;
const EMAIL_RE = /^[^\s@]+@[^\s@]+\.[^\s@]+$/;
const UUID_RE = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;
const SHORT_CODE_RE = /^[A-Z0-9_.\-:/#]{1,18}$/;
const PROTECTED_BRAND_RE =
  /^(?:VinaCore|MiniSSO|OIDC|JWT|MFA|SSO|PKCE|TOTP|RBAC|API|HTTP|HTTPS|JSON|XML|PDF|XLSX|CSV|Render|Cloudflare)$/i;

const TARGET_SCRIPT_RE = {
  ko: /[\uAC00-\uD7AF\u1100-\u11FF]/,
  ja: /[\u3040-\u30FF]/,
  zh: /[\u4E00-\u9FFF]/,
  'zh-cn': /[\u4E00-\u9FFF]/,
  'zh-tw': /[\u4E00-\u9FFF]/,
  th: /[\u0E00-\u0E7F]/,
  lo: /[\u0E80-\u0EFF]/,
  km: /[\u1780-\u17FF]/,
  ru: /[\u0400-\u04FF]/,
};

// WeakMap toàn cục giữ văn bản gốc để khôi phục 0ms khi quay về VI và tránh dịch chồng giữa các ngôn ngữ
const nodeOriginals = new WeakMap();
const nodeApplied = new WeakMap();
const memDomCaches = new Map();

function getDomCache(lang) {
  let map = memDomCaches.get(lang);
  if (map) return map;
  map = new Map();
  try {
    const raw = window.localStorage.getItem(DOM_TR_CACHE_PREFIX + lang);
    if (raw) {
      const obj = JSON.parse(raw);
      if (obj && typeof obj === 'object') {
        for (const [k, v] of Object.entries(obj)) {
          if (typeof v === 'string' && v.length > 0) map.set(k, v);
        }
      }
    }
  } catch {}
  memDomCaches.set(lang, map);
  return map;
}

function persistDomCache(lang, map) {
  try {
    if (map.size > MAX_DOM_CACHE_ENTRIES) {
      const overflow = map.size - MAX_DOM_CACHE_ENTRIES;
      let removed = 0;
      for (const k of map.keys()) {
        map.delete(k);
        if (++removed >= overflow) break;
      }
    }
    const obj = {};
    for (const [k, v] of map.entries()) obj[k] = v;
    window.localStorage.setItem(DOM_TR_CACHE_PREFIX + lang, JSON.stringify(obj));
  } catch {}
}

function isSkippableElement(el) {
  if (!el || el.nodeType !== 1) return true;
  if (SKIP_TAGS.has(el.tagName)) return true;
  if (el.closest?.('[data-no-translate], [translate="no"], [contenteditable="true"], code, pre, script, style, noscript, svg, math')) {
    return true;
  }
  // Ô dữ liệu (tên khách, số máy, địa chỉ) không được gửi ra máy chủ dịch; nhãn trạng thái và nút thì được.
  if (el.closest?.('td, .v, .mono, [data-private]') && !el.closest?.('.badge, .vc-badge, button, a.btn')) return true;
  return false;
}

function shouldAutoTranslateText(core, targetLang) {
  if (!core || core.length < 2 || core.length > 500) return false;
  if (PURE_NUMERIC_SYMBOL_RE.test(core)) return false;
  if (URL_RE.test(core) || EMAIL_RE.test(core) || UUID_RE.test(core)) return false;
  if (SHORT_CODE_RE.test(core) || PROTECTED_BRAND_RE.test(core)) return false;

  const hasVi = VI_DIACRITICS_RE.test(core);
  if (targetLang === 'en') return hasVi;

  const scriptRe = TARGET_SCRIPT_RE[targetLang];
  if (scriptRe && scriptRe.test(core) && !hasVi) return false;

  return hasVi || /[A-Za-z]{2,}/.test(core);
}

function splitWhitespace(text) {
  const core = text.trim();
  if (!core) return { lead: '', core: '', trail: '' };
  const idx = text.indexOf(core);
  return {
    lead: idx > 0 ? text.slice(0, idx) : '',
    core,
    trail: idx + core.length < text.length ? text.slice(idx + core.length) : '',
  };
}

function collectEligibleTextNodes() {
  if (typeof document === 'undefined' || !document.body) return [];
  const walker = document.createTreeWalker(document.body, NodeFilter.SHOW_TEXT);
  const nodes = [];
  let n;
  while ((n = walker.nextNode())) {
    const parent = n.parentElement;
    if (!parent || isSkippableElement(parent)) continue;
    const val = n.nodeValue;
    if (!val || !val.trim()) continue;
    nodes.push(n);
  }
  return nodes;
}

const I18nContext = createContext({
  lang: 'vi',
  languages: ['vi', 'en'],
  setLang: () => {},
  t: (_key, fallback) => fallback || '',
  config: {},
  refreshI18n: async () => {},
});

function isFresh(key) {
  try { return Date.now() - JSON.parse(window.sessionStorage.getItem(key)).ts < CACHE_TTL_MS; } catch { return false; }
}

function resolveSsoApiOrigin(ssoOrigin) {
  if (ssoOrigin) return String(ssoOrigin).replace(/\/+$/, '');
  if (typeof window !== 'undefined') {
    if (window.__VINACORE_CONFIG__?.ssoBaseUrl) {
      return String(window.__VINACORE_CONFIG__.ssoBaseUrl).replace(/\/+$/, '');
    }
    const h = window.location.hostname;
    const isLocalSso = (h === '127.0.0.1' || h === 'localhost') && window.location.port === '5099';
    if (h.includes('minisso') || isLocalSso) return '';
  }
  return getSsoAuthority() || DEFAULT_SSO_ORIGIN;
}

export function VinaI18nProvider({ children, ssoOrigin = '', defaultLang = 'vi' }) {
  const [lang, setLangState] = useState(() => {
    try {
      const saved = (window.localStorage.getItem(STORAGE_LANG_KEY) || '').trim().toLowerCase();
      if (/^[a-z]{2,8}(-[a-z]{2,4})?$/.test(saved)) return saved;
    } catch {}
    return defaultLang;
  });

  const [languages, setLanguages] = useState(() => {
    try {
      const raw = window.sessionStorage.getItem(LANGS_CACHE_KEY);
      if (raw) {
        const parsed = JSON.parse(raw);
        if (parsed && parsed.ts && Date.now() - parsed.ts < CACHE_TTL_MS && Array.isArray(parsed.languages) && parsed.languages.length > 0) {
          return parsed.languages;
        }
      }
    } catch {}
    return ['vi', 'en'];
  });

  const [messages, setMessages] = useState(() => {
    try {
      const savedLang = (window.localStorage.getItem(STORAGE_LANG_KEY) || defaultLang).trim().toLowerCase();
      const raw = window.sessionStorage.getItem(CACHE_PREFIX + savedLang);
      if (raw) {
        const parsed = JSON.parse(raw);
        if (parsed && parsed.ts && Date.now() - parsed.ts < CACHE_TTL_MS && parsed.messages) {
          return parsed.messages;
        }
      }
    } catch {}
    return {};
  });

  const [config, setConfig] = useState(() => {
    try {
      const raw = window.sessionStorage.getItem(CONFIG_CACHE_KEY);
      if (raw) {
        const parsed = JSON.parse(raw);
        if (parsed && parsed.ts && Date.now() - parsed.ts < CACHE_TTL_MS && parsed.config) {
          return parsed.config;
        }
      }
    } catch {}
    return {};
  });

  const base = resolveSsoApiOrigin(ssoOrigin);
  const langRef = useRef(lang);
  langRef.current = lang;
  const isApplyingDomRef = useRef(false);
  const inFlightKeysRef = useRef(new Set());
  const scanTimerRef = useRef(null);
  const domRunGenRef = useRef(0);
  const [translateDown, setTranslateDown] = useState(false);

  const loadAll = useCallback(async (targetLang, bypassCache = false) => {
    const code = /^[a-z]{2,8}(-[a-z]{2,4})?$/i.test(String(targetLang || ''))
      ? String(targetLang).trim().toLowerCase()
      : 'vi';

    if (!bypassCache && isFresh(CACHE_PREFIX + code) && isFresh(LANGS_CACHE_KEY) && isFresh(CONFIG_CACHE_KEY)) {
      try { setMessages(JSON.parse(window.sessionStorage.getItem(CACHE_PREFIX + code)).messages || {}); return; } catch {}
    }

    try {
      const resLangs = await fetch(`${base}/api/v1/i18n/languages`, { credentials: 'omit' });
      if (resLangs.ok) {
        const dataL = await resLangs.json();
        if (Array.isArray(dataL?.languages) && dataL.languages.length > 0) {
          setLanguages(dataL.languages);
          try {
            window.sessionStorage.setItem(LANGS_CACHE_KEY, JSON.stringify({ ts: Date.now(), languages: dataL.languages }));
          } catch {}
        }
      }
    } catch {}

    try {
      if (!bypassCache) {
        const cached = window.sessionStorage.getItem(CACHE_PREFIX + code);
        if (cached) {
          const parsed = JSON.parse(cached);
          if (parsed && parsed.ts && Date.now() - parsed.ts < CACHE_TTL_MS && parsed.messages) {
            setMessages(parsed.messages);
          }
        }
      }
      const res = await fetch(`${base}/api/v1/i18n/${encodeURIComponent(code)}`, { credentials: 'omit' });
      if (res.ok) {
        const data = await res.json();
        if (data && data.messages) {
          setMessages(data.messages);
          try {
            window.sessionStorage.setItem(CACHE_PREFIX + code, JSON.stringify({ ts: Date.now(), messages: data.messages }));
          } catch {}
        }
      }
    } catch {}

    try {
      const resCfg = await fetch(`${base}/api/v1/system/config`, { credentials: 'omit' });
      if (resCfg.ok) {
        const dataCfg = await resCfg.json();
        if (dataCfg && dataCfg.config) {
          setConfig(dataCfg.config);
          try {
            window.sessionStorage.setItem(CONFIG_CACHE_KEY, JSON.stringify({ ts: Date.now(), config: dataCfg.config }));
          } catch {}
        }
      }
    } catch {}
  }, [base]);

  useEffect(() => {
    if (typeof document !== 'undefined') document.documentElement.lang = lang;
    loadAll(lang, false);
  }, [lang, loadAll]);

  // ── DOM AUTO-TRANSLATOR (WeakMap + MutationObserver + debounce 140ms + localStorage) ──
  const restoreOriginalDom = useCallback(() => {
    if (typeof document === 'undefined' || !document.body) return;
    isApplyingDomRef.current = true;
    try {
      const walker = document.createTreeWalker(document.body, NodeFilter.SHOW_TEXT);
      let n;
      while ((n = walker.nextNode())) {
        if (!nodeOriginals.has(n)) continue;
        const applied = nodeApplied.get(n);
        if (applied !== undefined && n.nodeValue === applied) {
          n.nodeValue = nodeOriginals.get(n);
        }
        nodeApplied.delete(n);
      }
    } finally {
      isApplyingDomRef.current = false;
    }
  }, []);

  const runDomAutoTranslate = useCallback(async (targetLang, gen) => {
    if (typeof document === 'undefined' || !document.body) return;
    if (targetLang === 'vi' || langRef.current !== targetLang || domRunGenRef.current !== gen) return;

    const cache = getDomCache(targetLang);
    const nodes = collectEligibleTextNodes();
    const pendingByCore = new Map(); // core -> Array<{ node, lead, trail }>
    const immediateUpdates = [];

    for (const node of nodes) {
      const currentVal = node.nodeValue || '';
      const lastApplied = nodeApplied.get(node);
      let orig;
      if (lastApplied !== undefined && currentVal === lastApplied && nodeOriginals.has(node)) {
        orig = nodeOriginals.get(node);
      } else {
        orig = currentVal;
        nodeOriginals.set(node, orig);
        nodeApplied.delete(node);
      }

      const { lead, core, trail } = splitWhitespace(orig);
      if (!shouldAutoTranslateText(core, targetLang)) {
        if (currentVal !== orig) {
          immediateUpdates.push({ node, nextVal: orig, restoreOnly: true });
        }
        continue;
      }

      const cached = cache.get(core);
      if (cached !== undefined) {
        const nextVal = `${lead}${cached}${trail}`;
        if (currentVal !== nextVal) {
          immediateUpdates.push({ node, nextVal, restoreOnly: false });
        }
        continue;
      }

      if (!pendingByCore.has(core)) pendingByCore.set(core, []);
      pendingByCore.get(core).push({ node, lead, trail });
    }

    if (immediateUpdates.length > 0 && langRef.current === targetLang && domRunGenRef.current === gen) {
      isApplyingDomRef.current = true;
      try {
        for (const item of immediateUpdates) {
          item.node.nodeValue = item.nextVal;
          if (item.restoreOnly) nodeApplied.delete(item.node);
          else nodeApplied.set(item.node, item.nextVal);
        }
      } finally {
        isApplyingDomRef.current = false;
      }
    }

    const toFetch = [];
    for (const core of pendingByCore.keys()) {
      const fk = `${targetLang}\u001f${core}`;
      if (!inFlightKeysRef.current.has(fk)) {
        inFlightKeysRef.current.add(fk);
        toFetch.push(core);
      }
    }
    if (toFetch.length === 0) return;

    for (let i = 0; i < toFetch.length; i += DOM_BATCH_SIZE) {
      const chunk = toFetch.slice(i, i + DOM_BATCH_SIZE);
      try {
        const res = await fetch(`${base}/api/v1/i18n/translate-batch`, {
          method: 'POST',
          credentials: 'omit',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({ targetLang, texts: chunk }),
        });
        if (!res.ok) { setTranslateDown(true); continue; }
        setTranslateDown(false);
        const data = await res.json();
        const trMap = data?.translations;
        if (!trMap || typeof trMap !== 'object') continue;

        let changed = false;
        for (const core of chunk) {
          const val = trMap[core];
          if (typeof val === 'string' && val.trim().length > 0) {
            cache.set(core, val.trim());
            changed = true;
          }
        }
        if (changed) persistDomCache(targetLang, cache);

        if (langRef.current === targetLang && domRunGenRef.current === gen) {
          const applyChunk = () => {
            if (langRef.current !== targetLang || domRunGenRef.current !== gen) return;
            isApplyingDomRef.current = true;
            try {
              for (const core of chunk) {
                const tr = cache.get(core);
                if (!tr) continue;
                const targets = pendingByCore.get(core);
                if (!targets) continue;
                for (const { node, lead, trail } of targets) {
                  if (!node.isConnected) continue;
                  const orig = nodeOriginals.get(node);
                  if (orig === undefined) continue;
                  // Không ghi đè nếu React vừa thay đổi node sang chuỗi khác hoàn toàn
                  const cur = node.nodeValue || '';
                  const prevApplied = nodeApplied.get(node);
                  if (cur !== orig && cur !== prevApplied) continue;
                  const nextVal = `${lead}${tr}${trail}`;
                  if (cur !== nextVal) node.nodeValue = nextVal;
                  nodeApplied.set(node, nextVal);
                }
              }
            } finally {
              isApplyingDomRef.current = false;
            }
          };

          if (typeof window !== 'undefined' && typeof window.requestAnimationFrame === 'function') {
            window.requestAnimationFrame(applyChunk);
          } else {
            applyChunk();
          }
        }
      } catch {
        setTranslateDown(true); // giữ nguyên văn bản gốc
      } finally {
        for (const core of chunk) {
          inFlightKeysRef.current.delete(`${targetLang}\u001f${core}`);
        }
      }
    }
  }, [base]);

  useEffect(() => {
    if (typeof document === 'undefined' || !document.body) return undefined;

    if (scanTimerRef.current) {
      clearTimeout(scanTimerRef.current);
      scanTimerRef.current = null;
    }

    domRunGenRef.current += 1;
    const gen = domRunGenRef.current;

    if (lang === 'vi') {
      restoreOriginalDom();
      return undefined;
    }

    const scheduleScan = (delay = DOM_DEBOUNCE_MS) => {
      if (scanTimerRef.current) clearTimeout(scanTimerRef.current);
      scanTimerRef.current = setTimeout(() => {
        scanTimerRef.current = null;
        runDomAutoTranslate(lang, gen);
      }, delay);
    };

    // Quét lần đầu sau khi React commit xong DOM
    scheduleScan(60);

    const observer = new MutationObserver(() => {
      if (isApplyingDomRef.current) return;
      scheduleScan(DOM_DEBOUNCE_MS);
    });

    observer.observe(document.body, {
      childList: true,
      subtree: true,
      characterData: true,
    });

    return () => {
      observer.disconnect();
      if (scanTimerRef.current) {
        clearTimeout(scanTimerRef.current);
        scanTimerRef.current = null;
      }
    };
  }, [lang, messages, restoreOriginalDom, runDomAutoTranslate]);

  const setLang = useCallback((nextLang) => {
    const code = String(nextLang || 'vi').trim().toLowerCase();
    if (!/^[a-z]{2,8}(-[a-z]{2,4})?$/.test(code)) return;
    setLangState(code);
    try { window.localStorage.setItem(STORAGE_LANG_KEY, code); } catch {}
  }, []);

  const refreshI18n = useCallback(async () => {
    try {
      window.sessionStorage.removeItem(LANGS_CACHE_KEY);
      window.sessionStorage.removeItem(CONFIG_CACHE_KEY);
      languages.forEach((l) => window.sessionStorage.removeItem(CACHE_PREFIX + l));
    } catch {}
    await loadAll(lang, true);
  }, [lang, languages, loadAll]);

  const t = useCallback((key, fallback = '', vars = null) => {
    let text = (key && messages && Object.prototype.hasOwnProperty.call(messages, key) && messages[key])
      ? messages[key]
      : (fallback || key || '');
    if (vars && typeof vars === 'object') {
      for (const [vk, vv] of Object.entries(vars)) {
        text = text.replaceAll(`{${vk}}`, String(vv ?? ''));
      }
    }
    return text;
  }, [messages]);

  const value = useMemo(() => ({ lang, languages, setLang, t, config, refreshI18n }), [lang, languages, setLang, t, config, refreshI18n]);
  return (
    <I18nContext.Provider value={value}>
      {children}
      {translateDown && lang !== 'vi' && (
        <div role="status" data-no-translate="true" className="vc-i18n-down">
          Translation is unavailable. Some text stays in Vietnamese.
          <button type="button" onClick={() => setTranslateDown(false)} aria-label="Close">×</button>
        </div>
      )}
    </I18nContext.Provider>
  );
}

export function useVinaI18n() {
  return useContext(I18nContext);
}

/**
 * Nút chuyển ngôn ngữ ĐỘNG đọc trực tiếp từ DB MiniSSO (hỗ trợ thêm bất kỳ ngôn ngữ nào: VI, EN, ZH, JA, KO...).
 */
export function VinaLanguageSwitcher({ style = null }) {
  const { lang, languages, setLang } = useVinaI18n();
  const list = Array.isArray(languages) && languages.length > 0 ? languages : ['vi', 'en'];

  if (list.length > 3) {
    return (
      <select
        data-no-translate="true"
        aria-label="Chọn ngôn ngữ / Select language"
        value={lang}
        onChange={(e) => setLang(e.target.value)}
        style={{
          border: '1px solid #cbd5e1',
          borderRadius: 8,
          background: '#f8fafc',
          color: '#0f172a',
          padding: '4px 8px',
          fontSize: 12,
          fontWeight: 700,
          cursor: 'pointer',
          ...(style || {}),
        }}
      >
        {list.map((code) => (
          <option key={code} value={code}>{code.toUpperCase()}</option>
        ))}
      </select>
    );
  }

  return (
    <div
      data-no-translate="true"
      role="group"
      aria-label="Chuyển ngôn ngữ / Switch language"
      style={{
        display: 'inline-flex',
        alignItems: 'center',
        border: '1px solid #cbd5e1',
        borderRadius: 8,
        overflow: 'hidden',
        background: '#f8fafc',
        fontSize: 12,
        fontWeight: 700,
        ...(style || {}),
      }}
    >
      {list.map((code) => (
        <button
          key={code}
          type="button"
          onClick={() => setLang(code)}
          aria-pressed={lang === code}
          style={{
            border: 'none',
            padding: '5px 9px',
            cursor: 'pointer',
            background: lang === code ? 'var(--vc-brand)' : 'transparent',
            color: lang === code ? '#ffffff' : '#334155',
            fontWeight: 700,
            fontSize: 12,
          }}
        >
          {code.toUpperCase()}
        </button>
      ))}
    </div>
  );
}
