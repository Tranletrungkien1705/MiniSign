import React, { createContext, useCallback, useContext, useEffect, useMemo, useState } from 'react';

const STORAGE_LANG_KEY = 'vc_lang';
const CACHE_PREFIX = 'vc_i18n_cache_v2_';
const CONFIG_CACHE_KEY = 'vc_sys_config_cache_v2';
const LANGS_CACHE_KEY = 'vc_i18n_langs_cache_v2';
const CACHE_TTL_MS = 5 * 60 * 1000;
const DEFAULT_SSO_ORIGIN =
  (typeof import.meta !== 'undefined' && import.meta.env?.VITE_SSO_ORIGIN) ||
  'https://minisso-pw2f.onrender.com';

const I18nContext = createContext({
  lang: 'vi',
  languages: ['vi', 'en'],
  setLang: () => {},
  t: (_key, fallback) => fallback || '',
  config: {},
  refreshI18n: async () => {},
});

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
  return DEFAULT_SSO_ORIGIN;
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

  const loadAll = useCallback(async (targetLang, bypassCache = false) => {
    const code = /^[a-z]{2,8}(-[a-z]{2,4})?$/i.test(String(targetLang || ''))
      ? String(targetLang).trim().toLowerCase()
      : 'vi';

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

  const t = useCallback((key, fallback = '') => {
    if (key && messages && Object.prototype.hasOwnProperty.call(messages, key) && messages[key]) {
      return messages[key];
    }
    return fallback || key || '';
  }, [messages]);

  const value = useMemo(() => ({ lang, languages, setLang, t, config, refreshI18n }), [lang, languages, setLang, t, config, refreshI18n]);
  return <I18nContext.Provider value={value}>{children}</I18nContext.Provider>;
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
            background: lang === code ? '#0f766e' : 'transparent',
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
